using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Media.Imaging;

[assembly: AssemblyTitle("Drop Wheel")]
[assembly: AssemblyProduct("Drop Wheel")]
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace DropWheel
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            // Test commands: --convert <format> <file>...   and   --snapshot <out.png> <file>
            if (args.Length >= 3 && args[0] == "--convert") return ConvertFiles(args[1], args.Skip(2).ToArray());
            if (args.Length == 3 && args[0] == "--snapshot") return Snapshot(args[1], args[2]);

            bool first;
            using (var mutex = new Mutex(true, "DropWheel.SingleInstance", out first))
            {
                if (!first) return 0;
                Log.Trim();
                var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                app.DispatcherUnhandledException += (s, e) => { Log.Write("Error: " + e.Exception); e.Handled = true; };
                using (new TrayApp(app)) app.Run();
            }
            return 0;
        }

        static int ConvertFiles(string target, string[] files)
        {
            int failures = 0;
            foreach (string file in files)
            {
                try { Log.Write("OK " + Converter.Convert(file, target)); }
                catch (Exception ex) { Log.Write("FAILED " + file + " -> " + target + ": " + ex.Message); failures++; }
            }
            WordSession.Close();
            return failures;
        }

        static int Snapshot(string output, string file)
        {
            var window = new WheelWindow();
            window.Populate(new[] { Path.GetFullPath(file) });
            window.Highlight(0);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(window.Snapshot()));
            using (var s = File.Create(output)) png.Save(s);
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

        // Stops the log growing for ever.
        public static void Trim()
        {
            try
            {
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 256 * 1024) info.Delete();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
