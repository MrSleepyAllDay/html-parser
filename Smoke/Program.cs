using HtmlParser;

// The original task: change the content of a tag in a real-world (messy) HTML file.
var html = """
    <!DOCTYPE html>
    <html><head><title>Old &amp; busted</title>
    <body>
    <h1 id="title">Hello <b>world</b></h1>
    <p class="note">first
    <p class="note">second
    <table><tr><td>cell</table>
    <svg viewBox="0 0 10 10"><foreignObject><div>mixed</div></foreignObject></svg>
    <script>if (a < b && c) document.write("<p>not markup");</script>
    """;

var doc = Parser.Parse(html);

doc.GetElementById("title")!.SetText("New & improved <content>");
foreach (var p in doc.GetElementsByClassName("note").ToList()) p.SetInnerHtml("<em>replaced</em>");
doc.GetElementsByTagName("title").First().SetText("New title");

var output = Html.Serialize(doc);
Console.WriteLine(output);
Console.WriteLine("---- table text:      " + doc.GetElementsByTagName("table").First().TextContent().Trim());
Console.WriteLine("---- svg namespace:   " + doc.GetElementsByTagName("div").Count() + " html div(s), svg child = "
    + doc.Descendants().OfType<Element>().First(e => e.Name == "foreignObject").Namespace);
Console.WriteLine("---- re-parse stable: " + (Html.Serialize(Parser.Parse(output)) == output));
