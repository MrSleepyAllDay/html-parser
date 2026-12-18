using System.Text;

namespace HtmlParser;

public static class Ns
{
    public const string Html = "http://www.w3.org/1999/xhtml";
    public const string MathML = "http://www.w3.org/1998/Math/MathML";
    public const string Svg = "http://www.w3.org/2000/svg";
    public const string XLink = "http://www.w3.org/1999/xlink";
    public const string Xml = "http://www.w3.org/XML/1998/namespace";
    public const string XmlNs = "http://www.w3.org/2000/xmlns/";
}

public abstract class Node
{
    public Node? Parent { get; internal set; }
    public List<Node> Children { get; } = new();

    public void Append(Node child)
    {
        child.Parent?.Children.Remove(child);
        child.Parent = this;
        Children.Add(child);
    }

    public void InsertBefore(Node child, Node? reference)
    {
        if (reference is null) { Append(child); return; }
        child.Parent?.Children.Remove(child);
        child.Parent = this;
        Children.Insert(Children.IndexOf(reference), child);
    }

    public void Remove() { Parent?.Children.Remove(this); Parent = null; }
}

public sealed class Document : Node
{
    /// <summary>"no-quirks", "quirks" or "limited-quirks".</summary>
    public string Mode { get; set; } = "no-quirks";

    /// <summary>
    /// The pragma-set default language: what the last &lt;meta http-equiv="content-language"&gt; declared,
    /// or null. :lang() falls back to it for elements with no lang attribute in their ancestry.
    /// </summary>
    public string? DefaultLanguage { get; set; }
}

public sealed class DocumentFragment : Node { }

/// <summary>An attribute. Prefix is null except for the few namespaced attributes in foreign content.</summary>
public sealed record Attr(string Name, string Value, string? Prefix = null, string? Namespace = null)
{
    public string QualifiedName => Prefix is null ? Name : Prefix + " " + Name;
}

public class Element : Node
{
    public Element(string name, string ns = Ns.Html) { Name = name; Namespace = ns; }

    public string Name { get; }
    public string Namespace { get; }
    public List<Attr> Attributes { get; } = new();

    /// <summary>Non-null for a template element: the separate tree its children go into.</summary>
    public DocumentFragment? Content { get; set; }

    /// <summary>The parser's form element pointer is copied here for form-associated elements.</summary>
    public Element? Form { get; set; }

    public bool Is(string name) => Namespace == Ns.Html && Name == name;
    public bool IsOneOf(params string[] names) => Namespace == Ns.Html && Array.IndexOf(names, Name) >= 0;
    public string? this[string attr] => Attributes.Find(a => a.Prefix is null && a.Name == attr)?.Value;

    public void AddAttribute(Attr a) { if (!Attributes.Exists(x => x.QualifiedName == a.QualifiedName)) Attributes.Add(a); }
}

public static class NodeExtensions
{
    public static IEnumerable<Node> Descendants(this Node n)
    {
        foreach (var child in n.Children)
        {
            yield return child;
            if (child is Element { Content: not null } e)
                foreach (var d in e.Content.Descendants()) yield return d;
            foreach (var d in child.Descendants()) yield return d;
        }
    }

    public static Node DeepClone(this Node n)
    {
        Node copy = n switch
        {
            Element e => CloneElement(e),
            Text t => new Text(t.Data.ToString()),
            Comment c => new Comment(c.Data),
            ProcessingInstruction p => new ProcessingInstruction(p.Target, p.Data),
            DocumentType d => new DocumentType(d.Name, d.PublicId, d.SystemId),
            _ => new DocumentFragment(),
        };
        foreach (var child in n.Children) copy.Append(child.DeepClone());
        return copy;
    }

    static Element CloneElement(Element e)
    {
        var copy = new Element(e.Name, e.Namespace) { Form = e.Form };
        foreach (var a in e.Attributes) copy.AddAttribute(a);
        return copy;
    }
}

public sealed class Text : Node
{
    public Text(string data) => Data.Append(data);
    public StringBuilder Data { get; } = new();
}

public sealed class Comment : Node
{
    public Comment(string data) => Data = data;
    public string Data { get; }
}

public sealed class ProcessingInstruction : Node
{
    public ProcessingInstruction(string target, string data) { Target = target; Data = data; }
    public string Target { get; }
    public string Data { get; }
}

public sealed class DocumentType : Node
{
    public DocumentType(string name, string? publicId, string? systemId)
    { Name = name; PublicId = publicId; SystemId = systemId; }
    public string Name { get; }
    public string? PublicId { get; }
    public string? SystemId { get; }
}

/// <summary>Writes a tree in the html5lib-tests "#document" format, for comparing against expectations.</summary>
public static class TestSerializer
{
    public static string Serialize(Node root)
    {
        var sb = new StringBuilder();
        foreach (var child in root.Children) Write(child, 0, sb);
        return sb.ToString();
    }

    static void Write(Node node, int depth, StringBuilder sb)
    {
        var indent = new string(' ', depth * 2);
        switch (node)
        {
            case Element e:
                var prefix = e.Namespace switch { Ns.Svg => "svg ", Ns.MathML => "math ", _ => "" };
                sb.Append("| ").Append(indent).Append('<').Append(prefix).Append(e.Name).Append(">\n");
                foreach (var a in e.Attributes.OrderBy(a => a.QualifiedName, StringComparer.Ordinal))
                    sb.Append("| ").Append(indent).Append("  ").Append(a.QualifiedName).Append("=\"").Append(a.Value).Append("\"\n");
                if (e.Content is not null)
                {
                    sb.Append("| ").Append(indent).Append("  content\n");
                    foreach (var c in e.Content.Children) Write(c, depth + 2, sb);
                }
                break;
            case Text t:
                sb.Append("| ").Append(indent).Append('"').Append(t.Data).Append("\"\n");
                break;
            case Comment c2:
                sb.Append("| ").Append(indent).Append("<!-- ").Append(c2.Data).Append(" -->\n");
                break;
            case ProcessingInstruction pi:
                sb.Append("| ").Append(indent).Append("<?").Append(pi.Target).Append(' ').Append(pi.Data).Append("?>\n");
                break;
            case DocumentType d:
                sb.Append("| ").Append(indent).Append("<!DOCTYPE ").Append(d.Name);
                if (d.PublicId is not null || d.SystemId is not null)
                    sb.Append(" \"").Append(d.PublicId ?? "").Append("\" \"").Append(d.SystemId ?? "").Append('"');
                sb.Append(">\n");
                break;
        }
        foreach (var child in node.Children) Write(child, depth + 1, sb);
    }
}
