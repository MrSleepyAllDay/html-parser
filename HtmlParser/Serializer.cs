using System.Text;

namespace HtmlParser;

/// <summary>
/// Which shadow roots to write out, as &lt;template shadowrootmode&gt; elements (spec: getHTML()'s options).
/// By default none are, as with innerHTML.
/// </summary>
public sealed record SerializeOptions
{
    public static readonly SerializeOptions Default = new();

    /// <summary>Write every shadow root whose <see cref="ShadowRoot.Serializable"/> is true.</summary>
    public bool SerializableShadowRoots { get; init; }

    /// <summary>Write these shadow roots, serializable or not.</summary>
    public IReadOnlyCollection<ShadowRoot>? ShadowRoots { get; init; }
}

/// <summary>Serializing HTML fragments (spec 13.3): turns a parsed tree back into markup.</summary>
public static class Html
{
    static readonly HashSet<string> Void = new(StringComparer.Ordinal)
    {
        "area", "base", "basefont", "bgsound", "br", "col", "embed", "frame", "hr",
        "img", "input", "keygen", "link", "meta", "param", "source", "track", "wbr",
    };

    /// <summary>Elements whose contents are written literally, with no character escaping.</summary>
    static readonly HashSet<string> RawText = new(StringComparer.Ordinal)
    {
        "style", "script", "xmp", "iframe", "noembed", "noframes", "plaintext", "noscript",
    };

    /// <summary>The markup of <paramref name="node"/>'s children (its inner HTML).</summary>
    public static string Serialize(Node node) => Serialize(node, SerializeOptions.Default);

    /// <summary>
    /// The markup of <paramref name="node"/>'s children, writing the shadow roots that
    /// <paramref name="options"/> selects (spec: getHTML()).
    /// </summary>
    public static string Serialize(Node node, SerializeOptions options)
    {
        var sb = new StringBuilder();
        WriteChildren(node, sb, options);
        return sb.ToString();
    }

    /// <summary>The markup of <paramref name="node"/> itself, children included (its outer HTML).</summary>
    public static string SerializeOuter(Node node) => SerializeOuter(node, SerializeOptions.Default);

    public static string SerializeOuter(Node node, SerializeOptions options)
    {
        var sb = new StringBuilder();
        Write(node, sb, options);
        return sb.ToString();
    }

    /// <summary>
    /// Spec 13.3: a shadow root that qualifies comes first, as a declarative template; then the children,
    /// which for a template element are its template contents.
    /// </summary>
    static void WriteChildren(Node node, StringBuilder sb, SerializeOptions options)
    {
        if (node is Element { ShadowRoot: { } shadow }
            && ((options.SerializableShadowRoots && shadow.Serializable) || options.ShadowRoots?.Contains(shadow) == true))
        {
            sb.Append("<template shadowrootmode=\"").Append(shadow.Mode).Append('"');
            if (shadow.DelegatesFocus) sb.Append(" shadowrootdelegatesfocus=\"\"");
            if (shadow.Serializable) sb.Append(" shadowrootserializable=\"\"");
            if (shadow.Clonable) sb.Append(" shadowrootclonable=\"\"");
            if (shadow.SlotAssignment == "manual") sb.Append(" shadowrootslotassignment=\"manual\"");
            sb.Append('>');
            WriteChildren(shadow, sb, options);
            sb.Append("</template>");
        }

        var children = node is Element { Content: { } content } ? content.Children : node.Children;
        foreach (var child in children) Write(child, sb, options);
    }

    static void Write(Node node, StringBuilder sb, SerializeOptions options)
    {
        switch (node)
        {
            case Element e:
                sb.Append('<').Append(TagName(e));
                foreach (var a in e.Attributes)
                    sb.Append(' ').Append(AttrName(a)).Append("=\"").Append(Escape(a.Value, true)).Append('"');
                sb.Append('>');

                if (e.Namespace == Ns.Html && Void.Contains(e.Name)) return;
                if (e.Is("pre") || e.Is("textarea") || e.Is("listing"))
                    if (e.Children.FirstOrDefault() is Text { } first && first.Data.Length > 0 && first.Data[0] == '\n')
                        sb.Append('\n');   // a leading newline would be dropped when re-parsed

                WriteChildren(e, sb, options);
                sb.Append("</").Append(TagName(e)).Append('>');
                return;

            case Text t:
                var parent = (node.Parent as Element)?.Name;
                sb.Append(parent is not null && node.Parent is Element { Namespace: Ns.Html } && RawText.Contains(parent)
                    ? t.Data.ToString()
                    : Escape(t.Data.ToString(), false));
                return;

            case Comment c:
                sb.Append("<!--").Append(c.Data).Append("-->");
                return;

            case ProcessingInstruction pi:
                sb.Append("<?").Append(pi.Target).Append(' ').Append(pi.Data).Append('>');
                return;

            case DocumentType d:
                sb.Append("<!DOCTYPE ").Append(d.Name).Append('>');
                return;

            default:
                WriteChildren(node, sb, options);
                return;
        }
    }

    // Foreign elements keep the prefix they were parsed with, so the markup round-trips.
    static string TagName(Element e) => e.Namespace switch
    {
        Ns.MathML or Ns.Svg => e.Name,
        _ => e.Name,
    };

    static string AttrName(Attr a) => a.Namespace switch
    {
        Ns.XLink => "xlink:" + a.Name,
        Ns.Xml => "xml:" + a.Name,
        Ns.XmlNs => a.Prefix is null ? "xmlns" : "xmlns:" + a.Name,
        _ => a.Name,
    };

    static string Escape(string s, bool attribute)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            sb.Append(c switch
            {
                '&' => "&amp;",
                '\u00A0' => "&nbsp;",
                '"' when attribute => "&quot;",
                '<' when !attribute => "&lt;",
                '>' when !attribute => "&gt;",
                _ => c.ToString(),
            });
        return sb.ToString();
    }
}
