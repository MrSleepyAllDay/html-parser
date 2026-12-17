using System.Text;

namespace HtmlParser;

/// <summary>The encoding sniffing algorithm (spec 13.2.3.2) and the byte-stream prescan (13.2.3.3).</summary>
public static class Sniffing
{
    /// <summary>How many bytes the prescan looks at.</summary>
    public const int PrescanLimit = 1024;

    /// <summary>The encoding named by a leading byte order mark, or null when there is none.</summary>
    public static string? DetectBom(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return HtmlEncoding.Utf8;
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return HtmlEncoding.Utf16Be;
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return HtmlEncoding.Utf16Le;
        return null;
    }

    /// <summary>
    /// Decides the encoding to parse with: byte order mark, then the transport layer's charset,
    /// then a prescan of the first <see cref="PrescanLimit"/> bytes, then <paramref name="fallback"/>.
    /// </summary>
    public static SniffResult Sniff(byte[] bytes, string? transportCharset = null,
                                    string fallback = HtmlEncoding.Windows1252)
    {
        if (DetectBom(bytes) is { } bom) return new(bom, EncodingConfidence.Certain);

        if (transportCharset is not null)
        {
            var label = ExtractCharsetFromContentType(transportCharset) ?? transportCharset;
            if (HtmlEncoding.NameForLabel(label) is { } fromTransport)
                return new(fromTransport, EncodingConfidence.Certain);
        }

        if (PrescanMeta(bytes) is { } fromMeta) return new(fromMeta, EncodingConfidence.Tentative);

        return new(fallback, EncodingConfidence.Tentative);
    }

    /// <summary>Spec: "prescan a byte stream to determine its encoding". Returns an encoding name, or null.</summary>
    public static string? PrescanMeta(byte[] input)
    {
        var b = input;
        var limit = Math.Min(PrescanLimit, input.Length);
        var i = 0;
        var eof = false;        // running off the end of the buffer abandons the prescan

        while (i < limit)
        {
            if (Match(b, limit, i, "<!--"))
            {
                var end = Find(b, limit, i + 2, "-->");          // the closing "-->" may share the opener's dashes
                if (end < 0) return null;
                i = end + 3;
                continue;
            }

            if (Match(b, limit, i, "<meta") && i + 5 < limit && (IsSpace(b[i + 5]) || b[i + 5] == '/'))
            {
                i += 5;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var gotPragma = false;
                bool? needPragma = null;
                string? charset = null;

                while (GetAttribute(b, limit, ref i, ref eof) is { } attr)
                {
                    var (name, value) = attr;
                    if (!seen.Add(name)) continue;
                    switch (name)
                    {
                        case "http-equiv":
                            if (value == "content-type") gotPragma = true;
                            break;
                        case "content":
                            if (charset is null && ExtractCharsetFromContentType(value) is { } label
                                && HtmlEncoding.NameForLabel(label) is { } fromContent)
                            {
                                charset = fromContent;
                                needPragma = true;
                            }
                            break;
                        case "charset":
                            charset = HtmlEncoding.NameForLabel(value);
                            needPragma = false;
                            break;
                    }
                }

                if (eof) return null;
                if (needPragma is null) continue;
                if (needPragma == true && !gotPragma) continue;
                if (charset is null) continue;

                // A document that says UTF-16 was in fact decoded as something ASCII-compatible to get here.
                if (charset is HtmlEncoding.Utf16Le or HtmlEncoding.Utf16Be) charset = HtmlEncoding.Utf8;
                if (charset == HtmlEncoding.XUserDefined) charset = HtmlEncoding.Windows1252;
                return charset;
            }

            if (b[i] == '<' && i + 1 < limit
                && (IsAlpha(b[i + 1]) || (b[i + 1] == '/' && i + 2 < limit && IsAlpha(b[i + 2]))))
            {
                i += b[i + 1] == '/' ? 2 : 1;
                while (i < limit && !IsSpace(b[i]) && b[i] != '>') i++;        // past the tag name
                while (GetAttribute(b, limit, ref i, ref eof) is not null) { }
                if (eof) return null;
                while (i < limit && b[i] != '>') i++;
                i++;
                continue;
            }

            if (b[i] == '<' && i + 1 < limit && b[i + 1] is (byte)'!' or (byte)'/' or (byte)'?')
            {
                while (i < limit && b[i] != '>') i++;
                i++;
                continue;
            }

            i++;
        }

        return null;
    }

    /// <summary>Spec: "extract a character encoding from a meta element". Returns the label, not the name.</summary>
    public static string? ExtractCharsetFromContentType(string content)
    {
        var pos = 0;
        while (true)
        {
            var at = content.IndexOf("charset", pos, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;

            var i = at + "charset".Length;
            while (i < content.Length && IsSpace(content[i])) i++;
            if (i >= content.Length || content[i] != '=') { pos = at + 1; continue; }

            i++;
            while (i < content.Length && IsSpace(content[i])) i++;
            if (i >= content.Length) return null;

            if (content[i] is '"' or '\'')
            {
                var end = content.IndexOf(content[i], i + 1);
                return end < 0 ? null : content[(i + 1)..end];
            }

            var stop = i;
            while (stop < content.Length && content[stop] != ';' && !IsSpace(content[stop])) stop++;
            return content[i..stop];
        }
    }

    // ---- the prescan's byte-level helpers ----------------------------------------------------------

    /// <summary>Spec: "get an attribute". Null when the next thing is '&gt;' or the end of the buffer.</summary>
    static (string Name, string Value)? GetAttribute(byte[] b, int limit, ref int i, ref bool eof)
    {
        while (i < limit && (IsSpace(b[i]) || b[i] == '/')) i++;
        if (i >= limit) { eof = true; return null; }
        if (b[i] == '>') return null;

        var name = new StringBuilder();
        var value = new StringBuilder();
        var hasValue = false;

        while (true)
        {
            if (i >= limit) { eof = true; return null; }
            var c = b[i];
            if (c == '=' && name.Length > 0) { i++; hasValue = true; break; }

            if (IsSpace(c))
            {
                while (i < limit && IsSpace(b[i])) i++;
                if (i < limit && b[i] == '=') { i++; hasValue = true; }
                break;
            }

            if (c is (byte)'/' or (byte)'>') break;
            name.Append(Lower(c));
            i++;
        }

        if (!hasValue) return (name.ToString(), "");

        while (i < limit && IsSpace(b[i])) i++;
        if (i >= limit) { eof = true; return null; }

        if (b[i] is (byte)'"' or (byte)'\'')
        {
            var quote = b[i];
            i++;
            while (i < limit && b[i] != quote) { value.Append(Lower(b[i])); i++; }
            if (i >= limit) { eof = true; return null; }
            i++;
            return (name.ToString(), value.ToString());
        }

        if (b[i] == '>') return (name.ToString(), "");

        while (i < limit && !IsSpace(b[i]) && b[i] != '>') { value.Append(Lower(b[i])); i++; }
        if (i >= limit) { eof = true; return null; }
        return (name.ToString(), value.ToString());
    }

    static bool IsSpace(byte c) => c is 0x09 or 0x0A or 0x0C or 0x0D or 0x20;
    static bool IsSpace(char c) => c is '\t' or '\n' or '\f' or '\r' or ' ';
    static bool IsAlpha(byte c) => (byte)(c | 0x20) is >= (byte)'a' and <= (byte)'z';
    static char Lower(byte c) => (char)(c is >= (byte)'A' and <= (byte)'Z' ? c + 0x20 : c);

    static bool Match(byte[] b, int limit, int at, string ascii)
    {
        if (at + ascii.Length > limit) return false;
        for (var k = 0; k < ascii.Length; k++)
            if (Lower(b[at + k]) != char.ToLowerInvariant(ascii[k])) return false;
        return true;
    }

    static int Find(byte[] b, int limit, int from, string ascii)
    {
        for (var k = Math.Max(0, from); k + ascii.Length <= limit; k++)
            if (Match(b, limit, k, ascii)) return k;
        return -1;
    }
}
