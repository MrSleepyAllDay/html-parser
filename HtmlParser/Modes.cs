namespace HtmlParser;

public sealed partial class Parser
{
    bool ack;                                   // self-closing flag acknowledged for the current start tag
    void Ack() => ack = true;
    void Error(string code) => tk.Errors.Add(code);

    static Token Start(string name) => new(TokenKind.StartTag, name, Attrs: new List<(string, string)>());

    bool IsCommentLike(Token t) => t.Kind is TokenKind.Comment or TokenKind.ProcessingInstruction;

    void InsertCommentLike(Token t, (Node Parent, Node? Before)? at = null)
    {
        if (t.Kind == TokenKind.Comment) InsertComment(t, at); else InsertProcessingInstruction(t, at);
    }

    void HandleHtml(Token t)
    {
        switch (mode)
        {
            case Mode.Initial: Initial(t); break;
            case Mode.BeforeHtml: BeforeHtml(t); break;
            case Mode.BeforeHead: BeforeHead(t); break;
            case Mode.InHead: InHead(t); break;
            case Mode.InHeadNoscript: InHeadNoscript(t); break;
            case Mode.AfterHead: AfterHead(t); break;
            case Mode.InBody: InBody(t); break;
            case Mode.Text: TextMode(t); break;
            case Mode.InTable: InTable(t); break;
            case Mode.InTableText: InTableText(t); break;
            case Mode.InCaption: InCaption(t); break;
            case Mode.InColumnGroup: InColumnGroup(t); break;
            case Mode.InTableBody: InTableBody(t); break;
            case Mode.InRow: InRow(t); break;
            case Mode.InCell: InCell(t); break;
            case Mode.InTemplate: InTemplate(t); break;
            case Mode.AfterBody: AfterBody(t); break;
            case Mode.InFrameset: InFrameset(t); break;
            case Mode.AfterFrameset: AfterFrameset(t); break;
            case Mode.AfterAfterBody: AfterAfterBody(t); break;
            case Mode.AfterAfterFrameset: AfterAfterFrameset(t); break;
        }
    }

    // ===== 13.2.6.4.1 "initial" =====================================================================

    void Initial(Token t)
    {
        if (t.Kind == TokenKind.Character && IsWhitespace(t.Data)) return;
        if (IsCommentLike(t)) { InsertCommentLike(t, (doc, null)); return; }
        if (t.Kind == TokenKind.Doctype)
        {
            if (t.Data != "html" || t.PublicId is not null
                || (t.SystemId is not null && t.SystemId != "about:legacy-compat"))
                Error("non-conforming-doctype");
            doc.Append(new DocumentType(t.Data, t.PublicId, t.SystemId));
            doc.Mode = Foreign.DocumentMode(t.Data, t.PublicId, t.SystemId, t.ForceQuirks, false);
            mode = Mode.BeforeHtml;
            return;
        }
        Error("missing-doctype");
        doc.Mode = "quirks";
        mode = Mode.BeforeHtml;
        reprocess = true;
    }

    // ===== 13.2.6.4.2 "before html" =================================================================

    void BeforeHtml(Token t)
    {
        if (t.Kind == TokenKind.Doctype) { Error("unexpected-doctype"); return; }
        if (IsCommentLike(t)) { InsertCommentLike(t, (doc, null)); return; }
        if (t.Kind == TokenKind.Character && IsWhitespace(t.Data)) return;

        if (t.Kind == TokenKind.StartTag && t.Data == "html")
        {
            var e = CreateElementForToken(t, Ns.Html, doc);
            doc.Append(e);
            open.Add(e);
            mode = Mode.BeforeHead;
            return;
        }
        if (t.Kind == TokenKind.EndTag && t.Data is not ("head" or "body" or "html" or "br")) { Error("unexpected-end-tag"); return; }

        var html = new Element("html");
        doc.Append(html);
        open.Add(html);
        mode = Mode.BeforeHead;
        reprocess = true;
    }

    // ===== 13.2.6.4.3 "before head" =================================================================

    void BeforeHead(Token t)
    {
        if (t.Kind == TokenKind.Character && IsWhitespace(t.Data)) return;
        if (IsCommentLike(t)) { InsertCommentLike(t); return; }
        if (t.Kind == TokenKind.Doctype) { Error("unexpected-doctype"); return; }
        if (t.Kind == TokenKind.StartTag && t.Data == "html") { InBody(t); return; }
        if (t.Kind == TokenKind.StartTag && t.Data == "head")
        {
            head = InsertHtmlElement(t);
            mode = Mode.InHead;
            return;
        }
        if (t.Kind == TokenKind.EndTag && t.Data is not ("head" or "body" or "html" or "br")) { Error("unexpected-end-tag"); return; }

        head = InsertHtmlElement(Start("head"));
        mode = Mode.InHead;
        reprocess = true;
    }

    // ===== 13.2.6.4.4 "in head" =====================================================================

    void InHead(Token t)
    {
        if (t.Kind == TokenKind.Character && IsWhitespace(t.Data)) { InsertCharacters(t.Data); return; }
        if (IsCommentLike(t)) { InsertCommentLike(t); return; }
        if (t.Kind == TokenKind.Doctype) { Error("unexpected-doctype"); return; }

        if (t.Kind == TokenKind.StartTag)
            switch (t.Data)
            {
                case "html": InBody(t); return;
                case "base" or "basefont" or "bgsound" or "link" or "meta":
                    if (t.Data == "meta") { NoteMetaEncoding(t); NoteContentLanguage(t); }
                    InsertHtmlElement(t);
                    open.RemoveAt(open.Count - 1);
                    Ack();
                    return;
                case "title": ParseTextElement(t, State.Rcdata); return;
                case "noscript" when Scripting: ParseTextElement(t, State.Rawtext); return;
                case "noframes" or "style": ParseTextElement(t, State.Rawtext); return;
                case "noscript":
                    InsertHtmlElement(t);
                    mode = Mode.InHeadNoscript;
                    return;
                case "script": ParseTextElement(t, State.ScriptData); return;
                case "template":
                {
                    var tpl = InsertTemplate(t);
                    formatting.Add(null);
                    if (open.Exists(e => e.Is("body"))) framesetOk = false;
                    mode = Mode.InTemplate;
                    PushTemplateMode();
                    // spec: a patching template's contents are parsed as content of what they patch into.
                    if (tpl.InsertionTarget is not null && CurrentNode == tpl)
                        templateModes[^1] = mode = tpl.TemplateContentNamespace == Ns.Html ? Mode.InTemplate : Mode.InBody;
                    return;
                }
                case "head": Error("unexpected-start-tag"); return;
            }

        if (t.Kind == TokenKind.EndTag)
            switch (t.Data)
            {
                case "head": open.RemoveAt(open.Count - 1); mode = Mode.AfterHead; return;
                case "body" or "html" or "br": break;
                case "template":
                    if (!open.Exists(e => e.Is("template"))) { Error("unexpected-end-tag"); return; }
                    GenerateImpliedEndTagsThoroughly();
                    if (!CurrentNode.Is("template")) Error("unexpected-end-tag");

                    // spec: a patching template's markers go once its contents are in place.
                    var template = open.FindLast(e => e.Is("template"))!;
                    if (template.InsertionTarget is not null)
                    {
                        template.InsertionStart?.Remove();
                        template.InsertionEnd?.Remove();
                        template.InsertionTarget = template.InsertionStart = template.InsertionEnd = null;
                    }

                    PopUntil("template");
                    ClearFormattingToMarker();
                    if (templateModes.Count > 0) templateModes.RemoveAt(templateModes.Count - 1);
                    ResetInsertionMode();
                    return;
                default: Error("unexpected-end-tag"); return;
            }

        open.RemoveAt(open.Count - 1);          // pop the head element
        mode = Mode.AfterHead;
        reprocess = true;
    }

    // ===== 13.2.6.4.5 "in head noscript" ============================================================

    void InHeadNoscript(Token t)
    {
        if (t.Kind == TokenKind.Doctype) { Error("unexpected-doctype"); return; }
        if (t.Kind == TokenKind.StartTag && t.Data == "html") { InBody(t); return; }
        if (t.Kind == TokenKind.EndTag && t.Data == "noscript")
        {
            open.RemoveAt(open.Count - 1);
            mode = Mode.InHead;
            return;
        }
        if ((t.Kind == TokenKind.Character && IsWhitespace(t.Data)) || IsCommentLike(t)
            || (t.Kind == TokenKind.StartTag && t.Data is "basefont" or "bgsound" or "link" or "meta" or "noframes" or "style"))
        { InHead(t); return; }

        if (t.Kind == TokenKind.StartTag && t.Data is "head" or "noscript") { Error("unexpected-start-tag"); return; }
        if (t.Kind == TokenKind.EndTag && t.Data != "br") { Error("unexpected-end-tag"); return; }

        Error("unexpected-token-in-noscript");
        open.RemoveAt(open.Count - 1);
        mode = Mode.InHead;
        reprocess = true;
    }

    // ===== 13.2.6.4.6 "after head" ==================================================================

    void AfterHead(Token t)
    {
        if (t.Kind == TokenKind.Character && IsWhitespace(t.Data)) { InsertCharacters(t.Data); return; }
        if (IsCommentLike(t)) { InsertCommentLike(t); return; }
        if (t.Kind == TokenKind.Doctype) { Error("unexpected-doctype"); return; }

        if (t.Kind == TokenKind.StartTag)
            switch (t.Data)
            {
                case "html": InBody(t); return;
                case "body":
                    InsertHtmlElement(t);
                    framesetOk = false;
                    mode = Mode.InBody;
                    return;
                case "frameset":
                    InsertHtmlElement(t);
                    mode = Mode.InFrameset;
                    return;
                case "base" or "basefont" or "bgsound" or "link" or "meta" or "noframes"
                     or "script" or "style" or "template" or "title":
                    Error("unexpected-start-tag");
                    open.Add(head!);
                    InHead(t);
                    open.Remove(head!);
                    return;
                case "head": Error("unexpected-start-tag"); return;
            }

        if (t.Kind == TokenKind.EndTag)
        {
            if (t.Data == "template") { InHead(t); return; }
            if (t.Data is not ("body" or "html" or "br")) { Error("unexpected-end-tag"); return; }
        }

        InsertHtmlElement(Start("body"));
        mode = Mode.InBody;
        reprocess = true;
    }

    // ===== 13.2.6.4.8 "text" ========================================================================

    void TextMode(Token t)
    {
        if (t.Kind == TokenKind.Character) { InsertCharacters(t.Data); return; }
        if (t.Kind == TokenKind.Eof)
        {
            Error("eof-in-text");
            open.RemoveAt(open.Count - 1);
            mode = originalMode;
            reprocess = true;
            return;
        }
        if (t.Kind == TokenKind.EndTag)
        {
            var current = CurrentNode;
            open.RemoveAt(open.Count - 1);
            mode = originalMode;
            if (t.Data == "script" && current.Is("script") && host is not null) RunScriptElement(current, svg: false);
        }
    }

    // ===== 13.2.6.4.9 "in table" ====================================================================

    static readonly string[] ClearTable = { "table", "template", "html" };
    static readonly string[] ClearTableBody = { "tbody", "tfoot", "thead", "template", "html" };
    static readonly string[] ClearTableRow = { "tr", "template", "html" };

    void ClearStackBackTo(string[] names)
    {
        while (!CurrentNode.IsOneOf(names)) open.RemoveAt(open.Count - 1);
    }

    void InTable(Token t)
    {
        if (t.Kind == TokenKind.Character && CurrentNode.IsOneOf("table", "tbody", "template", "tfoot", "thead", "tr"))
        {
            pendingTableChars.Clear();
            originalMode = mode;
            mode = Mode.InTableText;
            reprocess = true;
            return;
        }
        if (IsCommentLike(t)) { InsertCommentLike(t); return; }
        if (t.Kind == TokenKind.Doctype) { Error("unexpected-doctype"); return; }

        if (t.Kind == TokenKind.StartTag)
            switch (t.Data)
            {
                case "caption":
                    ClearStackBackTo(ClearTable);
                    formatting.Add(null);
                    InsertHtmlElement(t);
                    mode = Mode.InCaption;
                    return;
                case "colgroup":
                    ClearStackBackTo(ClearTable);
                    InsertHtmlElement(t);
                    mode = Mode.InColumnGroup;
                    return;
                case "col":
                    ClearStackBackTo(ClearTable);
                    InsertHtmlElement(Start("colgroup"));
                    mode = Mode.InColumnGroup;
                    reprocess = true;
                    return;
                case "tbody" or "tfoot" or "thead":
                    ClearStackBackTo(ClearTable);
                    InsertHtmlElement(t);
                    mode = Mode.InTableBody;
                    return;
                case "td" or "th" or "tr":
                    ClearStackBackTo(ClearTable);
                    InsertHtmlElement(Start("tbody"));
                    mode = Mode.InTableBody;
                    reprocess = true;
                    return;
                case "table":
                    Error("unexpected-start-tag-implies-end-tag");
                    if (!InTableScope("table")) return;
                    PopUntil("table");
                    ResetInsertionMode();
                    reprocess = true;
                    return;
                case "style" or "script" or "template": InHead(t); return;
                case "input":
                    if ((t.Attrs?.Find(a => a.Name == "type").Value ?? "").ToLowerInvariant() != "hidden") break;
                    Error("unexpected-start-tag");
                    InsertHtmlElement(t);
                    open.RemoveAt(open.Count - 1);
                    Ack();
                    return;
                case "form":
                    Error("unexpected-start-tag");
                    if (!InTemplateContents && form is not null) return;
                    var tableForm = InsertHtmlElement(t);
                    if (!InTemplateContents) form = tableForm;
                    open.RemoveAt(open.Count - 1);
                    return;
            }

        if (t.Kind == TokenKind.EndTag)
            switch (t.Data)
            {
                case "table":
                    if (!InTableScope("table")) { Error("unexpected-end-tag"); return; }
                    PopUntil("table");
                    ResetInsertionMode();
                    return;
                case "body" or "caption" or "col" or "colgroup" or "html"
                     or "tbody" or "td" or "tfoot" or "th" or "thead" or "tr":
                    Error("unexpected-end-tag");
                    return;
                case "template": InHead(t); return;
            }

        if (t.Kind == TokenKind.Eof) { InBody(t); return; }

        Error("unexpected-token-in-table");
        fosterParenting = true;
        InBody(t);
        fosterParenting = false;
    }

    // ===== 13.2.6.4.10 "in table text" ==============================================================

    void InTableText(Token t)
    {
        if (t.Kind == TokenKind.Character)
        {
            if (t.Data == "\0") { Error("unexpected-null-character"); return; }
            pendingTableChars.Add(t);
            return;
        }

        if (pendingTableChars.Exists(c => !IsWhitespace(c.Data)))
        {
            foreach (var c in pendingTableChars)
            {
                Error("unexpected-char-in-table");
                fosterParenting = true;
                InBody(c);
                fosterParenting = false;
            }
        }
        else foreach (var c in pendingTableChars) InsertCharacters(c.Data);

        pendingTableChars.Clear();
        mode = originalMode;
        reprocess = true;
    }

    // ===== 13.2.6.4.11 "in caption" =================================================================

    void InCaption(Token t)
    {
        if (t.Kind == TokenKind.EndTag && t.Data == "caption")
        {
            if (!InTableScope("caption")) { Error("unexpected-end-tag"); return; }
            GenerateImpliedEndTags();
            if (!CurrentNode.Is("caption")) Error("unexpected-end-tag");
            PopUntil("caption");
            ClearFormattingToMarker();
            mode = Mode.InTable;
            return;
        }
        if ((t.Kind == TokenKind.StartTag && t.Data is "caption" or "col" or "colgroup" or "tbody"
                or "td" or "tfoot" or "th" or "thead" or "tr")
            || (t.Kind == TokenKind.EndTag && t.Data == "table"))
        {
            Error("unexpected-token-in-caption");
            if (!InTableScope("caption")) return;
            GenerateImpliedEndTags();
            if (!CurrentNode.Is("caption")) Error("unexpected-end-tag");
            PopUntil("caption");
            ClearFormattingToMarker();
            mode = Mode.InTable;
            reprocess = true;
            return;
        }
        if (t.Kind == TokenKind.EndTag && t.Data is "body" or "col" or "colgroup" or "html"
            or "tbody" or "td" or "tfoot" or "th" or "thead" or "tr")
        { Error("unexpected-end-tag"); return; }

        InBody(t);
    }

    // ===== 13.2.6.4.12 "in column group" ============================================================

    void InColumnGroup(Token t)
    {
        if (t.Kind == TokenKind.Character && IsWhitespace(t.Data)) { InsertCharacters(t.Data); return; }
        if (IsCommentLike(t)) { InsertCommentLike(t); return; }
        if (t.Kind == TokenKind.Doctype) { Error("unexpected-doctype"); return; }
        if (t.Kind == TokenKind.StartTag && t.Data == "html") { InBody(t); return; }
        if (t.Kind == TokenKind.StartTag && t.Data == "col")
        {
            InsertHtmlElement(t);
            open.RemoveAt(open.Count - 1);
            Ack();
            return;
        }
        if (t.Kind == TokenKind.EndTag && t.Data == "colgroup")
        {
            if (!CurrentNode.Is("colgroup")) { Error("unexpected-end-tag"); return; }
            open.RemoveAt(open.Count - 1);
            mode = Mode.InTable;
            return;
        }
        if (t.Kind == TokenKind.EndTag && t.Data == "col") { Error("unexpected-end-tag"); return; }
        if ((t.Kind == TokenKind.StartTag || t.Kind == TokenKind.EndTag) && t.Data == "template") { InHead(t); return; }
        if (t.Kind == TokenKind.Eof) { InBody(t); return; }

        if (!CurrentNode.Is("colgroup")) { Error("unexpected-token-in-colgroup"); return; }
        open.RemoveAt(open.Count - 1);
        mode = Mode.InTable;
        reprocess = true;
    }

    // ===== 13.2.6.4.13 "in table body" ==============================================================

    void InTableBody(Token t)
    {
        if (t.Kind == TokenKind.StartTag && t.Data == "tr")
        {
            ClearStackBackTo(ClearTableBody);
            InsertHtmlElement(t);
            mode = Mode.InRow;
            return;
        }
        if (t.Kind == TokenKind.StartTag && t.Data is "th" or "td")
        {
            Error("unexpected-cell-in-table-body");
            ClearStackBackTo(ClearTableBody);
            InsertHtmlElement(Start("tr"));
            mode = Mode.InRow;
            reprocess = true;
            return;
        }
        if (t.Kind == TokenKind.EndTag && t.Data is "tbody" or "tfoot" or "thead")
        {
            if (!InTableScope(t.Data)) { Error("unexpected-end-tag"); return; }
            ClearStackBackTo(ClearTableBody);
            open.RemoveAt(open.Count - 1);
            mode = Mode.InTable;
            return;
        }
        if ((t.Kind == TokenKind.StartTag && t.Data is "caption" or "col" or "colgroup" or "tbody" or "tfoot" or "thead")
            || (t.Kind == TokenKind.EndTag && t.Data == "table"))
        {
            if (!InTableScope("tbody") && !InTableScope("thead") && !InTableScope("tfoot"))
            { Error("unexpected-token-in-table-body"); return; }
            ClearStackBackTo(ClearTableBody);
            open.RemoveAt(open.Count - 1);
            mode = Mode.InTable;
            reprocess = true;
            return;
        }
        if (t.Kind == TokenKind.EndTag && t.Data is "body" or "caption" or "col" or "colgroup" or "html"
            or "td" or "th" or "tr")
        { Error("unexpected-end-tag"); return; }

        InTable(t);
    }

    // ===== 13.2.6.4.14 "in row" =====================================================================

    void InRow(Token t)
    {
        if (t.Kind == TokenKind.StartTag && t.Data is "th" or "td")
        {
            ClearStackBackTo(ClearTableRow);
            InsertHtmlElement(t);
            mode = Mode.InCell;
            formatting.Add(null);
            return;
        }
        if (t.Kind == TokenKind.EndTag && t.Data == "tr")
        {
            if (!InTableScope("tr")) { Error("unexpected-end-tag"); return; }
            ClearStackBackTo(ClearTableRow);
            open.RemoveAt(open.Count - 1);
            mode = Mode.InTableBody;
            return;
        }
        if ((t.Kind == TokenKind.StartTag && t.Data is "caption" or "col" or "colgroup" or "tbody"
                or "tfoot" or "thead" or "tr")
            || (t.Kind == TokenKind.EndTag && t.Data == "table"))
        {
            if (!InTableScope("tr")) { Error("unexpected-token-in-row"); return; }
            ClearStackBackTo(ClearTableRow);
            open.RemoveAt(open.Count - 1);
            mode = Mode.InTableBody;
            reprocess = true;
            return;
        }
        if (t.Kind == TokenKind.EndTag && t.Data is "tbody" or "tfoot" or "thead")
        {
            if (!InTableScope(t.Data)) { Error("unexpected-end-tag"); return; }
            if (!InTableScope("tr")) return;
            ClearStackBackTo(ClearTableRow);
            open.RemoveAt(open.Count - 1);
            mode = Mode.InTableBody;
            reprocess = true;
            return;
        }
        if (t.Kind == TokenKind.EndTag && t.Data is "body" or "caption" or "col" or "colgroup" or "html" or "td" or "th")
        { Error("unexpected-end-tag"); return; }

        InTable(t);
    }

    // ===== 13.2.6.4.15 "in cell" ====================================================================

    void CloseCell()
    {
        GenerateImpliedEndTags();
        if (!CurrentNode.IsOneOf("td", "th")) Error("unexpected-cell-end");
        while (open.Count > 0)
        {
            var e = open[^1];
            open.RemoveAt(open.Count - 1);
            if (e.IsOneOf("td", "th")) break;
        }
        ClearFormattingToMarker();
        mode = Mode.InRow;
    }

    void InCell(Token t)
    {
        if (t.Kind == TokenKind.EndTag && t.Data is "td" or "th")
        {
            if (!InTableScope(t.Data)) { Error("unexpected-end-tag"); return; }
            GenerateImpliedEndTags();
            if (!CurrentNode.Is(t.Data)) Error("unexpected-end-tag");
            PopUntil(t.Data);
            ClearFormattingToMarker();
            mode = Mode.InRow;
            return;
        }
        if (t.Kind == TokenKind.StartTag && t.Data is "caption" or "col" or "colgroup" or "tbody" or "td"
            or "tfoot" or "th" or "thead" or "tr")
        {
            if (!InTableScope("td") && !InTableScope("th")) { Error("unexpected-start-tag-in-cell"); return; }
            CloseCell();
            reprocess = true;
            return;
        }
        if (t.Kind == TokenKind.EndTag && t.Data is "body" or "col" or "colgroup" or "html")
        { Error("unexpected-end-tag"); return; }
        if (t.Kind == TokenKind.EndTag && t.Data is "table" or "tbody" or "tfoot" or "thead" or "tr")
        {
            if (!InTableScope(t.Data)) { Error("unexpected-end-tag"); return; }
            CloseCell();
            reprocess = true;
            return;
        }

        InBody(t);
    }

    // ===== 13.2.6.4.16 "in template" ================================================================

    void InTemplate(Token t)
    {
        if (t.Kind is TokenKind.Character or TokenKind.Comment or TokenKind.ProcessingInstruction or TokenKind.Doctype)
        { InBody(t); return; }

        if (t.Kind == TokenKind.StartTag)
            switch (t.Data)
            {
                case "base" or "basefont" or "bgsound" or "link" or "meta" or "noframes"
                     or "script" or "style" or "template" or "title": InHead(t); return;
                case "caption" or "colgroup" or "tbody" or "tfoot" or "thead":
                    SwitchTemplateMode(Mode.InTable);
                    return;
                case "col": SwitchTemplateMode(Mode.InColumnGroup); return;
                case "tr": SwitchTemplateMode(Mode.InTableBody); return;
                case "td" or "th": SwitchTemplateMode(Mode.InRow); return;
                default: SwitchTemplateMode(Mode.InBody); return;
            }

        if (t.Kind == TokenKind.EndTag)
        {
            if (t.Data == "template") InHead(t); else Error("unexpected-end-tag");
            return;
        }

        if (t.Kind == TokenKind.Eof)
        {
            if (!open.Exists(e => e.Is("template"))) { StopParsing(); return; }
            Error("eof-in-template");
            GenerateImpliedEndTagsThoroughly();
            PopUntil("template");
            ClearFormattingToMarker();
            if (templateModes.Count > 0) templateModes.RemoveAt(templateModes.Count - 1);
            ResetInsertionMode();
            reprocess = true;
        }
    }

    void SwitchTemplateMode(Mode m)
    {
        if (templateModes.Count > 0) templateModes.RemoveAt(templateModes.Count - 1);
        templateModes.Add(m);
        mode = m;
        reprocess = true;
    }

    // ===== 13.2.6.4.17 "after body" =================================================================

    void AfterBody(Token t)
    {
        if (t.Kind == TokenKind.Character && IsWhitespace(t.Data)) { InBody(t); return; }
        if (IsCommentLike(t)) { InsertCommentLike(t, (open[0], null)); return; }
        if (t.Kind == TokenKind.Doctype) { Error("unexpected-doctype"); return; }
        if (t.Kind == TokenKind.StartTag && t.Data == "html") { InBody(t); return; }
        if (t.Kind == TokenKind.EndTag && t.Data == "html")
        {
            if (Fragment) { Error("unexpected-end-tag"); return; }
            mode = Mode.AfterAfterBody;
            return;
        }
        if (t.Kind == TokenKind.Eof) { StopParsing(); return; }

        Error("unexpected-token-after-body");
        mode = Mode.InBody;
        reprocess = true;
    }

    // ===== 13.2.6.4.18 "in frameset" ================================================================

    void InFrameset(Token t)
    {
        if (t.Kind == TokenKind.Character && IsWhitespace(t.Data)) { InsertCharacters(t.Data); return; }
        if (IsCommentLike(t)) { InsertCommentLike(t); return; }
        if (t.Kind == TokenKind.Doctype) { Error("unexpected-doctype"); return; }
        if (t.Kind == TokenKind.StartTag && t.Data == "html") { InBody(t); return; }
        if (t.Kind == TokenKind.StartTag && t.Data == "frameset") { InsertHtmlElement(t); return; }
        if (t.Kind == TokenKind.EndTag && t.Data == "frameset")
        {
            if (CurrentNode.Is("html")) { Error("unexpected-end-tag"); return; }
            open.RemoveAt(open.Count - 1);
            if (!Fragment && !CurrentNode.Is("frameset")) mode = Mode.AfterFrameset;
            return;
        }
        if (t.Kind == TokenKind.StartTag && t.Data == "frame")
        {
            InsertHtmlElement(t);
            open.RemoveAt(open.Count - 1);
            Ack();
            return;
        }
        if (t.Kind == TokenKind.StartTag && t.Data == "noframes") { InHead(t); return; }
        if (t.Kind == TokenKind.Eof)
        {
            if (!CurrentNode.Is("html")) Error("eof-in-frameset");
            StopParsing();
            return;
        }
        Error("unexpected-token-in-frameset");
    }

    // ===== 13.2.6.4.19 "after frameset" =============================================================

    void AfterFrameset(Token t)
    {
        if (t.Kind == TokenKind.Character && IsWhitespace(t.Data)) { InsertCharacters(t.Data); return; }
        if (IsCommentLike(t)) { InsertCommentLike(t); return; }
        if (t.Kind == TokenKind.Doctype) { Error("unexpected-doctype"); return; }
        if (t.Kind == TokenKind.StartTag && t.Data == "html") { InBody(t); return; }
        if (t.Kind == TokenKind.EndTag && t.Data == "html") { mode = Mode.AfterAfterFrameset; return; }
        if (t.Kind == TokenKind.StartTag && t.Data == "noframes") { InHead(t); return; }
        if (t.Kind == TokenKind.Eof) { StopParsing(); return; }
        Error("unexpected-token-after-frameset");
    }

    // ===== 13.2.6.4.20 / .21 "after after body" and "after after frameset" ==========================

    void AfterAfterBody(Token t)
    {
        if (IsCommentLike(t)) { InsertCommentLike(t, (doc, null)); return; }
        if (t.Kind == TokenKind.Doctype
            || (t.Kind == TokenKind.Character && IsWhitespace(t.Data))
            || (t.Kind == TokenKind.StartTag && t.Data == "html"))
        { InBody(t); return; }
        if (t.Kind == TokenKind.Eof) { StopParsing(); return; }

        Error("unexpected-token-after-after-body");
        mode = Mode.InBody;
        reprocess = true;
    }

    void AfterAfterFrameset(Token t)
    {
        if (IsCommentLike(t)) { InsertCommentLike(t, (doc, null)); return; }
        if (t.Kind == TokenKind.Doctype
            || (t.Kind == TokenKind.Character && IsWhitespace(t.Data))
            || (t.Kind == TokenKind.StartTag && t.Data == "html"))
        { InBody(t); return; }
        if (t.Kind == TokenKind.Eof) { StopParsing(); return; }
        if (t.Kind == TokenKind.StartTag && t.Data == "noframes") { InHead(t); return; }
        Error("unexpected-token-after-after-frameset");
    }
}
