using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace DropWheel
{
    // Lives in the system tray and runs the conversions in the background.
    class TrayApp : IDisposable
    {
        readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
        readonly WheelWindow wheel = new WheelWindow();
        readonly DragWatcher watcher;
        readonly BlockingCollection<Tuple<string[], string>> jobs = new BlockingCollection<Tuple<string[], string>>();
        readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        readonly Thread worker;
        string lastResult;

        public TrayApp(System.Windows.Application app)
        {
            wheel.Chosen += (files, target) =>
            {
                Notify("Converting to " + target.ToUpperInvariant() + "...", Describe(files), Forms.ToolTipIcon.Info);
                jobs.Add(Tuple.Create(files, target));
            };
            watcher = new DragWatcher(wheel);

            tray.Icon = MakeIcon();
            tray.Text = "Drop Wheel: drag a file and pause";
            tray.ContextMenuStrip = BuildMenu(app);
            tray.Visible = true;
            tray.BalloonTipClicked += (s, e) => { if (lastResult != null) Process.Start("explorer.exe", "/select,\"" + lastResult + "\""); };

            worker = new Thread(Work) { IsBackground = true, Name = "Converter" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();

            watcher.Start();
            Log.Write("Started");
            Notify("Drop Wheel is running", "Drag a file, then hold still for a moment (or press Alt).", Forms.ToolTipIcon.Info);
        }

        Forms.ContextMenuStrip BuildMenu(System.Windows.Application app)
        {
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add(Toggle("Pause", () => watcher.Paused, on => watcher.Paused = on));
            menu.Items.Add(Toggle("Show notifications", () => Settings.Notifications, on => Settings.Notifications = on));
            menu.Items.Add(Toggle("Start with Windows", () => Settings.StartsWithWindows, on => Settings.StartsWithWindows = on));
            menu.Items.Add("Open log", null, (s, e) => { Log.Write("Log opened"); Process.Start("notepad.exe", "\"" + Log.FilePath + "\""); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Exit", null, (s, e) => app.Shutdown());
            return menu;
        }

        // A menu item with a tick that follows a setting.
        static Forms.ToolStripMenuItem Toggle(string text, Func<bool> get, Action<bool> set)
        {
            var item = new Forms.ToolStripMenuItem(text) { Checked = get() };
            item.Click += (s, e) => { set(!get()); item.Checked = get(); };
            return item;
        }

        void Work()
        {
            while (!jobs.IsCompleted)
            {
                Tuple<string[], string> job;
                if (jobs.TryTake(out job, WordSession.IdleMs)) Run(job.Item1, job.Item2);
                else WordSession.Close(); // nothing to do for a while
            }
            WordSession.Close();
        }

        void Run(string[] files, string target)
        {
            var done = new List<string>();
            var errors = new List<string>();
            foreach (string file in files)
            {
                try
                {
                    string result = Converter.Convert(file, target);
                    Log.Write("Saved " + result);
                    done.Add(result);
                }
                catch (Exception ex)
                {
                    Log.Write("Failed " + file + " -> " + target + ": " + ex);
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

        static string Describe(IList<string> paths)
        {
            return paths.Count == 1 ? Path.GetFileName(paths[0]) : paths.Count + " files";
        }

        void Notify(string title, string text, Forms.ToolTipIcon icon)
        {
            // Failures always show, otherwise a missing file would go unexplained.
            if (!Settings.Notifications && icon != Forms.ToolTipIcon.Error) return;
            if (text.Length > 250) text = text.Substring(0, 247) + "...";
            tray.ShowBalloonTip(4000, title, text, icon);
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
            watcher.Stop();
            jobs.CompleteAdding();
            worker.Join(5000); // lets the worker close its copy of Word
            tray.Visible = false;
            tray.Dispose();
            wheel.Close();
            Log.Write("Stopped");
        }
    }
}
