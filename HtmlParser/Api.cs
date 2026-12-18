namespace HtmlParser;

/// <summary>Small conveniences on top of the parsed tree: finding elements and replacing their contents.</summary>
public static partial class Dom
{
    static readonly char[] SpaceSeparator = { ' ' };

    public static Document ParseDocument(string html) => Parser.Parse(html);

    public static Element? GetElementById(this Node root, string id) =>
        root.Descendants().OfType<Element>().FirstOrDefault(e => e["id"] == id);

    public static IEnumerable<Element> GetElementsByTagName(this Node root, string name) =>
        root.Descendants().OfType<Element>().Where(e => e.Namespace == Ns.Html && e.Name == name);

    public static IEnumerable<Element> GetElementsByClassName(this Node root, string className) =>
        root.Descendants().OfType<Element>()
            .Where(e => (e["class"] ?? "").Split(SpaceSeparator, StringSplitOptions.RemoveEmptyEntries).Contains(className));

    /// <summary>All the text inside this node, with no markup.</summary>
    public static string TextContent(this Node node) =>
        string.Concat(node.Descendants().OfType<Text>().Select(t => t.Data.ToString()));

    /// <summary>Replaces the element's children with a single text node (markup characters are escaped on output).</summary>
    public static void SetText(this Element e, string text)
    {
        foreach (var child in e.Children.ToList()) child.Remove();
        e.Append(new Text(text));
    }

    /// <summary>
    /// Replaces the element's children (a template's contents) with the result of parsing
    /// <paramref name="html"/> inside it, as innerHTML does: &lt;template shadowrootmode&gt; stays a template.
    /// </summary>
    public static void SetInnerHtml(this Element e, string html) => ReplaceContent(e, html, ParseOptions.Default);

    /// <summary>
    /// As <see cref="SetInnerHtml"/>, but declarative shadow roots are allowed (spec: setHTMLUnsafe), so
    /// &lt;template shadowrootmode="open"&gt; attaches a shadow root to its parent element. A top-level one never
    /// attaches to <paramref name="e"/> itself: the shadow host is the current node, not the context element.
    /// </summary>
    public static void SetHtmlUnsafe(this Element e, string html) =>
        ReplaceContent(e, html, new ParseOptions { DeclarativeShadowRoots = true });

    static void ReplaceContent(Element e, string html, ParseOptions options)
    {
        Node target = e.Content is { } content and not ShadowRoot ? content : e;
        foreach (var child in target.Children.ToList()) child.Remove();
        foreach (var node in Parser.ParseFragment(html, e, options, out _)) target.Append(node);
    }

    // ---- CSS selectors -------------------------------------------------------------------------

    static readonly Dictionary<string, CompiledSelector> Cache = new(StringComparer.Ordinal);

    static CompiledSelector Compiled(string selector)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue(selector, out var c)) Cache[selector] = c = Selectors.Compile(selector);
            return c;
        }
    }

    // Each takes an optional SelectorState, which answers :hover, :focus, :target and the other
    // pseudo-classes that depend on user interaction; without one they match nothing.

    /// <summary>The first descendant matching the selector, in tree order.</summary>
    public static Element? QuerySelector(this Node root, string selector, SelectorState? state = null)
    {
        var compiled = Compiled(selector);
        var scope = root as Element;
        return root.Descendants().OfType<Element>().FirstOrDefault(e => compiled.Matches(e, scope, state));
    }

    /// <summary>Every descendant matching the selector, in tree order.</summary>
    public static IEnumerable<Element> QuerySelectorAll(this Node root, string selector, SelectorState? state = null)
    {
        var compiled = Compiled(selector);
        var scope = root as Element;
        return root.Descendants().OfType<Element>().Where(e => compiled.Matches(e, scope, state));
    }

    /// <summary>Whether this element itself matches the selector.</summary>
    public static bool Matches(this Element e, string selector, SelectorState? state = null) =>
        Compiled(selector).Matches(e, null, state);

    /// <summary>This element or its nearest ancestor matching the selector.</summary>
    public static Element? Closest(this Element e, string selector, SelectorState? state = null)
    {
        var compiled = Compiled(selector);
        for (Node? n = e; n is not null; n = n.Parent)
            if (n is Element candidate && compiled.Matches(candidate, null, state)) return candidate;
        return null;
    }

    /// <summary>
    /// The element a URL fragment points at, for <see cref="SelectorState.Target"/> (spec: "find a potential
    /// indicated element"): the first element whose id is the fragment, else the first &lt;a&gt; with that
    /// name, trying the fragment as given and then percent-decoded. Null for none, and for "top", which
    /// indicates the top of the document rather than an element. A leading '#' is ignored.
    /// </summary>
    public static Element? FindTarget(this Document doc, string fragment)
    {
        if (fragment.StartsWith("#", StringComparison.Ordinal)) fragment = fragment.Substring(1);
        if (fragment.Length == 0) return null;

        var decoded = Uri.UnescapeDataString(fragment);
        foreach (var candidate in decoded == fragment ? new[] { fragment } : new[] { fragment, decoded })
        {
            // The document tree only: template contents are not part of it.
            var elements = TreeOrder(doc).ToList();
            var found = elements.FirstOrDefault(e => e["id"] == candidate)
                        ?? elements.FirstOrDefault(e => e.Is("a") && e["name"] == candidate);
            if (found is not null) return found;
        }
        return null;
    }

    static IEnumerable<Element> TreeOrder(Node n)
    {
        foreach (var child in n.Children)
        {
            if (child is not Element e) continue;
            yield return e;
            foreach (var d in TreeOrder(e)) yield return d;
        }
    }

    public static string InnerHtml(this Node node) => Html.Serialize(node);
    public static string OuterHtml(this Node node) => Html.SerializeOuter(node);
}
