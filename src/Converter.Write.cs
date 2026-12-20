using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DropWheel
{
    static partial class Converter
    {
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
                var rendering = new object();
                var workers = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount)) };
                try
                {
                    Parallel.For(0, pages.Count, workers, i =>
                    {
                        BitmapSource page;
                        lock (rendering) page = pages.Get(i);
                        string name = stem + " page " + (i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0') + "." + target;
                        WriteImage(Path.Combine(work, name), target, page);
                    });
                }
                catch (AggregateException ex) { throw new InvalidOperationException(ex.InnerException.Message, ex); }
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
    }
}
