namespace HtmlParser;

public sealed partial class Parser
{
    // Start tags that close an open <p> and are otherwise inserted plainly.
    static readonly string[] BlockLike =
    {
        "address", "article", "aside", "blockquote", "center", "details", "dialog", "dir", "div", "dl",
        "fieldset", "figcaption", "figure", "footer", "header", "hgroup", "main", "menu", "nav", "ol",
        "p", "search", "section", "summary", "ul",
    };

    // The matching end tags, plus the elements whose end tag only closes an open element of that name.
    static readonly string[] BlockLikeEnd =
    {
        "address", "article", "aside", "blockquote", "button", "center", "details", "dialog", "dir",
        "div", "dl", "fieldset", "figcaption", "figure", "footer", "header", "hgroup", "listing",
        "main", "menu", "nav", "ol", "pre", "search", "section", "select", "summary", "ul",
    };

    static readonly string[] Headings = { "h1", "h2", "h3", "h4", "h5", "h6" };

    // ===== 13.2.6.4.7 "in body" =====================================================================

    void InBody(Token t)
    {
        switch (t.Kind)
        {
            case TokenKind.Character:
                if (t.Data == "\0") { Error("unexpected-null-character"); return; }
                ReconstructFormatting();
                InsertCharacters(t.Data);
                if (!IsWhitespace(t.Data) && !InTemplateContents) framesetOk = false;
                return;

            case TokenKind.Comment or TokenKind.ProcessingInstruction:
                InsertCommentLike(t);
                return;

            case TokenKind.Doctype:
                Error("unexpected-doctype");
                return;

            case TokenKind.Eof:
                if (templateModes.Count > 0) { InTemplate(t); return; }
                if (open.Exists(e => !e.IsOneOf("dd", "dt", "li", "optgroup", "option", "p", "rb", "rp", "rt",
                                                "rtc", "tbody", "td", "tfoot", "th", "thead", "tr", "body", "html")))
                    Error("eof-with-open-elements");
                StopParsing();
                return;

            case TokenKind.StartTag: InBodyStartTag(t); return;
            case TokenKind.EndTag: InBodyEndTag(t); return;
        }
    }

    void InBodyStartTag(Token t)
    {
        switch (t.Data)
        {
            case "html":
                Error("unexpected-start-tag");
                if (open.Exists(e => e.Is("template"))) return;
                foreach (var a in t.Attrs ?? new List<(string, string)>())
                    open[0].AddAttribute(new Attr(a.Item1, a.Item2));
                return;

            case "base" or "basefont" or "bgsound" or "link" or "meta" or "noframes"
                 or "script" or "style" or "template" or "title":
                InHead(t);
                return;

            case "body":
                Error("unexpected-start-tag");
                if (open.Count < 2 || !open[1].Is("body") || open.Exists(e => e.Is("template"))) return;
                framesetOk = false;
                foreach (var a in t.Attrs ?? new List<(string, string)>())
                    open[1].AddAttribute(new Attr(a.Item1, a.Item2));
                return;

            case "frameset":
                Error("unexpected-start-tag");
                if (open.Count < 2 || !open[1].Is("body") || !framesetOk) return;
                open[1].Remove();
                while (open.Count > 1) open.RemoveAt(open.Count - 1);
                InsertHtmlElement(t);
                mode = Mode.InFrameset;
                return;

            case var n when Array.IndexOf(BlockLike, n) >= 0:
                if (InButtonScope("p")) ClosePElement();
                InsertHtmlElement(t);
                return;

            case var n when Array.IndexOf(Headings, n) >= 0:
                if (InButtonScope("p")) ClosePElement();
                if (CurrentNode.IsOneOf(Headings)) { Error("nested-heading"); open.RemoveAt(open.Count - 1); }
                InsertHtmlElement(t);
                return;

            case "pre" or "listing":
                if (InButtonScope("p")) ClosePElement();
                InsertHtmlElement(t);
                ignoreNextLf = true;
                framesetOk = false;
                return;

            case "form":
                if (form is not null && !InTemplateContents) { Error("unexpected-form"); return; }
                if (InButtonScope("p")) ClosePElement();
                var insideTemplate = InTemplateContents;
                var f = InsertHtmlElement(t);
                if (!insideTemplate) form = f;
                return;

            case "li":
                framesetOk = false;
                for (var i = open.Count - 1; i >= 0; i--)
                {
                    var node = open[i];
                    if (node.Is("li")) { GenerateImpliedEndTags("li"); PopUntil("li"); break; }
                    if (IsSpecial(node) && !node.IsOneOf("address", "div", "p")) break;
                }
                if (InButtonScope("p")) ClosePElement();
                InsertHtmlElement(t);
                return;

            case "dd" or "dt":
                framesetOk = false;
                for (var i = open.Count - 1; i >= 0; i--)
                {
                    var node = open[i];
                    if (node.IsOneOf("dd", "dt"))
                    {
                        GenerateImpliedEndTags(node.Name);
                        PopUntil(node.Name);
                        break;
                    }
                    if (IsSpecial(node) && !node.IsOneOf("address", "div", "p")) break;
                }
                if (InButtonScope("p")) ClosePElement();
                InsertHtmlElement(t);
                return;

            case "plaintext":
                if (InButtonScope("p")) ClosePElement();
                InsertHtmlElement(t);
                tk.State = State.Plaintext;
                return;

            case "button":
                if (InScope("button"))
                {
                    Error("nested-button");
                    GenerateImpliedEndTags();
                    PopUntil("button");
                }
                ReconstructFormatting();
                InsertHtmlElement(t);
                framesetOk = false;
                return;

            case "a":
                var existing = FormattingAfterMarker("a");
                if (existing is not null)
                {
                    Error("nested-a");
                    var endA = new Token(TokenKind.EndTag, "a");
                    if (AdoptionAgency(endA)) AnyOtherEndTag(endA);
                    formatting.Remove(existing);
                    open.Remove(existing);
                }
                ReconstructFormatting();
                PushFormatting(InsertHtmlElement(t));
                return;

            case "b" or "big" or "code" or "em" or "font" or "i" or "s" or "small"
                 or "strike" or "strong" or "tt" or "u":
                ReconstructFormatting();
                PushFormatting(InsertHtmlElement(t));
                return;

            case "nobr":
                ReconstructFormatting();
                if (InScope("nobr"))
                {
                    Error("nested-nobr");
                    var endNobr = new Token(TokenKind.EndTag, "nobr");
                    if (AdoptionAgency(endNobr)) AnyOtherEndTag(endNobr);
                    ReconstructFormatting();
                }
                PushFormatting(InsertHtmlElement(t));
                return;

            case "applet" or "marquee" or "object":
                ReconstructFormatting();
                InsertHtmlElement(t);
                formatting.Add(null);
                framesetOk = false;
                return;

            case "table":
                if (doc.Mode != "quirks" && InButtonScope("p")) ClosePElement();
                InsertHtmlElement(t);
                framesetOk = false;
                mode = Mode.InTable;
                return;

            case "area" or "br" or "embed" or "img" or "keygen" or "wbr":
                ReconstructFormatting();
                InsertHtmlElement(t);
                open.RemoveAt(open.Count - 1);
                Ack();
                framesetOk = false;
                return;

            case "input":
                if (InScope("select")) { Error("input-closes-select"); PopUntil("select"); }
                else if (Fragment && context!.Is("select")) { Error("input-in-select-fragment"); return; }
                ReconstructFormatting();
                InsertHtmlElement(t);
                open.RemoveAt(open.Count - 1);
                Ack();
                if ((t.Attrs?.Find(a => a.Name == "type").Value ?? "").ToLowerInvariant() != "hidden") framesetOk = false;
                return;

            case "param" or "source" or "track":
                InsertHtmlElement(t);
                open.RemoveAt(open.Count - 1);
                Ack();
                return;

            case "hr":
                if (InButtonScope("p")) ClosePElement();
                if (CurrentNode.Is("option")) open.RemoveAt(open.Count - 1);
                if (CurrentNode.Is("optgroup")) open.RemoveAt(open.Count - 1);
                InsertHtmlElement(t);
                open.RemoveAt(open.Count - 1);
                Ack();
                framesetOk = false;
                return;

            case "image":
                Error("image-start-tag");
                InBodyStartTag(t with { Data = "img" });
                return;

            case "textarea":
                InsertHtmlElement(t);
                ignoreNextLf = true;
                tk.State = State.Rcdata;
                originalMode = mode;
                framesetOk = false;
                mode = Mode.Text;
                return;

            case "xmp":
                if (InButtonScope("p")) ClosePElement();
                ReconstructFormatting();
                framesetOk = false;
                ParseTextElement(t, State.Rawtext);
                return;

            case "iframe":
                framesetOk = false;
                ParseTextElement(t, State.Rawtext);
                return;

            case "noembed":
                ParseTextElement(t, State.Rawtext);
                return;

            case "noscript" when Scripting:
                ParseTextElement(t, State.Rawtext);
                return;

            case "select":
                // Customizable select (2025): a nested select closes the open one instead of nesting.
                if (Fragment && context!.Is("select")) { Error("unexpected-select"); return; }
                if (InScope("select"))
                {
                    Error("nested-select");
                    PopUntil("select");
                    return;
                }
                ReconstructFormatting();
                InsertHtmlElement(t);
                framesetOk = false;
                return;

            case "option":
                if (CurrentNode.Is("option")) open.RemoveAt(open.Count - 1);
                ReconstructFormatting();
                InsertHtmlElement(t);
                return;

            case "optgroup":
                if (CurrentNode.Is("option")) open.RemoveAt(open.Count - 1);
                if (CurrentNode.Is("optgroup")) open.RemoveAt(open.Count - 1);
                ReconstructFormatting();
                InsertHtmlElement(t);
                return;

            case "rb" or "rtc":
                if (InScope("ruby")) GenerateImpliedEndTags();
                if (!CurrentNode.Is("ruby")) Error("unexpected-ruby-child");
                InsertHtmlElement(t);
                return;

            case "rp" or "rt":
                if (InScope("ruby")) GenerateImpliedEndTags("rtc");
                if (!CurrentNode.IsOneOf("ruby", "rtc")) Error("unexpected-ruby-child");
                InsertHtmlElement(t);
                return;

            case "math":
                ReconstructFormatting();
                InsertAdjustedForeign(t, Ns.MathML);
                return;

            case "svg":
                ReconstructFormatting();
                InsertAdjustedForeign(t, Ns.Svg);
                return;

            case "caption" or "col" or "colgroup" or "frame" or "head"
                 or "tbody" or "td" or "tfoot" or "th" or "thead" or "tr":
                Error("unexpected-start-tag");
                return;

            default:
                ReconstructFormatting();
                InsertHtmlElement(t);
                return;
        }
    }

    void InBodyEndTag(Token t)
    {
        switch (t.Data)
        {
            case "template": InHead(t); return;

            case "body":
                if (!InScope("body")) { Error("unexpected-end-tag"); return; }
                CheckBodyClose();
                mode = Mode.AfterBody;
                return;

            case "html":
                if (!InScope("body")) { Error("unexpected-end-tag"); return; }
                CheckBodyClose();
                mode = Mode.AfterBody;
                reprocess = true;
                return;

            case var n when Array.IndexOf(BlockLikeEnd, n) >= 0:
                if (!InScope(n)) { Error("unexpected-end-tag"); return; }
                GenerateImpliedEndTags();
                if (!CurrentNode.Is(n)) Error("unexpected-end-tag");
                PopUntil(n);
                return;

            case "form":
                if (!InTemplateContents)
                {
                    var node = form;
                    form = null;
                    if (node is null || !InScope(node)) { Error("unexpected-end-tag"); return; }
                    GenerateImpliedEndTags();
                    if (CurrentNode != node) Error("unexpected-end-tag");
                    open.Remove(node);
                }
                else
                {
                    if (!InScope("form")) { Error("unexpected-end-tag"); return; }
                    GenerateImpliedEndTags();
                    if (!CurrentNode.Is("form")) Error("unexpected-end-tag");
                    PopUntil("form");
                }
                return;

            case "p":
                if (!InButtonScope("p"))
                {
                    Error("unexpected-end-tag");
                    InsertHtmlElement(Start("p"));
                }
                ClosePElement();
                return;

            case "li":
                if (!InListItemScope("li")) { Error("unexpected-end-tag"); return; }
                GenerateImpliedEndTags("li");
                if (!CurrentNode.Is("li")) Error("unexpected-end-tag");
                PopUntil("li");
                return;

            case "dd" or "dt":
                if (!InScope(t.Data)) { Error("unexpected-end-tag"); return; }
                GenerateImpliedEndTags(t.Data);
                if (!CurrentNode.Is(t.Data)) Error("unexpected-end-tag");
                PopUntil(t.Data);
                return;

            case var n when Array.IndexOf(Headings, n) >= 0:
                if (!Array.Exists(Headings, InScopeNoExtra)) { Error("unexpected-end-tag"); return; }
                GenerateImpliedEndTags();
                if (!CurrentNode.Is(n)) Error("unexpected-end-tag");
                while (open.Count > 0)
                {
                    var e = open[^1];
                    open.RemoveAt(open.Count - 1);
                    if (e.IsOneOf(Headings)) break;
                }
                return;

            case "a" or "b" or "big" or "code" or "em" or "font" or "i" or "nobr" or "s"
                 or "small" or "strike" or "strong" or "tt" or "u":
                if (AdoptionAgency(t)) AnyOtherEndTag(t);
                return;

            case "applet" or "marquee" or "object":
                if (!InScope(t.Data)) { Error("unexpected-end-tag"); return; }
                GenerateImpliedEndTags();
                if (!CurrentNode.Is(t.Data)) Error("unexpected-end-tag");
                PopUntil(t.Data);
                ClearFormattingToMarker();
                return;

            case "br":
                Error("br-end-tag");
                InBodyStartTag(Start("br"));
                return;

            default:
                AnyOtherEndTag(t);
                return;
        }
    }

    bool InScopeNoExtra(string name) => InScope(name);

    void CheckBodyClose()
    {
        if (open.Exists(e => !e.IsOneOf("dd", "dt", "li", "optgroup", "option", "p", "rb", "rp", "rt",
                                        "rtc", "tbody", "td", "tfoot", "th", "thead", "tr", "body", "html")))
            Error("unexpected-end-tag");
    }

    void AnyOtherEndTag(Token t)
    {
        for (var i = open.Count - 1; i >= 0; i--)
        {
            var node = open[i];
            if (node.Namespace == Ns.Html && node.Name == t.Data)
            {
                GenerateImpliedEndTags(t.Data);
                if (node != CurrentNode) Error("unexpected-end-tag");
                while (open.Count > i) open.RemoveAt(open.Count - 1);
                return;
            }
            if (IsSpecial(node)) { Error("unexpected-end-tag"); return; }
        }
    }

    Element? FormattingAfterMarker(string name)
    {
        for (var i = formatting.Count - 1; i >= 0; i--)
        {
            if (formatting[i] is null) return null;
            if (formatting[i]!.Is(name)) return formatting[i];
        }
        return null;
    }

    // ===== the adoption agency algorithm (13.2.6.4.7) ===============================================

    /// <summary>Returns true when the caller should fall back to the "any other end tag" steps.</summary>
    bool AdoptionAgency(Token t)
    {
        var subject = t.Data;

        if (CurrentNode.Is(subject) && !formatting.Contains(CurrentNode))
        {
            open.RemoveAt(open.Count - 1);
            return false;
        }

        for (var outer = 0; outer < 8; outer++)
        {
            var fmt = FormattingAfterMarker(subject);
            if (fmt is null) return true;

            if (!open.Contains(fmt)) { Error("adoption-agency-1"); formatting.Remove(fmt); return false; }
            if (!InScope(fmt)) { Error("adoption-agency-2"); return false; }
            if (fmt != CurrentNode) Error("adoption-agency-3");

            var fmtIndex = open.IndexOf(fmt);
            var furthestIndex = -1;
            for (var i = fmtIndex + 1; i < open.Count; i++)
                if (IsSpecial(open[i])) { furthestIndex = i; break; }

            if (furthestIndex < 0)
            {
                PopUntil(fmt);
                formatting.Remove(fmt);
                return false;
            }

            var furthestBlock = open[furthestIndex];
            var commonAncestor = open[fmtIndex - 1];
            var bookmark = formatting.IndexOf(fmt);

            var nodeIndex = furthestIndex;
            Element node = furthestBlock, lastNode = furthestBlock;

            for (var inner = 1; ; inner++)
            {
                nodeIndex--;
                node = open[nodeIndex];
                if (node == fmt) break;

                if (inner > 3 && formatting.Contains(node)) formatting.Remove(node);
                if (!formatting.Contains(node)) { open.RemoveAt(nodeIndex); continue; }

                var replacement = new Element(node.Name, node.Namespace) { Form = node.Form };
                foreach (var a in node.Attributes) replacement.AddAttribute(a);
                formatting[formatting.IndexOf(node)] = replacement;
                open[nodeIndex] = replacement;
                node = replacement;

                if (lastNode == furthestBlock) bookmark = formatting.IndexOf(node) + 1;

                node.Append(lastNode);
                lastNode = node;
            }

            var place = AppropriatePlace(commonAncestor);
            place.Parent.InsertBefore(lastNode, place.Before);

            var newFmt = new Element(fmt.Name, fmt.Namespace) { Form = fmt.Form };
            foreach (var a in fmt.Attributes) newFmt.AddAttribute(a);
            foreach (var child in furthestBlock.Children.ToList()) newFmt.Append(child);
            furthestBlock.Append(newFmt);

            formatting.Remove(fmt);
            formatting.Insert(Math.Min(bookmark, formatting.Count), newFmt);

            open.Remove(fmt);
            open.Insert(open.IndexOf(furthestBlock) + 1, newFmt);
        }

        return false;
    }

    // ===== 13.2.6.5 foreign content =================================================================

    void InsertAdjustedForeign(Token t, string ns)
    {
        var attrs = (t.Attrs ?? new List<(string, string)>())
            .Select(a => new Attr(a.Item1, a.Item2))
            .Select(a => ns == Ns.MathML ? Foreign.AdjustMathML(a) : a)
            .Select(a => ns == Ns.Svg && Foreign.SvgAttributes.TryGetValue(a.Name, out var fixedName)
                            ? a with { Name = fixedName } : a)
            .Select(Foreign.AdjustForeign)
            .ToList();

        var name = ns == Ns.Svg && Foreign.SvgTagNames.TryGetValue(t.Data, out var svgName) ? svgName : t.Data;

        var place = AppropriatePlace();
        var e = new Element(name, ns);
        foreach (var a in attrs) e.AddAttribute(a);
        if (form is not null && !open.Exists(x => x.Is("template")) && IsFormAssociated(e)) e.Form = form;
        place.Parent.InsertBefore(e, place.Before);
        open.Add(e);

        if (t.SelfClosing) { open.RemoveAt(open.Count - 1); Ack(); }
    }

    static readonly string[] ForeignBreakout =
    {
        "b", "big", "blockquote", "body", "br", "center", "code", "dd", "div", "dl", "dt", "em", "embed",
        "h1", "h2", "h3", "h4", "h5", "h6", "head", "hr", "i", "img", "li", "listing", "menu", "meta",
        "nobr", "ol", "p", "pre", "ruby", "s", "small", "span", "strong", "strike", "sub", "sup",
        "table", "tt", "u", "ul", "var",
    };

    void HandleForeign(Token t)
    {
        switch (t.Kind)
        {
            case TokenKind.Character:
                if (t.Data == "\0") { Error("unexpected-null-character"); InsertCharacters("\uFFFD"); return; }
                InsertCharacters(t.Data);
                if (!IsWhitespace(t.Data)) framesetOk = false;
                return;

            case TokenKind.Comment or TokenKind.ProcessingInstruction:
                InsertCommentLike(t);
                return;

            case TokenKind.Doctype:
                Error("unexpected-doctype");
                return;

            case TokenKind.StartTag:
                var breakout = Array.IndexOf(ForeignBreakout, t.Data) >= 0
                    || (t.Data == "font" && (t.Attrs ?? new List<(string, string)>())
                            .Exists(a => a.Name is "color" or "face" or "size"));
                if (breakout)
                {
                    Error("html-start-tag-in-foreign-content");
                    while (!(CurrentNode.Namespace == Ns.Html
                             || IsMathMlTextIntegrationPoint(CurrentNode) || IsHtmlIntegrationPoint(CurrentNode)))
                        open.RemoveAt(open.Count - 1);
                    HandleHtml(t);   // spec: reprocess "in HTML content", bypassing the dispatcher
                    return;
                }
                InsertAdjustedForeign(t, AdjustedCurrentNode.Namespace);
                return;

            case TokenKind.EndTag:
                if (t.Data is "br" or "p")
                {
                    Error("html-end-tag-in-foreign-content");
                    while (!(CurrentNode.Namespace == Ns.Html
                             || IsMathMlTextIntegrationPoint(CurrentNode) || IsHtmlIntegrationPoint(CurrentNode)))
                        open.RemoveAt(open.Count - 1);
                    HandleHtml(t);
                    return;
                }
                if (t.Data == "script" && CurrentNode.Namespace == Ns.Svg && CurrentNode.Name == "script")
                {
                    open.RemoveAt(open.Count - 1);
                    return;
                }
                if (CurrentNode.Name.ToLowerInvariant() != t.Data) Error("unexpected-end-tag");
                for (var i = open.Count - 1; ; i--)
                {
                    if (i == 0) return;                       // the topmost element: fragment case
                    if (open[i].Name.ToLowerInvariant() == t.Data)
                    {
                        while (open.Count > i) open.RemoveAt(open.Count - 1);
                        return;
                    }
                    // Once the walk reaches an HTML element the token is handled in HTML content instead.
                    if (open[i - 1].Namespace == Ns.Html) { HandleHtml(t); return; }
                }
        }
    }
}
