using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NHCI.PdfEngine
{
    /// <summary>What the produced PDF has to be, beyond "a PDF of the page".</summary>
    public sealed class PdfOutputOptions
    {
        /// <summary>Write PDF/A-3B (embedded fonts, XMP metadata, sRGB output intent) instead of a plain PDF.</summary>
        public bool PdfA3 { get; set; }

        /// <summary>A file embedded in the PDF as its "associated file" (PDF/A-3), e.g. the invoice XML. Needs <see cref="PdfA3"/>.</summary>
        public byte[] AttachedFile { get; set; }

        public string AttachedFileName { get; set; } = "attachment.xml";
        public string AttachedFileMimeType { get; set; } = "text/xml";
        public string AttachedFileDescription { get; set; }

        /// <summary>
        /// When true, HTML/CSS the engine cannot honour (flex/grid/float layout, external images or fonts, scripts, ...)
        /// makes the render throw <see cref="UnsupportedHtmlException"/> instead of silently producing a different layout.
        /// </summary>
        public bool Strict { get; set; }

        /// <summary>Filled by the renderer with what it could not honour (also when <see cref="Strict"/> is false).</summary>
        public IList<string> Warnings { get; } = new List<string>();
    }

    /// <summary>Thrown in <see cref="PdfOutputOptions.Strict"/> mode when the document uses HTML/CSS the engine does not support.</summary>
    public sealed class UnsupportedHtmlException : Exception
    {
        public UnsupportedHtmlException(IReadOnlyList<string> problems)
            : base("The HTML uses features this engine does not support: " + string.Join("; ", problems))
        {
            Problems = problems;
        }

        public IReadOnlyList<string> Problems { get; }
    }

    /// <summary>Turns a self-contained HTML document into PDF bytes, honouring its print CSS (@page size, margins, breaks).</summary>
    public interface IHtmlToPdfRenderer
    {
        Task<byte[]> RenderAsync(string html, CancellationToken cancellationToken = default);

        /// <summary>Same as <see cref="RenderAsync(string, CancellationToken)"/> with control over the kind of PDF produced.</summary>
        Task<byte[]> RenderAsync(string html, PdfOutputOptions options, CancellationToken cancellationToken = default) =>
            RenderAsync(html, cancellationToken);
    }
}
