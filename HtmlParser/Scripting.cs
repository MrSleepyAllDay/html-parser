using System.Text;

namespace HtmlParser;

/// <summary>What kind of script the parser is asking the host to run (spec: the script's "type").</summary>
public enum ScriptKind { Classic, Module, ImportMap }

/// <summary>
/// Runs scripts for the parser. The library has no script engine of its own: give it one through
/// <see cref="ParseOptions.ScriptHost"/>, for example by binding a JavaScript engine to the
/// <see cref="ScriptContext.Document"/>. The host also fetches external scripts (<see cref="ScriptContext.Src"/>).
/// Exceptions thrown by the host propagate out of the parse.
/// </summary>
public interface IScriptHost
{
    void Execute(ScriptContext context);
}

/// <summary>One script the parser wants run, and the document.write() that script may call.</summary>
public sealed class ScriptContext
{
    readonly Parser parser;

    internal ScriptContext(Parser parser, Element script, ScriptKind kind, string? src)
    {
        this.parser = parser;
        Script = script;
        Kind = kind;
        Src = src;
    }

    /// <summary>The document being parsed. Scripts may change it; the parser carries on with what they leave.</summary>
    public Document Document => parser.Doc;

    /// <summary>The script element (an HTML script, or an SVG script in foreign content).</summary>
    public Element Script { get; }

    public ScriptKind Kind { get; }

    /// <summary>The URL of an external script (its src, or for SVG its href), unresolved; null for an inline script.</summary>
    public string? Src { get; }

    public bool IsExternal => Src is not null;

    /// <summary>The script's source text: its child text, for an inline script.</summary>
    public string Text => string.Concat(Script.Children.OfType<Text>().Select(t => t.Data.ToString()));

    /// <summary>
    /// document.write(): inserts markup just before the insertion point and parses it straight away. Throws
    /// once parsing has finished, where a browser would run document.open() and replace the document.
    /// </summary>
    public void Write(params string[] text) => parser.DocumentWrite(string.Concat(text));

    /// <summary>document.writeln(): <see cref="Write"/> followed by a newline.</summary>
    public void WriteLine(params string[] text) => parser.DocumentWrite(string.Concat(text) + "\n");
}

public sealed partial class Parser
{
    IScriptHost? host;
    int scriptNestingLevel, ignoreDestructiveWrites;
    bool parserPause, abandoned;
    ScriptContext? pendingParsingBlockingScript;
    readonly List<ScriptContext> deferredScripts = new(), asapScripts = new();

    internal Document Doc => doc;

    bool RunsScripts => host is not null && Scripting && !Fragment;

    // ---- the parse loop ----------------------------------------------------------------------------

    void Run()
    {
        Pump(nested: false);
        if (abandoned) return;

        // spec 13.2.7 "the end": scripts that will execute when the document has finished parsing, in
        // order. Async scripts run here too, after them: with no event loop there is no "as soon as possible".
        foreach (var s in deferredScripts) ExecuteScript(s);
        foreach (var s in asapScripts) ExecuteScript(s);
        deferredScripts.Clear();
        asapScripts.Clear();

        UpdateSelectedContents();
    }

    /// <summary>
    /// Feeds tokens to tree construction. A nested invocation (from document.write) stops at the insertion
    /// point, or when a script it reaches has to wait for a parsing-blocking script (the parser pause flag).
    /// </summary>
    void Pump(bool nested)
    {
        var input = tk.Input;
        var wasNested = input.StopAtInsertionPoint;
        input.StopAtInsertionPoint = nested;
        try
        {
            while (!stopped && !(nested && parserPause))
            {
                if (tk.NextToken() is not { } token) return;          // reached the insertion point
                Process(token);
                if (token.Kind == TokenKind.Eof) return;
            }
        }
        finally { input.StopAtInsertionPoint = wasNested; }
    }

    void Process(Token t)
    {
        if (ignoreNextLf)
        {
            ignoreNextLf = false;
            if (t.Kind == TokenKind.Character && t.Data == "\n") return;
        }

        ack = false;
        do { reprocess = false; Dispatch(t); } while (reprocess);
        if (t.SelfClosing && !ack) Error("non-void-html-element-start-tag-with-trailing-solidus");
        if (stopped) return;

        // The tokenizer has not read past this token yet, so CDATA support can still be set for it.
        tk.AllowCdata = open.Count > 0 && ParserNamespace(AdjustedCurrentNode) != Ns.Html;
    }

    // ---- script end tags (13.2.6.4.8 "text", 13.2.6.5 foreign content) -------------------------------

    /// <summary>
    /// Spec: the "text" insertion mode's steps for an end tag whose tag name is "script", from the point
    /// where the element has been popped; also used for an SVG script end tag in foreign content.
    /// </summary>
    void RunScriptElement(Element script, bool svg)
    {
        var input = tk.Input;
        input.PushInsertionPoint(tk.Position);           // "just before the next input character"
        scriptNestingLevel++;
        if (svg) ProcessSvgScript(script); else PrepareScript(script);
        scriptNestingLevel--;
        if (scriptNestingLevel == 0) parserPause = false;
        input.PopInsertionPoint();

        if (pendingParsingBlockingScript is null) return;
        if (scriptNestingLevel > 0)
        {
            // Abort the nested tokenizer invocations; the outermost script end tag runs the blocking script.
            parserPause = true;
            return;
        }

        while (pendingParsingBlockingScript is { } blocking)
        {
            pendingParsingBlockingScript = null;
            input.PushInsertionPoint(tk.Position);
            scriptNestingLevel++;
            ExecuteScript(blocking);
            scriptNestingLevel--;
            if (scriptNestingLevel == 0) parserPause = false;
            input.PopInsertionPoint();                    // undefined again
        }
    }

    /// <summary>
    /// Spec (4.12.1.1): "prepare the script element", for a parser-inserted script. The host fetches
    /// external scripts synchronously, so a parsing-blocking script is ready as soon as it is reached.
    /// </summary>
    void PrepareScript(Element el)
    {
        var src = el["src"];
        if (src is null && ChildText(el).Length == 0) return;
        if (!IsConnected(el)) return;
        if (ScriptType(el) is not { } kind) return;      // a data block: never run
        if (!RunsScripts) return;

        if (kind == ScriptKind.Classic && el["nomodule"] is not null) return;
        if (kind == ScriptKind.Classic && el["event"] is { } ev && el["for"] is { } forAttr)
        {
            if (!TrimAscii(forAttr).Equals("window", StringComparison.OrdinalIgnoreCase)) return;
            var e = TrimAscii(ev).ToLowerInvariant();
            if (e is not ("onload" or "onload()")) return;
        }
        if (src is not null && (kind == ScriptKind.ImportMap || src.Length == 0)) return;   // spec: an error event

        var ctx = new ScriptContext(this, el, kind, src);
        var isAsync = el["async"] is not null;
        var isDefer = el["defer"] is not null;

        if (kind == ScriptKind.ImportMap) ExecuteScript(ctx);                       // registered immediately
        else if (isAsync && (src is not null || kind == ScriptKind.Module)) asapScripts.Add(ctx);
        else if (kind == ScriptKind.Module || (src is not null && isDefer)) deferredScripts.Add(ctx);
        else if (src is not null) pendingParsingBlockingScript = ctx;
        else ExecuteScript(ctx);                                                    // inline classic
    }

    /// <summary>
    /// SVG's "process the SVG script element": an SVG script in an HTML document runs as it is parsed,
    /// inline or from its href, when its type is JavaScript.
    /// </summary>
    void ProcessSvgScript(Element el)
    {
        if (!RunsScripts || !IsConnected(el)) return;
        var type = el["type"];
        if (type is not null && type.Length > 0 && !IsJavaScriptMimeType(TrimAscii(type))) return;
        var href = el["href"] ?? el.Attributes.Find(a => a.Namespace == Ns.XLink && a.Name == "href")?.Value;
        if (href is null && ChildText(el).Length == 0) return;
        ExecuteScript(new ScriptContext(this, el, ScriptKind.Classic, href));
    }

    /// <summary>Spec: "execute the script element".</summary>
    void ExecuteScript(ScriptContext ctx)
    {
        // A document.write from an external or module script cannot replace the document once parsing is over.
        var shielded = ctx.IsExternal || ctx.Kind == ScriptKind.Module;
        if (shielded) ignoreDestructiveWrites++;
        try { host!.Execute(ctx); }
        finally { if (shielded) ignoreDestructiveWrites--; }
    }

    /// <summary>Spec: document.write's steps, from "if the insertion point is undefined".</summary>
    internal void DocumentWrite(string text)
    {
        var input = tk.Input;
        if (input.InsertionPoint is null)
        {
            if (ignoreDestructiveWrites > 0) return;
            throw new InvalidOperationException(
                "document.write() with no insertion point (after parsing has finished) would run document.open(), " +
                "which this parser does not implement");
        }

        input.InsertAtInsertionPoint(InputStream.Normalize(text));
        if (pendingParsingBlockingScript is not null) return;

        // The script that called this is still mid-way through its own token's processing.
        var (savedAck, savedReprocess) = (ack, reprocess);
        Pump(nested: true);
        (ack, reprocess) = (savedAck, savedReprocess);
    }

    // ---- helpers ------------------------------------------------------------------------------------

    static string ChildText(Element e)
    {
        var sb = new StringBuilder();
        foreach (var c in e.Children)
            if (c is Text t) sb.Append(t.Data);
        return sb.ToString();
    }

    bool IsConnected(Node n)
    {
        while (n.Parent is not null) n = n.Parent;
        return n == doc;
    }

    static string TrimAscii(string s) => s.Trim(' ', '\t', '\n', '\f', '\r');

    /// <summary>Spec: the script block's type string, then which kind of script it is; null for a data block.</summary>
    static ScriptKind? ScriptType(Element el)
    {
        var type = el["type"];
        var language = el["language"];
        string t;
        if (type is null && language is not null && language.Length > 0) t = "text/" + language;
        else if (type is null || type.Length == 0) t = "text/javascript";
        else t = TrimAscii(type);

        if (IsJavaScriptMimeType(t)) return ScriptKind.Classic;
        if (t.Equals("module", StringComparison.OrdinalIgnoreCase)) return ScriptKind.Module;
        if (t.Equals("importmap", StringComparison.OrdinalIgnoreCase)) return ScriptKind.ImportMap;
        return null;
    }

    static readonly HashSet<string> JavaScriptMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/ecmascript", "application/javascript", "application/x-ecmascript", "application/x-javascript",
        "text/ecmascript", "text/javascript", "text/javascript1.0", "text/javascript1.1", "text/javascript1.2",
        "text/javascript1.3", "text/javascript1.4", "text/javascript1.5", "text/jscript", "text/livescript",
        "text/x-ecmascript", "text/x-javascript",
    };

    /// <summary>Spec (MIME Sniffing): "JavaScript MIME type essence match" — the whole string, no parameters.</summary>
    static bool IsJavaScriptMimeType(string s) => JavaScriptMimeTypes.Contains(s);
}
