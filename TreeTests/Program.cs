// Runs the WPT tree-construction suite: dotnet run -- path/to/wpt/html/syntax/parsing/resources
using System.Text;
using System.Text.RegularExpressions;
using HtmlParser;

var dir = args.Length > 0 ? args[0] : "resources";
var only = args.Length > 1 ? args[1] : null;              // optional: one .dat file to run
var show = int.TryParse(Environment.GetEnvironmentVariable("SHOW"), out var n) ? n : 10;
var stream = Environment.GetEnvironmentVariable("STREAM") == "1";      // read documents in tiny pieces

int pass = 0, fail = 0, errorDiffs = 0, errorDelta = 0;
var failedFiles = new Dictionary<string, int>();

foreach (var file in Directory.GetFiles(dir, "*.dat").Order())
{
    var name = Path.GetFileName(file);
    // The scripted tests run their scripts in Jint; the others assume scripts are never executed.
    var scripted = name.StartsWith("scripted_", StringComparison.Ordinal);
    if (only is not null && name != only) continue;

    foreach (var test in ParseFile(File.ReadAllText(file).Replace("\r\n", "\n")))
    {
        // With no #script-off / #script-on the test must give the same tree either way.
        foreach (var scripting in test.Scripting is bool s ? new[] { s } : new[] { true, false })
        {
            string actual;
            List<string> errors;
            try
            {
                if (test.Fragment is null)
                {
                    var options = new ParseOptions
                    {
                        Scripting = scripting,
                        ScriptHost = scripted && scripting ? new JintHost() : null,
                    };
                    var doc = stream
                        ? Parser.Parse(new TrickleReader(test.Data), options, out errors)
                        : Parser.Parse(test.Data, options, out errors);
                    actual = TestSerializer.Serialize(doc);
                }
                else
                {
                    var ctx = test.Fragment.StartsWith("svg ") ? new Element(test.Fragment[4..], Ns.Svg)
                            : test.Fragment.StartsWith("math ") ? new Element(test.Fragment[5..], Ns.MathML)
                            : new Element(test.Fragment);
                    if (ctx.Is("template")) ctx.Content = new DocumentFragment();
                    var nodes = Parser.ParseFragment(test.Data, ctx, scripting, out errors);
                    var holder = new DocumentFragment();
                    foreach (var node in nodes) holder.Append(node);
                    actual = TestSerializer.Serialize(holder);
                }
            }
            catch (Exception ex)
            {
                actual = "EXCEPTION: " + ex.GetType().Name + ": " + ex.Message;
                errors = new List<string>();
            }

            if (actual.TrimEnd('\n') == test.Document.TrimEnd('\n'))
            {
                pass++;
                if (errors.Count != test.ErrorCount)
                {
                    errorDiffs++;
                    errorDelta += errors.Count - test.ErrorCount;
                    if (Environment.GetEnvironmentVariable("ERRORS") == "1" && errorDiffs <= 20)
                        Console.WriteLine($"ERRCOUNT {name}: expected {test.ErrorCount}, got {errors.Count} " +
                                          $"[{string.Join(",", errors)}] for {test.Data.Replace("\n", "\\n")}");
                }
            }
            else
            {
                fail++;
                failedFiles[name] = failedFiles.GetValueOrDefault(name) + 1;
                if (fail <= show)
                    Console.WriteLine($"FAIL {name} (scripting={scripting}){(test.Fragment is null ? "" : $" fragment={test.Fragment}")}\n" +
                                      $"  input:    {test.Data.Replace("\n", "\\n")}\n" +
                                      $"  expected:\n{Indent(test.Document)}  actual:\n{Indent(actual)}");
            }
        }
    }
}

static string Indent(string s) =>
    string.Concat(s.TrimEnd('\n').Split('\n').Select(l => "    " + l + "\n"));

Console.WriteLine($"trees: {pass} passed, {fail} failed; error-count mismatches among passes: {errorDiffs} (net {errorDelta:+#;-#;0})");
foreach (var (f, c) in failedFiles.OrderByDescending(e => e.Value)) Console.WriteLine($"  {f}: {c}");
return fail == 0 ? 0 : 1;

static IEnumerable<TestCase> ParseFile(string text)
{
    foreach (var chunk in Regex.Split(text, @"\n\n(?=#data\n|#description\n)"))
    {
        var body = chunk;
        if (body.StartsWith("#description\n"))
        {
            var at = body.IndexOf("\n#data\n", StringComparison.Ordinal);
            if (at < 0) continue;
            body = body[(at + 1)..];
        }
        if (!body.StartsWith("#data\n")) continue;
        body = body["#data\n".Length..];

        var errorsAt = body.StartsWith("#errors\n") ? 0 : body.IndexOf("\n#errors\n", StringComparison.Ordinal) + 1;
        if (errorsAt <= 0 && !body.StartsWith("#errors\n")) continue;
        var data = body[..(errorsAt == 0 ? 0 : errorsAt - 1)];
        var rest = body[errorsAt..].Split('\n');

        var test = new TestCase { Data = data };
        var section = "";
        var document = new StringBuilder();
        for (var i = 0; i < rest.Length; i++)
        {
            var line = rest[i];
            switch (line)
            {
                case "#errors" or "#new-errors" or "#document" or "#document-fragment":
                    section = line;
                    continue;
                case "#script-off": test.Scripting = false; section = ""; continue;
                case "#script-on": test.Scripting = true; section = ""; continue;
            }

            switch (section)
            {
                case "#errors":
                    if (line.Length > 0) test.ErrorCount++;
                    break;
                case "#new-errors":
                    if (line.Length > 0) test.NewErrorCount++;
                    break;
                case "#document-fragment": test.Fragment = line; break;
                case "#document": document.Append(line).Append('\n'); break;
            }
        }
        test.Document = document.ToString();
        yield return test;
    }
}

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

sealed class TestCase
{
    public string Data = "";
    public string Document = "";
    public string? Fragment;
    public bool? Scripting;
    public int ErrorCount;
    public int NewErrorCount;
}
