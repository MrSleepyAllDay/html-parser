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

Console.WriteLine(failures == 0 ? "api: all checks passed" : $"api: {failures} failed");
return failures == 0 ? 0 : 1;
