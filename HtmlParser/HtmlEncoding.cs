using System.Reflection;
using System.Text;

namespace HtmlParser;

/// <summary>How firmly the document's encoding is known (spec: "encoding confidence").</summary>
public enum EncodingConfidence { Tentative, Certain, Irrelevant }

public readonly record struct SniffResult(string Name, EncodingConfidence Confidence);

/// <summary>
/// Encoding labels and decoding, per the WHATWG Encoding Standard. Names are the spec's names
/// ("windows-1252", "UTF-8"); <see cref="Resolve"/> turns one into a .NET <see cref="Encoding"/>.
/// </summary>
public static class HtmlEncoding
{
    static readonly char[] SpaceSeparator = { ' ' };

    public const string Utf8 = "UTF-8";
    public const string Utf16Le = "UTF-16LE";
    public const string Utf16Be = "UTF-16BE";
    public const string Windows1252 = "windows-1252";
    public const string Replacement = "replacement";
    public const string XUserDefined = "x-user-defined";

    // The Encoding Standard's "names and labels" table: every label, lowercased, to its encoding's name.
    static readonly Dictionary<string, string> Labels = BuildLabels(new (string Name, string Labels)[]
    {
        (Utf8, "unicode-1-1-utf-8 unicode11utf8 unicode20utf8 utf-8 utf8 x-unicode20utf8"),

        ("IBM866", "866 cp866 csibm866 ibm866"),
        ("ISO-8859-2", "csisolatin2 iso-8859-2 iso-ir-101 iso8859-2 iso88592 iso_8859-2 iso_8859-2:1987 l2 latin2"),
        ("ISO-8859-3", "csisolatin3 iso-8859-3 iso-ir-109 iso8859-3 iso88593 iso_8859-3 iso_8859-3:1988 l3 latin3"),
        ("ISO-8859-4", "csisolatin4 iso-8859-4 iso-ir-110 iso8859-4 iso88594 iso_8859-4 iso_8859-4:1988 l4 latin4"),
        ("ISO-8859-5", "csisolatincyrillic cyrillic iso-8859-5 iso-ir-144 iso8859-5 iso88595 iso_8859-5 iso_8859-5:1988"),
        ("ISO-8859-6", "arabic asmo-708 csiso88596e csiso88596i csisolatinarabic ecma-114 iso-8859-6 iso-8859-6-e " +
                       "iso-8859-6-i iso-ir-127 iso8859-6 iso88596 iso_8859-6 iso_8859-6:1987"),
        ("ISO-8859-7", "csisolatingreek ecma-118 elot_928 greek greek8 iso-8859-7 iso-ir-126 iso8859-7 iso88597 " +
                       "iso_8859-7 iso_8859-7:1987 sun_eu_greek"),
        ("ISO-8859-8", "csiso88598e csisolatinhebrew hebrew iso-8859-8 iso-8859-8-e iso-ir-138 iso8859-8 iso88598 " +
                       "iso_8859-8 iso_8859-8:1988 visual"),
        ("ISO-8859-8-I", "csiso88598i iso-8859-8-i logical"),
        ("ISO-8859-10", "csisolatin6 iso-8859-10 iso-ir-157 iso8859-10 iso885910 l6 latin6"),
        ("ISO-8859-13", "iso-8859-13 iso8859-13 iso885913"),
        ("ISO-8859-14", "iso-8859-14 iso8859-14 iso885914"),
        ("ISO-8859-15", "csisolatin9 iso-8859-15 iso8859-15 iso885915 iso_8859-15 l9"),
        ("ISO-8859-16", "iso-8859-16"),
        ("KOI8-R", "cskoi8r koi koi8 koi8-r koi8_r"),
        ("KOI8-U", "koi8-ru koi8-u"),
        ("macintosh", "csmacintosh mac macintosh x-mac-roman"),
        ("windows-874", "dos-874 iso-8859-11 iso8859-11 iso885911 tis-620 windows-874"),
        ("windows-1250", "cp1250 windows-1250 x-cp1250"),
        ("windows-1251", "cp1251 windows-1251 x-cp1251"),
        (Windows1252, "ansi_x3.4-1968 ascii cp1252 cp819 csisolatin1 ibm819 iso-8859-1 iso-ir-100 iso8859-1 " +
                      "iso88591 iso_8859-1 iso_8859-1:1987 l1 latin1 us-ascii windows-1252 x-cp1252"),
        ("windows-1253", "cp1253 windows-1253 x-cp1253"),
        ("windows-1254", "cp1254 csisolatin5 iso-8859-9 iso-ir-148 iso8859-9 iso88599 iso_8859-9 iso_8859-9:1989 " +
                         "l5 latin5 windows-1254 x-cp1254"),
        ("windows-1255", "cp1255 windows-1255 x-cp1255"),
        ("windows-1256", "cp1256 windows-1256 x-cp1256"),
        ("windows-1257", "cp1257 windows-1257 x-cp1257"),
        ("windows-1258", "cp1258 windows-1258 x-cp1258"),
        ("x-mac-cyrillic", "x-mac-cyrillic x-mac-ukrainian"),

        ("GBK", "chinese csgb2312 csiso58gb231280 gb2312 gb_2312 gb_2312-80 gbk iso-ir-58 x-gbk"),
        ("gb18030", "gb18030"),
        ("Big5", "big5 big5-hkscs cn-big5 csbig5 x-x-big5"),
        ("EUC-JP", "cseucpkdfmtjapanese euc-jp x-euc-jp"),
        ("ISO-2022-JP", "csiso2022jp iso-2022-jp"),
        ("Shift_JIS", "csshiftjis ms932 ms_kanji shift-jis shift_jis sjis windows-31j x-sjis"),
        ("EUC-KR", "cseuckr csksc56011987 euc-kr iso-ir-149 korean ks_c_5601-1987 ks_c_5601-1989 ksc5601 " +
                   "ksc_5601 windows-949"),

        (Replacement, "csiso2022kr hz-gb-2312 iso-2022-cn iso-2022-cn-ext iso-2022-kr replacement"),
        (Utf16Be, "unicodefffe utf-16be"),
        (Utf16Le, "csunicode iso-10646-ucs-2 ucs-2 unicode unicodefeff utf-16 utf-16le"),
        (XUserDefined, "x-user-defined"),
    });

    static Dictionary<string, string> BuildLabels((string Name, string Labels)[] rows)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, labels) in rows)
            foreach (var label in labels.Split(SpaceSeparator, StringSplitOptions.RemoveEmptyEntries))
                map.Add(label, name);                     // Add throws if a label were listed twice
        return map;
    }

    static readonly Dictionary<string, int> CodePages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["IBM866"] = 866, ["ISO-8859-2"] = 28592, ["ISO-8859-3"] = 28593, ["ISO-8859-4"] = 28594,
        ["ISO-8859-5"] = 28595, ["ISO-8859-6"] = 28596, ["ISO-8859-7"] = 28597, ["ISO-8859-8"] = 28598,
        ["ISO-8859-8-I"] = 38598, ["ISO-8859-10"] = 28600, ["ISO-8859-13"] = 28603, ["ISO-8859-14"] = 28604,
        ["ISO-8859-15"] = 28605, ["ISO-8859-16"] = 28606, ["KOI8-R"] = 20866, ["KOI8-U"] = 21866,
        ["macintosh"] = 10000, ["windows-874"] = 874, ["windows-1250"] = 1250, ["windows-1251"] = 1251,
        ["windows-1253"] = 1253, ["windows-1254"] = 1254, ["windows-1255"] = 1255, ["windows-1256"] = 1256,
        ["windows-1257"] = 1257, ["windows-1258"] = 1258, ["x-mac-cyrillic"] = 10007,
        ["GBK"] = 936, ["gb18030"] = 54936, ["Big5"] = 950, ["EUC-JP"] = 51932,
        ["ISO-2022-JP"] = 50220, ["Shift_JIS"] = 932, ["EUC-KR"] = 51949,
    };

    /// <summary>Spec: "get an encoding". Returns the encoding's name, or null when the label is unknown.</summary>
    public static string? NameForLabel(string label) =>
        Labels.TryGetValue(label.Trim(" \t\n\r\f".ToCharArray()).ToLowerInvariant(), out var name) ? name : null;

    /// <summary>Whether <paramref name="name"/> is one of the spec's encoding names.</summary>
    public static bool IsKnownName(string name) => Labels.ContainsValue(name);

    static int registered;

    /// <summary>
    /// A .NET decoder for a spec encoding name. UTF-8, UTF-16, windows-1252, x-user-defined and
    /// replacement need nothing extra; the other legacy encodings come from
    /// System.Text.Encoding.CodePages, which this registers when it is present.
    /// </summary>
    public static Encoding Resolve(string name)
    {
        switch (name)
        {
            case Utf8: return new UTF8Encoding(false);
            case Utf16Le: return new UnicodeEncoding(false, false);
            case Utf16Be: return new UnicodeEncoding(true, false);
            case Windows1252: return SingleByteEncoding.Windows1252;
            case XUserDefined: return SingleByteEncoding.UserDefined;
            case Replacement: return ReplacementEncoding.Instance;
        }

        if (!CodePages.TryGetValue(name, out var codePage))
            throw new ArgumentException($"\"{name}\" is not an encoding name from the Encoding Standard", nameof(name));

        if (Interlocked.Exchange(ref registered, 1) == 0)
        {
            // Done by reflection so the library itself takes no package dependency.
            var type = Type.GetType("System.Text.CodePagesEncodingProvider, System.Text.Encoding.CodePages");
            if (type?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
                is EncodingProvider provider)
                Encoding.RegisterProvider(provider);
        }

        try { return Encoding.GetEncoding(codePage); }
        catch (NotSupportedException e)
        {
            throw new NotSupportedException(
                $"{name} (code page {codePage}) is not available on this platform. Add a reference to " +
                "System.Text.Encoding.CodePages, or register an EncodingProvider that supplies it.", e);
        }
    }

    /// <summary>Decodes bytes with the named encoding, dropping a leading BOM that matches it.</summary>
    public static string Decode(byte[] bytes, string name)
    {
        var skip = Sniffing.DetectBom(bytes) == name ? (name == Utf8 ? 3 : 2) : 0;
        return Resolve(name).GetString(bytes, skip, bytes.Length - skip);
    }
}

/// <summary>A single-byte encoding built from a 256-entry table; used for windows-1252 and x-user-defined.</summary>
sealed class SingleByteEncoding : Encoding
{
    readonly char[] map = new char[256];
    readonly string name;

    SingleByteEncoding(string name, string high)
    {
        this.name = name;
        for (var i = 0; i < 128; i++) map[i] = (char)i;
        for (var i = 0; i < 128; i++) map[128 + i] = high[i];
    }

    public static readonly SingleByteEncoding Windows1252 = new("windows-1252",
        // 0x80-0x9F from the spec's index; 0xA0-0xFF is Latin-1.
        "\u20AC\u0081\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\u008D\u017D\u008F" +
        "\u0090\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\u009D\u017E\u0178" +
        new string(Enumerable.Range(0xA0, 96).Select(c => (char)c).ToArray()));

    public static readonly SingleByteEncoding UserDefined = new("x-user-defined",
        new string(Enumerable.Range(0xF780, 128).Select(c => (char)c).ToArray()));

    public override string WebName => name;
    public override string ToString() => name;

    public override int GetCharCount(byte[] bytes, int index, int count) => count;

    public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
    {
        for (var i = 0; i < byteCount; i++) chars[charIndex + i] = map[bytes[byteIndex + i]];
        return byteCount;
    }

    public override int GetMaxCharCount(int byteCount) => byteCount;

    public override int GetByteCount(char[] chars, int index, int count) => count;

    public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex)
    {
        for (var i = 0; i < charCount; i++)
        {
            var c = chars[charIndex + i];
            var b = Array.IndexOf(map, c);
            bytes[byteIndex + i] = (byte)(b >= 0 ? b : '?');
        }
        return charCount;
    }

    public override int GetMaxByteCount(int charCount) => charCount;
}

/// <summary>The spec's "replacement" encoding: any non-empty input decodes to a single U+FFFD.</summary>
sealed class ReplacementEncoding : Encoding
{
    public static readonly ReplacementEncoding Instance = new();

    public override string WebName => "replacement";
    public override int GetCharCount(byte[] bytes, int index, int count) => count == 0 ? 0 : 1;

    public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
    {
        if (byteCount == 0) return 0;
        chars[charIndex] = '\uFFFD';
        return 1;
    }

    public override int GetMaxCharCount(int byteCount) => byteCount == 0 ? 0 : 1;

    // Decoding a stream in pieces must still give one U+FFFD for the whole input, not one per piece.
    public override Decoder GetDecoder() => new OnceDecoder();

    sealed class OnceDecoder : Decoder
    {
        bool emitted;
        public override int GetCharCount(byte[] bytes, int index, int count) => emitted || count == 0 ? 0 : 1;

        public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
        {
            if (emitted || byteCount == 0) return 0;
            emitted = true;
            chars[charIndex] = '\uFFFD';
            return 1;
        }
    }

    public override int GetByteCount(char[] chars, int index, int count) => 0;
    public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex) => 0;
    public override int GetMaxByteCount(int charCount) => 0;
}
