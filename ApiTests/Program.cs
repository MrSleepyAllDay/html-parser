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

// ---- template contents and declarative shadow DOM ------------------------------------------------

{
    // Serializing a template writes its contents (they are not its children).
    var tplDoc = Parser.Parse("<template><p>x</p></template>");
    Check("template contents serialized", Html.Serialize(tplDoc), "<html><head><template><p>x</p></template></head><body></body></html>");
    var tplEl = tplDoc.GetElementsByTagName("template").First();
    tplEl.SetInnerHtml("<i>y</i>");
    Check("SetInnerHtml on a template sets its contents", tplEl.Children.Count + ":" + Html.Serialize(tplEl), "0:<i>y</i>");
    Check("cloning a template clones its contents", Html.SerializeOuter(tplEl.DeepClone()), "<template><i>y</i></template>");

    const string markup = """
        <div id="host"><template shadowrootmode="open" shadowrootserializable shadowrootclonable><p id="in">shadow</p></template><span>light</span></div>
        <div id="closed"><template shadowrootmode="CLOSED" shadowrootdelegatesfocus><b>c</b></template></div>
        <div id="twice"><template shadowrootmode="open">1</template><template shadowrootmode="open">2</template></div>
        <a id="cannot"><template shadowrootmode="open">x</template></a>
        <my-el id="custom"><template shadowrootmode="open" shadowrootslotassignment="manual">ce</template></my-el>
        <template id="plain" shadowrootmode="bogus">t</template>
        """;

    var off = Parser.Parse(markup);
    Check("off by default: stays a template", off.GetElementById("host")!.ShadowRoot is null
        && off.GetElementById("host")!.Children[0] is Element { Name: "template" }, true);

    var on = Parser.Parse(markup, new ParseOptions { DeclarativeShadowRoots = true }, out _);
    var host = on.GetElementById("host")!;
    var shadow = host.ShadowRoot!;
    Check("shadow root attached", shadow is { Mode: "open", Serializable: true, Clonable: true, DelegatesFocus: false, Declarative: true }, true);
    Check("shadow root contents", Ids(shadow.Children), "in");
    Check("the template is not in the tree", Ids(host.Children), "span");
    Check("shadow contents are not descendants", on.QuerySelector("#in"), null);
    Check("ShadowIncludingDescendants", on.ShadowIncludingDescendants().OfType<Element>().Any(e => e["id"] == "in"), true);
    Check("closed, delegatesfocus", on.GetElementById("closed")!.ShadowRoot is { Mode: "closed", DelegatesFocus: true }, true);
    var twice = on.GetElementById("twice")!;
    Check("a second shadow root stays a template", $"{twice.ShadowRoot?.TextContent()}|{Ids(twice.Children)}", "1|template");
    var cannot = on.GetElementById("cannot")!;
    Check("<a> cannot host a shadow root", cannot.ShadowRoot is null && cannot.Children.Count == 1, true);
    Check("a custom element can", on.GetElementById("custom")!.ShadowRoot?.SlotAssignment, "manual");
    Check("an invalid mode is an ordinary template", on.GetElementById("plain")?.Content?.TextContent(), "t");
    Check("test dump shows the shadow root", TestSerializer.Serialize(host.Parent!).Contains("#shadow-root (open)"), true);

    // Serialization: shadow roots are written only when asked for.
    Check("innerHTML leaves shadow roots out", Html.Serialize(host), "<span>light</span>");
    var withShadow = Html.Serialize(host, new SerializeOptions { SerializableShadowRoots = true });
    Check("getHTML({serializableShadowRoots})", withShadow,
          "<template shadowrootmode=\"open\" shadowrootserializable=\"\" shadowrootclonable=\"\"><p id=\"in\">shadow</p></template><span>light</span>");
    var closedHost = on.GetElementById("closed")!;
    Check("a non-serializable root needs ShadowRoots",
          Html.Serialize(closedHost, new SerializeOptions { SerializableShadowRoots = true }) + "|" +
          Html.Serialize(closedHost, new SerializeOptions { ShadowRoots = new[] { closedHost.ShadowRoot! } }),
          "|<template shadowrootmode=\"closed\" shadowrootdelegatesfocus=\"\"><b>c</b></template>");

    // (Not the whole body: #twice's leftover template would become a shadow root when parsed again.)
    var all = new SerializeOptions { SerializableShadowRoots = true };
    var outer = Html.SerializeOuter(host, all);
    var reparsed = Parser.Parse(outer, new ParseOptions { DeclarativeShadowRoots = true }, out _);
    Check("round trip through serialization", Html.SerializeOuter(reparsed.GetElementById("host")!, all), outer);

    // Cloning copies a clonable shadow root, and only that.
    var clone = (Element)host.DeepClone();
    Check("clonable shadow root cloned", clone.ShadowRoot is { Mode: "open" } r && r != shadow && Ids(r.Children) == "in", true);
    Check("non-clonable shadow root not cloned", ((Element)closedHost.DeepClone()).ShadowRoot, null);

    // setHTMLUnsafe allows declarative shadow roots; innerHTML does not. A top-level template never attaches
    // one to the element itself (spec: the host is the current node, not the adjusted current node).
    var div = new Element("div");
    div.SetHtmlUnsafe("<template shadowrootmode=open><b>s</b></template><span><template shadowrootmode=open><i>t</i></template></span>");
    var span = div.Children.OfType<Element>().First(e => e.Name == "span");
    Check("SetHtmlUnsafe", $"{(div.ShadowRoot is null ? "-" : "attached")}|{Ids(div.Children)}|{(span.ShadowRoot is null ? "-" : Ids(span.ShadowRoot.Children))}",
          "-|template,span|i");
    var div2 = new Element("div");
    div2.SetInnerHtml("<template shadowrootmode=open><b>s</b></template>");
    Check("SetInnerHtml keeps the template", div2.ShadowRoot is null && Ids(div2.Children) == "template", true);

    // AttachShadow follows the DOM's rules.
    CheckThrows<InvalidOperationException>("attachShadow on <a>", () => new Element("a").AttachShadow("open"));
    CheckThrows<InvalidOperationException>("attachShadow twice", () => { var d = new Element("div"); d.AttachShadow("open"); d.AttachShadow("open"); });
    Check("attachShadow over a declarative root empties and reuses it", host.AttachShadow("open") == shadow && shadow.Children.Count == 0 && !shadow.Declarative, true);
}

// ---- <template for>: patching content into place -------------------------------------------------

{
    string Body(string html) => Html.Serialize(Parser.Parse("<body>" + html).GetElementsByTagName("body").First());

    Check("<?marker>: inserted at the marker, which then goes",
          Body("<ul><li>a</li><?marker name=\"m\"><li>z</li></ul><template for=\"m\"><li>new</li></template>"),
          "<ul><li>a</li><li>new</li><li>z</li></ul>");
    Check("<?start>…<?end>: the range is replaced",
          Body("<div><?start name=\"r\">Loading…<?end></div><p>after</p><template for=\"r\"><b>done</b></template>"),
          "<div><b>done</b></div><p>after</p>");
    Check("no <?end>: replaced to the end of the parent",
          Body("<div>keep<?start name='x'>old<b>older</b></div><template for=x>new</template>"), "<div>keepnew</div>");
    Check("start/end pairs nest",
          Body("<div><?start name='a'>1<?start name='b'>2<?end>3<?end>4</div><template for=a>X</template>"), "<div>X4</div>");
    Check("the first match in tree order wins",
          Body("<p><?marker name='d'></p><p><?marker name='d'></p><template for=d>1</template>"), "<p>1</p><p><?marker name='d'></p>");
    Check("no match: an ordinary template", Body("<template for=\"nope\">x</template>"), "<template for=\"nope\">x</template>");
    Check("empty for: an ordinary template", Body("<?marker name=\"\"><template for=\"\">x</template>"),
          "<?marker name=\"\"><template for=\"\">x</template>");
    Check("a marker whose data is not pseudo-attributes never matches",
          Body("<?marker name=m><template for=m>x</template>"), "<?marker name=m><template for=\"m\">x</template>");

    var headDoc = Parser.Parse("<head><?marker name='h'></head><body><template for=h><meta name=x></template><p>b</p>");
    Check("a template in body patches the head",
          Html.Serialize(headDoc.GetElementsByTagName("head").First()) + "|" + Html.Serialize(headDoc.GetElementsByTagName("body").First()),
          "<meta name=\"x\">|<p>b</p>");

    var svgDoc = Parser.Parse("<body><svg><?marker name='s'></svg><template for=s><circle r=1></circle></template>");
    Check("content patched into SVG is SVG", svgDoc.Descendants().OfType<Element>().FirstOrDefault(e => e.Name == "circle")?.Namespace, Ns.Svg);

    // The template's own contents decide its insertion mode, not its parent's namespace: these parents are
    // SVG and MathML elements, but integration points, so table parts must survive as in any template.
    foreach (var (open, close) in new[] { ("<svg><foreignObject>", "</foreignObject></svg>"), ("<svg><desc>", "</desc></svg>"),
                                          ("<math><mi>", "</mi></math>") })
        foreach (var part in new[] { "<tr><td>x</td></tr>", "<td>x</td>", "<col>" })
            Check($"{part} in a template in {open}", Body($"{open}<template>{part}</template>{close}"),
                  $"{open}<template>{part}</template>{close}");

    var fragment = Parser.ParseFragment("<?marker name='f'>b<template for=f>a</template>", new Element("div"));
    Check("in a fragment", Ids(fragment), "\"a\",\"b\"");

    var pi = new ProcessingInstruction("marker", "name=\"a&amp;b&#x21;\"  other='1'");
    Check("PI attributes", $"{pi.GetAttribute("name")}|{pi.GetAttribute("other")}|{pi.GetAttribute("none")}", "a&b!|1|");
    Check("PI attributes need whitespace between them", new ProcessingInstruction("t", "a=\"1\"b=\"2\"").Attributes.Count, 0);
    Check("PI attributes reject '<'", new ProcessingInstruction("t", "a=\"<\"").Attributes.Count, 0);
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
