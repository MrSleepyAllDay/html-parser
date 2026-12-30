// Runs the html5lib-tests tokenizer suite: dotnet run -- path/to/html5lib-tests/tokenizer
using System.Text.Json;
using System.Text.RegularExpressions;
using HtmlParser;

var dir = args.Length > 0 ? args[0] : "html5lib-tests/tokenizer";
var stream = Environment.GetEnvironmentVariable("STREAM") == "1";      // read the input in tiny pieces
var startStates = new Dictionary<string, State>
{
    ["Data state"] = State.Data, ["PLAINTEXT state"] = State.Plaintext, ["RCDATA state"] = State.Rcdata,
    ["RAWTEXT state"] = State.Rawtext, ["Script data state"] = State.ScriptData, ["CDATA section state"] = State.CdataSection,
};

// Both sides become a list of strings, with adjacent character tokens merged (the suite allows split characters).
static List<string> Normalize(IEnumerable<string> tokens)
{
    var list = new List<string>();
    foreach (var t in tokens)
        if (t.StartsWith("C:", StringComparison.Ordinal) && list.Count > 0 && list[^1].StartsWith("C:", StringComparison.Ordinal)) list[^1] += t[2..];
        else list.Add(t);
    return list;
}
static string Attrs(IEnumerable<(string Name, string Value)> a) =>
    string.Join(",", a.OrderBy(x => x.Name, StringComparer.Ordinal).Select(x => $"{x.Name}={x.Value}"));

int pass = 0, fail = 0, errorDiffs = 0, skipped = 0;
foreach (var file in Directory.GetFiles(dir, "*.test").Order())
{
    using var doc = JsonDocument.Parse(File.ReadAllText(file));
    if (!doc.RootElement.TryGetProperty("tests", out var tests)) continue;   // xmlViolation.test uses another key

    foreach (var t in tests.EnumerateArray())
    {
        var dbl = t.TryGetProperty("doubleEscaped", out var d) && d.GetBoolean();
        string Un(string s) => dbl ? Regex.Replace(s, @"\\u([0-9A-Fa-f]{4})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString()) : s;
        string? Str(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : Un(e.GetString()!);

        var expected = new List<string>();
        foreach (var o in t.GetProperty("output").EnumerateArray())
        {
            if (o.ValueKind == JsonValueKind.String) continue;   // "ParseError" markers in older files
            var a = o.EnumerateArray().ToArray();
            expected.Add(a[0].GetString() switch
            {
                "Character" => "C:" + Str(a[1]),
                "Comment" => "M:" + Str(a[1]),
                "StartTag" => $"S:{Str(a[1])}|{Attrs(a[2].EnumerateObject().Select(p => (Un(p.Name), Str(p.Value)!)))}|{(a.Length > 3 && a[3].GetBoolean())}",
                "EndTag" => "E:" + Str(a[1]),
                "ProcessingInstruction" => $"P:{Str(a[1])}|{Str(a[2])}",
                "DOCTYPE" => $"D:{Str(a[1]) ?? "<null>"}|{Str(a[2]) ?? "<null>"}|{Str(a[3]) ?? "<null>"}|{a[4].GetBoolean()}",
                var k => "?" + k,
            });
        }
        if (expected.Any(x => x.StartsWith("?", StringComparison.Ordinal))) { skipped++; continue; }
        var want = Normalize(expected);
        var wantErrors = t.TryGetProperty("errors", out var ee)
            ? ee.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Object ? e.GetProperty("code").GetString()! : e.GetString()!).Order().ToList()
            : null;

        foreach (var s in t.TryGetProperty("initialStates", out var st) ? st.EnumerateArray().Select(x => x.GetString()!) : new[] { "Data state" })
        {
            var input = Un(t.GetProperty("input").GetString()!);
            var tk = stream ? new Tokenizer(new TrickleReader(input)) : new Tokenizer(input);
            tk.State = startStates[s];
            tk.LastStartTag = t.TryGetProperty("lastStartTag", out var l) ? l.GetString()! : "";
            var got = Normalize(tk.Run().Where(x => x.Kind != TokenKind.Eof).Select(x => x.Kind switch
            {
                TokenKind.Character => "C:" + x.Data,
                TokenKind.Comment => "M:" + x.Data,
                TokenKind.StartTag => $"S:{x.Data}|{Attrs(x.Attrs!)}|{x.SelfClosing}",
                TokenKind.EndTag => "E:" + x.Data,
                TokenKind.ProcessingInstruction => $"P:{x.Data}|{x.InstructionData}",
                _ => $"D:{(x.Data == "" ? "<null>" : x.Data)}|{x.PublicId ?? "<null>"}|{x.SystemId ?? "<null>"}|{!x.ForceQuirks}",
            }));

            if (got.SequenceEqual(want)) pass++;
            else
            {
                fail++;
                if (fail <= 15)
                    Console.WriteLine($"FAIL {Path.GetFileName(file)} [{s}] {t.GetProperty("description").GetString()}\n  input: {t.GetProperty("input").GetString()}\n  want:  {string.Join(" ", want)}\n  got:   {string.Join(" ", got)}");
            }
            if (wantErrors != null && !tk.Errors.Order().SequenceEqual(wantErrors)) errorDiffs++;
        }
    }
}
Console.WriteLine($"tokens: {pass} passed, {fail} failed; {skipped} skipped; error-code lists differing: {errorDiffs}");
return fail == 0 ? 0 : 1;

/// <summary>Hands out its text one to three characters per read, so every construct straddles reads (STREAM=1).</summary>
sealed class TrickleReader : TextReader
{
    readonly string text;
    int pos, turn;
    public TrickleReader(string text) => this.text = text;
    public override int Read(char[] buffer, int index, int count)
    {
        var n = Math.Min(Math.Min(count, 1 + turn++ % 3), text.Length - pos);
        text.CopyTo(pos, buffer, index, n);
        pos += n;
        return n;
    }
}
