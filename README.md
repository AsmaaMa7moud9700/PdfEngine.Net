# NHCI.PdfEngine

HTML → PDF engine written from scratch for .NET. **No PDF library, no browser** – only the .NET base class library.

- Own PDF writer (objects, xref, Flate, `/ID`), TrueType parser and glyph-id-preserving subsetter (Type0 / Identity-H, ToUnicode)
- Arabic shaping (Unicode joining + Presentation Forms-B) and UAX #9 bidi, so Arabic and English (and mixed text) render correctly
- PNG decoder (all filters, Adam7, alpha) and JPEG pass-through
- Optional **PDF/A-3B** output in one pass: XMP metadata, generated sRGB ICC output intent, embedded fonts and an attached file (e.g. a ZATCA invoice XML)

## Usage

```csharp
using NHCI.PdfEngine;

var renderer = new HtmlPdfRenderer();

byte[] pdf = await renderer.RenderAsync(html);

// PDF/A-3B with the invoice XML attached
byte[] pdfA = await renderer.RenderAsync(html, new PdfOutputOptions
{
    PdfA3 = true,
    AttachedFile = xmlBytes,
    AttachedFileName = "InvoiceXml.xml"
});
```

## What HTML it understands

A purpose-built renderer for report templates, **not a general browser engine**:

- `@page` size/margins, `@font-face` with data-URI fonts, data-URI images
- bands (`.rpt-header`, `.band`, `.rpt-footer`) made of absolutely positioned boxes (`.tb`, `.abs`)
- fixed-layout tables (colgroup, colspan, repeating `thead`, borders, background)
- text with font/size/weight/colour/alignment/`dir`, `pageNumber` / `totalPages` spans, `break-before:page`
- see `tests/NHCI.PdfEngine.Tests/Samples/*.html` for the expected markup

Not supported: flex/grid/float flow layout, JavaScript, kerning/GPOS.

### Unsupported HTML is reported, not hidden

```csharp
var options = new PdfOutputOptions();
byte[] pdf = await renderer.RenderAsync(html, options);
foreach (string problem in options.Warnings) Console.WriteLine(problem);   // e.g. "display:flex on <div> is not supported ..."

// or fail instead of producing a different layout:
await renderer.RenderAsync(html, new PdfOutputOptions { Strict = true });  // throws UnsupportedHtmlException
```

Reported: `display:flex/grid`, `float`, `position:fixed/sticky`, `<script>`, external images and `@font-face` URLs, and documents without bands.

A plain document without bands (headings, paragraphs, tables) is laid out as simple flowing text (default margins 0.75in unless `@page` sets them) instead of an empty page; images and rich CSS in such documents are not drawn.

Fonts: the template's own `@font-face` first, then system TrueType fonts (Arial/Tahoma/Times on Windows, Liberation/DejaVu on Linux). One Arabic-capable TrueType font must be available.

## Build and test

```bash
dotnet build
dotnet test
```
