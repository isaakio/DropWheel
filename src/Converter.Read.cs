using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Streams;

namespace DropWheel
{
    static partial class Converter
    {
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
            var frames = new BitmapSource[count];
            for (int i = 0; i < count; i++)
            {
                frames[i] = Upright(decoder.Frames[i]);
                if (!frames[i].IsFrozen) frames[i].Freeze();
            }
            return new Pages { Count = count, Get = i => frames[i] };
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

        static readonly Guid BmpEncoder = new Guid("69be8bb4-d66d-47c8-865a-ed1589433782");

        static BitmapSource RenderPage(PdfDocument pdf, int index)
        {
            byte[] bmp = Task.Run(() =>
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
                    options.BitmapEncoderId = BmpEncoder;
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

            var decoder = BitmapDecoder.Create(new MemoryStream(bmp), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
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
    }
}
