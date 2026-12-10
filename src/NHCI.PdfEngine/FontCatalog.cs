using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NHCI.PdfEngine.Native;

namespace NHCI.PdfEngine
{
    /// <summary>A font program plus whether bold / italic still has to be simulated when drawing it.</summary>
    internal sealed class ResolvedFont
    {
        public TrueTypeFont Font;
        public bool SyntheticBold;
        public bool SyntheticItalic;
    }

    /// <summary>
    /// Resolves a CSS font stack to an embeddable font: the template's own @font-face data first, then fonts installed on
    /// the machine (Arial / Times New Roman / Tahoma on Windows, Liberation or DejaVu on Linux). Parsed fonts are cached for
    /// the life of the process (keyed by content hash / path), so a report never re-reads a font it has seen before.
    /// </summary>
    internal sealed class FontCatalog
    {
        private static readonly string[] LinuxFontRoots =
        {
            "/usr/share/fonts", "/usr/local/share/fonts", "/usr/share/fonts/truetype", "/app/fonts"
        };

        // family (lower case) -> candidate file names for regular, bold, italic, bold italic (Windows names first, Linux substitutes after)
        private static readonly Dictionary<string, string[]> SystemFamilies = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["arial"] = new[] { "arial.ttf", "arialbd.ttf", "ariali.ttf", "arialbi.ttf", "LiberationSans-Regular.ttf", "LiberationSans-Bold.ttf", "LiberationSans-Italic.ttf", "LiberationSans-BoldItalic.ttf" },
            ["times new roman"] = new[] { "times.ttf", "timesbd.ttf", "timesi.ttf", "timesbi.ttf", "LiberationSerif-Regular.ttf", "LiberationSerif-Bold.ttf", "LiberationSerif-Italic.ttf", "LiberationSerif-BoldItalic.ttf" },
            ["tahoma"] = new[] { "tahoma.ttf", "tahomabd.ttf", "tahoma.ttf", "tahomabd.ttf" },
            ["dejavu sans"] = new[] { "DejaVuSans.ttf", "DejaVuSans-Bold.ttf", "DejaVuSans-Oblique.ttf", "DejaVuSans-BoldOblique.ttf" },
        };

        private static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["helvetica"] = "arial",
            ["sans-serif"] = "arial",
            ["system-ui"] = "arial",
            ["segoe ui"] = "arial",
            ["times"] = "times new roman",
            ["serif"] = "times new roman",
        };

        // Arabic-capable families tried when the chosen font has no glyph for the text.
        private static readonly string[] ArabicFallbacks = { "arial", "tahoma", "dejavu sans" };

        private static readonly ConcurrentDictionary<string, string> PathCache = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, TrueTypeFont> ProgramCache = new ConcurrentDictionary<string, TrueTypeFont>(StringComparer.Ordinal);
        private static readonly object MissingFontLock = new object();

        private readonly List<FontFaceRule> _faces;
        private readonly Dictionary<FontFaceRule, TrueTypeFont> _embedded = new Dictionary<FontFaceRule, TrueTypeFont>();

        public FontCatalog(IEnumerable<FontFaceRule> faces)
        {
            _faces = faces?.ToList() ?? new List<FontFaceRule>();
        }

        public ResolvedFont Resolve(string fontFamilyList, int weight, bool italic)
        {
            foreach (string raw in Css.SplitTopLevel(fontFamilyList ?? "Arial", ','))
            {
                string family = raw.Trim().Trim('"', '\'');
                ResolvedFont font = ResolveFamily(family, weight, italic);
                if (font != null)
                    return font;
            }

            return ResolveFamily("arial", weight, italic)
                   ?? ResolveFamily("dejavu sans", weight, italic)
                   ?? throw new InvalidOperationException(
                       "No usable font was found for the report (looked for the template's fonts, Arial, Liberation Sans and DejaVu Sans). "
                       + "Install a TrueType font such as Arial or DejaVu Sans on this machine.");
        }

        /// <summary>A font that has Arabic glyphs, used when the requested font lacks them (null when none is installed).</summary>
        public ResolvedFont ResolveArabicFallback(int weight, bool italic)
        {
            foreach (string family in ArabicFallbacks)
            {
                ResolvedFont font = ResolveFamily(family, weight, italic);
                if (font != null && font.Font.HasGlyph(0x0627))
                    return font;
            }

            return null;
        }

        private ResolvedFont ResolveFamily(string family, int weight, bool italic)
        {
            FontFaceRule face = PickFace(family, weight, italic);
            if (face != null)
            {
                TrueTypeFont program = LoadEmbedded(face);
                if (program != null)
                {
                    return new ResolvedFont
                    {
                        Font = program,
                        SyntheticBold = weight >= 600 && face.Weight < 600,
                        SyntheticItalic = italic && !face.Italic
                    };
                }
            }

            if (Aliases.TryGetValue(family, out string alias))
                family = alias;

            if (!SystemFamilies.TryGetValue(family, out string[] files))
                return null;

            bool bold = weight >= 600;
            int styleIndex = (bold ? 1 : 0) + (italic ? 2 : 0);

            // exact style first, then the regular face of the same file list
            foreach (int index in new[] { styleIndex, styleIndex + 4, 0, 4 })
            {
                if (index >= files.Length)
                    continue;

                TrueTypeFont program = LoadSystem(files[index]);
                if (program != null)
                {
                    bool exactBold = (index % 4 & 1) == 1;
                    bool exactItalic = (index % 4 & 2) == 2;
                    return new ResolvedFont { Font = program, SyntheticBold = bold && !exactBold, SyntheticItalic = italic && !exactItalic };
                }
            }

            return null;
        }

        private FontFaceRule PickFace(string family, int weight, bool italic)
        {
            return _faces
                .Where(f => string.Equals(f.Family, family, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.Italic == italic ? 0 : 1)
                .ThenBy(f => Math.Abs(f.Weight - weight))
                .ThenByDescending(f => f.Weight)
                .FirstOrDefault();
        }

        private TrueTypeFont LoadEmbedded(FontFaceRule face)
        {
            if (_embedded.TryGetValue(face, out TrueTypeFont cached))
                return cached;

            TrueTypeFont program = null;
            try
            {
                string key = "data:" + Convert.ToHexString(SHA1.HashData(face.Data));
                program = ProgramCache.GetOrAdd(key, _ => TrueTypeFont.Load(face.Data));
                if (!program.EmbeddingAllowed)
                    program = null;
            }
            catch (Exception)
            {
                // A corrupt, unsupported (CFF/WOFF) or non-embeddable font blob: fall through to the installed fonts.
                program = null;
            }

            _embedded[face] = program;
            return program;
        }

        private static TrueTypeFont LoadSystem(string fileName)
        {
            string path = FindFile(fileName);
            if (path is null)
                return null;

            try
            {
                return ProgramCache.GetOrAdd("file:" + path, _ => TrueTypeFont.Load(File.ReadAllBytes(path)));
            }
            catch (Exception)
            {
                return null;   // unreadable or unsupported font file: treated as not installed
            }
        }

        private static string FindFile(string fileName)
        {
            return PathCache.GetOrAdd(fileName, name =>
            {
                string windowsFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                if (!string.IsNullOrEmpty(windowsFonts))
                {
                    string candidate = Path.Combine(windowsFonts, name);
                    if (File.Exists(candidate))
                        return candidate;
                }

                foreach (string root in LinuxFontRoots)
                {
                    try
                    {
                        if (!Directory.Exists(root))
                            continue;

                        string found = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                            .FirstOrDefault(p => string.Equals(Path.GetFileName(p), name, StringComparison.OrdinalIgnoreCase));
                        if (found != null)
                            return found;
                    }
                    catch (Exception)
                    {
                        // Unreadable directory: keep looking elsewhere.
                    }
                }

                return null;
            });
        }
    }
}
