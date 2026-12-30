// Selector engine tests: dotnet run --project SelectorTests
using HtmlParser;

const string Doc = """
    <!DOCTYPE html>
    <html lang="en-GB">
    <body>
    <div id="a" class="box wide" data-x="foo bar">
      <p id="p1" class="first">one</p>
      <p id="p2">two <b id="b1">bold</b></p>
      <span id="s1">three</span>
      <p id="p3" class="first last">four</p>
    </div>
    <div id="b" class="box">
      <ul id="list"><li id="l1">1<li id="l2" class="sel">2<li id="l3">3<li id="l4" class="sel">4</ul>
      <a id="link" href="https://example.com/x">link</a>
      <input id="i1" type="CHECKBOX" checked>
      <input id="i2" type="text" required disabled>
      <svg id="svg" viewBox="0 0 1 1"><rect id="rect" width="1"/><foreignObject id="fo"><div id="inner">x</div></foreignObject></svg>
    </div>
    <div id="empty"></div>
    <div id="ws">   </div>
    <div id="comment"><!-- c --></div>
    """;

var doc = Parser.Parse(Doc);
var failures = 0;

void Check(string selector, string expected, Node? root = null)
{
    string actual;
    try
    {
        actual = string.Join(",", (root ?? doc).QuerySelectorAll(selector).Select(e => e["id"] ?? e.Name));
    }
    catch (Exception ex) { actual = ex.GetType().Name + ": " + ex.Message; }

    if (actual == expected) return;
    failures++;
    Console.WriteLine($"FAIL  {selector}\n        expected: {expected}\n        actual:   {actual}");
}

void CheckThrows(string selector)
{
    try
    {
        _ = doc.QuerySelectorAll(selector).ToList();
        failures++;
        Console.WriteLine($"FAIL  {selector}\n        expected a SelectorException, got none");
    }
    catch (SelectorException) { }
}

// type, universal, descendant and child combinators
Check("p", "p1,p2,p3");
Check("DIV", "a,b,inner,empty,ws,comment");                 // type names are case-insensitive for HTML
Check("#a > p", "p1,p2,p3");
Check("div p", "p1,p2,p3");
Check("* > b", "b1");
Check("#svg div", "inner");

// id, class, attribute
Check(".first", "p1,p3");
Check(".box.wide", "a");
Check(".first.last", "p3");
Check("[data-x~=bar]", "a");
Check("[data-x~=ba]", "");
Check("[data-x^=foo]", "a");
Check("[data-x$='bar']", "a");
Check("[data-x*='o b']", "a");
Check("[data-x=\"foo bar\"]", "a");
Check("[lang|=en]", "html");
Check("[lang|=e]", "");
Check("[checked]", "i1");
Check("a[href$='/x']", "link");

// attribute value case-sensitivity: "type" is one of HTML's case-insensitive attributes
Check("[type=checkbox]", "i1");
Check("[type=checkbox s]", "");
Check("[type=CHECKBOX s]", "i1");
Check("[id=A]", "");
Check("[id=A i]", "a");

// sibling combinators
Check("p + span", "s1");
Check("p ~ span", "s1");
Check("span ~ p", "p3");
Check("li + li", "l2,l3,l4");

// structural pseudo-classes
Check("li:nth-child(2)", "l2");
Check("li:nth-child(odd)", "l1,l3");
Check("li:nth-child(even)", "l2,l4");
Check("li:nth-child(2n)", "l2,l4");
Check("li:nth-child(-n+2)", "l1,l2");
Check("li:nth-child(n)", "l1,l2,l3,l4");
Check("li:nth-last-child(1)", "l4");
Check("li:nth-last-child(2n+1)", "l2,l4");
Check("li:first-child", "l1");
Check("li:last-child", "l4");
Check("li:only-child", "");
Check("#list li:nth-child(2 of .sel)", "l4");
Check("#list li:nth-child(1 of .sel)", "l2");
Check("p:first-of-type", "p1");
Check("p:last-of-type", "p3");
Check("p:nth-of-type(2)", "p2");
Check("span:only-of-type", "s1");
Check("#a > :only-of-type", "s1");
Check(":root", "html");
Check("div:empty", "empty,comment");                        // whitespace counts as content, as in browsers
Check("b:only-child", "b1");

// logical pseudo-classes
Check("p:not(.first)", "p2");
Check("#a > :not(p)", "s1");
Check(":is(span, b)", "b1,s1");
Check(":where(span, b)", "b1,s1");
Check("div:has(> ul)", "b");
Check("div:has(span)", "a");
Check("div:has(> span)", "a");
Check("#a > :has(+ span)", "p2");
Check("div:has(.missing)", "");
Check("p:has(b)", "p2");
Check("li:not(:nth-child(odd))", "l2,l4");
Check(":is(#a, #b):has(svg)", "b");

// state pseudo-classes that a static document can answer
Check("a:any-link", "link");
Check("a:link", "link");
Check("input:checked", "i1");
Check("input:disabled", "i2");
Check("input:enabled", "i1");
Check("input:required", "i2");
Check("input:optional", "i1");

// namespaces: SVG and MathML element names stay case-sensitive
Check("rect", "rect");
Check("svg|rect", "rect");
Check("*|rect", "rect");
Check("html|rect", "");
Check("foreignObject", "fo");
Check("foreignobject", "");
Check("html|div", "a,b,inner,empty,ws,comment");
Check("svg|*", "svg,rect,fo");

// selector lists and escapes
Check("span, b", "b1,s1");
Check("#a\\,b", "");                                        // an escaped comma is part of the id
Check("li:nth-child( 2 )", "l2");

// scoping: querying from an element only sees its descendants, and :scope is that element
var divA = doc.GetElementById("a")!;
Check("p", "p1,p2,p3", divA);
Check(":scope > p", "p1,p2,p3", divA);
Check(":scope p", "p1,p2,p3", divA);
Check("div", "", divA);

// Matches and Closest
var b1 = doc.GetElementById("b1")!;
if (!b1.Matches("p > b")) { failures++; Console.WriteLine("FAIL  b1.Matches(\"p > b\")"); }
if (b1.Matches("div > b")) { failures++; Console.WriteLine("FAIL  b1 should not match div > b"); }
if (b1.Closest("div")?["id"] != "a") { failures++; Console.WriteLine("FAIL  b1.Closest(\"div\")"); }
if (b1.Closest(".missing") is not null) { failures++; Console.WriteLine("FAIL  b1.Closest(\".missing\")"); }
if (doc.QuerySelector("p")?["id"] != "p1") { failures++; Console.WriteLine("FAIL  QuerySelector(\"p\")"); }

// escapes in identifiers, on a document that needs them
var odd = Parser.Parse("""<div id="a.b" class="c:d">x</div><p id="e f">y</p>""");
Check("#a\\.b", "a.b", odd);
Check(".c\\:d", "a.b", odd);
Check("[id='e f']", "e f", odd);
Check("#\\65 \\ f", "e f", odd);                            // hex escape plus an escaped space

// :lang(): inherited lang/xml:lang, then the pragma-set default, then the transport's, by extended filtering
void CheckIn(Node root, string selector, string expected, SelectorState? state = null)
{
    string actual;
    try { actual = string.Join(",", root.QuerySelectorAll(selector, state).Select(e => e["id"] ?? e.Name)); }
    catch (Exception ex) { actual = ex.GetType().Name + ": " + ex.Message; }
    if (actual == expected) return;
    failures++;
    Console.WriteLine($"FAIL  {selector}\n        expected: {expected}\n        actual:   {actual}");
}

var langDoc = Parser.Parse("""
    <html lang="de-Latn-DE"><head><meta http-equiv="content-language" content="fr"></head><body>
    <p id="de">x</p><p id="en" lang="en-US">y <span id="unk" lang="">z</span></p>
    <svg><g id="g" xml:lang="ja"/></svg><p id="pri" lang="x-private">w</p>
    """);
CheckIn(langDoc, "p:lang(de)", "de");
CheckIn(langDoc, "p:lang(de-DE)", "de");                   // extended filtering skips the script subtag
CheckIn(langDoc, "p:lang(\"*-DE\")", "de");
CheckIn(langDoc, "p:lang(DE-latn)", "de");                 // case-insensitive
CheckIn(langDoc, "p:lang(de-CH)", "");
CheckIn(langDoc, ":lang(en)", "en");
CheckIn(langDoc, "p:lang(fr, en)", "en");
CheckIn(langDoc, "span:lang(en)", "");                     // lang="" is an unknown language
CheckIn(langDoc, "span:lang('')", "unk");
CheckIn(langDoc, "g:lang(ja)", "g");                       // xml:lang on a foreign element
CheckIn(langDoc, "p:lang(x)", "pri");
CheckSpecificity(":lang(en, fr)", "(0,1,0)");

var pragmaDoc = Parser.Parse("""<meta http-equiv="Content-Language" content=" fr-CA "><p id="q">x</p>""");
CheckIn(pragmaDoc, "p:lang(fr)", "q");
var commaDoc = Parser.Parse("""<meta http-equiv="content-language" content="fr, en"><p id="q">x</p>""");
CheckIn(commaDoc, "p:lang(fr)", "");                       // a comma makes the pragma ignored
CheckIn(commaDoc, "p:lang(es)", "q", new SelectorState { DefaultLanguage = "es-MX" });
if (pragmaDoc.DefaultLanguage != "fr-CA") { failures++; Console.WriteLine($"FAIL  DefaultLanguage = {pragmaDoc.DefaultLanguage}"); }
CheckThrows(":lang()");
CheckThrows(":lang(en,)");

// pseudo-classes that need a SelectorState; with none they match nothing
var stateDoc = Parser.Parse("""
    <div id="o"><a id="l1" href="/a">a</a><a id="l2" href="/b">b</a><a id="anchor" name="sec%201">c</a>
    <form id="fm"><input id="f"></form></div>
    """);
var l1 = stateDoc.GetElementById("l1")!;
var input = stateDoc.GetElementById("f")!;
var state = new SelectorState
{
    Hovered = l1, Active = l1, Focused = input,
    Target = stateDoc.FindTarget("#l2"),
    IsVisited = e => e["href"] == "/a",
};
CheckIn(stateDoc, "div:hover, a:hover", "o,l1", state);
CheckIn(stateDoc, "a:active", "l1", state);
CheckIn(stateDoc, ":focus", "f", state);
CheckIn(stateDoc, ":focus-visible", "", state);
CheckIn(stateDoc, ":focus-visible", "f", new SelectorState { Focused = input, FocusVisible = true });
CheckIn(stateDoc, "div:focus-within, form:focus-within", "o,fm", state);
CheckIn(stateDoc, ":target", "l2", state);
CheckIn(stateDoc, "div:target-within", "o", state);
CheckIn(stateDoc, "a:visited", "l1", state);
CheckIn(stateDoc, "a:link", "l2", state);
CheckIn(stateDoc, "a:any-link", "l1,l2", state);
CheckIn(stateDoc, ":hover, :focus, :target, :visited, :active", "");
CheckIn(stateDoc, "a:link", "l1,l2");
if (stateDoc.FindTarget("sec%201")?["id"] != "anchor")       // the raw fragment is tried before decoding
{ failures++; Console.WriteLine("FAIL  FindTarget by <a name>"); }
if (stateDoc.FindTarget("top") is not null || stateDoc.FindTarget("") is not null)
{ failures++; Console.WriteLine("FAIL  FindTarget(top / empty) should be null"); }
if (!input.Matches(":focus", state) || input.Closest("div:focus-within", state)?["id"] != "o")
{ failures++; Console.WriteLine("FAIL  Matches/Closest with a state"); }

// specificity: the examples from Selectors 4, plus the functional pseudo-classes
void CheckSpecificity(string selector, string expected)
{
    var actual = string.Join(" ", Selectors.Compile(selector).Specificities);
    if (actual == expected) return;
    failures++;
    Console.WriteLine($"FAIL  specificity of {selector}\n        expected: {expected}\n        actual:   {actual}");
}

CheckSpecificity("*", "(0,0,0)");
CheckSpecificity("LI", "(0,0,1)");
CheckSpecificity("UL LI", "(0,0,2)");
CheckSpecificity("UL OL+LI", "(0,0,3)");
CheckSpecificity("H1 + *[REL=up]", "(0,1,1)");
CheckSpecificity("UL OL LI.red", "(0,1,3)");
CheckSpecificity("LI.red.level", "(0,2,1)");
CheckSpecificity("#x34y", "(1,0,0)");
CheckSpecificity("#s12:not(FOO)", "(1,0,1)");
CheckSpecificity(".foo :is(.bar, #baz)", "(1,1,0)");
CheckSpecificity(":where(#a, .b) p", "(0,0,1)");
CheckSpecificity("li:nth-child(2n of #a, .b)", "(1,1,1)");
CheckSpecificity("li:nth-child(2n)", "(0,1,1)");
CheckSpecificity("div:has(> #a)", "(1,0,1)");                // the implicit :scope of :has counts for nothing
CheckSpecificity(":scope > p", "(0,1,1)");                   // a written :scope does count
CheckSpecificity("svg|*, *|rect", "(0,0,0) (0,0,1)");

var p1 = doc.GetElementById("p1")!;
var p2 = doc.GetElementById("p2")!;
var listSel = Selectors.Compile("p, #p2, div p");
if (listSel.MatchSpecificity(p2)?.ToString() != "(1,0,0)") { failures++; Console.WriteLine("FAIL  MatchSpecificity(p2)"); }
if (listSel.MatchSpecificity(p1)?.ToString() != "(0,0,2)") { failures++; Console.WriteLine("FAIL  MatchSpecificity(p1)"); }
if (Selectors.Compile("span").MatchSpecificity(p1) is not null) { failures++; Console.WriteLine("FAIL  MatchSpecificity with no match"); }
if (!(new Specificity(0, 2, 0) > new Specificity(0, 1, 9))) { failures++; Console.WriteLine("FAIL  Specificity ordering"); }

// invalid selectors are reported, not silently ignored
CheckThrows("p::before");
CheckThrows("p >");
CheckThrows(":nth-child(2x)");
CheckThrows("[href");
CheckThrows("p:unknown-thing");
CheckThrows("unknownprefix|p");
CheckThrows(":has(");
CheckThrows("");

Console.WriteLine(failures == 0 ? "selectors: all checks passed" : $"selectors: {failures} failed");
return failures == 0 ? 0 : 1;
