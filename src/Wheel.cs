using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace DropWheel
{
    // The ring of format choices. It is a see-through window placed around the
    // cursor in the middle of a drag, and it is itself the thing you drop onto.
    class WheelWindow : Window
    {
        public const double Diameter = 440;
        public const double Outer = 200;
        const double Inner = 82;

        readonly Canvas root = new Canvas { Width = Diameter, Height = Diameter };
        readonly List<Path> wedges = new List<Path>();
        readonly List<string> targets = new List<string>();
        string[] files = new string[0];
        int hovered = -1;
        IDropTargetHelper helper;
        bool imageShown; // we are currently drawing the held file's picture

        public event Action<string[], string> Chosen;

        // True once a drag carrying convertible files has reached the window.
        public bool HasFiles { get { return targets.Count > 0; } }
        // True when the drag carries something this tool can't convert.
        public bool Rejected { get; private set; }

        public WheelWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Width = Diameter;
            Height = Diameter;
            Content = root;
            AllowDrop = true;
            Clear();

            try { helper = (IDropTargetHelper)new DragDropHelper(); }
            catch (COMException) { helper = null; }

            DragEnter += OnEnter;
            DragOver += OnOver;
            DragLeave += OnLeave;
            Drop += OnDrop;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            // Never take focus away from the window the file is being dragged from.
            IntPtr handle = new WindowInteropHelper(this).Handle;
            Native.SetWindowLong(handle, Native.GWL_EXSTYLE,
                Native.GetWindowLong(handle, Native.GWL_EXSTYLE) | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
        }

        // Empties the wheel, leaving an invisible disc that can still sense a drag.
        public void Clear()
        {
            files = new string[0];
            targets.Clear();
            wedges.Clear();
            hovered = -1;
            Rejected = false;
            root.Children.Clear();
            var sensor = new Ellipse { Width = Outer * 2, Height = Outer * 2, Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
            Place(sensor, Diameter / 2 - Outer, Diameter / 2 - Outer);
        }

        // x and y are screen pixels.
        public void ShowAt(int x, int y)
        {
            Clear();
            IntPtr handle = new WindowInteropHelper(this).EnsureHandle();
            // Moving twice lets Windows apply the destination screen's scaling first.
            for (int pass = 0; pass < 2; pass++)
            {
                double half = Diameter / 2 * Native.ScaleAt(x, y);
                Native.SetWindowPos(handle, Native.HWND_TOPMOST, (int)(x - half), (int)(y - half), (int)(half * 2), (int)(half * 2), Native.SWP_NOACTIVATE);
            }
            Show();
        }

        public void Populate(string[] paths)
        {
            Clear();
            List<string> options = Converter.CommonTargets(paths);
            if (options.Count == 0) { Rejected = true; return; }
            files = paths;
            targets.AddRange(options);

            double c = Diameter / 2, step = 360.0 / targets.Count;
            for (int i = 0; i < targets.Count; i++)
            {
                double middle = -90 + i * step;
                var wedge = new Path
                {
                    Data = Wedge(c, middle - step / 2 + 1.2, middle + step / 2 - 1.2),
                    Stroke = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
                    StrokeThickness = 1
                };
                wedges.Add(wedge);
                root.Children.Add(wedge);

                double r = (Inner + Outer) / 2, a = middle * Math.PI / 180;
                var label = new StackPanel { Width = 90, IsHitTestVisible = false };
                label.Children.Add(Text(FormatName(targets[i]), 17, FontWeights.SemiBold, 255));
                label.Children.Add(Text(Subtitle(targets[i]), 10.5, FontWeights.Normal, 200));
                Place(label, c + r * Math.Cos(a) - 45, c + r * Math.Sin(a) - 19);
            }

            // The middle stays clear for Windows' picture of the file being held.
            var hub = new Ellipse
            {
                Width = Inner * 2 - 10, Height = Inner * 2 - 10, IsHitTestVisible = false,
                Fill = new SolidColorBrush(Color.FromArgb(150, 18, 20, 28))
            };
            Place(hub, c - Inner + 5, c - Inner + 5);
            string name = files.Length == 1 ? System.IO.Path.GetFileName(files[0]) : files.Length + " files";
            var caption = Text(name, 12, FontWeights.SemiBold, 255);
            caption.Width = Inner * 2 - 34;
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            Place(caption, c - caption.Width / 2, c + 34);
            Paint();
        }

        public void Highlight(int index)
        {
            if (index == hovered) return;
            hovered = index;
            Paint();
        }

        public System.Windows.Media.Imaging.BitmapSource Snapshot()
        {
            root.Measure(new Size(Diameter, Diameter));
            root.Arrange(new Rect(0, 0, Diameter, Diameter));
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Diameter * 2, (int)Diameter * 2, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(root);
            return bitmap;
        }

        void Paint()
        {
            for (int i = 0; i < wedges.Count; i++)
            {
                Color accent = Accent(targets[i]);
                wedges[i].Fill = new SolidColorBrush(i == hovered
                    ? Color.FromArgb(255, accent.R, accent.G, accent.B)
                    : Color.FromArgb(225, 30, 33, 44));
                wedges[i].Stroke = new SolidColorBrush(i == hovered ? Colors.White : Color.FromArgb(190, accent.R, accent.G, accent.B));
                wedges[i].StrokeThickness = i == hovered ? 2.5 : 1.5;
            }
        }

        void Place(UIElement element, double x, double y)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            root.Children.Add(element);
        }

        static TextBlock Text(string value, double size, FontWeight weight, byte opacity)
        {
            return new TextBlock
            {
                Text = value, FontSize = size, FontWeight = weight, TextAlignment = TextAlignment.Center,
                FontFamily = new FontFamily("Segoe UI"), IsHitTestVisible = false,
                Foreground = new SolidColorBrush(Color.FromArgb(opacity, 255, 255, 255))
            };
        }

        static Geometry Wedge(double c, double from, double to)
        {
            Func<double, double, Point> at = (r, deg) => new Point(c + r * Math.Cos(deg * Math.PI / 180), c + r * Math.Sin(deg * Math.PI / 180));
            var figure = new PathFigure { StartPoint = at(Outer, from), IsClosed = true };
            bool large = to - from > 180;
            figure.Segments.Add(new ArcSegment(at(Outer, to), new Size(Outer, Outer), 0, large, SweepDirection.Clockwise, true));
            figure.Segments.Add(new LineSegment(at(Inner, to), true));
            figure.Segments.Add(new ArcSegment(at(Inner, from), new Size(Inner, Inner), 0, large, SweepDirection.Counterclockwise, true));
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            return geometry;
        }

        int SegmentAt(Point p)
        {
            if (targets.Count == 0) return -1;
            double dx = p.X - Diameter / 2, dy = p.Y - Diameter / 2, d = Math.Sqrt(dx * dx + dy * dy);
            if (d < Inner || d > Outer) return -1;
            double step = 360.0 / targets.Count;
            double angle = (Math.Atan2(dy, dx) * 180 / Math.PI + 90 + step / 2 + 360) % 360;
            return Math.Min(targets.Count - 1, (int)(angle / step));
        }

        static string FormatName(string t) { return t == "docx" ? "Word" : t == "txt" ? "Text" : t.ToUpperInvariant(); }

        static string Subtitle(string t)
        {
            switch (t)
            {
                case "docx": return ".docx";
                case "txt": return ".txt";
                case "pdf": return "document";
                case "webp": return "lossless";
                case "jpg": return "photo";
                case "png": return "sharp";
                case "gif": return "256 colours";
                case "tiff": return "print";
                default: return "bitmap";
            }
        }

        static Color Accent(string t)
        {
            switch (t)
            {
                case "docx": return Color.FromRgb(43, 103, 196);
                case "pdf": return Color.FromRgb(204, 62, 54);
                case "jpg": return Color.FromRgb(214, 124, 28);
                case "png": return Color.FromRgb(34, 142, 98);
                case "webp": return Color.FromRgb(126, 87, 194);
                case "tiff": return Color.FromRgb(20, 135, 150);
                case "gif": return Color.FromRgb(190, 70, 130);
                default: return Color.FromRgb(100, 112, 130);
            }
        }

        // ---------- drag and drop ----------

        void OnEnter(object sender, DragEventArgs e)
        {
            string[] paths = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;
            if (paths == null || paths.Length == 0) Rejected = true;
            else if (!files.SequenceEqual(paths)) Populate(paths);
            Report(e);
            // Folders and other things we can't convert are left completely alone.
            if (!HasFiles) return;
            imageShown = true;
            Image(h => { var p = Native.Cursor(); h.DragEnter(new WindowInteropHelper(this).Handle, (ComData)e.Data, ref p, (int)e.Effects); });
        }

        void OnOver(object sender, DragEventArgs e)
        {
            Report(e);
            if (imageShown) Image(h => { var p = Native.Cursor(); h.DragOver(ref p, (int)e.Effects); });
        }

        void OnLeave(object sender, DragEventArgs e)
        {
            Highlight(-1);
            ReleaseImage();
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            int index = Report(e);
            if (imageShown)
            {
                imageShown = false;
                Image(h => { var p = Native.Cursor(); h.Drop((ComData)e.Data, ref p, (int)e.Effects); });
            }
            if (index < 0) return;
            string[] chosenFiles = files;
            string target = targets[index];
            Dismiss();
            if (Chosen != null) Chosen(chosenFiles, target);
        }

        // The only way to close the wheel. Windows may never send "drag left" to a
        // window that has been hidden, which strands the file's picture on screen.
        public void Dismiss()
        {
            ReleaseImage();
            Hide();
            Clear();
        }

        void ReleaseImage()
        {
            if (!imageShown) return;
            imageShown = false;
            Image(h => h.DragLeave());
        }

        int Report(DragEventArgs e)
        {
            int index = SegmentAt(e.GetPosition(root));
            Highlight(index);
            // Always "copy": the app the file came from must never move or delete it.
            e.Effects = index >= 0 ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            return index;
        }

        // Keeps Explorer's picture of the held file visible over the wheel. Cosmetic only.
        void Image(Action<IDropTargetHelper> action)
        {
            if (helper == null) return;
            try { action(helper); }
            catch (Exception ex) { Log.Write("Drag image: " + ex.Message); helper = null; }
        }
    }

    [ComImport, Guid("4657278A-411B-11d2-839A-00C04FD918D0")]
    class DragDropHelper { }

    [ComImport, Guid("4657278B-411B-11d2-839A-00C04FD918D0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDropTargetHelper
    {
        void DragEnter(IntPtr window, ComData data, ref Native.POINT point, int effect);
        void DragLeave();
        void DragOver(ref Native.POINT point, int effect);
        void Drop(ComData data, ref Native.POINT point, int effect);
        void Show([MarshalAs(UnmanagedType.Bool)] bool show);
    }
}
