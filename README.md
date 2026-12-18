# Spec-compliant HTML parser (C#)

[![CI](https://github.com/your-name/html-parser/actions/workflows/ci.yml/badge.svg)](https://github.com/your-name/html-parser/actions/workflows/ci.yml)

A from-scratch WHATWG HTML parser for .NET: tokenizer, tree construction, encoding sniffing,
serialization and CSS selector queries. No package dependencies, on any target framework.

```
dotnet add package HtmlParser
```

Targets `netstandard2.0` (so .NET Framework 4.6.1+, Mono and Unity can use it) and `net8.0`.

```csharp
var doc = Parser.ParseFile("index.html");             // sniffs the encoding, decodes, parses
foreach (var a in doc.QuerySelectorAll("a[href^='http://']"))
    a.AddAttribute(new Attr("rel", "noopener"));
doc.QuerySelector("#title")!.SetText("New content");
File.WriteAllText("index.html", Html.Serialize(doc));
```

## Layout

    HtmlParser/           the library
      Tokenizer.cs        13.2.5 tokenization — all 84 states
      TreeBuilder.cs      13.2.4/13.2.6 parse state, insertion helpers, fragment parsing
      Modes.cs            the insertion modes other than "in body"
      InBody.cs           "in body", the adoption agency algorithm, foreign content
      Foreign.cs          SVG/MathML name and attribute tables, quirks-mode DOCTYPE rules
      Dom.cs              Node/Element/Text/Comment/PI/DocumentType + html5lib tree dump
      Serializer.cs       13.3 serializing HTML fragments
      HtmlEncoding.cs     Encoding Standard labels, names and decoders
      Sniffing.cs         13.2.3.2 encoding sniffing and 13.2.3.3 byte-stream prescan
      Selectors.cs        selector matching (Selectors Level 4 subset)
      SelectorParser.cs   the selector grammar
      Api.cs              QuerySelector(All), Matches, Closest, FindTarget, SetText, SetInnerHtml, SetHtmlUnsafe
      XPath.cs            XPath 1.0 through an XPathNavigator over the tree
      Input.cs            the input stream: a sliding window over a TextReader, insertion points, decoding
      Scripting.cs        running scripts through an IScriptHost, document.write
      Polyfills.cs        Index/Range/IsExternalInit for netstandard2.0 (internal, compiled only there)
      entities.json       the named character reference table, embedded at build time
    TokenizerTests/       runs the html5lib tokenizer suite
    TreeTests/            runs the WPT tree-construction suite (references Jint, for scripted_*.dat)
    SelectorTests/        checks over the selector engine
    EncodingTests/        runs the html5lib encoding suite
    ApiTests/             XPath, streaming, the script host, shadow roots, <template for>
    Smoke/                parse, edit, serialize round trip
    .github/workflows/    CI: builds both frameworks, runs every suite, packs the library

`entities.json` comes from <https://html.spec.whatwg.org/entities.json>, which is part of the HTML
Standard (CC-BY 4.0). CI checks the committed copy against the published one and warns if it drifts.
The build fails with a clear message if the file is missing.

## Building

    dotnet build                      # both target frameworks
    dotnet pack -c Release            # produces the .nupkg and .snupkg in bin/Release

The .NET 8 SDK includes SourceLink, so the package carries source-stepping information with no
`PackageReference`. On an older SDK, add `Microsoft.SourceLink.GitHub`.

## Conformance

The suites are not vendored; fetch them once and point the runners at them. CI does the same.

    # tokenizer: 7046/7046, error codes matching
    git clone --depth 1 https://github.com/html5lib/html5lib-tests
    dotnet run --project TokenizerTests -- html5lib-tests/tokenizer

    # tree construction: 3904 runs (both scripting modes), all passing, scripted_*.dat included
    git clone --filter=blob:none --sparse --depth 1 https://github.com/web-platform-tests/wpt
    cd wpt && git sparse-checkout set html/syntax/parsing && cd ..
    dotnet run --project TreeTests -- wpt/html/syntax/parsing/resources

    # selectors, and the APIs the corpora do not cover
    dotnet run --project SelectorTests
    dotnet run --project ApiTests

    # encoding: 82 corpus tests + 39 unit checks, all passing
    dotnet run --project EncodingTests -- html5lib-tests/encoding

Set `STREAM=1` to run the tokenizer and tree suites again with the input fed a few characters at a
time, which exercises the streaming input's chunk boundaries.

Tree shape matches on every test. Parse-error *counts* match on ~90% of them; the
rest are tests whose `#errors` lists predate the spec's error codes (some list none
at all for input that clearly has errors).

## Encoding

`Parser.ParseBytes(bytes)` and `Parser.ParseFile(path)` decide the encoding the way a browser
does, then decode and parse:

1. a byte order mark (UTF-8, UTF-16BE, UTF-16LE) — confidence *certain*;
2. the transport layer's charset, if you pass one (`"text/html; charset=..."` or a bare label);
3. a prescan of the first 1024 bytes for `<meta charset>` or a Content-Type pragma;
4. windows-1252, or whatever `fallback` you pass to `Sniffing.Sniff`.

A `<meta>` past those 1024 bytes is still honoured (the spec's "change the encoding"): a seekable
stream, which includes `ParseBytes` and `ParseFile`, is re-parsed once from the start; a stream that
has been all ASCII so far switches decoder in place; otherwise the request is ignored and
`StreamParseInfo.EncodingChangeIgnored` says so. A certain encoding is never overridden, and a
UTF-16 document cannot be changed at all.

`HtmlEncoding.NameForLabel` implements "get an encoding" over the Encoding Standard's full label
table (so `iso-8859-1` and `us-ascii` resolve to windows-1252, and `iso-2022-kr` to `replacement`).
`HtmlEncoding.Resolve` turns a name into a .NET `Encoding`: UTF-8, UTF-16, windows-1252,
x-user-defined and `replacement` are built in and need no package, and the remaining legacy
encodings come from `System.Text.Encoding.CodePages`, which the library registers by reflection if
it is present — there is no package reference. .NET's provider has no tables for ISO-8859-10,
ISO-8859-14 or ISO-8859-16, so those three throw `NotSupportedException` naming the gap. The
multi-byte decoders (`EUC-JP`, `GBK`, `Big5`) are .NET's and differ from the Encoding Standard's
indexes in rare edge cases.

## Selectors

`QuerySelector`, `QuerySelectorAll`, `Matches` and `Closest` take a selector string.
Supported: type/universal with namespace prefixes (`svg|rect`, `*|a`, `|a`), `#id`,
`.class`, attribute selectors with `= ~= |= ^= $= *=` and the `i`/`s` flags, the four
combinators, `:root :empty :first-child :last-child :only-child :first-of-type
:last-of-type :only-of-type :nth-child() :nth-last-child() :nth-of-type()
:nth-last-of-type()` (including `An+B of S`), `:not() :is() :where() :has() :scope`,
`:lang()` (RFC 4647 extended filtering, so `:lang(de)` matches `de-CH` and `:lang("*-CH")` works),
and the state pseudo-classes `:any-link :link :visited :checked :disabled :enabled :required
:optional :hover :active :focus :focus-visible :focus-within :target :target-within`.
Identifier escapes (`#a\.b`, `#\65 f`) are handled.

A static tree has no pointer, focus or history, so those states come from a `SelectorState` you
pass in; without one they match nothing. `doc.FindTarget(fragment)` finds the element a URL fragment
indicates, for `Target`. An element's language comes from `xml:lang`/`lang`, then a
`<meta http-equiv=content-language>`, then `SelectorState.DefaultLanguage`.

`CompiledSelector.Specificities` gives each alternative's specificity, and `MatchSpecificity(e)`
the highest among those that match, which is what a cascade needs. `:where()` counts nothing and
`:is() :not() :has()` count their most specific argument, as in Selectors Level 4.

HTML case rules are applied: type and attribute *names* match case-insensitively for
HTML elements and case-sensitively for SVG/MathML, and attribute *values* match
case-insensitively for the attributes HTML defines that way (`type`, `rel`, `dir`, …).
`:empty` follows browsers and Selectors 3, where whitespace counts as content; the
Level 4 change that makes whitespace-only elements match is not implemented anywhere
and is not implemented here.

Pseudo-elements are rejected, and an invalid selector throws `SelectorException`
rather than matching nothing.

## Usage

```csharp
var doc = Parser.Parse(File.ReadAllText("index.html"));
doc.GetElementById("title")!.SetText("New content");
File.WriteAllText("index.html", Html.Serialize(doc));
```

`Parser.ParseFragment(html, contextElement)` is the innerHTML-style entry point. Settings beyond
the scripting flag go in a `ParseOptions`, which every entry point takes.

## Streaming

`Parser.Parse(TextReader)` and `Parser.ParseStream(Stream)` read the input as the parser consumes
it, through a sliding window, so a large document is never held whole as text: memory follows the
size of the tree, not of the input. `ParseStream` sniffs the encoding from the first 1024 bytes and
decodes incrementally; `ParseFile` uses it. Its `out StreamParseInfo` overload reports the encoding
used and whether a late `<meta>` change had to be ignored.

## XPath

`node.SelectNodes(xpath)`, `node.SelectSingleNode(xpath)` and `node.EvaluateXPath(xpath)` run XPath
1.0 through .NET's own engine, over an `XPathNavigator` (`node.CreateNavigator()`) on the tree.
`EvaluateXPath` returns a `double`, `string`, `bool` or a list of `XPathHit` (a node, and the
attribute when one was selected). The prefixes `svg`, `math` and `xlink` are bound; pass an
`IXmlNamespaceResolver` for others. As with `document.evaluate`, template contents are not
traversed.

HTML elements report an empty namespace URI, so that `//div` matches them without a prefix. The
price is that `namespace-uri()` returns `""` for them, and that name tests are case-sensitive:
`//DIV` matches nothing.

## Scripting

The library has no script engine. Give the parser one through `ParseOptions.ScriptHost`, an
`IScriptHost` whose `Execute(ScriptContext)` runs each script as the parser reaches its end tag.
The context carries the document, the script element, its kind and its `src`, and `Write` and
`WriteLine`, which are `document.write`: the text is parsed at the insertion point before the
parser continues, as in a browser. Defer and module scripts run after parsing; async scripts too,
which is a simplification. Fragments never run scripts. `TreeTests/JintHost.cs` is a working
host over [Jint](https://github.com/sebastienros/jint), and how the `scripted_*.dat` tests run.

## Shadow roots and `<template for>`

With `ParseOptions.DeclarativeShadowRoots` on (it is off by default, as for `DOMParser`),
`<template shadowrootmode="open|closed">` attaches a `ShadowRoot` to its parent element, which
`element.ShadowRoot` returns. `SetHtmlUnsafe` allows them where `SetInnerHtml` does not.
`Html.Serialize(node, new SerializeOptions { SerializableShadowRoots = true })` writes them back out,
as `getHTML()` does. Cloning copies only clonable roots.

A `<template for="name">` patches its contents into the document at `<?marker name="name">`, or
in place of what lies between `<?start name="name">` and `<?end>`, as the HTML Standard's
"prepare content patching" describes. The name must be quoted: processing-instruction data
follows the pseudo-attribute rules, which `ProcessingInstruction.GetAttribute` implements.

## Before publishing

`HtmlParser.csproj` and `LICENSE` carry placeholders, each marked `TODO`:

- **`PackageId`** — ids are global on nuget.org, so prefix it (`Contoso.HtmlParser`) and check it is free.
- **`Authors`, `Company`, `Copyright`** — and the copyright line in `LICENSE`.
- **`RepositoryUrl`, `PackageProjectUrl`** — also where SourceLink sends debuggers, and where the CI
  badge at the top of this file points.

Then:

    dotnet pack -c Release
    dotnet nuget push bin/Release/*.nupkg --api-key <key> --source https://api.nuget.org/v3/index.json

## Not implemented

- `document.open()`, and `document.write()` after parsing has finished, which would need it (it
  throws `InvalidOperationException`).
- Accurate `async` script ordering: async scripts run after the deferred ones, not when they load.
- Push-style input (`Feed(chunk)`): streaming pulls from a `TextReader` or `Stream`.
- Slot assignment, and the shadow-tree selectors `:host`, `:host()` and `::slotted()`; also `:dir()`.
- XPath namespace and case handling for HTML elements (see XPath above).
- The HTML sanitizer, so `SetHtml` (the safe sibling of `SetHtmlUnsafe`) is not provided.
