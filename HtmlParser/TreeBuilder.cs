using System.Text;

namespace HtmlParser;

/// <summary>The parser's settings.</summary>
public sealed record ParseOptions
{
    public static readonly ParseOptions Default = new();

    /// <summary>The scripting flag: whether &lt;noscript&gt; content is raw text (on) or parsed as markup (off).</summary>
    public bool Scripting { get; init; } = true;

    /// <summary>
    /// Runs the document's scripts as they are parsed, document.write() included. Null (the default)
    /// runs nothing. Needs <see cref="Scripting"/>; never used for fragments, whose scripts do not run.
    /// </summary>
    public IScriptHost? ScriptHost { get; init; }

    /// <summary>
    /// The document's "allow declarative shadow roots": whether &lt;template shadowrootmode="open|closed"&gt;
    /// attaches a <see cref="ShadowRoot"/> to its parent instead of staying a template. Off by default, as
    /// for DOMParser and innerHTML; on, as for a page a browser loads, or parseHTMLUnsafe and setHTMLUnsafe.
    /// </summary>
    public bool DeclarativeShadowRoots { get; init; }
}

/// <summary>What <see cref="Parser.ParseStream(Stream, string?, ParseOptions?, out StreamParseInfo)"/> found out about the bytes.</summary>
public readonly record struct StreamParseInfo(string Encoding, bool EncodingChangeIgnored, List<string> Errors);

/// <summary>
/// Tree construction (spec 13.2.6). Drives <see cref="Tokenizer"/> and builds a <see cref="Document"/>.
/// Scripts run only through an <see cref="IScriptHost"/> given in <see cref="ParseOptions.ScriptHost"/>; without
/// one, a script element's contents are parsed as text and nothing runs.
/// </summary>
public sealed partial class Parser
{
    public enum Mode
    {
        Initial, BeforeHtml, BeforeHead, InHead, InHeadNoscript, AfterHead, InBody, Text,
        InTable, InTableText, InCaption, InColumnGroup, InTableBody, InRow, InCell, InTemplate,
        AfterBody, InFrameset, AfterFrameset, AfterAfterBody, AfterAfterFrameset,
    }

    // ---- parse state (13.2.4) ------------------------------------------------------------------

    readonly Tokenizer tk;
    readonly Document doc = new();
    readonly List<Element> open = new();              // stack of open elements: [0] is topmost
    readonly List<Element?> formatting = new();       // active formatting elements; null is a marker
    readonly List<Mode> templateModes = new();
    readonly List<Token> pendingTableChars = new();

    Mode mode = Mode.Initial, originalMode;
    Element? head, form, context;
    bool framesetOk = true, fosterParenting, ignoreNextLf, stopped, reprocess;

    public bool Scripting { get; init; }

    /// <summary>The encoding name a &lt;meta&gt; asked for, if any; <see cref="ParseBytes(byte[], string?, bool)"/> acts on it.</summary>
    public string? RequestedEncoding { get; private set; }

    /// <summary>Spec: a meta element's charset attribute, or its Content-Type pragma.</summary>
    void NoteMetaEncoding(Token t)
    {
        if (RequestedEncoding is not null) return;

        var label = t.Attrs?.Find(a => a.Name == "charset").Value;
        if (label is null)
        {
            var httpEquiv = t.Attrs?.Find(a => a.Name == "http-equiv").Value;
            var content = t.Attrs?.Find(a => a.Name == "content").Value;
            if (content is not null && string.Equals(httpEquiv, "content-type", StringComparison.OrdinalIgnoreCase))
                label = Sniffing.ExtractCharsetFromContentType(content);
        }

        if (label is null || HtmlEncoding.NameForLabel(label) is not { } name) return;
        RequestedEncoding = name;
        if (OnEncodingRequest?.Invoke(name) == true) { abandoned = true; StopParsing(); }
    }

    /// <summary>
    /// Told the first encoding a &lt;meta&gt; asks for, while parsing bytes with tentative confidence.
    /// Returns true to abandon this parse, because the bytes will be parsed again in that encoding.
    /// </summary>
    Func<string, bool>? OnEncodingRequest { get; set; }

    /// <summary>
    /// spec (4.2.5.3 pragma directives, "content language state"): a meta element's
    /// http-equiv="content-language" sets the pragma-set default language, unless its value has a comma.
    /// </summary>
    void NoteContentLanguage(Token t)
    {
        if (Fragment) return;                     // the element is not inserted into this document
        var httpEquiv = t.Attrs?.Find(a => a.Name == "http-equiv").Value;
        var content = t.Attrs?.Find(a => a.Name == "content").Value;
        if (content is null || !string.Equals(httpEquiv, "content-language", StringComparison.OrdinalIgnoreCase)) return;
        if (content.IndexOf(',') >= 0) return;

        var start = 0;
        while (start < content.Length && content[start] is '\t' or '\n' or '\f' or '\r' or ' ') start++;
        var end = start;
        while (end < content.Length && content[end] is not ('\t' or '\n' or '\f' or '\r' or ' ')) end++;
        if (end > start) doc.DefaultLanguage = content.Substring(start, end - start);
    }
    public List<string> Errors => tk.Errors;

    Element CurrentNode => open[^1];
    Element AdjustedCurrentNode => Fragment && open.Count == 1 ? context! : CurrentNode;
    bool Fragment => context is not null;

    /// <summary>Spec: "the parser is parsing template contents" — true inside a template, fragment case included.</summary>
    bool InTemplateContents => open.Exists(e => e.Is("template")) || (Fragment && templateModes.Count > 0);

    Parser(Tokenizer tokenizer, ParseOptions options)
    {
        tk = tokenizer;
        Scripting = options.Scripting;
        host = options.ScriptHost;
        declarativeShadowRoots = options.DeclarativeShadowRoots;
    }

    // ---- entry points --------------------------------------------------------------------------

    public static Document Parse(string html, bool scripting = true) => Parse(html, scripting, out _);

    public static Document Parse(string html, bool scripting, out List<string> errors) =>
        Parse(html, new ParseOptions { Scripting = scripting }, out errors);

    public static Document Parse(string html, ParseOptions options, out List<string> errors)
    {
        var p = new Parser(new Tokenizer(html), options);
        p.Run();
        errors = p.Errors;
        return p.doc;
    }

    /// <summary>
    /// Parses text as it is read, so the markup itself is never held in memory whole (the resulting tree
    /// still is). Use <see cref="ParseStream(Stream, string?, ParseOptions?)"/> for bytes.
    /// </summary>
    public static Document Parse(TextReader reader, ParseOptions? options = null) => Parse(reader, options, out _);

    public static Document Parse(TextReader reader, ParseOptions? options, out List<string> errors)
    {
        var p = new Parser(new Tokenizer(reader), options ?? ParseOptions.Default);
        p.Run();
        errors = p.Errors;
        return p.doc;
    }

    /// <summary>
    /// Parses bytes: sniffs the encoding (BOM, transport charset, prescan, fallback), decodes and parses.
    /// A &lt;meta&gt; past the prescan's 1024 bytes that names another encoding causes one re-parse,
    /// which is the spec's "change the encoding" step.
    /// </summary>
    public static Document ParseBytes(byte[] bytes, string? transportCharset = null, bool scripting = true) =>
        ParseBytes(bytes, transportCharset, scripting, out _, out _);

    public static Document ParseBytes(byte[] bytes, string? transportCharset, bool scripting,
                                      out string encodingUsed, out List<string> errors)
    {
        var doc = ParseStream(new MemoryStream(bytes, writable: false), transportCharset,
                              new ParseOptions { Scripting = scripting }, out var info);
        encodingUsed = info.Encoding;
        errors = info.Errors;
        return doc;
    }

    public static Document ParseFile(string path, string? transportCharset = null, bool scripting = true)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        return ParseStream(stream, transportCharset, new ParseOptions { Scripting = scripting });
    }

    /// <summary>
    /// Parses a byte stream as it is read: sniffs the encoding from the first 1024 bytes (BOM, transport
    /// charset, prescan, fallback), then decodes a buffer at a time, so the markup is never held in memory
    /// whole (the resulting tree still is). The stream is read to its end and not closed.
    /// </summary>
    public static Document ParseStream(Stream stream, string? transportCharset = null, ParseOptions? options = null) =>
        ParseStream(stream, transportCharset, options, out _);

    /// <summary>
    /// As <see cref="ParseStream(Stream, string?, ParseOptions?)"/>, also reporting the encoding used.
    /// A &lt;meta&gt; that names another encoding while the sniffed one is only tentative is the spec's
    /// "change the encoding" step: a seekable stream is parsed again from where it started; otherwise the
    /// decoder is switched in place if every byte so far was ASCII; otherwise the request is ignored and
    /// <see cref="StreamParseInfo.EncodingChangeIgnored"/> says so.
    /// </summary>
    public static Document ParseStream(Stream stream, string? transportCharset, ParseOptions? options,
                                       out StreamParseInfo info)
    {
        options ??= ParseOptions.Default;
        var start = stream.CanSeek ? stream.Position : 0;
        var prefix = ReadPrefix(stream);
        var sniffed = Sniffing.Sniff(prefix, transportCharset);
        var name = sniffed.Name;
        var tentative = sniffed.Confidence == EncodingConfidence.Tentative;

        while (true)
        {
            var reader = new DecodingReader(stream, prefix, name);
            var parser = new Parser(new Tokenizer(reader), options);
            string? restartWith = null;
            var ignored = false;

            if (tentative)
                parser.OnEncodingRequest = requested =>
                {
                    if (ChangeEncoding(requested, reader.EncodingName) is not { } changed) return false;
                    if (stream.CanSeek) { restartWith = changed; return true; }
                    if (!reader.TrySwitch(changed)) ignored = true;
                    return false;
                };

            parser.Run();

            if (restartWith is not null)
            {
                // The encoding is now certain: the re-parse does not consider another change.
                stream.Position = start;
                prefix = ReadPrefix(stream);
                name = restartWith;
                tentative = false;
                continue;
            }

            info = new StreamParseInfo(reader.EncodingName, ignored, parser.Errors);
            return parser.doc;
        }
    }

    /// <summary>The first <see cref="Sniffing.PrescanLimit"/> bytes, or fewer if the stream ends first.</summary>
    static byte[] ReadPrefix(Stream stream)
    {
        var buffer = new byte[Sniffing.PrescanLimit];
        var n = 0;
        while (n < buffer.Length)
        {
            var read = stream.Read(buffer, n, buffer.Length - n);
            if (read <= 0) break;
            n += read;
        }
        if (n < buffer.Length) Array.Resize(ref buffer, n);
        return buffer;
    }

    /// <summary>Spec: "change the encoding". Returns the encoding to re-parse with, or null to keep the current one.</summary>
    internal static string? ChangeEncoding(string requested, string current)
    {
        if (requested is HtmlEncoding.Utf16Le or HtmlEncoding.Utf16Be) requested = HtmlEncoding.Utf8;
        if (requested == HtmlEncoding.XUserDefined) requested = HtmlEncoding.Windows1252;
        if (requested == current) return null;
        if (current is HtmlEncoding.Utf16Le or HtmlEncoding.Utf16Be) return null;   // UTF-16 cannot be overridden
        return requested;
    }

    /// <summary>The HTML fragment parsing algorithm (13.4). Returns the context element's new children.</summary>
    public static List<Node> ParseFragment(string html, Element contextElement, bool scripting = true) =>
        ParseFragment(html, contextElement, scripting, out _);

    public static List<Node> ParseFragment(string html, Element contextElement, bool scripting, out List<string> errors) =>
        ParseFragment(html, contextElement, new ParseOptions { Scripting = scripting }, out errors);

    public static List<Node> ParseFragment(string html, Element contextElement, ParseOptions options, out List<string> errors)
    {
        var p = new Parser(new Tokenizer(html), options);
        p.InitFragment(contextElement);
        p.Run();
        errors = p.Errors;
        return p.open[0].Children.ToList();
    }

    void InitFragment(Element ctx)
    {
        context = ctx;
        doc.Mode = "no-quirks";
        tk.State = ctx.Namespace != Ns.Html ? State.Data : ctx.Name switch
        {
            "title" or "textarea" => State.Rcdata,
            "style" or "xmp" or "iframe" or "noembed" or "noframes" => State.Rawtext,
            "noscript" when Scripting => State.Rawtext,
            "script" => State.ScriptData,
            "plaintext" => State.Plaintext,
            _ => State.Data,
        };

        var root = new Element("html");
        doc.Append(root);
        open.Add(root);
        if (ctx.Is("template")) templateModes.Add(Mode.InTemplate);

        // The form element pointer is seeded from the context element's ancestors.
        for (Node? e = ctx; e is not null; e = e.Parent)
            if (e is Element { Namespace: Ns.Html, Name: "form" } f) { form = f; break; }

        ResetInsertionMode();
    }

    /// <summary>
    /// A select's selected option mirrors its children into the select's selectedcontent element
    /// (spec: the option element's "children parsed" steps). Run once the tree is complete, since the
    /// result only depends on the finished tree.
    /// </summary>
    void UpdateSelectedContents()
    {
        foreach (var select in doc.Descendants().OfType<Element>().Where(e => e.Is("select")))
        {
            var target = select.Descendants().OfType<Element>().FirstOrDefault(e => e.Is("selectedcontent"));
            if (target is null) continue;

            var options = select.Descendants().OfType<Element>().Where(e => e.Is("option")).ToList();
            var selected = options.LastOrDefault(o => o["selected"] is not null) ?? options.FirstOrDefault();

            foreach (var child in target.Children.ToList()) child.Remove();
            if (selected is null) continue;
            foreach (var child in selected.Children) target.Append(child.DeepClone());
        }
    }

    // ---- tree construction dispatcher ------------------------------------------------------------

    void Dispatch(Token t)
    {
        var adjusted = open.Count == 0 ? null : AdjustedCurrentNode;
        var useHtmlRules =
            adjusted is null
            || ParserNamespace(adjusted) == Ns.Html
            || (IsMathMlTextIntegrationPoint(adjusted) && t.Kind == TokenKind.StartTag && t.Data is not ("mglyph" or "malignmark"))
            || (IsMathMlTextIntegrationPoint(adjusted) && t.Kind == TokenKind.Character)
            || (adjusted.Namespace == Ns.MathML && adjusted.Name == "annotation-xml"
                && t.Kind == TokenKind.StartTag && t.Data == "svg")
            || (IsHtmlIntegrationPoint(adjusted) && t.Kind is TokenKind.StartTag or TokenKind.Character)
            || t.Kind == TokenKind.Eof;

        if (useHtmlRules) HandleHtml(t); else HandleForeign(t);
    }

    static bool IsMathMlTextIntegrationPoint(Element e) =>
        e.Namespace == Ns.MathML && e.Name is "mi" or "mo" or "mn" or "ms" or "mtext";

    static bool IsHtmlIntegrationPoint(Element e) =>
        (e.Namespace == Ns.MathML && e.Name == "annotation-xml"
            && (e["encoding"] ?? "").ToLowerInvariant() is "text/html" or "application/xhtml+xml")
        || (e.Namespace == Ns.Svg && e.Name is "foreignObject" or "desc" or "title");

    // ---- element categories -----------------------------------------------------------------------

    static readonly HashSet<string> SpecialHtml = new()
    {
        "address", "applet", "area", "article", "aside", "base", "basefont", "bgsound", "blockquote",
        "body", "br", "button", "caption", "center", "col", "colgroup", "dd", "details", "dir", "div",
        "dl", "dt", "embed", "fieldset", "figcaption", "figure", "footer", "form", "frame", "frameset",
        "h1", "h2", "h3", "h4", "h5", "h6", "head", "header", "hgroup", "hr", "html", "iframe", "img",
        "input", "keygen", "li", "link", "listing", "main", "marquee", "menu", "meta", "nav", "noembed",
        "noframes", "noscript", "object", "ol", "p", "param", "plaintext", "pre", "script", "search",
        "section", "select", "source", "style", "summary", "table", "tbody", "td", "template", "textarea",
        "tfoot", "th", "thead", "title", "tr", "track", "ul", "wbr", "xmp",
    };

    static readonly string[] FormattingNames =
        { "a", "b", "big", "code", "em", "font", "i", "nobr", "s", "small", "strike", "strong", "tt", "u" };

    static bool IsSpecial(Element e) => e.Namespace switch
    {
        Ns.Html => SpecialHtml.Contains(e.Name),
        Ns.MathML => e.Name is "mi" or "mo" or "mn" or "ms" or "mtext" or "annotation-xml",
        Ns.Svg => e.Name is "foreignObject" or "desc" or "title",
        _ => false,
    };

    // ---- scopes ------------------------------------------------------------------------------------

    static readonly string[] BaseScope =
        { "applet", "caption", "html", "table", "td", "th", "marquee", "object", "select", "template" };

    static bool IsScopeBoundary(Element e, string[] extra) =>
        (e.Namespace == Ns.Html && (Array.IndexOf(BaseScope, e.Name) >= 0 || Array.IndexOf(extra, e.Name) >= 0))
        || (e.Namespace == Ns.MathML && e.Name is "mi" or "mo" or "mn" or "ms" or "mtext" or "annotation-xml")
        || (e.Namespace == Ns.Svg && e.Name is "foreignObject" or "desc" or "title");

    bool InScope(string name, params string[] extra)
    {
        for (var i = open.Count - 1; i >= 0; i--)
        {
            if (open[i].Is(name)) return true;
            if (IsScopeBoundary(open[i], extra)) return false;
        }
        return false;
    }

    bool InScope(Element target, params string[] extra)
    {
        for (var i = open.Count - 1; i >= 0; i--)
        {
            if (open[i] == target) return true;
            if (IsScopeBoundary(open[i], extra)) return false;
        }
        return false;
    }

    bool InListItemScope(string name) => InScope(name, "ol", "ul");
    bool InButtonScope(string name) => InScope(name, "button");

    bool InTableScope(string name)
    {
        for (var i = open.Count - 1; i >= 0; i--)
        {
            if (open[i].Is(name)) return true;
            if (open[i].IsOneOf("html", "table", "template")) return false;
        }
        return false;
    }

    // ---- inserting nodes (13.2.6.1) -----------------------------------------------------------------

    (Node Parent, Node? Before) AppropriatePlace(Element? overrideTarget = null)
    {
        var target = overrideTarget ?? CurrentNode;
        Node parent = target;
        Node? before = null;

        if (fosterParenting && target.IsOneOf("table", "tbody", "tfoot", "thead", "tr"))
        {
            var lastTemplate = open.FindLastIndex(e => e.Is("template"));
            var lastTable = open.FindLastIndex(e => e.Is("table"));
            if (lastTemplate >= 0 && (lastTable < 0 || lastTemplate > lastTable)) parent = open[lastTemplate];
            else if (lastTable < 0) return (open[0], null);      // fragment case
            else if (open[lastTable].Parent is not null) return (open[lastTable].Parent!, open[lastTable]);
            else parent = open[lastTable - 1];
        }

        if (parent is not Element { Content: not null } tpl) return (parent, before);

        // spec: a template's children go into its contents, or, while it patches, to where it patches
        // (before the end marker while that is still there).
        if (tpl.InsertionTarget is not { } patchTarget) return (tpl.Content, null);
        if (tpl.InsertionEnd is { } end && end.Parent == patchTarget) return (patchTarget, end);
        return (patchTarget, null);
    }

    Element CreateElementForToken(Token t, string ns, Node intendedParent)
    {
        var e = new Element(t.Data, ns);
        foreach (var a in t.Attrs ?? new List<(string, string)>())
            e.AddAttribute(new Attr(a.Item1, a.Item2));

        if (form is not null && !open.Exists(x => x.Is("template"))
            && (!e.IsOneOf("button", "fieldset", "input", "object", "output", "select", "textarea")
                || e["form"] is null)
            && IsFormAssociated(e))
            e.Form = form;

        return e;
    }

    static bool IsFormAssociated(Element e) =>
        e.IsOneOf("button", "fieldset", "input", "object", "output", "select", "textarea", "img");

    Element InsertHtmlElement(Token t) => InsertForeignElement(t, Ns.Html);

    Element InsertForeignElement(Token t, string ns)
    {
        var place = AppropriatePlace();
        var e = CreateElementForToken(t, ns, place.Parent);
        InsertIfPossible(place, e);
        open.Add(e);
        return e;
    }

    /// <summary>
    /// Spec: "if it is possible to insert element at the adjusted insertion location". It always is, unless
    /// a script has moved things so that the location is the Document itself, which may hold one element.
    /// The element still goes on the stack of open elements.
    /// </summary>
    static void InsertIfPossible((Node Parent, Node? Before) place, Element e)
    {
        if (place.Parent is Document d && d.Children.Exists(c => c is Element)) return;
        if (place.Before is not null && place.Before.Parent != place.Parent) return;
        for (Node? n = place.Parent; n is not null; n = n.Parent is { } up ? up : (n as ShadowRoot)?.Host)
            if (n == e) return;                                 // would make a cycle
        place.Parent.InsertBefore(e, place.Before);
    }

    void InsertCharacters(string s)
    {
        var place = AppropriatePlace();
        if (place.Parent is Document) return;

        var index = place.Before is null ? place.Parent.Children.Count : place.Parent.Children.IndexOf(place.Before);
        if (index > 0 && place.Parent.Children[index - 1] is Text t) t.Data.Append(s);
        else place.Parent.InsertBefore(new Text(s), place.Before);
    }

    void InsertComment(Token t, (Node Parent, Node? Before)? at = null)
    {
        var place = at ?? AppropriatePlace();
        place.Parent.InsertBefore(new Comment(t.Data), place.Before);
    }

    void InsertProcessingInstruction(Token t, (Node Parent, Node? Before)? at = null)
    {
        var place = at ?? AppropriatePlace();
        place.Parent.InsertBefore(new ProcessingInstruction(t.Data, t.InstructionData), place.Before);
    }

    /// <summary>Spec: "parsing elements that contain only text" (RCDATA / RAWTEXT).</summary>
    void ParseTextElement(Token t, State rawState)
    {
        InsertHtmlElement(t);
        tk.State = rawState;
        originalMode = mode;
        mode = Mode.Text;
    }

    // ---- implied end tags ----------------------------------------------------------------------------

    static readonly string[] Implied = { "dd", "dt", "li", "optgroup", "option", "p", "rb", "rp", "rt", "rtc" };

    void GenerateImpliedEndTags(string? except = null)
    {
        while (CurrentNode.Namespace == Ns.Html && Array.IndexOf(Implied, CurrentNode.Name) >= 0
               && CurrentNode.Name != except)
            open.RemoveAt(open.Count - 1);
    }

    void GenerateImpliedEndTagsThoroughly()
    {
        while (CurrentNode.IsOneOf("caption", "colgroup", "dd", "dt", "li", "optgroup", "option", "p",
                                   "rb", "rp", "rt", "rtc", "tbody", "td", "tfoot", "th", "thead", "tr"))
            open.RemoveAt(open.Count - 1);
    }

    void ClosePElement()
    {
        GenerateImpliedEndTags("p");
        if (!CurrentNode.Is("p")) Error("unclosed-elements-in-p");
        PopUntil("p");
    }

    void PopUntil(string name)
    {
        while (open.Count > 0)
        {
            var e = open[^1];
            open.RemoveAt(open.Count - 1);
            if (e.Is(name)) break;
        }
    }

    void PopUntil(Element target)
    {
        while (open.Count > 0)
        {
            var e = open[^1];
            open.RemoveAt(open.Count - 1);
            if (e == target) break;
        }
    }

    // ---- active formatting elements (13.2.4.3) ----------------------------------------------------------

    // spec: an entry in the list of active formatting elements remembers "the token for which the element
    // was created". Reconstruction, the adoption agency and the Noah's Ark clause work from that token's
    // attributes, which a script may since have changed on the element itself.
    readonly Dictionary<Element, List<Attr>> formattingTokens = new();

    List<Attr> TokenAttributes(Element e) => formattingTokens.TryGetValue(e, out var a) ? a : e.Attributes;

    /// <summary>Spec: "create an element for the token for which the element entry was created".</summary>
    Element CreateFromFormattingToken(Element entry)
    {
        var attrs = TokenAttributes(entry);
        var e = new Element(entry.Name, entry.Namespace) { Form = entry.Form };
        foreach (var a in attrs) e.AddAttribute(a);
        formattingTokens[e] = attrs;
        return e;
    }

    void PushFormatting(Element e)
    {
        formattingTokens[e] = new List<Attr>(e.Attributes);
        var count = 0;
        for (var i = formatting.Count - 1; i >= 0; i--)
        {
            if (formatting[i] is null) break;
            var o = formatting[i]!;
            if (o.Name == e.Name && o.Namespace == e.Namespace && SameAttributes(o, e) && ++count == 3)
            {
                formatting.RemoveAt(i);
                break;
            }
        }
        formatting.Add(e);
    }

    bool SameAttributes(Element a, Element b)
    {
        var x = TokenAttributes(a);
        var y = TokenAttributes(b);
        return x.Count == y.Count && x.All(p => y.Any(q => q.QualifiedName == p.QualifiedName && q.Value == p.Value));
    }

    void ReconstructFormatting()
    {
        if (formatting.Count == 0) return;
        if (formatting[^1] is null || open.Contains(formatting[^1]!)) return;

        var i = formatting.Count - 1;
        while (i > 0 && formatting[i - 1] is not null && !open.Contains(formatting[i - 1]!)) i--;

        for (; i < formatting.Count; i++)
        {
            var entry = formatting[i]!;
            var clone = CloneForInsertion(entry);
            formatting[i] = clone;
        }
    }

    Element CloneForInsertion(Element source)
    {
        var place = AppropriatePlace();
        var clone = CreateFromFormattingToken(source);
        InsertIfPossible(place, clone);
        open.Add(clone);
        return clone;
    }

    void ClearFormattingToMarker()
    {
        while (formatting.Count > 0)
        {
            var last = formatting[^1];
            formatting.RemoveAt(formatting.Count - 1);
            if (last is null) break;
        }
    }

    // ---- reset the insertion mode appropriately -----------------------------------------------------------

    void ResetInsertionMode()
    {
        for (var i = open.Count - 1; i >= 0; i--)
        {
            var node = open[i];
            var last = i == 0;
            if (last && Fragment) node = context!;

            if (node.IsOneOf("td", "th") && !last) { mode = Mode.InCell; return; }
            if (node.Is("tr")) { mode = Mode.InRow; return; }
            if (node.IsOneOf("tbody", "thead", "tfoot")) { mode = Mode.InTableBody; return; }
            if (node.Is("caption")) { mode = Mode.InCaption; return; }
            if (node.Is("colgroup")) { mode = Mode.InColumnGroup; return; }
            if (node.Is("table")) { mode = Mode.InTable; return; }
            if (node.Is("template")) { mode = templateModes[^1]; return; }
            if (node.Is("head") && !last) { mode = Mode.InHead; return; }
            if (node.Is("body")) { mode = Mode.InBody; return; }
            if (node.Is("frameset")) { mode = Mode.InFrameset; return; }
            if (node.Is("html")) { mode = head is null ? Mode.BeforeHead : Mode.AfterHead; return; }
            if (last) { mode = Mode.InBody; return; }
        }
        mode = Mode.InBody;
    }

    /// <summary>
    /// Spec: "push a template insertion mode". The namespace is that of the template's contents, not of its
    /// parent: a template in an integration point such as foreignObject still holds HTML.
    /// </summary>
    void PushTemplateMode(string contentNamespace)
    {
        var m = contentNamespace == Ns.Html ? Mode.InTemplate : Mode.InBody;
        templateModes.Add(m);
        mode = m;
    }

    void StopParsing() => stopped = true;

    readonly bool declarativeShadowRoots;

    /// <summary>
    /// Spec 13.2.6.4.4 "in head", a start tag whose tag name is "template": creating the element and deciding
    /// what it becomes. With declarative shadow roots allowed, shadowrootmode="open" or "closed" makes its
    /// contents a shadow root of the current node. Otherwise a for attribute naming a &lt;?marker&gt; or
    /// &lt;?start&gt; processing instruction patches its contents into place there. Either way the template is
    /// only pushed on the stack, never inserted; failing both, it is an ordinary template.
    /// </summary>
    Element InsertTemplate(Token t)
    {
        string? Attr(string name) => t.Attrs?.Find(a => a.Name == name).Value;

        // spec: the current node, not the adjusted current node, "so that in the fragment case a top-level
        // template element never attaches a shadow root to the parser's fragment context element".
        var host = CurrentNode;
        var hostIsRoot = host == open[0];
        var place = AppropriatePlace();
        var template = CreateElementForToken(t, Ns.Html, place.Parent);
        open.Add(template);

        var shadowMode = Attr("shadowrootmode")?.ToLowerInvariant();
        if (shadowMode is "open" or "closed")
        {
            // A host that already has a shadow root, or cannot have one ("attach a shadow root" throws),
            // gets an ordinary template instead.
            if (!declarativeShadowRoots || hostIsRoot || host.ShadowRoot is not null || !host.CanHostShadowRoot)
            {
                template.Content = new DocumentFragment();
                InsertIfPossible(place, template);
                return template;
            }

            var shadow = host.AttachShadow(shadowMode,
                clonable: Attr("shadowrootclonable") is not null,
                serializable: Attr("shadowrootserializable") is not null,
                delegatesFocus: Attr("shadowrootdelegatesfocus") is not null,
                slotAssignment: string.Equals(Attr("shadowrootslotassignment"), "manual", StringComparison.OrdinalIgnoreCase) ? "manual" : "named");
            shadow.Declarative = true;
            template.Content = shadow;
            return template;
        }

        template.Content = new DocumentFragment();
        if (Attr("for") is null)
        {
            InsertIfPossible(place, template);
            return template;
        }

        var (scope, referenceChild) = place;
        if (referenceChild is not null && referenceChild.Parent != scope) return template;

        // spec: "to support patching head with a template inside body, without allowing a fragment parser
        // targeting body to patch head".
        if (scope is Element { Parent: Element { Parent: Document } html } body && body.Is("body") && html.Is("html")
            && html.Children.Find(c => c is Element { Namespace: Ns.Html, Name: "body" or "frameset" }) == body
            && open.Contains(body))
            scope = html;

        if (!PrepareContentPatching(scope, template)) InsertIfPossible(place, template);
        return template;
    }

    /// <summary>Spec (4.12.3): "prepare content patching" — finds the markers and clears the range between them.</summary>
    bool PrepareContentPatching(Node scope, Element template)
    {
        // (Looking up a custom element definition for "template" with an is value always fails here: there
        // are no custom element definitions.)
        var markerName = template["for"]!;
        if (markerName.Length == 0) return false;

        var (start, end) = FindMarkers(scope, markerName);
        if (start is null) return false;

        Node? patchTarget = start.Parent;
        // Our fragment parser collects the fragment under its own html element, standing in for the spec's
        // host-less DocumentFragment: both mean the fragment context element here.
        if ((patchTarget is DocumentFragment and not ShadowRoot) || (Fragment && patchTarget == open[0]))
            patchTarget = context;
        if (patchTarget is Element p && (IsMathMlTextIntegrationPoint(p) || (p.Namespace == Ns.MathML && p.Name == "annotation-xml")))
            return false;

        template.InsertionTarget = start.Parent;
        template.InsertionStart = start;
        template.InsertionEnd = end;
        template.TemplateContentNamespace = ResolveParserContextNamespace(patchTarget);
        if (start == end) return true;

        var removed = new List<Node>();
        for (var n = NextSibling(start); n is not null && n != end; n = NextSibling(n)) removed.Add(n);
        foreach (var n in removed)
            if (n.Parent is not null) n.Remove();
        return true;
    }

    static Node? NextSibling(Node n)
    {
        var siblings = n.Parent?.Children;
        if (siblings is null) return null;
        var i = siblings.IndexOf(n);
        return i + 1 < siblings.Count ? siblings[i + 1] : null;
    }

    /// <summary>
    /// Spec (4.12.3): "find markers" — the first &lt;?marker name=…&gt;, or &lt;?start name=…&gt; with the
    /// &lt;?end&gt; that closes it among its following siblings (start/end pairs nest), in tree order.
    /// </summary>
    static (ProcessingInstruction? Start, ProcessingInstruction? End) FindMarkers(Node scope, string name)
    {
        // DOM descendants: template contents and shadow trees are not part of them.
        foreach (var child in scope.Children)
        {
            if (child is ProcessingInstruction pi && pi.GetAttribute("name") == name)
            {
                if (pi.Target == "marker") return (pi, pi);
                if (pi.Target == "start")
                {
                    var nesting = 0;
                    for (var sibling = NextSibling(pi); sibling is not null; sibling = NextSibling(sibling))
                    {
                        if (sibling is not ProcessingInstruction spi) continue;
                        if (spi.Target == "start") nesting++;
                        if (spi.Target == "end")
                        {
                            if (nesting == 0) return (pi, spi);
                            nesting--;
                        }
                    }
                    return (pi, null);          // no <?end>: the range runs to the end of the parent
                }
            }
            if (FindMarkers(child, name) is { Start: not null } found) return found;
        }
        return (null, null);
    }

    /// <summary>Spec: "the parser namespace" of an element — for a template, the namespace of what it patches into.</summary>
    static string ParserNamespace(Element e) => e.Is("template") ? e.TemplateContentNamespace : e.Namespace;

    /// <summary>Spec: "resolve a parser context namespace".</summary>
    static string ResolveParserContextNamespace(Node? node)
    {
        if (node is ShadowRoot shadow) node = shadow.Host;
        if (node is not Element e) return Ns.Html;
        if (e.Is("template")) return e.TemplateContentNamespace;
        if (IsHtmlIntegrationPoint(e)) return Ns.Html;
        return e.Namespace is Ns.Svg or Ns.MathML ? e.Namespace : Ns.Html;
    }

    static bool IsWhitespace(string s) => s.All(c => c is '\t' or '\n' or '\f' or '\r' or ' ');
}
