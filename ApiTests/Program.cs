// Checks for the library's API beyond the conformance suites: dotnet run --project ApiTests
using System.Xml.XPath;
using HtmlParser;

var failures = 0;

void Check(string what, object? actual, object? expected)
{
    if (Equals(actual, expected)) return;
    failures++;
    Console.WriteLine($"FAIL  {what}\n        expected: {expected}\n        actual:   {actual}");
}

void CheckThrows<T>(string what, Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    catch (Exception ex) { failures++; Console.WriteLine($"FAIL  {what}: expected {typeof(T).Name}, got {ex.GetType().Name}: {ex.Message}"); return; }
    failures++;
    Console.WriteLine($"FAIL  {what}: expected {typeof(T).Name}, got none");
}

string Ids(IEnumerable<Node> nodes) =>
    string.Join(",", nodes.Select(n => n switch
    {
        Element e => e["id"] ?? e.Name,
        Text t => "\"" + t.Data + "\"",
        Comment c => "<!--" + c.Data + "-->",
        ProcessingInstruction pi => "<?" + pi.Target + ">",
        _ => n.GetType().Name,
    }));

// ---- XPath ----------------------------------------------------------------------------------------

{
    var doc = Parser.Parse("""
        <!DOCTYPE html><html><body>
        <div id="a" class="x y"><p id="p1">one</p><p id="p2" lang="en">two <b id="b">bold</b></p></div>
        <svg id="s" xmlns:xlink="http://www.w3.org/1999/xlink"><rect id="r" width="1"/><a xlink:href="#q"/></svg>
        <!--note--><template><p id="t">inside</p></template>
        """);

    Check("//p", Ids(doc.SelectNodes("//p")), "p1,p2");                       // template contents are not children
    Check("count(//p)", doc.EvaluateXPath("count(//p)"), 2.0);
    Check("string(//p[2])", doc.EvaluateXPath("string(//p[2])"), "two bold");
    Check("boolean(//div)", doc.EvaluateXPath("boolean(//div)"), true);
    Check("//p[@lang='en']/b", Ids(doc.SelectNodes("//p[@lang='en']/b")), "b");
    Check("id('a')/p[1]", Ids(doc.SelectNodes("id('a')/p[1]")), "p1");
    Check("//rect is in the SVG namespace", Ids(doc.SelectNodes("//rect")), "");
    Check("//svg:rect", Ids(doc.SelectNodes("//svg:rect")), "r");
    Check("namespace-uri(//svg:rect)", doc.EvaluateXPath("namespace-uri(//svg:rect)"), "http://www.w3.org/2000/svg");
    Check("namespace-uri(//div)", doc.EvaluateXPath("namespace-uri(//div)"), "");
    Check("//svg:a/@xlink:href", doc.EvaluateXPath("string(//svg:a/@xlink:href)"), "#q");
    Check("xmlns attributes are not attributes", doc.EvaluateXPath("count(//svg:svg/@*)"), 1.0);
    Check("//comment()", Ids(doc.SelectNodes("//comment()")), "<!--note-->");
    Check("//b/text()", Ids(doc.SelectNodes("//b/text()")), "\"bold\"");
    Check("doctype is not in the model", Ids(doc.SelectNodes("/node()")), "html");

    var attrs = (List<XPathHit>)doc.EvaluateXPath("//div/@class");
    Check("//div/@class", attrs.Count == 1 ? $"{((Element)attrs[0].Node)["id"]}.{attrs[0].Attribute?.Name}={attrs[0].Attribute?.Value}" : attrs.Count.ToString(), "a.class=x y");
    CheckThrows<XPathException>("SelectNodes on attributes", () => doc.SelectNodes("//@class"));
    CheckThrows<XPathException>("SelectNodes on a number", () => doc.SelectNodes("count(//p)"));
    CheckThrows<XPathException>("a syntax error", () => doc.SelectNodes("//p["));

    var div = doc.GetElementById("a")!;
    Check("relative to an element", Ids(div.SelectNodes("p")), "p1,p2");
    Check("parent axis", Ids(div.SelectNodes("..")), "body");
    Check("SelectSingleNode", (div.SelectSingleNode(".//b") as Element)?["id"], "b");
    Check("SelectSingleNode, none", div.SelectSingleNode("table"), null);

    var tpl = doc.Descendants().OfType<Element>().First(e => e.Is("template"));
    Check("inside template contents", Ids(tpl.Content!.SelectNodes("//p")), "t");

    var nav = doc.GetElementById("p2")!.CreateNavigator();
    Check("navigator Value", nav.Value, "two bold");
    Check("navigator UnderlyingObject", nav.UnderlyingObject, doc.GetElementById("p2"));
}

// ---- streaming ------------------------------------------------------------------------------------

byte[] Latin1(string s) => s.Select(c => (byte)c).ToArray();
string BodyText(Document d) => d.GetElementsByTagName("body").First().TextContent();

{
    // A CR LF pair split across two reads is still one newline.
    var crlf = Parser.ParseStream(new ByteTrickle(Latin1("<pre>\na\r\nb\rc</pre>"), 1));
    Check("CR LF across reads", BodyText(crlf), "a\nb\nc");

    var fromReader = Parser.Parse(new StringReader("<title>t</title><p>x\r\ny"));
    Check("Parse(TextReader)", BodyText(fromReader), "x\ny");

    var padding = new string(' ', 1100);                       // pushes the <meta> past the 1024-byte prescan

    // Non-seekable, non-ASCII before a late <meta>: the change cannot be made, and is reported.
    var late = Latin1("<p>\u00E9" + padding + "<meta charset=utf-8><p>\u00C3\u00A9");
    var d1 = Parser.ParseStream(new ByteTrickle(late, 7), null, null, out var i1);
    Check("late meta, non-seekable, non-ASCII: encoding", i1.Encoding, "windows-1252");
    Check("late meta, non-seekable, non-ASCII: ignored", i1.EncodingChangeIgnored, true);
    Check("late meta, non-seekable, non-ASCII: text", BodyText(d1).Replace(" ", ""), "\u00E9\u00C3\u00A9");

    // Non-seekable, ASCII so far: the decoder is switched in place.
    var ascii = Latin1("<p>a" + padding + "<meta charset=utf-8><p>\u00C3\u00A9");
    var d2 = Parser.ParseStream(new ByteTrickle(ascii, 7), null, null, out var i2);
    Check("late meta, non-seekable, ASCII: encoding", i2.Encoding, "UTF-8");
    Check("late meta, non-seekable, ASCII: not ignored", i2.EncodingChangeIgnored, false);
    Check("late meta, non-seekable, ASCII: text", BodyText(d2).Replace(" ", ""), "a\u00E9");

    // Seekable: parsed again from the start in the new encoding.
    var d3 = Parser.ParseStream(new MemoryStream(late), null, null, out var i3);
    Check("late meta, seekable: encoding", i3.Encoding, "UTF-8");
    Check("late meta, seekable: text", BodyText(d3).Replace(" ", ""), "\uFFFD\u00E9");

    // The replacement encoding yields one U+FFFD for the whole input, however it is read.
    var d4 = Parser.ParseStream(new ByteTrickle(Latin1(new string('x', 5000)), 3), "iso-2022-kr", null, out var i4);
    Check("replacement encoding, read in pieces", i4.Encoding + " " + BodyText(d4), "replacement \uFFFD");

    var file = Path.GetTempFileName();
    try
    {
        File.WriteAllBytes(file, new byte[] { 0xEF, 0xBB, 0xBF }.Concat(System.Text.Encoding.UTF8.GetBytes("<p>caf\u00E9")).ToArray());
        Check("ParseFile with a BOM", BodyText(Parser.ParseFile(file)), "caf\u00E9");
    }
    finally { File.Delete(file); }

    // A 64 MB document is never held in memory: whitespace in the "initial" insertion mode makes no
    // nodes and no errors, so what the parse keeps is only the input window.
    const long size = 64L << 20;
    var big = new SpaceStream(size, "<p>end");
    var errorsBefore = GC.GetTotalMemory(true);
    var bigDoc = Parser.ParseStream(big);
    var peakMb = (big.PeakMemory - errorsBefore) / (1024.0 * 1024.0);
    Check("64 MB stream parsed", BodyText(bigDoc), "end");
    if (peakMb > 32) { failures++; Console.WriteLine($"FAIL  64 MB stream: peak managed memory grew by {peakMb:F1} MB"); }
}

// ---- scripting: a host in C# stands in for a script engine ---------------------------------------

{
    // Each script's text (or src) names what it does, so the host needs no interpreter.
    var log = new List<string>();
    ScriptContext? kept = null;
    var host = new LambdaHost(ctx =>
    {
        var name = ctx.Src ?? ctx.Text;
        log.Add($"{name}:{ctx.Kind}");
        switch (name)
        {
            case "w-i": ctx.Write("<i>b"); break;
            case "w-split-tag": ctx.Write("<b"); ctx.Write(" id=x>y"); break;
            case "w-split-ref": ctx.Write("&am"); ctx.Write("p;!"); break;
            case "w-lines": ctx.WriteLine("one"); ctx.Write("two"); break;
            case "a.js": ctx.Write("<p>from-a</p>"); break;
            case "w-ext": ctx.Write("<script src=b.js></script>Y"); break;
            case "b.js": ctx.Write("B"); break;
            case "d.js": ctx.Write("ignored"); break;            // after parsing: no insertion point, so ignored
            case "keep": kept = ctx; break;
        }
    });

    string Run(string html, bool scripting = true)
    {
        log.Clear();
        // <body> first, so the scripts land in the body rather than the head.
        var d = Parser.Parse("<body>" + html, new ParseOptions { ScriptHost = host, Scripting = scripting }, out _);
        return Html.Serialize(d.GetElementsByTagName("body").First());
    }

    Check("write", Run("a<script>w-i</script>c"), "a<script>w-i</script><i>bc</i>");
    Check("a tag split across two writes", Run("<script>w-split-tag</script>z"), "<script>w-split-tag</script><b id=\"x\">yz</b>");
    Check("a reference split across two writes", Run("<script>w-split-ref</script>"), "<script>w-split-ref</script>&amp;!");
    Check("writeln", Run("<script>w-lines</script>"), "<script>w-lines</script>one\ntwo");
    Check("parsing-blocking external script", Run("<script src=a.js></script>X"), "<script src=\"a.js\"></script><p>from-a</p>X");
    Check("blocking script written by a script", Run("<script>w-ext</script>Z"),
          "<script>w-ext</script><script src=\"b.js\"></script>BYZ");
    Check("blocking script order", string.Join(" ", log), "w-ext:Classic b.js:Classic");

    Run("<script defer src=d.js></script><script async src=e.js></script><script type=module>m</script>" +
        "<script>i</script><script type=text/plain>data</script><script nomodule>nm</script>" +
        "<script type=importmap>{}</script><svg><script>s</script></svg>");
    Check("execution order and kinds", string.Join(" ", log),
          "i:Classic {}:ImportMap s:Classic d.js:Classic m:Module e.js:Classic");

    Run("<script>i</script>", scripting: false);
    Check("scripting off runs nothing", log.Count, 0);
    Check("fragments run nothing",
          Parser.ParseFragment("<script>i</script>", new Element("div"), new ParseOptions { ScriptHost = host }, out _).Count + log.Count, 1);

    Run("<script>keep</script>");
    CheckThrows<InvalidOperationException>("document.write after parsing", () => kept!.Write("x"));

    // Streaming input and document.write together.
    log.Clear();
    var streamed = Parser.Parse(new StringReader("a<script>w-i</script>c"), new ParseOptions { ScriptHost = host });
    Check("write while streaming", Html.Serialize(streamed.GetElementsByTagName("body").First()), "a<script>w-i</script><i>bc</i>");
}

Console.WriteLine(failures == 0 ? "api: all checks passed" : $"api: {failures} failed");
return failures == 0 ? 0 : 1;

sealed class LambdaHost : IScriptHost
{
    readonly Action<ScriptContext> run;
    public LambdaHost(Action<ScriptContext> run) => this.run = run;
    public void Execute(ScriptContext context) => run(context);
}

/// <summary>A non-seekable stream that hands out at most <c>step</c> bytes per read.</summary>
sealed class ByteTrickle : Stream
{
    readonly byte[] data;
    readonly int step;
    int pos;
    public ByteTrickle(byte[] data, int step) { this.data = data; this.step = step; }
    public override int Read(byte[] buffer, int offset, int count)
    {
        var n = Math.Min(Math.Min(count, step), data.Length - pos);
        Array.Copy(data, pos, buffer, offset, n);
        pos += n;
        return n;
    }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => pos; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>A non-seekable stream of <c>spaces</c> spaces and then a tail, sampling the heap as it is read.</summary>
sealed class SpaceStream : Stream
{
    readonly long spaces;
    readonly byte[] tail;
    long pos, nextSample;
    public long PeakMemory { get; private set; }
    public SpaceStream(long spaces, string tail) { this.spaces = spaces; this.tail = System.Text.Encoding.ASCII.GetBytes(tail); }
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (pos >= nextSample)
        {
            PeakMemory = Math.Max(PeakMemory, GC.GetTotalMemory(true));
            nextSample += 8L << 20;
        }
        var n = 0;
        while (n < count && pos < spaces + tail.Length)
        {
            buffer[offset + n++] = pos < spaces ? (byte)' ' : tail[pos - spaces];
            pos++;
        }
        return n;
    }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => pos; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
