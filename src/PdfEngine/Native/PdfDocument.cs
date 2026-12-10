using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PdfEngine.Native
{
    internal sealed class PdfDocumentOptions
    {
        public string Title { get; set; }
        public string Author { get; set; }
        public string Subject { get; set; }
        public string Producer { get; set; } = "PdfEngine.Net";
        public DateTime CreationDate { get; set; } = DateTime.UtcNow;

        /// <summary>Write PDF/A-3B: XMP metadata, an sRGB OutputIntent and (optionally) an associated file.</summary>
        public bool PdfA3B { get; set; }

        /// <summary>A file attached to the document (PDF/A-3 allows any type), e.g. the invoice XML. Needs <see cref="PdfA3B"/>.</summary>
        public byte[] AttachedFile { get; set; }
        public string AttachedFileName { get; set; } = "attachment.xml";
        public string AttachedFileMimeType { get; set; } = "text/xml";
        public string AttachedFileDescription { get; set; }
    }

    /// <summary>One page: its size, its drawing canvas and the resources it uses.</summary>
    internal sealed class PdfPage
    {
        private readonly PdfDocument _document;
        private readonly List<PdfEmbeddedFont> _fonts = new List<PdfEmbeddedFont>();
        private readonly List<PdfImage> _images = new List<PdfImage>();
        private readonly List<string> _shadings = new List<string>();

        internal PdfPage(PdfDocument document, float width, float height)
        {
            _document = document;
            Width = width;
            Height = height;
            Canvas = new PdfCanvas(this);
        }

        public float Width { get; }
        public float Height { get; }
        public PdfCanvas Canvas { get; }

        internal string UseFont(PdfEmbeddedFont font)
        {
            _document.Register(font);
            if (!_fonts.Contains(font))
                _fonts.Add(font);

            return font.Name;
        }

        internal string UseImage(PdfImage image)
        {
            _document.Register(image);
            if (!_images.Contains(image))
                _images.Add(image);

            return image.Name;
        }

        internal string AddShading(double x0, double y0, double x1, double y1, PdfColor from, PdfColor to)
        {
            string dictionary = "<< /ShadingType 2 /ColorSpace /DeviceRGB /Coords [" + PdfFile.Num(x0) + " " + PdfFile.Num(y0) + " "
                + PdfFile.Num(x1) + " " + PdfFile.Num(y1) + "] /Function << /FunctionType 2 /Domain [0 1] /C0 [" + from.Components
                + "] /C1 [" + to.Components + "] /N 1 >> /Extend [true true] >>";
            _shadings.Add(dictionary);
            return "Sh" + _shadings.Count.ToString(CultureInfo.InvariantCulture);
        }

        internal string ResourceDictionary()
        {
            StringBuilder sb = new StringBuilder("<< /ProcSet [/PDF /Text /ImageB /ImageC]");
            if (_fonts.Count > 0)
                sb.Append(" /Font << ").Append(string.Join(" ", _fonts.Select(f => PdfFile.Name(f.Name) + " " + f.ObjectNumber + " 0 R"))).Append(" >>");
            if (_images.Count > 0)
                sb.Append(" /XObject << ").Append(string.Join(" ", _images.Select(i => PdfFile.Name(i.Name) + " " + i.ObjectNumber + " 0 R"))).Append(" >>");
            if (_shadings.Count > 0)
                sb.Append(" /Shading << ").Append(string.Join(" ", _shadings.Select((s, i) => "/Sh" + (i + 1).ToString(CultureInfo.InvariantCulture) + " " + s))).Append(" >>");

            return sb.Append(" >>").ToString();
        }
    }

    /// <summary>A PDF document under construction: pages plus the fonts and images they share.</summary>
    internal sealed class PdfDocument
    {
        private readonly List<PdfPage> _pages = new List<PdfPage>();
        private readonly List<PdfEmbeddedFont> _fonts = new List<PdfEmbeddedFont>();
        private readonly List<PdfImage> _images = new List<PdfImage>();
        private readonly Dictionary<TrueTypeFont, PdfEmbeddedFont> _fontByProgram = new Dictionary<TrueTypeFont, PdfEmbeddedFont>();

        public IReadOnlyList<PdfPage> Pages => _pages;

        public PdfPage AddPage(float width, float height)
        {
            PdfPage page = new PdfPage(this, width, height);
            _pages.Add(page);
            return page;
        }

        /// <summary>The (single) embedded-font object for a font program; created on first use.</summary>
        public PdfEmbeddedFont GetFont(TrueTypeFont font)
        {
            if (!_fontByProgram.TryGetValue(font, out PdfEmbeddedFont embedded))
            {
                embedded = new PdfEmbeddedFont(font);
                _fontByProgram[font] = embedded;
            }

            return embedded;
        }

        internal void Register(PdfEmbeddedFont font)
        {
            if (font.Name is null)
            {
                font.Name = "F" + (_fonts.Count + 1).ToString(CultureInfo.InvariantCulture);
                _fonts.Add(font);
            }
        }

        internal void Register(PdfImage image)
        {
            if (image.Name is null)
            {
                image.Name = "Im" + (_images.Count + 1).ToString(CultureInfo.InvariantCulture);
                _images.Add(image);
            }
        }

        public byte[] Save(PdfDocumentOptions options = null)
        {
            options ??= new PdfDocumentOptions();
            if (_pages.Count == 0)
                AddPage(595.28f, 841.89f);

            PdfFile file = new PdfFile();
            int catalog = file.Reserve();
            int pagesRoot = file.Reserve();

            foreach (PdfEmbeddedFont font in _fonts)
                font.ObjectNumber = font.Write(file);

            foreach (PdfImage image in _images)
                image.ObjectNumber = WriteImage(file, image);

            List<int> pageObjects = new List<int>();
            foreach (PdfPage page in _pages)
            {
                int content = file.AddStream(string.Empty, Encoding.Latin1.GetBytes(page.Canvas.Content));
                pageObjects.Add(file.Add("<< /Type /Page /Parent " + pagesRoot + " 0 R /MediaBox [0 0 " + PdfFile.Num(page.Width) + " "
                    + PdfFile.Num(page.Height) + "] /Resources " + page.ResourceDictionary()
                    + (options.PdfA3B ? " /Group << /Type /Group /S /Transparency /CS /DeviceRGB >>" : string.Empty)
                    + " /Contents " + content + " 0 R >>"));
            }

            file.Set(pagesRoot, "<< /Type /Pages /Count " + pageObjects.Count + " /Kids [" + string.Join(" ", pageObjects.Select(p => p + " 0 R")) + "] >>");
            DateTime created = options.CreationDate.ToUniversalTime();
            string date = "D:" + created.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "Z";
            file.Set(catalog, "<< /Type /Catalog /Pages " + pagesRoot + " 0 R" + (options.PdfA3B ? PdfAEntries(file, options, created, date) : string.Empty) + " >>");

            StringBuilder info = new StringBuilder("<< /Producer " + PdfFile.TextString(options.Producer) + " /CreationDate (" + date + ") /ModDate (" + date + ")");
            if (!string.IsNullOrEmpty(options.Title)) info.Append(" /Title ").Append(PdfFile.TextString(options.Title));
            if (!string.IsNullOrEmpty(options.Author)) info.Append(" /Author ").Append(PdfFile.TextString(options.Author));
            if (!string.IsNullOrEmpty(options.Subject)) info.Append(" /Subject ").Append(PdfFile.TextString(options.Subject));
            info.Append(" >>");
            int infoObject = file.Add(info.ToString());

            byte[] id = MD5.HashData(Encoding.UTF8.GetBytes(date + "|" + options.Title + "|" + _pages.Sum(p => p.Canvas.Content.Length)));
            return file.ToArray(catalog, infoObject, id);
        }

        /// <summary>The catalog entries that make the file PDF/A-3B: XMP metadata, the OutputIntent and the associated file.</summary>
        private static string PdfAEntries(PdfFile file, PdfDocumentOptions options, DateTime created, string pdfDate)
        {
            int profile = file.AddStream("/N 3 /Alternate /DeviceRGB", SrgbIccProfile.Build());
            int intent = file.Add("<< /Type /OutputIntent /S /GTS_PDFA1 /OutputConditionIdentifier (sRGB IEC61966-2.1)"
                + " /RegistryName (http://www.color.org) /Info (sRGB IEC61966-2.1) /DestOutputProfile " + profile + " 0 R >>");
            int xmp = file.AddStream("/Type /Metadata /Subtype /XML", Encoding.UTF8.GetBytes(BuildXmp(options, created)), deflate: false);

            StringBuilder entries = new StringBuilder();
            entries.Append(" /Metadata ").Append(xmp).Append(" 0 R /OutputIntents [").Append(intent).Append(" 0 R]");

            if (options.AttachedFile != null)
            {
                byte[] data = options.AttachedFile;
                string name = string.IsNullOrEmpty(options.AttachedFileName) ? "attachment.xml" : options.AttachedFileName;
                int embedded = file.AddStream("/Type /EmbeddedFile /Subtype " + PdfFile.Name(options.AttachedFileMimeType ?? "text/xml")
                    + " /Params << /Size " + data.Length.ToString(CultureInfo.InvariantCulture) + " /ModDate (" + pdfDate + ") /CheckSum <"
                    + Convert.ToHexString(MD5.HashData(data)) + "> >>", data);
                int spec = file.Add("<< /Type /Filespec /F " + PdfFile.TextString(name) + " /UF " + PdfFile.TextString(name)
                    + " /Desc " + PdfFile.TextString(options.AttachedFileDescription ?? name)
                    + " /AFRelationship /Data /EF << /F " + embedded + " 0 R /UF " + embedded + " 0 R >> >>");
                entries.Append(" /AF [").Append(spec).Append(" 0 R]")
                       .Append(" /Names << /EmbeddedFiles << /Names [").Append(PdfFile.TextString(name)).Append(' ').Append(spec).Append(" 0 R] >> >>");
            }

            return entries.ToString();
        }

        /// <summary>The XMP packet; its values must equal the Info dictionary's (a PDF/A rule), so both are built from the same options.</summary>
        private static string BuildXmp(PdfDocumentOptions options, DateTime created)
        {
            string iso = created.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            string producer = System.Security.SecurityElement.Escape(options.Producer ?? string.Empty);
            string title = string.IsNullOrEmpty(options.Title)
                ? string.Empty
                : "\n      <dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">" + System.Security.SecurityElement.Escape(options.Title) + "</rdf:li></rdf:Alt></dc:title>\n    ";

            StringBuilder xmp = new StringBuilder();
            xmp.Append("<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n");
            xmp.Append("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">\n");
            xmp.Append("  <rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">\n");
            xmp.Append("    <rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:pdf=\"http://ns.adobe.com/pdf/1.3/\"");
            xmp.Append(" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\" xmlns:pdfaid=\"http://www.aiim.org/pdfa/ns/id/\"");
            xmp.Append(" pdf:Producer=\"").Append(producer).Append('"');
            xmp.Append(" xmp:CreateDate=\"").Append(iso).Append("\" xmp:ModifyDate=\"").Append(iso).Append("\" xmp:MetadataDate=\"").Append(iso).Append('"');
            xmp.Append(" pdfaid:part=\"3\" pdfaid:conformance=\"B\"");
            xmp.Append(title.Length == 0 ? "/>\n" : ">" + title + "</rdf:Description>\n");
            xmp.Append("  </rdf:RDF>\n</x:xmpmeta>\n<?xpacket end=\"w\"?>");
            return xmp.ToString();
        }

        private static int WriteImage(PdfFile file, PdfImage image)
        {
            string colorSpace = image.Components == 1 ? "/DeviceGray" : "/DeviceRGB";
            string common = "/Type /XObject /Subtype /Image /Width " + image.Width + " /Height " + image.Height
                + " /ColorSpace " + colorSpace + " /BitsPerComponent 8";

            if (image.JpegData != null)
                return file.AddStream(common + " /Filter /DCTDecode", image.JpegData, deflate: false);

            string mask = string.Empty;
            if (image.Alpha != null)
            {
                int smask = file.AddStream("/Type /XObject /Subtype /Image /Width " + image.Width + " /Height " + image.Height
                    + " /ColorSpace /DeviceGray /BitsPerComponent 8", image.Alpha);
                mask = " /SMask " + smask + " 0 R";
            }

            return file.AddStream(common + mask, image.Samples);
        }
    }
}
