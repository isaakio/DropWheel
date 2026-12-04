using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Streams;

namespace DropWheel
{
    // Turns one file into another format. Originals are only ever read, and
    // existing files are never overwritten.
    static class Converter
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
                WordExport(source, temp, "pdf");
                return SaveImages(source, target, PdfPages(temp));
            }
            finally { TryDelete(temp); }
        }

        // ---------- reading ----------

        class Pages
        {
            public int Count;
            public Func<int, BitmapSource> Get;
        }

        static Pages ImagePages(string path)
        {
            BitmapDecoder decoder;
            try
            {
                using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    decoder = BitmapDecoder.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            }
            catch (NotSupportedException)
            {
                throw new InvalidOperationException("Windows can't read this image. HEIC and AVIF files need the free codec extensions from the Microsoft Store.");
            }
            // Only TIFF frames are real pages; for an animated GIF use the first frame.
            string ext = Path.GetExtension(path).ToLowerInvariant();
            int count = (ext == ".tif" || ext == ".tiff") ? decoder.Frames.Count : 1;
            return new Pages { Count = count, Get = i => Upright(decoder.Frames[i]) };
        }

        // Applies the camera's rotation tag so photos don't come out sideways.
        static BitmapSource Upright(BitmapFrame frame)
        {
            int o = 1;
            var meta = frame.Metadata as BitmapMetadata;
            if (meta != null)
            {
                foreach (string query in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })
                {
                    try
                    {
                        object v = meta.GetQuery(query);
                        if (v != null) { o = System.Convert.ToInt32(v); break; }
                    }
                    catch (Exception) { }
                }
            }
            if (o < 2 || o > 8) return frame;
            var group = new TransformGroup();
            if (o == 5 || o == 6) group.Children.Add(new RotateTransform(90));
            if (o == 3) group.Children.Add(new RotateTransform(180));
            if (o == 7 || o == 8) group.Children.Add(new RotateTransform(270));
            if (o == 2 || o == 5 || o == 7) group.Children.Add(new ScaleTransform(-1, 1));
            if (o == 4) group.Children.Add(new ScaleTransform(1, -1));
            var turned = new TransformedBitmap(frame, group);
            turned.Freeze();
            return turned;
        }

        static Pages PdfPages(string path)
        {
            PdfDocument pdf;
            try
            {
                pdf = Task.Run(() =>
                {
                    StorageFile file = Wait(StorageFile.GetFileFromPathAsync(path));
                    return Wait(PdfDocument.LoadFromFileAsync(file));
                }).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Couldn't open the PDF. It may be password protected or damaged. (" + ex.Message.Trim() + ")");
            }
            return new Pages { Count = (int)pdf.PageCount, Get = i => RenderPage(pdf, i) };
        }

        static BitmapSource RenderPage(PdfDocument pdf, int index)
        {
            byte[] png = Task.Run(() =>
            {
                using (PdfPage page = pdf.GetPage((uint)index))
                using (var stream = new InMemoryRandomAccessStream())
                {
                    // Page size is in 1/96 inch. Cap very large pages.
                    double scale = PdfDpi / 96.0;
                    double longest = Math.Max(page.Size.Width, page.Size.Height) * scale;
                    if (longest > 6000) scale *= 6000 / longest;
                    var options = new PdfPageRenderOptions();
                    options.DestinationWidth = (uint)Math.Max(1, Math.Round(page.Size.Width * scale));
                    options.DestinationHeight = (uint)Math.Max(1, Math.Round(page.Size.Height * scale));
                    var render = page.RenderToStreamAsync(stream, options);
                    while (render.Status == AsyncStatus.Started) Thread.Sleep(5);
                    if (render.Status != AsyncStatus.Completed) throw render.ErrorCode;
                    var bytes = new byte[stream.Size];
                    using (var reader = new DataReader(stream.GetInputStreamAt(0)))
                    {
                        Wait(reader.LoadAsync((uint)bytes.Length));
                        reader.ReadBytes(bytes);
                    }
                    return bytes;
                }
            }).GetAwaiter().GetResult();

            var decoder = BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapSource src = Bgra(decoder.Frames[0]);
            int w = src.PixelWidth, h = src.PixelHeight;
            var pixels = new byte[w * h * 4];
            src.CopyPixels(pixels, w * 4, 0);
            var result = BitmapSource.Create(w, h, PdfDpi, PdfDpi, PixelFormats.Bgra32, null, pixels, w * 4);
            result.Freeze();
            return result;
        }

        // Blocks until a Windows runtime operation finishes. Only call off the UI thread.
        static T Wait<T>(IAsyncOperation<T> operation)
        {
            while (operation.Status == AsyncStatus.Started) Thread.Sleep(5);
            if (operation.Status != AsyncStatus.Completed) throw operation.ErrorCode;
            return operation.GetResults();
        }

        // ---------- writing ----------

        static string SaveImages(string source, string target, Pages pages)
        {
            string dir = Path.GetDirectoryName(source);
            string stem = Path.GetFileNameWithoutExtension(source);
            if (pages.Count == 0) throw new InvalidOperationException("There are no pages in this file.");

            // PDF and TIFF hold every page in one file.
            if (target == "pdf" || target == "tiff" || pages.Count == 1)
            {
                string temp = TempFile(target);
                try
                {
                    if (target == "pdf") WritePdf(temp, pages);
                    else if (target == "tiff")
                    {
                        var enc = new TiffBitmapEncoder { Compression = TiffCompressOption.Zip };
                        for (int i = 0; i < pages.Count; i++) enc.Frames.Add(BitmapFrame.Create(pages.Get(i)));
                        using (var s = File.Create(temp)) enc.Save(s);
                    }
                    else WriteImage(temp, target, pages.Get(0));
                    return MoveToFree(temp, dir, stem, target);
                }
                finally { TryDelete(temp); }
            }

            // Several pages: build them in a hidden-away temp folder, then move it into place.
            string work = Path.Combine(Path.GetTempPath(), "DropWheel-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                int digits = Math.Max(2, pages.Count.ToString(CultureInfo.InvariantCulture).Length);
                for (int i = 0; i < pages.Count; i++)
                {
                    string name = stem + " page " + (i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0') + "." + target;
                    WriteImage(Path.Combine(work, name), target, pages.Get(i));
                }
                string folder = FreeName(dir, stem + " (" + target.ToUpperInvariant() + " pages)", "");
                Directory.CreateDirectory(folder);
                foreach (string f in Directory.GetFiles(work)) File.Move(f, Path.Combine(folder, Path.GetFileName(f)));
                return folder;
            }
            finally
            {
                try { Directory.Delete(work, true); }
                catch (IOException) { }
            }
        }

        static void WriteImage(string path, string target, BitmapSource image)
        {
            if (target == "webp")
            {
                BitmapSource b = Bgra(image);
                var pixels = new byte[b.PixelWidth * b.PixelHeight * 4];
                b.CopyPixels(pixels, b.PixelWidth * 4, 0);
                File.WriteAllBytes(path, WebP.EncodeLossless(pixels, b.PixelWidth, b.PixelHeight));
                return;
            }
            BitmapEncoder enc;
            switch (target)
            {
                case "jpg": enc = new JpegBitmapEncoder { QualityLevel = 92 }; image = OnWhite(image); break;
                case "bmp": enc = new BmpBitmapEncoder(); image = OnWhite(image); break;
                case "png": enc = new PngBitmapEncoder(); break;
                case "gif": enc = new GifBitmapEncoder(); break;
                default: throw new InvalidOperationException("Unknown format " + target);
            }
            enc.Frames.Add(BitmapFrame.Create(image));
            using (var s = File.Create(path)) enc.Save(s);
        }

        static BitmapSource Bgra(BitmapSource source)
        {
            if (source.Format == PixelFormats.Bgra32) return source;
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            converted.Freeze();
            return converted;
        }

        // JPG and BMP have no transparency, so see-through areas become white.
        static BitmapSource OnWhite(BitmapSource source)
        {
            BitmapSource b = Bgra(source);
            int w = b.PixelWidth, h = b.PixelHeight;
            var from = new byte[w * h * 4];
            b.CopyPixels(from, w * 4, 0);
            int stride = (w * 3 + 3) & ~3;
            var to = new byte[stride * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 4, o = y * stride + x * 3, a = from[i + 3];
                    for (int c = 0; c < 3; c++) to[o + c] = (byte)((from[i + c] * a + 255 * (255 - a) + 127) / 255);
                }
            double dx = source.DpiX > 1 ? source.DpiX : 96, dy = source.DpiY > 1 ? source.DpiY : 96;
            var result = BitmapSource.Create(w, h, dx, dy, PixelFormats.Bgr24, null, to, stride);
            result.Freeze();
            return result;
        }

        // A small PDF writer: one JPEG picture per page.
        static void WritePdf(string path, Pages pages)
        {
            var inv = CultureInfo.InvariantCulture;
            using (var s = File.Create(path))
            {
                var offsets = new SortedDictionary<int, long>();
                Action<string> text = t => { byte[] b = Encoding.ASCII.GetBytes(t); s.Write(b, 0, b.Length); };
                Action<int> begin = n => { offsets[n] = s.Position; text(n + " 0 obj\n"); };

                text("%PDF-1.4\n");
                begin(1); text("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
                var kids = new StringBuilder();
                for (int i = 0; i < pages.Count; i++) kids.Append(3 + i * 3).Append(" 0 R ");
                begin(2); text("<< /Type /Pages /Count " + pages.Count + " /Kids [ " + kids + "] >>\nendobj\n");

                for (int i = 0; i < pages.Count; i++)
                {
                    BitmapSource image = OnWhite(pages.Get(i));
                    var enc = new JpegBitmapEncoder { QualityLevel = 95 };
                    enc.Frames.Add(BitmapFrame.Create(image));
                    var jpeg = new MemoryStream();
                    enc.Save(jpeg);

                    double w = image.PixelWidth * 72.0 / image.DpiX, h = image.PixelHeight * 72.0 / image.DpiY;
                    // PDF pages may be at most 14400 points on a side.
                    double shrink = Math.Min(1.0, 14400.0 / Math.Max(w, h));
                    string ws = (w * shrink).ToString("0.##", inv), hs = (h * shrink).ToString("0.##", inv);
                    int page = 3 + i * 3, img = page + 1, content = page + 2;

                    begin(page);
                    text("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + ws + " " + hs + "] /Resources << /XObject << /Im0 " + img + " 0 R >> >> /Contents " + content + " 0 R >>\nendobj\n");
                    begin(img);
                    text("<< /Type /XObject /Subtype /Image /Width " + image.PixelWidth + " /Height " + image.PixelHeight +
                         " /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length " + jpeg.Length + " >>\nstream\n");
                    jpeg.WriteTo(s);
                    text("\nendstream\nendobj\n");
                    string draw = "q " + ws + " 0 0 " + hs + " 0 0 cm /Im0 Do Q";
                    begin(content);
                    text("<< /Length " + draw.Length + " >>\nstream\n" + draw + "\nendstream\nendobj\n");
                }

                long xref = s.Position;
                text("xref\n0 " + (offsets.Count + 1) + "\n0000000000 65535 f \n");
                foreach (var pair in offsets) text(pair.Value.ToString("0000000000", inv) + " 00000 n \n");
                text("trailer\n<< /Size " + (offsets.Count + 1) + " /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
            }
        }

        // ---------- Microsoft Word ----------

        static string ViaWord(string source, string input, string target)
        {
            string temp = TempFile(target);
            try
            {
                WordExport(input, temp, target);
                return MoveToFree(temp, Path.GetDirectoryName(source), Path.GetFileNameWithoutExtension(source), target);
            }
            finally { TryDelete(temp); }
        }

        static void WordExport(string input, string output, string target)
        {
            Type type = Type.GetTypeFromProgID("Word.Application");
            if (type == null) throw new InvalidOperationException("This conversion needs Microsoft Word.");
            dynamic word = Activator.CreateInstance(type);
            string step = "starting Word";
            try
            {
                word.Visible = false;
                word.DisplayAlerts = 0;
                word.AutomationSecurity = 3; // never run macros from converted files
                step = "opening the file";
                // Arguments: name, confirm conversions, read only, add to recent, password.
                // The dummy password makes a protected file fail instead of waiting on a hidden prompt.
                dynamic doc = word.Documents.Open(input, false, true, false, "?");
                step = "saving";
                object none = Type.Missing;
                if (target == "txt") // plain text, written as UTF-8
                    doc.SaveAs2(output, 2, none, none, false, none, none, none, none, none, none, 65001);
                else if (target == "pdf") doc.ExportAsFixedFormat(output, 17); // much faster than "Save as"
                else doc.SaveAs2(output, 16);
                step = "closing";
                doc.Close(false);
            }
            catch (COMException ex)
            {
                throw new InvalidOperationException("Microsoft Word failed while " + step + ". " + ex.Message.Trim(), ex);
            }
            finally
            {
                try { word.Quit(false); }
                catch (COMException) { }
                // The cast matters: a dynamic call here would touch the Word that just quit and fail.
                object handle = word;
                Marshal.FinalReleaseComObject(handle);
            }
        }

        // ---------- file names ----------

        static string TempFile(string ext)
        {
            return Path.Combine(Path.GetTempPath(), "DropWheel-" + Guid.NewGuid().ToString("N") + "." + ext);
        }

        static string FreeName(string dir, string stem, string ext)
        {
            string candidate = Path.Combine(dir, stem + ext);
            for (int n = 2; File.Exists(candidate) || Directory.Exists(candidate); n++)
                candidate = Path.Combine(dir, stem + " (" + n + ")" + ext);
            return candidate;
        }

        static string MoveToFree(string temp, string dir, string stem, string ext)
        {
            string final = FreeName(dir, stem, "." + ext);
            File.Move(temp, final);
            return final;
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
        }
    }
}
