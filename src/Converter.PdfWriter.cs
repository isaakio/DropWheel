using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media.Imaging;

namespace DropWheel
{
    static partial class Converter
    {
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
    }
}
