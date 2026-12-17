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
      Api.cs              QuerySelector(All), Matches, Closest, GetElementById, SetText, SetInnerHtml
    TokenizerTests/       runs the html5lib tokenizer suite
    TreeTests/            runs the WPT tree-construction suite
    SelectorTests/        ~110 checks over the selector engine
      Polyfills.cs        Index/Range/IsExternalInit for netstandard2.0 (internal, compiled only there)
      entities.json       the named character reference table, embedded at build time
    TokenizerTests/       ... the four suites below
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

    # tree construction: 1973 tests (3898 runs incl. both scripting modes), all passing
    git clone --filter=blob:none --sparse --depth 1 https://github.com/web-platform-tests/wpt
    cd wpt && git sparse-checkout set html/syntax/parsing && cd ..
    dotnet run --project TreeTests -- wpt/html/syntax/parsing/resources

    # selectors: ~110 checks
    dotnet run --project SelectorTests

    # encoding: 82 corpus tests + 39 unit checks, all passing
    dotnet run --project EncodingTests -- html5lib-tests/encoding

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

A `<meta>` past those 1024 bytes is still honoured: the tree builder records what it asks for and
`ParseBytes` re-parses once from the bytes, which is the spec's "change the encoding" step. A
certain encoding is never overridden, and a UTF-16 document cannot be changed at all.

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
and the static state pseudo-classes `:any-link :link :checked :disabled :enabled
:required :optional`. Identifier escapes (`#a\.b`, `#\65 f`) are handled.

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

`Parser.ParseFragment(html, contextElement)` is the innerHTML-style entry point.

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

Scripting (`document.write`, so `scripted_*.dat` is skipped), declarative shadow DOM,
`<template for>`, XPath, specificity (there is no cascade to use it for), selectors
that depend on live state (`:hover`, `:focus`, `:target`, `:lang()`), and streaming
(the whole input is decoded before parsing, so very large documents are held in memory).
