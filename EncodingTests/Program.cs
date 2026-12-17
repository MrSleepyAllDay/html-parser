// Runs the html5lib encoding suite plus unit checks: dotnet run -- path/to/html5lib-tests/encoding
using System.Text;
using HtmlParser;

var dir = args.Length > 0 ? args[0] : "html5lib-tests/encoding";
int pass = 0, fail = 0;

void Fail(string what, string expected, string actual)
{
    fail++;
    if (fail <= 25) Console.WriteLine($"FAIL {what}\n  expected: {expected}\n  actual:   {actual}");
}

void Check(string what, string expected, string actual)
{
    if (expected == actual) pass++; else Fail(what, expected, actual);
}

// ---- the html5lib corpus: each test is a byte string plus the encoding it should be parsed with ----

foreach (var file in Directory.GetFiles(dir, "*.dat").Order())
{
    var name = Path.GetFileName(file);
    foreach (var (data, expected) in ParseDat(File.ReadAllBytes(file)))
    {
        Parser.ParseBytes(data, null, true, out var got, out _);
        if (string.Equals(got, expected, StringComparison.OrdinalIgnoreCase)) pass++;
        else Fail($"{name}: {Preview(data)}", expected, got);
    }
}

// ---- byte order marks beat everything else -------------------------------------------------------

Check("utf-8 BOM", "UTF-8", Sniffing.Sniff(Bytes(0xEF, 0xBB, 0xBF, (byte)'h'), "iso-8859-2").Name);
Check("utf-16le BOM", "UTF-16LE", Sniffing.Sniff(Bytes(0xFF, 0xFE, (byte)'h', 0)).Name);
Check("utf-16be BOM", "UTF-16BE", Sniffing.Sniff(Bytes(0xFE, 0xFF, 0, (byte)'h')).Name);
Check("BOM confidence", "Certain", Sniffing.Sniff(Bytes(0xEF, 0xBB, 0xBF)).Confidence.ToString());

// ---- the transport layer beats the document ------------------------------------------------------

Check("transport charset", "ISO-8859-2",
    Sniffing.Sniff(Ascii("<meta charset=utf-8>"), "text/html; charset=iso-8859-2").Name);
Check("transport bare label", "UTF-8", Sniffing.Sniff(Ascii("<p>"), "utf-8").Name);
Check("transport unknown label falls through", "windows-1252", Sniffing.Sniff(Ascii("<p>"), "bogus-9000").Name);
Check("meta confidence", "Tentative", Sniffing.Sniff(Ascii("<meta charset=utf-8>")).Confidence.ToString());

// ---- the prescan ---------------------------------------------------------------------------------

Check("pragma", "UTF-8",
    Sniffing.Sniff(Ascii("<meta http-equiv='Content-Type' content='text/html; charset=utf-8'>")).Name);
Check("pragma without http-equiv is ignored", "windows-1252",
    Sniffing.Sniff(Ascii("<meta content='text/html; charset=utf-8'>")).Name);
Check("charset in a comment is ignored", "windows-1252",
    Sniffing.Sniff(Ascii("<!-- <meta charset=utf-8> --><p>")).Name);
Check("prescan stops at 1024 bytes", "windows-1252",
    Sniffing.Sniff(Ascii(new string(' ', 1020) + "<meta charset=utf-8>")).Name);
Check("utf-16 claim becomes utf-8", "UTF-8", Sniffing.Sniff(Ascii("<meta charset=utf-16le>")).Name);
Check("x-user-defined claim becomes windows-1252", "windows-1252",
    Sniffing.Sniff(Ascii("<meta charset=x-user-defined>")).Name);
Check("meta after another tag", "UTF-8", Sniffing.Sniff(Ascii("<html><head><meta charset=utf-8>")).Name);
Check("attribute values are skipped", "UTF-8",
    Sniffing.Sniff(Ascii("<div title='<meta charset=iso-8859-2>'><meta charset=utf-8>")).Name);

// ---- labels ----------------------------------------------------------------------------------------

Check("iso-8859-1 label", "windows-1252", HtmlEncoding.NameForLabel("ISO-8859-1") ?? "null");
Check("ascii label", "windows-1252", HtmlEncoding.NameForLabel("us-ascii") ?? "null");
Check("utf8 label", "UTF-8", HtmlEncoding.NameForLabel(" utf8 ") ?? "null");
Check("iso8859-2 label", "ISO-8859-2", HtmlEncoding.NameForLabel("iso8859-2") ?? "null");
Check("sjis label", "Shift_JIS", HtmlEncoding.NameForLabel("x-sjis") ?? "null");
Check("gb2312 label", "GBK", HtmlEncoding.NameForLabel("gb2312") ?? "null");
Check("iso-2022-kr label", "replacement", HtmlEncoding.NameForLabel("iso-2022-kr") ?? "null");
Check("unknown label", "null", HtmlEncoding.NameForLabel("bogus") ?? "null");

// ---- decoding ----------------------------------------------------------------------------------------

Check("windows-1252 high bytes", "€\u2019ÿ", HtmlEncoding.Decode(Bytes(0x80, 0x92, 0xFF), "windows-1252"));
Check("windows-1252 unmapped stays C1", "\u0081", HtmlEncoding.Decode(Bytes(0x81), "windows-1252"));
Check("x-user-defined", "\uF7FF", HtmlEncoding.Decode(Bytes(0xFF), "x-user-defined"));
Check("replacement", "\uFFFD", HtmlEncoding.Decode(Bytes(0x41, 0x42), "replacement"));
Check("utf-8 BOM is dropped", "hi", HtmlEncoding.Decode(Bytes(0xEF, 0xBB, 0xBF, (byte)'h', (byte)'i'), "UTF-8"));
Check("utf-16le BOM is dropped", "hi",
    HtmlEncoding.Decode(Bytes(0xFF, 0xFE, (byte)'h', 0, (byte)'i', 0), "UTF-16LE"));
Check("euc-jp via code pages", "日本", HtmlEncoding.Decode(Bytes(0xC6, 0xFC, 0xCB, 0xDC), "EUC-JP"));
Check("iso-8859-2 via code pages", "ě", HtmlEncoding.Decode(Bytes(0xEC), "ISO-8859-2"));

try
{
    HtmlEncoding.Resolve("ISO-8859-10");
    Check("unavailable code page", "NotSupportedException", "no exception");
}
catch (NotSupportedException) { pass++; }
catch (Exception e) { Check("unavailable code page", "NotSupportedException", e.GetType().Name); }

try
{
    HtmlEncoding.Resolve("not-an-encoding");
    Check("unknown name", "ArgumentException", "no exception");
}
catch (ArgumentException) { pass++; }

// ---- parsing bytes end to end --------------------------------------------------------------------------

{
    // windows-1252 bytes, no declaration: 0x92 is a right single quote.
    var doc = Parser.ParseBytes(Bytes((byte)'<', (byte)'p', (byte)'>', 0x92), null, true, out var used, out _);
    Check("default decode", "windows-1252|\u2019", used + "|" + doc.QuerySelector("p")!.TextContent());
}
{
    var utf8 = Encoding.UTF8.GetBytes("<meta charset=utf-8><p>héllo");
    var doc = Parser.ParseBytes(utf8, null, true, out var used, out _);
    Check("meta utf-8", "UTF-8|héllo", used + "|" + doc.QuerySelector("p")!.TextContent());
}
{
    // A meta past the prescan limit: the parser must notice and re-parse with the new encoding.
    var html = "<!doctype html><title>" + new string('x', 1100) + "</title><meta charset=utf-8><p>héllo";
    var doc = Parser.ParseBytes(Encoding.UTF8.GetBytes(html), null, true, out var used, out _);
    Check("late meta re-parse", "UTF-8|héllo", used + "|" + doc.QuerySelector("p")!.TextContent());
}
{
    // With the transport layer certain, a late meta must not trigger a re-parse.
    var html = "<!doctype html><title>" + new string('x', 1100) + "</title><meta charset=iso-8859-2><p>x";
    Parser.ParseBytes(Encoding.UTF8.GetBytes(html), "utf-8", true, out var used, out _);
    Check("certain beats late meta", "UTF-8", used);
}
{
    var doc = Parser.ParseBytes(Bytes(0xFF, 0xFE, (byte)'<', 0, (byte)'p', 0, (byte)'>', 0, (byte)'h', 0),
                                null, true, out var used, out _);
    Check("utf-16le document", "UTF-16LE|h", used + "|" + doc.QuerySelector("p")!.TextContent());
}

Console.WriteLine($"encoding: {pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;

static byte[] Bytes(params byte[] b) => b;
static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

static string Preview(byte[] data) =>
    new string(data.Take(60).Select(b => b is >= 0x20 and < 0x7F ? (char)b : '.').ToArray());

static IEnumerable<(byte[] Data, string Encoding)> ParseDat(byte[] file)
{
    var text = Encoding.Latin1.GetString(file).Replace("\r\n", "\n");
    foreach (var chunk in text.Split("\n\n#data\n"))
    {
        var body = chunk.StartsWith("#data\n") ? chunk["#data\n".Length..] : chunk;
        var at = body.LastIndexOf("\n#encoding\n", StringComparison.Ordinal);
        if (at < 0) continue;
        var expected = body[(at + "\n#encoding\n".Length)..].Trim();
        if (expected.Length == 0) continue;
        yield return (Encoding.Latin1.GetBytes(body[..at]), expected);
    }
}
