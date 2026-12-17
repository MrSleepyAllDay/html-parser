namespace HtmlParser;

/// <summary>Small conveniences on top of the parsed tree: finding elements and replacing their contents.</summary>
public static class Dom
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

    /// <summary>Replaces the element's children with the result of parsing <paramref name="html"/> inside it.</summary>
    public static void SetInnerHtml(this Element e, string html)
    {
        foreach (var child in e.Children.ToList()) child.Remove();
        foreach (var node in Parser.ParseFragment(html, e)) e.Append(node);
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

    /// <summary>The first descendant matching the selector, in tree order.</summary>
    public static Element? QuerySelector(this Node root, string selector)
    {
        var compiled = Compiled(selector);
        var scope = root as Element;
        return root.Descendants().OfType<Element>().FirstOrDefault(e => compiled.Matches(e, scope));
    }

    /// <summary>Every descendant matching the selector, in tree order.</summary>
    public static IEnumerable<Element> QuerySelectorAll(this Node root, string selector)
    {
        var compiled = Compiled(selector);
        var scope = root as Element;
        return root.Descendants().OfType<Element>().Where(e => compiled.Matches(e, scope));
    }

    /// <summary>Whether this element itself matches the selector.</summary>
    public static bool Matches(this Element e, string selector) => Compiled(selector).Matches(e);

    /// <summary>This element or its nearest ancestor matching the selector.</summary>
    public static Element? Closest(this Element e, string selector)
    {
        var compiled = Compiled(selector);
        for (Node? n = e; n is not null; n = n.Parent)
            if (n is Element candidate && compiled.Matches(candidate)) return candidate;
        return null;
    }

    public static string InnerHtml(this Node node) => Html.Serialize(node);
    public static string OuterHtml(this Node node) => Html.SerializeOuter(node);
}
