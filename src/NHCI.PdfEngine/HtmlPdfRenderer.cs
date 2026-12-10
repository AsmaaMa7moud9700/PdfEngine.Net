using System;
using System.Threading;
using System.Threading.Tasks;

namespace NHCI.PdfEngine
{
    /// <summary>
    /// Turns a report template into PDF bytes with our own PDF engine (Rendering/Pdf/Native): no browser, no download, no
    /// third-party library. It understands the subset of HTML/CSS the generated report templates use (bands of
    /// absolutely positioned boxes, fixed-layout tables, data-URI fonts and images, @page size and margins).
    /// Stateless, so it can be registered as a singleton.
    /// </summary>
    public sealed class HtmlPdfRenderer : IHtmlToPdfRenderer
    {
        public Task<byte[]> RenderAsync(string html, CancellationToken cancellationToken = default) =>
            RenderAsync(html, null, cancellationToken);

        public Task<byte[]> RenderAsync(string html, PdfOutputOptions options, CancellationToken cancellationToken = default)
        {
            if (html is null)
                throw new ArgumentNullException(nameof(html));

            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new PdfDocumentBuilder(html, options).Build());
        }
    }
}
