using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("Drop Wheel")]
[assembly: AssemblyProduct("Drop Wheel")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace DropWheel
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            // Test commands: --convert <format> <file>...   and   --snapshot <out.png> <file>
            if (args.Length >= 3 && args[0] == "--convert")
            {
                int failures = 0;
                foreach (string file in args.Skip(2))
                {
                    try { Log.Write("OK " + Converter.Convert(file, args[1])); }
                    catch (Exception ex) { Log.Write("FAILED " + file + " -> " + args[1] + ": " + ex.Message); failures++; }
                }
                return failures;
            }
            if (args.Length == 3 && args[0] == "--snapshot")
            {
                var window = new WheelWindow();
                window.Populate(new[] { Path.GetFullPath(args[2]) });
                window.Highlight(0);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(window.Snapshot()));
                using (var s = File.Create(args[1])) png.Save(s);
                return 0;
            }

            bool first;
            using (var mutex = new Mutex(true, "DropWheel.SingleInstance", out first))
            {
                if (!first) return 0;
                var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                app.DispatcherUnhandledException += (s, e) => { Log.Write("Error: " + e.Exception); e.Handled = true; };
                using (new TrayApp(app)) app.Run();
            }
            return 0;
        }
    }

    static class Log
    {
        public static readonly string FilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DropWheel.log");
        static readonly object Gate = new object();
        public static void Write(string line)
        {
            lock (Gate)
            {
                try { File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + Environment.NewLine); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    // Lives in the system tray, notices file drags, and runs the conversions.
    class TrayApp : IDisposable
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const int HoldMs = 400;

        readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
        readonly WheelWindow wheel = new WheelWindow();
        readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Input);
        readonly BlockingCollection<Tuple<string[], string>> jobs = new BlockingCollection<Tuple<string[], string>>();
        readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        string lastResult;
        bool paused;
        bool showNotifications = File.Exists(NotificationsFlag);

        // drag tracking
        bool wasDown, dragged, tried;
        Native.POINT pressed, resting, centre;
        DateTime restingSince, shownAt, releasedAt;

        public TrayApp(System.Windows.Application app)
        {
            wheel.Chosen += (files, target) =>
            {
                Notify("Converting to " + target.ToUpperInvariant() + "...", Describe(files), Forms.ToolTipIcon.Info);
                jobs.Add(Tuple.Create(files, target));
            };

            var menu = new Forms.ContextMenuStrip();
            var pause = new Forms.ToolStripMenuItem("Pause");
            pause.Click += (s, e) => { paused = !paused; pause.Checked = paused; if (paused) wheel.Dismiss(); };
            var startup = new Forms.ToolStripMenuItem("Start with Windows") { Checked = StartsWithWindows() };
            startup.Click += (s, e) => { SetStartWithWindows(!StartsWithWindows()); startup.Checked = StartsWithWindows(); };
            var notifications = new Forms.ToolStripMenuItem("Show notifications") { Checked = showNotifications };
            notifications.Click += (s, e) =>
            {
                SetNotifications(!showNotifications);
                notifications.Checked = showNotifications;
            };
            menu.Items.Add(pause);
            menu.Items.Add(notifications);
            menu.Items.Add(startup);
            menu.Items.Add("Open log", null, (s, e) => { Log.Write("Log opened"); Process.Start("notepad.exe", "\"" + Log.FilePath + "\""); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Exit", null, (s, e) => app.Shutdown());

            tray.Icon = MakeIcon();
            tray.Text = "Drop Wheel: drag a file and pause";
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            tray.BalloonTipClicked += (s, e) => { if (lastResult != null) Process.Start("explorer.exe", "/select,\"" + lastResult + "\""); };

            var worker = new Thread(Work) { IsBackground = true, Name = "Converter" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();

            timer.Interval = TimeSpan.FromMilliseconds(30);
            timer.Tick += (s, e) => Watch();
            timer.Start();
            Log.Write("Started");
            Notify("Drop Wheel is running", "Drag a file, then hold still for a moment (or press Alt).", Forms.ToolTipIcon.Info);
        }

        // Windows has no "a file is being dragged" event, so watch for the pattern:
        // button held, mouse moved, then a short pause (or Alt). The wheel then opens
        // invisibly and only draws itself if a file drag actually reaches it.
        void Watch()
        {
            bool down = Native.PrimaryButtonDown();
            Native.POINT p = Native.Cursor();
            DateTime now = DateTime.UtcNow;
            // Safety net: with the button up no drag exists, so no picture of ours should remain.
            if (!down && !wheel.IsVisible) Native.HideOwnDragImages();
            if (paused) return;

            if (down && !wasDown)
            {
                pressed = resting = p;
                restingSince = now;
                dragged = tried = false;
            }
            if (!down && wasDown) releasedAt = now;
            wasDown = down;

            if (wheel.IsVisible)
            {
                double reach = (WheelWindow.Outer + 25) * Native.ScaleAt(centre.X, centre.Y);
                bool gone = Distance(p, centre) > reach;
                bool notFiles = wheel.Rejected || (!wheel.HasFiles && (now - shownAt).TotalMilliseconds > 350);
                // Wait briefly after release so Windows can deliver the drop first.
                bool released = !down && (now - releasedAt).TotalMilliseconds > 400;
                if (Native.KeyDown(Native.VK_ESCAPE) || notFiles || released || (down && gone))
                {
                    wheel.Dismiss();
                    resting = p;
                    restingSince = now;
                }
                return;
            }

            if (!down) return;
            double scale = Native.ScaleAt(p.X, p.Y);
            if (Distance(p, pressed) > 14 * scale) dragged = true;
            if (Distance(p, resting) > 7 * scale)
            {
                resting = p;
                restingSince = now;
                tried = false;
            }
            bool held = (now - restingSince).TotalMilliseconds >= HoldMs;
            bool alt = Native.KeyDown(Native.VK_MENU);
            if (dragged && !tried && (held || alt))
            {
                tried = true; // once per resting place
                centre = p;
                shownAt = now;
                wheel.ShowAt(p.X, p.Y);
            }
        }

        static double Distance(Native.POINT a, Native.POINT b)
        {
            double x = a.X - b.X, y = a.Y - b.Y;
            return Math.Sqrt(x * x + y * y);
        }

        void Work()
        {
            foreach (var job in jobs.GetConsumingEnumerable())
            {
                var done = new List<string>();
                var errors = new List<string>();
                foreach (string file in job.Item1)
                {
                    try
                    {
                        string result = Converter.Convert(file, job.Item2);
                        Log.Write("Saved " + result);
                        done.Add(result);
                    }
                    catch (Exception ex)
                    {
                        Log.Write("Failed " + file + " -> " + job.Item2 + ": " + ex);
                        errors.Add(Path.GetFileName(file) + ": " + ex.Message);
                    }
                }
                ui.BeginInvoke(new Action(() =>
                {
                    if (errors.Count > 0) Notify("Couldn't convert", string.Join("\n", errors), Forms.ToolTipIcon.Error);
                    else
                    {
                        lastResult = done[done.Count - 1];
                        Notify("Saved (click to show)", Describe(done), Forms.ToolTipIcon.Info);
                    }
                }));
            }
        }

        static string Describe(IList<string> paths)
        {
            return paths.Count == 1 ? Path.GetFileName(paths[0]) : paths.Count + " files";
        }

        // The file's presence means "on", so notifications are off unless chosen.
        static readonly string NotificationsFlag = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "notifications.on");

        void SetNotifications(bool on)
        {
            showNotifications = on;
            try
            {
                if (on) File.WriteAllText(NotificationsFlag, "");
                else File.Delete(NotificationsFlag);
            }
            catch (Exception ex) { Log.Write("Couldn't save the notification setting: " + ex.Message); }
        }

        void Notify(string title, string text, Forms.ToolTipIcon icon)
        {
            // Failures always show, otherwise a missing file would go unexplained.
            if (!showNotifications && icon != Forms.ToolTipIcon.Error) return;
            if (text.Length > 250) text = text.Substring(0, 247) + "...";
            tray.ShowBalloonTip(4000, title, text, icon);
        }

        static string Command { get { return "\"" + Assembly.GetExecutingAssembly().Location + "\""; } }

        static bool StartsWithWindows()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && (key.GetValue("DropWheel") as string) == Command;
        }

        static void SetStartWithWindows(bool on)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) key.SetValue("DropWheel", Command);
                else key.DeleteValue("DropWheel", false);
            }
        }

        static Drawing.Icon MakeIcon()
        {
            using (var bitmap = new Drawing.Bitmap(32, 32))
            {
                using (var g = Drawing.Graphics.FromImage(bitmap))
                {
                    g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    Drawing.Color[] colours = { Drawing.Color.FromArgb(43, 103, 196), Drawing.Color.FromArgb(214, 124, 28), Drawing.Color.FromArgb(34, 142, 98), Drawing.Color.FromArgb(126, 87, 194) };
                    for (int i = 0; i < 4; i++)
                        using (var pen = new Drawing.Pen(colours[i], 8)) g.DrawArc(pen, 5, 5, 22, 22, i * 90 + 4, 82);
                }
                return Drawing.Icon.FromHandle(bitmap.GetHicon());
            }
        }

        public void Dispose()
        {
            timer.Stop();
            jobs.CompleteAdding();
            tray.Visible = false;
            tray.Dispose();
            wheel.Close();
            Log.Write("Stopped");
        }
    }

    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        public const int VK_MENU = 0x12, VK_ESCAPE = 0x1B;
        public const int GWL_EXSTYLE = -20, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;
        public const uint SWP_NOACTIVATE = 0x10;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT point);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT point, uint flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);
        static readonly uint OwnProcess = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        // Hides any drag picture window belonging to this app (never another program's).
        public static void HideOwnDragImages()
        {
            IntPtr window = IntPtr.Zero;
            while ((window = FindWindowEx(IntPtr.Zero, window, "SysDragImage", null)) != IntPtr.Zero)
            {
                uint process;
                GetWindowThreadProcessId(window, out process);
                if (process == OwnProcess && IsWindowVisible(window))
                {
                    ShowWindow(window, 0);
                    Log.Write("Removed a leftover drag picture");
                }
            }
        }

        public static POINT Cursor() { POINT p; GetCursorPos(out p); return p; }
        public static bool KeyDown(int key) { return (GetAsyncKeyState(key) & 0x8000) != 0; }
        // Respects the left-handed (swapped buttons) mouse setting.
        public static bool PrimaryButtonDown() { return KeyDown(GetSystemMetrics(23) != 0 ? 2 : 1); }

        public static double ScaleAt(int x, int y)
        {
            uint dx, dy;
            IntPtr monitor = MonitorFromPoint(new POINT { X = x, Y = y }, 2);
            return GetDpiForMonitor(monitor, 0, out dx, out dy) == 0 ? dx / 96.0 : 1.0;
        }
    }
}
