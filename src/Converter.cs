using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DropWheel
{
    static partial class Converter
    {
        const double PdfDpi = 200;

        static readonly string[] ImageExts = { ".jpg", ".jpeg", ".jfif", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".heif", ".avif" };
        static readonly string[] WordExts = { ".docx", ".doc", ".rtf", ".odt", ".txt" };

        static string Normalise(string ext)
        {
            ext = ext.ToLowerInvariant();
            if (ext == ".jpeg" || ext == ".jfif") return "jpg";
            if (ext == ".tif") return "tiff";
            return ext.TrimStart('.');
        }

        public static List<string> TargetsFor(string path)
        {
            if (!File.Exists(path)) return new List<string>();
            string ext = Path.GetExtension(path).ToLowerInvariant();
            string[] all;
            if (ext == ".pdf") all = new[] { "docx", "jpg", "png", "webp", "tiff", "txt" };
            else if (ImageExts.Contains(ext)) all = new[] { "jpg", "png", "webp", "pdf", "tiff", "bmp", "gif" };
            else if (WordExts.Contains(ext)) all = new[] { "pdf", "docx", "txt", "jpg", "png", "webp" };
            else return new List<string>();
            string own = Normalise(ext);
            return all.Where(t => t != own).ToList();
        }

        // Formats that every one of the files can be turned into.
        public static List<string> CommonTargets(IList<string> paths)
        {
            if (paths.Count == 0) return new List<string>();
            IEnumerable<string> common = TargetsFor(paths[0]);
            foreach (string p in paths.Skip(1)) common = common.Intersect(TargetsFor(p));
            return common.ToList();
        }

        // Returns the new file, or the new folder when there is one image per page.
        public static string Convert(string source, string target)
        {
            source = Path.GetFullPath(source);
            if (!TargetsFor(source).Contains(target))
                throw new InvalidOperationException("Can't turn " + Path.GetFileName(source) + " into " + target.ToUpperInvariant() + ".");

            string ext = Path.GetExtension(source).ToLowerInvariant();
            if (ext == ".pdf")
            {
                if (target == "docx" || target == "txt") return ViaWord(source, source, target);
                return SaveImages(source, target, PdfPages(source));
            }
            if (ImageExts.Contains(ext))
                return SaveImages(source, target, ImagePages(source));

            if (target == "pdf" || target == "docx" || target == "txt") return ViaWord(source, source, target);

            // Word document to pictures: go through a temporary PDF.
            string temp = TempFile("pdf");
            try
            {
                WordSession.Export(source, temp, "pdf");
                return SaveImages(source, target, PdfPages(temp));
            }
            finally { TryDelete(temp); }
        }
    }
}
