// Runs the scripts in scripted_*.dat with Jint, a JavaScript interpreter written in C#. Only this test
// runner references it: the library has no package dependencies and no script engine of its own.
using HtmlParser;
using Jint;

/// <summary>A script host with just the DOM the scripted tree-construction tests use.</summary>
sealed class JintHost : IScriptHost
{
    readonly Engine engine = new(o => o.TimeoutInterval(TimeSpan.FromSeconds(5)));
    ScriptContext? current;

    public void Execute(ScriptContext context)
    {
        var outer = current;
        current = context;
        try
        {
            if (outer is null) engine.SetValue("document", new JsDocument(this, context.Document));
            engine.Execute(context.Text);
        }
        catch (Jint.Runtime.JavaScriptException ex)
        {
            // A browser reports a script's exception and carries on parsing.
            Console.Error.WriteLine("script error: " + ex.Message);
        }
        finally { current = outer; }
    }

    internal ScriptContext Current => current ?? throw new InvalidOperationException("no script is running");
}

// The members are named as in the DOM, which is how scripts reach them.
#pragma warning disable IDE1006

sealed class JsDocument
{
    readonly JintHost host;
    readonly Document doc;

    public JsDocument(JintHost host, Document doc) { this.host = host; this.doc = doc; }

    public void write(params string[] text) => host.Current.Write(text);
    public void writeln(params string[] text) => host.Current.WriteLine(text);

    public JsElement? documentElement => JsElement.Wrap(doc.Children.OfType<Element>().FirstOrDefault());
    public JsElement? body => JsElement.Wrap(doc.GetElementsByTagName("body").FirstOrDefault());

    public JsElement? getElementById(string id) =>
        JsElement.Wrap(doc.Descendants().OfType<Element>().FirstOrDefault(e => e["id"] == id));

    public JsElement[] getElementsByTagName(string name) =>
        doc.GetElementsByTagName(name.ToLowerInvariant()).Select(e => new JsElement(e)).ToArray();

    public JsElement? querySelector(string selector) => JsElement.Wrap(doc.QuerySelector(selector));

    public JsElement appendChild(JsElement child) { doc.Append(child.Element); return child; }
}

sealed class JsElement
{
    public JsElement(Element element) => Element = element;
    internal Element Element { get; }

    internal static JsElement? Wrap(Element? e) => e is null ? null : new JsElement(e);

    public string tagName => Element.Name.ToUpperInvariant();

    public string id
    {
        get => Element["id"] ?? "";
        set => setAttribute("id", value);
    }

    public string? getAttribute(string name) => Element[name];

    public void setAttribute(string name, string value)
    {
        var i = Element.Attributes.FindIndex(a => a.Prefix is null && a.Name == name);
        if (i >= 0) Element.Attributes[i] = Element.Attributes[i] with { Value = value };
        else Element.Attributes.Add(new Attr(name, value));
    }

    public void remove() => Element.Remove();

    public JsElement appendChild(JsElement child) { Element.Append(child.Element); return child; }
}
