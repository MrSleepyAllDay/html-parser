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

public class DocumentFragment : Node { }

/// <summary>
/// A shadow root (DOM "shadow root"): the separate tree attached to a shadow host. It is not one of the
/// host's children, so <see cref="NodeExtensions.Descendants"/>, selectors and XPath do not enter it; use
/// <see cref="NodeExtensions.ShadowIncludingDescendants"/> or <see cref="Element.ShadowRoot"/>.
/// </summary>
public sealed class ShadowRoot : DocumentFragment
{
    internal ShadowRoot(Element host, string mode, bool clonable, bool serializable, bool delegatesFocus, string slotAssignment)
    {
        Host = host;
        Mode = mode;
        Clonable = clonable;
        Serializable = serializable;
        DelegatesFocus = delegatesFocus;
        SlotAssignment = slotAssignment;
    }

    public Element Host { get; }

    /// <summary>"open" or "closed".</summary>
    public string Mode { get; }

    public bool Clonable { get; }
    public bool Serializable { get; }
    public bool DelegatesFocus { get; }

    /// <summary>"named" or "manual".</summary>
    public string SlotAssignment { get; }

    /// <summary>Whether a &lt;template shadowrootmode&gt; created it, rather than <see cref="Element.AttachShadow"/>.</summary>
    public bool Declarative { get; internal set; }
}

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

    // A template element's state while it patches content into place (spec 4.12.3: its insertion target,
    // insertion start marker, insertion end marker and template content namespace).
    internal Node? InsertionTarget { get; set; }
    internal ProcessingInstruction? InsertionStart { get; set; }
    internal ProcessingInstruction? InsertionEnd { get; set; }
    internal string TemplateContentNamespace { get; set; } = Ns.Html;

    /// <summary>The parser's form element pointer is copied here for form-associated elements.</summary>
    public Element? Form { get; set; }

    /// <summary>
    /// The shadow root attached to this element, if any. Unlike the DOM's element.shadowRoot, a closed
    /// shadow root is returned too: there is no script here for it to be hidden from.
    /// </summary>
    public ShadowRoot? ShadowRoot { get; private set; }

    static readonly HashSet<string> ShadowHostNames = new(StringComparer.Ordinal)
    {
        "article", "aside", "blockquote", "body", "div", "footer", "h1", "h2", "h3", "h4", "h5", "h6",
        "header", "main", "nav", "p", "section", "span",
    };

    /// <summary>Spec (DOM, "attach a shadow root"): whether this element may host a shadow root at all.</summary>
    public bool CanHostShadowRoot =>
        Namespace == Ns.Html && (ShadowHostNames.Contains(Name) || IsValidCustomElementName(Name));

    /// <summary>
    /// Spec (DOM, "attach a shadow root"). Throws <see cref="InvalidOperationException"/> (the DOM's
    /// NotSupportedError) for an element that cannot host one, or that already has one, unless that one
    /// is declarative and of the same mode, which is then emptied and reused.
    /// </summary>
    public ShadowRoot AttachShadow(string mode, bool clonable = false, bool serializable = false,
                                   bool delegatesFocus = false, string slotAssignment = "named")
    {
        if (mode is not ("open" or "closed")) throw new ArgumentException("mode must be \"open\" or \"closed\"", nameof(mode));
        if (slotAssignment is not ("named" or "manual"))
            throw new ArgumentException("slotAssignment must be \"named\" or \"manual\"", nameof(slotAssignment));
        if (!CanHostShadowRoot) throw new InvalidOperationException($"<{Name}> cannot host a shadow root");

        if (ShadowRoot is { } existing)
        {
            if (!existing.Declarative || existing.Mode != mode)
                throw new InvalidOperationException($"<{Name}> already hosts a shadow root");
            foreach (var child in existing.Children.ToList()) child.Remove();
            existing.Declarative = false;
            return existing;
        }

        return ShadowRoot = new ShadowRoot(this, mode, clonable, serializable, delegatesFocus, slotAssignment);
    }

    static readonly HashSet<string> ReservedCustomElementNames = new(StringComparer.Ordinal)
    {
        "annotation-xml", "color-profile", "font-face", "font-face-src", "font-face-uri", "font-face-format",
        "font-face-name", "missing-glyph",
    };

    /// <summary>Spec (HTML, "valid custom element name"): a lowercase name with a hyphen, not one SVG/MathML reserve.</summary>
    public static bool IsValidCustomElementName(string name)
    {
        if (name.Length == 0 || name[0] is not (>= 'a' and <= 'z') || name.IndexOf('-') < 0) return false;
        if (ReservedCustomElementNames.Contains(name)) return false;
        foreach (var c in name)
        {
            // PCENChar: ASCII lowercase letters, digits, "-", ".", "_", and most of Unicode beyond ASCII.
            var ok = c is '-' or '.' or '_' or (>= '0' and <= '9') or (>= 'a' and <= 'z') or '\u00B7'
                     || c is (>= '\u00C0' and <= '\u00D6') or (>= '\u00D8' and <= '\u00F6') or (>= '\u00F8' and <= '\u037D')
                     || c is (>= '\u037F' and <= '\u1FFF') or '\u200C' or '\u200D' or '\u203F' or '\u2040'
                     || c is (>= '\u2070' and <= '\u218F') or (>= '\u2C00' and <= '\u2FEF') or (>= '\u3001' and <= '\uD7FF')
                     || c is (>= '\uF900' and <= '\uFDCF') or (>= '\uFDF0' and <= '\uFFFD')
                     || char.IsSurrogate(c);                 // U+10000 to U+EFFFF, as a pair
            if (!ok) return false;
        }
        return true;
    }

    public bool Is(string name) => Namespace == Ns.Html && Name == name;
    public bool IsOneOf(params string[] names) => Namespace == Ns.Html && Array.IndexOf(names, Name) >= 0;
    public string? this[string attr] => Attributes.Find(a => a.Prefix is null && a.Name == attr)?.Value;

    public void AddAttribute(Attr a) { if (!Attributes.Exists(x => x.QualifiedName == a.QualifiedName)) Attributes.Add(a); }
}

public static class NodeExtensions
{
    /// <summary>
    /// Descendants, plus the contents of every shadow root found on the way, each right after its host
    /// (DOM: "shadow-including descendant").
    /// </summary>
    public static IEnumerable<Node> ShadowIncludingDescendants(this Node n)
    {
        foreach (var child in n.Children)
        {
            yield return child;
            if (child is Element { ShadowRoot: { } shadow })
                foreach (var d in shadow.ShadowIncludingDescendants()) yield return d;
            if (child is Element { Content: not null and not ShadowRoot } e)
                foreach (var d in e.Content.ShadowIncludingDescendants()) yield return d;
            foreach (var d in child.ShadowIncludingDescendants()) yield return d;
        }
    }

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
        if (e.Content is { } content and not ShadowRoot)
        {
            // spec: cloning a template clones its contents too.
            copy.Content = new DocumentFragment();
            foreach (var child in content.Children) copy.Content.Append(child.DeepClone());
        }

        // spec (DOM, "clone a node"): a clonable shadow root is cloned with its host.
        if (e.ShadowRoot is { Clonable: true } shadow)
        {
            var root = copy.AttachShadow(shadow.Mode, shadow.Clonable, shadow.Serializable, shadow.DelegatesFocus, shadow.SlotAssignment);
            root.Declarative = shadow.Declarative;
            foreach (var child in shadow.Children) root.Append(child.DeepClone());
        }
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

    Dictionary<string, string>? attributes;

    /// <summary>
    /// Spec (DOM): the processing instruction's attribute map, read from its data by the rules for parsing
    /// pseudo-attributes (as in &lt;?xml-stylesheet href="a.css"?&gt;). Empty when the data does not follow them.
    /// </summary>
    public IReadOnlyDictionary<string, string> Attributes => attributes ??= ParsePseudoAttributes(Data) ?? new();

    /// <summary>Spec (DOM): "get a processing instruction attribute" — the value, or null.</summary>
    public string? GetAttribute(string name) => Attributes.TryGetValue(name, out var v) ? v : null;

    /// <summary>
    /// The pseudo-attribute grammar of "Associating Style Sheets with XML documents": whitespace-separated
    /// Name = "value" or Name = 'value' pairs, values holding character references and the five predefined
    /// entity references but no '&lt;' or bare '&amp;'. Null when the data does not match.
    /// </summary>
    static Dictionary<string, string>? ParsePseudoAttributes(string s)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var i = 0;
        static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r';
        static bool IsNameStart(char c) => char.IsLetter(c) || c is '_' or ':' || c > 0x7F;
        static bool IsNameChar(char c) => IsNameStart(c) || char.IsDigit(c) || c is '.' or '-';

        while (true)
        {
            var spaced = i == 0;
            while (i < s.Length && IsSpace(s[i])) { i++; spaced = true; }
            if (i == s.Length) return map;
            if (!spaced || !IsNameStart(s[i])) return null;       // pseudo-attributes are separated by whitespace

            var start = i;
            while (i < s.Length && IsNameChar(s[i])) i++;
            var name = s.Substring(start, i - start);
            while (i < s.Length && IsSpace(s[i])) i++;
            if (i == s.Length || s[i] != '=') return null;
            i++;
            while (i < s.Length && IsSpace(s[i])) i++;
            if (i == s.Length || s[i] is not ('"' or '\'')) return null;

            var quote = s[i++];
            var value = new StringBuilder();
            while (true)
            {
                if (i == s.Length || s[i] == '<') return null;
                var c = s[i];
                if (c == quote) { i++; break; }
                if (c != '&') { value.Append(c); i++; continue; }

                var semi = s.IndexOf(';', i);
                if (semi < 0) return null;
                var reference = s.Substring(i + 1, semi - i - 1);
                i = semi + 1;
                switch (reference)
                {
                    case "amp": value.Append('&'); continue;
                    case "lt": value.Append('<'); continue;
                    case "gt": value.Append('>'); continue;
                    case "quot": value.Append('"'); continue;
                    case "apos": value.Append('\''); continue;
                }
                var hex = reference.StartsWith("#x", StringComparison.Ordinal);
                if (!reference.StartsWith("#", StringComparison.Ordinal)
                    || !int.TryParse(reference.Substring(hex ? 2 : 1), hex ? System.Globalization.NumberStyles.AllowHexSpecifier
                                                                          : System.Globalization.NumberStyles.None,
                                     System.Globalization.CultureInfo.InvariantCulture, out var code)
                    || code is 0 or > 0x10FFFF || code is >= 0xD800 and <= 0xDFFF)
                    return null;
                value.Append(char.ConvertFromUtf32(code));
            }
            map[name] = value.ToString();
        }
    }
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
                if (e.ShadowRoot is { } shadow)
                {
                    sb.Append("| ").Append(indent).Append("  #shadow-root (").Append(shadow.Mode).Append(")\n");
                    foreach (var c in shadow.Children) Write(c, depth + 2, sb);
                }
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
