using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NHCI.PdfEngine;
using NHCI.PdfEngine;
using NHCI.PdfEngine.Native;
using Shouldly;
using Xunit;

namespace NHCI.PdfEngine.Tests.Native
{
    public class NativePdfATests
    {
        private const string Xml = "<Invoice xmlns=\"urn:oasis:names:specification:ubl:schema:xsd:Invoice-2\"><ID>INV-1</ID></Invoice>";

        private static PdfOutputOptions Options(bool attach = true) => new PdfOutputOptions
        {
            PdfA3 = true,
            AttachedFile = attach ? Encoding.UTF8.GetBytes(Xml) : null,
            AttachedFileName = "InvoiceXml.xml"
        };

        private static async Task<(byte[] Bytes, MiniPdf Pdf)> Render(string templateName, PdfOutputOptions options)
        {
            string html = SampleDocuments.Html(templateName);
            byte[] bytes = await new HtmlPdfRenderer().RenderAsync(html, options);
            return (bytes, MiniPdf.Parse(bytes));
        }

        [Theory]
        [InlineData("invoice-en")]
        [InlineData("invoice-ar")]
        public async Task A_pdfa3b_file_has_xmp_output_intent_embedded_fonts_and_the_associated_xml(string template)
        {
            (byte[] bytes, MiniPdf pdf) = await Render(template, Options());

            pdf.Header.ShouldBe("%PDF-1.7");
            Latin1(bytes).ShouldNotContain("/Encrypt");

            // catalog
            int catalog = pdf.RootObject;
            string catalogText = pdf.Dictionary(catalog);
            catalogText.ShouldContain("/Metadata");
            catalogText.ShouldContain("/OutputIntents");
            catalogText.ShouldContain("/AF");
            catalogText.ShouldContain("/EmbeddedFiles");

            // XMP: PDF/A identification, and it matches the Info dictionary
            string xmp = Encoding.UTF8.GetString(pdf.Stream(pdf.Reference(catalog, "/Metadata")));
            xmp.ShouldContain("pdfaid:part=\"3\"");
            xmp.ShouldContain("pdfaid:conformance=\"B\"");
            xmp.TrimEnd().ShouldEndWith("<?xpacket end=\"w\"?>");
            int info = int.Parse(Regex.Match(pdf.Trailer, @"/Info (\d+) 0 R").Groups[1].Value);
            string infoText = pdf.Dictionary(info);
            Regex.Match(infoText, @"/Producer \((.*?)\)").Groups[1].Value.ShouldBe(Regex.Match(xmp, "pdf:Producer=\"(.*?)\"").Groups[1].Value);
            xmp.ShouldContain("<rdf:li xml:lang=\"x-default\">" + Regex.Match(infoText, @"/Title \((.*?)\)").Groups[1].Value + "</rdf:li>");
            string pdfDate = Regex.Match(infoText, @"/CreationDate \(D:(\d{14})Z\)").Groups[1].Value;
            DateTime.ParseExact(pdfDate, "yyyyMMddHHmmss", null).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'").ShouldBe(Regex.Match(xmp, "xmp:CreateDate=\"(.*?)\"").Groups[1].Value);

            // output intent with an sRGB ICC profile
            string intents = pdf.Dictionary(catalog);
            int intent = int.Parse(Regex.Match(intents, @"/OutputIntents \[(\d+) 0 R\]").Groups[1].Value);
            pdf.Dictionary(intent).ShouldContain("/S /GTS_PDFA1");
            byte[] icc = pdf.Stream(pdf.Reference(intent, "/DestOutputProfile"));
            AssertValidIccHeader(icc);

            // the associated file
            int spec = pdf.Find("/Type /Filespec").Single();
            string specText = pdf.Dictionary(spec);
            specText.ShouldContain("/AFRelationship /Data");
            specText.ShouldContain("/F (InvoiceXml.xml)");
            specText.ShouldContain("/UF (InvoiceXml.xml)");
            int embedded = pdf.Reference(spec, "/EF << /F");
            pdf.StreamText(embedded).ShouldBe(Xml);
            string embeddedText = pdf.Dictionary(embedded);
            embeddedText.ShouldContain("/Subtype /text#2Fxml");
            embeddedText.ShouldContain("/Size " + Encoding.UTF8.GetByteCount(Xml));
            embeddedText.ShouldContain("/CheckSum <" + Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(Xml))) + ">");

            // every font is embedded, every page carries the transparency group, no DeviceGray painting
            foreach (int type0 in pdf.Find("/Subtype /Type0"))
            {
                int cid = pdf.Reference(type0, "/DescendantFonts");
                pdf.Dictionary(cid).ShouldContain("/CIDToGIDMap /Identity");
                pdf.Dictionary(pdf.Reference(cid, "/FontDescriptor")).ShouldContain("/FontFile2");
                pdf.Dictionary(type0).ShouldContain("/ToUnicode");
            }

            foreach (int page in pdf.Find("/Type /Page "))
            {
                pdf.Dictionary(page).ShouldContain("/Group << /Type /Group /S /Transparency /CS /DeviceRGB >>");
                Regex.IsMatch(pdf.StreamText(pdf.Reference(page, "/Contents")), @"(^|\n)[0-9. ]+ [gG]\n").ShouldBeFalse();
            }
        }

        [Fact]
        public async Task Without_an_attachment_the_file_is_still_pdfa_but_has_no_associated_file()
        {
            (_, MiniPdf pdf) = await Render("invoice-ar", Options(attach: false));

            string catalog = pdf.Dictionary(pdf.RootObject);
            catalog.ShouldContain("/OutputIntents");
            catalog.ShouldNotContain("/AF");
            pdf.Find("/Type /Filespec").ShouldBeEmpty();
        }

        [Fact]
        public async Task A_plain_render_does_not_claim_pdfa()
        {
            string html = SampleDocuments.Html("invoice-ar");

            MiniPdf pdf = MiniPdf.Parse(await new HtmlPdfRenderer().RenderAsync(html));

            string catalog = pdf.Dictionary(pdf.RootObject);
            catalog.ShouldNotContain("/OutputIntents");
            catalog.ShouldNotContain("/Metadata");
        }

        [Fact]
        public void The_generated_srgb_profile_is_a_well_formed_icc_profile()
        {
            byte[] profile = SrgbIccProfile.Build();

            AssertValidIccHeader(profile);
            // tag table: 9 tags, each inside the file
            int tags = ReadInt(profile, 128);
            tags.ShouldBe(9);
            for (int i = 0; i < tags; i++)
            {
                int entry = 132 + i * 12;
                int offset = ReadInt(profile, entry + 4), size = ReadInt(profile, entry + 8);
                (offset >= 132 + tags * 12).ShouldBeTrue();
                (offset + size <= profile.Length).ShouldBeTrue();
                (offset % 4).ShouldBe(0);
            }
        }

        [Fact]
        public void Windows_colour_management_accepts_the_generated_srgb_profile()
        {
            if (!OperatingSystem.IsWindows())
                return;

            byte[] profile = SrgbIccProfile.Build();
            GCHandle pin = GCHandle.Alloc(profile, GCHandleType.Pinned);
            try
            {
                Profile descriptor = new Profile { Type = 2, Data = pin.AddrOfPinnedObject(), Size = (uint)profile.Length };
                IntPtr handle = OpenColorProfileW(ref descriptor, 1, 1, 3);
                handle.ShouldNotBe(IntPtr.Zero, "mscms refused to open the profile");
                try
                {
                    IsColorProfileValid(handle, out bool valid).ShouldBeTrue();
                    valid.ShouldBeTrue("mscms reports the profile as invalid");
                }
                finally
                {
                    CloseColorProfile(handle);
                }
            }
            finally
            {
                pin.Free();
            }
        }

        // ------------------------------------------------------------------ helpers

        private static string Latin1(byte[] bytes) => Encoding.Latin1.GetString(bytes);

        private static int ReadInt(byte[] b, int o) => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];

        private static void AssertValidIccHeader(byte[] icc)
        {
            ReadInt(icc, 0).ShouldBe(icc.Length);                                   // declared size
            Encoding.ASCII.GetString(icc, 36, 4).ShouldBe("acsp");
            Encoding.ASCII.GetString(icc, 16, 4).ShouldBe("RGB ");
            Encoding.ASCII.GetString(icc, 20, 4).ShouldBe("XYZ ");
            Encoding.ASCII.GetString(icc, 12, 4).ShouldBe("mntr");
            (icc[8] == 2 || icc[8] == 4).ShouldBeTrue();                            // ICC major version 2 or 4
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Profile
        {
            public uint Type;
            public IntPtr Data;
            public uint Size;
        }

        [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenColorProfileW(ref Profile profile, uint desiredAccess, uint shareMode, uint creationMode);

        [DllImport("mscms.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseColorProfile(IntPtr profile);

        [DllImport("mscms.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsColorProfileValid(IntPtr profile, [MarshalAs(UnmanagedType.Bool)] out bool valid);
    }
}
