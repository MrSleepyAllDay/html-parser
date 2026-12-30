using System.Text;
using System.Xml;
using System.Xml.XPath;

namespace HtmlParser;

/// <summary>One item of an XPath node-set: a node, or an attribute together with the element that carries it.</summary>
public readonly record struct XPathHit(Node Node, Attr? Attribute);

/// <summary>
/// XPath 1.0 over the parsed tree, evaluated by .NET's own engine (System.Xml.XPath, part of netstandard2.0)
/// through <see cref="HtmlNavigator"/>, so there is no dependency and no XPath code of our own to get wrong.
/// </summary>
public static partial class Dom
{
    static readonly Dictionary<string, XPathExpression> XPathCache = new(StringComparer.Ordinal);

    /// <summary>The prefixes bound when the caller passes no resolver: svg, math and xlink (xml is always bound).</summary>
    public static IXmlNamespaceResolver DefaultXPathNamespaces { get; } = CreateDefaultNamespaces();

    static XmlNamespaceManager CreateDefaultNamespaces()
    {
        var m = new XmlNamespaceManager(new NameTable());
        m.AddNamespace("svg", Ns.Svg);
        m.AddNamespace("math", Ns.MathML);
        m.AddNamespace("xlink", Ns.XLink);
        return m;
    }

    /// <summary>A navigator positioned on <paramref name="node"/>, for using System.Xml.XPath directly.</summary>
    public static XPathNavigator CreateNavigator(this Node node) => new HtmlNavigator(node);

    /// <summary>
    /// Evaluates an XPath 1.0 expression with <paramref name="context"/> as the context node. The result is a
    /// <see cref="double"/>, <see cref="string"/>, <see cref="bool"/> or, for a node-set, a
    /// <see cref="List{T}"/> of <see cref="XPathHit"/> in document order.
    /// </summary>
    public static object EvaluateXPath(this Node context, string xpath, IXmlNamespaceResolver? namespaces = null)
    {
        var result = new HtmlNavigator(context).Evaluate(CompiledXPath(xpath, namespaces));
        if (result is not XPathNodeIterator it) return result;

        var hits = new List<XPathHit>();
        while (it.MoveNext()) hits.Add(((HtmlNavigator)it.Current!).Hit);
        return hits;
    }

    /// <summary>
    /// The nodes an XPath expression selects, in document order. Attribute results have no
    /// <see cref="Node"/> of their own; select them with <see cref="EvaluateXPath"/>.
    /// </summary>
    public static IEnumerable<Node> SelectNodes(this Node context, string xpath, IXmlNamespaceResolver? namespaces = null)
    {
        var result = context.EvaluateXPath(xpath, namespaces);
        if (result is not List<XPathHit> hits)
            throw new XPathException($"\"{xpath}\" evaluates to a {result.GetType().Name}, not a node-set; use EvaluateXPath");
        if (hits.Exists(h => h.Attribute is not null))
            throw new XPathException($"\"{xpath}\" selects attributes, which are not nodes here; use EvaluateXPath");
        return hits.ConvertAll(h => h.Node);
    }

    /// <summary>The first node, in document order, that an XPath expression selects, or null.</summary>
    public static Node? SelectSingleNode(this Node context, string xpath, IXmlNamespaceResolver? namespaces = null) =>
        context.SelectNodes(xpath, namespaces).FirstOrDefault();

    static XPathExpression CompiledXPath(string xpath, IXmlNamespaceResolver? namespaces)
    {
        XPathExpression? compiled;
        lock (XPathCache)
            if (!XPathCache.TryGetValue(xpath, out compiled)) XPathCache[xpath] = compiled = XPathExpression.Compile(xpath);

        // SetContext changes the expression, so each evaluation works on its own copy.
        var expr = compiled.Clone();
        expr.SetContext(namespaces ?? DefaultXPathNamespaces);
        return expr;
    }
}

/// <summary>
/// Presents the tree in the XPath data model. Document and DocumentFragment are the root node; doctypes
/// are not part of the model; namespace declarations (xmlns attributes) are not attributes.
/// Template contents are not children of the template, as in <c>document.evaluate</c>.
/// <para>
/// Deviation from browsers: HTML elements report an empty namespace URI. That is what lets an unprefixed
/// name test such as <c>//div</c> match them, which browsers achieve with a special rule for HTML
/// documents that .NET's engine has no hook for. So <c>namespace-uri()</c> is "" for HTML elements, and
/// name tests are case-sensitive (element names are already lowercase). SVG and MathML elements keep their
/// namespaces: select them with a prefix, <c>//svg:rect</c>.
/// </para>
/// </summary>
public sealed class HtmlNavigator : XPathNavigator
{
    readonly Node root;
    readonly XmlNameTable names;
    Node node;
    int attr = -1;                                    // >= 0: positioned on that attribute of node

    public HtmlNavigator(Node node)
    {
        this.node = node;
        root = node;
        while (root.Parent is not null) root = root.Parent;
        names = new NameTable();
    }

    HtmlNavigator(HtmlNavigator other)
    {
        root = other.root;
        names = other.names;
        node = other.node;
        attr = other.attr;
    }

    /// <summary>The current node, or for an attribute the element that carries it.</summary>
    public Node CurrentNode => node;

    /// <summary>The current attribute, or null when positioned on a node.</summary>
    public Attr? CurrentAttribute => attr >= 0 ? ((Element)node).Attributes[attr] : null;

    internal XPathHit Hit => new(node, CurrentAttribute);

    public override object UnderlyingObject => (object?)CurrentAttribute ?? node;

    // ---- the XPath view of a node ---------------------------------------------------------------------

    static bool Visible(Node n) => n is Element or Text or Comment or ProcessingInstruction;
    static bool VisibleAttr(Attr a) => a.Namespace != Ns.XmlNs;

    public override XPathNodeType NodeType => attr >= 0 ? XPathNodeType.Attribute : node switch
    {
        Element => XPathNodeType.Element,
        Text => XPathNodeType.Text,
        Comment => XPathNodeType.Comment,
        ProcessingInstruction => XPathNodeType.ProcessingInstruction,
        _ => XPathNodeType.Root,
    };

    public override string LocalName => names.Add(attr >= 0 ? CurrentAttribute!.Name : node switch
    {
        Element e => e.Name,
        ProcessingInstruction pi => pi.Target,
        _ => "",
    });

    public override string Name => attr >= 0 && CurrentAttribute!.Prefix is { } p
        ? names.Add(p + ":" + CurrentAttribute.Name)
        : LocalName;

    public override string NamespaceURI => names.Add(attr >= 0
        ? CurrentAttribute!.Namespace ?? ""
        : node is Element e && e.Namespace != Ns.Html ? e.Namespace : "");

    public override string Prefix => names.Add(attr >= 0 ? CurrentAttribute!.Prefix ?? "" : "");

    public override string BaseURI => "";

    public override bool IsEmptyElement => node is Element e && attr < 0 && !e.Children.Exists(Visible);

    public override XmlNameTable NameTable => names;

    public override string Value => attr >= 0 ? CurrentAttribute!.Value : node switch
    {
        Text t => t.Data.ToString(),
        Comment c => c.Data,
        ProcessingInstruction pi => pi.Data,
        _ => StringValue(node),
    };

    /// <summary>spec (XPath 1.0): an element's or the root's string-value is all its descendant text, in order.</summary>
    static string StringValue(Node n)
    {
        var sb = new StringBuilder();
        void Walk(Node x)
        {
            foreach (var c in x.Children)
                if (c is Text t) sb.Append(t.Data);
                else if (c is Element) Walk(c);
        }
        Walk(n);
        return sb.ToString();
    }

    // ---- moving ------------------------------------------------------------------------------------

    public override XPathNavigator Clone() => new HtmlNavigator(this);

    public override bool IsSamePosition(XPathNavigator other) =>
        other is HtmlNavigator o && o.root == root && o.node == node && o.attr == attr;

    public override bool MoveTo(XPathNavigator other)
    {
        if (other is not HtmlNavigator o || o.root != root) return false;
        node = o.node;
        attr = o.attr;
        return true;
    }

    public override bool MoveToFirstAttribute()
    {
        if (attr >= 0 || node is not Element e) return false;
        var i = e.Attributes.FindIndex(VisibleAttr);
        if (i < 0) return false;
        attr = i;
        return true;
    }

    public override bool MoveToNextAttribute()
    {
        if (attr < 0) return false;
        var attrs = ((Element)node).Attributes;
        var i = attrs.FindIndex(attr + 1, VisibleAttr);
        if (i < 0) return false;
        attr = i;
        return true;
    }

    public override bool MoveToFirstNamespace(XPathNamespaceScope namespaceScope) => false;
    public override bool MoveToNextNamespace(XPathNamespaceScope namespaceScope) => false;

    public override bool MoveToFirstChild()
    {
        if (attr >= 0) return false;
        var child = node.Children.Find(Visible);
        if (child is null) return false;
        node = child;
        return true;
    }

    public override bool MoveToNext() => MoveToSibling(+1);
    public override bool MoveToPrevious() => MoveToSibling(-1);

    bool MoveToSibling(int step)
    {
        if (attr >= 0 || node == root || node.Parent is null) return false;
        var siblings = node.Parent.Children;
        for (var i = siblings.IndexOf(node) + step; i >= 0 && i < siblings.Count; i += step)
            if (Visible(siblings[i])) { node = siblings[i]; return true; }
        return false;
    }

    public override bool MoveToParent()
    {
        if (attr >= 0) { attr = -1; return true; }
        if (node == root || node.Parent is null) return false;
        node = node.Parent;
        return true;
    }

    public override bool MoveToId(string id)
    {
        var found = FindId(root, id);
        if (found is null) return false;
        node = found;
        attr = -1;
        return true;
    }

    static Element? FindId(Node n, string id)
    {
        foreach (var c in n.Children)
        {
            if (c is not Element e) continue;
            if (e["id"] == id) return e;
            if (FindId(e, id) is { } d) return d;
        }
        return null;
    }
}
