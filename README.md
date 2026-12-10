<p align="center">
  <img src="https://raw.githubusercontent.com/AsmaaMa7moud9700/PdfEngine.Net/main/assets/icon.png" width="128" alt="PdfEngine.Net logo">
</p>

<h1 align="center">NHCI.PdfEngine</h1>

<p align="center">
  HTML &rarr; PDF / PDF/A-3B for .NET, written from scratch.<br>
  <b>No PDF library. No browser.</b> Only the .NET base class library. English and Arabic.
</p>

<p align="center">
  <a href="https://github.com/AsmaaMa7moud9700/PdfEngine.Net/actions"><img alt="CI" src="https://github.com/AsmaaMa7moud9700/PdfEngine.Net/actions/workflows/ci.yml/badge.svg"></a>
  <a href="https://www.nuget.org/packages/NHCI.PdfEngine"><img alt="NuGet" src="https://img.shields.io/nuget/v/NHCI.PdfEngine"></a>
</p>

---

## Why

Headless browsers and commercial PDF libraries are heavy, licence-encumbered, or struggle with Arabic. This engine does the whole job itself, so there is nothing to install on the server and nothing to licence:

- **Own PDF writer** – objects, cross-reference table, Flate streams, document `/ID`
- **TrueType parser and subsetter** – fonts are embedded as Type0 / Identity-H with a `ToUnicode` map, so text stays searchable
- **Arabic shaping and bidi** – Unicode joining with Presentation Forms-B, UAX #9 bidirectional reordering, mixed Arabic/English/number text
- **Images** – PNG (all filters, Adam7, transparency) and JPEG
- **PDF/A-3B in one pass** – XMP metadata, generated sRGB output intent, embedded fonts, and an attached file (for example an e-invoice XML for ZATCA)

## Install

```bash
dotnet add package NHCI.PdfEngine
```

Targets .NET 8 and .NET 10.

## Quick start

```csharp
using NHCI.PdfEngine;

var renderer = new HtmlPdfRenderer();           // stateless, safe as a singleton

byte[] pdf = await renderer.RenderAsync(html);
```

PDF/A-3B with an attached XML:

```csharp
byte[] pdfA = await renderer.RenderAsync(html, new PdfOutputOptions
{
    PdfA3 = true,
    AttachedFile = xmlBytes,
    AttachedFileName = "InvoiceXml.xml"
});
```

## What HTML it understands

This is a renderer for **report templates**, not a general browser engine. Write documents in the *band model*:

| Supported | Notes |
|---|---|
| `@page` | page size, orientation, margins |
| Bands | `.rpt-header`, `.band`, `.rpt-footer`; footer/header repeat on every page |
| Boxes | absolutely positioned `.tb` / `.abs` boxes with borders, background, radius, 2-colour gradient |
| Tables | fixed layout, `colgroup`, `colspan`, repeating `thead`, border styles |
| Text | font family/size/weight/style, colour, alignment, `dir`, `white-space:pre-wrap` |
| Fonts | `@font-face` with a `data:` URI, then system TrueType fonts |
| Images | `data:` URI PNG / JPEG |
| Page numbers | `<span class="pageNumber">` and `<span class="totalPages">` |
| Page breaks | `break-before: page` |

A plain document without bands (headings, paragraphs, tables) is laid out as simple flowing text instead of an empty page.

**Not supported:** `display:flex/grid`, `float`, free-flow modern CSS, JavaScript, external images/fonts, kerning/GPOS.

See [`tests/NHCI.PdfEngine.Tests/Samples`](tests/NHCI.PdfEngine.Tests/Samples) for English and Arabic examples of the expected markup.

## Unsupported HTML is reported, not hidden

```csharp
var options = new PdfOutputOptions();
byte[] pdf = await renderer.RenderAsync(html, options);

foreach (string problem in options.Warnings)
    Console.WriteLine(problem);   // e.g. "display:flex on <div> is not supported ..."
```

Or fail instead of producing a different layout:

```csharp
await renderer.RenderAsync(html, new PdfOutputOptions { Strict = true });   // throws UnsupportedHtmlException
```

## Fonts

The package does not ship fonts. Provide them in the HTML with `@font-face` and a `data:` URI (recommended, fully portable), or make sure a TrueType font with Arabic coverage is installed (Arial/Tahoma on Windows, Liberation or DejaVu on Linux).

## Build and test

```bash
dotnet build
dotnet test
dotnet pack src/NHCI.PdfEngine -c Release -o artifacts
```

## Status

PDF/A structure is covered by tests (XMP, output intent, embedded fonts, associated file). It has not been validated with veraPDF yet; validate your own documents before relying on them for compliance.

## License

A license has not been chosen yet. Until a `LICENSE` file is added, all rights are reserved.
