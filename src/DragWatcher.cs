using System;
using System.Windows.Threading;

namespace DropWheel
{
    // Windows has no "a file is being dragged" event, so watch for the pattern:
    // button held, mouse moved, then a short pause (or Alt). The wheel then opens
    // invisibly and only draws itself if a file drag actually reaches it.
    class DragWatcher
    {
        const int HoldMs = 300;

        readonly WheelWindow wheel;
        readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Input);
        bool wasDown, dragged, tried, paused;
        Native.POINT pressed, resting, centre;
        DateTime restingSince, shownAt, releasedAt;

        public DragWatcher(WheelWindow wheel)
        {
            this.wheel = wheel;
            timer.Interval = TimeSpan.FromMilliseconds(30);
            timer.Tick += (s, e) => Watch();
        }

        public bool Paused
        {
            get { return paused; }
            set
            {
                paused = value;
                if (paused) wheel.Dismiss();
            }
        }

        public void Start() { timer.Start(); }
        public void Stop() { timer.Stop(); }

        void Watch()
        {
            bool down = Native.PrimaryButtonDown();
            // Safety net: with the button up no drag exists, so no picture of ours should remain.
            if (!down && !wheel.IsVisible) Native.HideOwnDragImages();
            if (paused) return;

            Native.POINT p = Native.Cursor();
            DateTime now = DateTime.UtcNow;
            if (down && !wasDown)
            {
                pressed = resting = p;
                restingSince = now;
                dragged = tried = false;
            }
            if (!down && wasDown) releasedAt = now;
            wasDown = down;

            if (wheel.IsVisible) MaybeClose(down, p, now);
            else if (down) MaybeOpen(p, now);
        }

        void MaybeOpen(Native.POINT p, DateTime now)
        {
            double scale = Native.ScaleAt(p.X, p.Y);
            if (Distance(p, pressed) > 14 * scale) dragged = true;
            if (Distance(p, resting) > 7 * scale)
            {
                resting = p;
                restingSince = now;
                tried = false;
            }
            bool held = (now - restingSince).TotalMilliseconds >= HoldMs;
            if (!dragged || tried || !(held || Native.KeyDown(Native.VK_MENU))) return;
            tried = true; // once per resting place
            centre = p;
            shownAt = now;
            wheel.ShowAt(p.X, p.Y);
        }

        void MaybeClose(bool down, Native.POINT p, DateTime now)
        {
            double reach = (WheelWindow.Outer + 25) * Native.ScaleAt(centre.X, centre.Y);
            bool gone = down && Distance(p, centre) > reach;
            bool notFiles = wheel.Rejected || (!wheel.HasFiles && (now - shownAt).TotalMilliseconds > 350);
            // Wait briefly after release so Windows can deliver the drop first.
            bool released = !down && (now - releasedAt).TotalMilliseconds > 400;
            if (!(gone || notFiles || released || Native.KeyDown(Native.VK_ESCAPE))) return;
            wheel.Dismiss();
            resting = p;
            restingSince = now;
        }

        static double Distance(Native.POINT a, Native.POINT b)
        {
            double x = a.X - b.X, y = a.Y - b.Y;
            return Math.Sqrt(x * x + y * y);
        }
    }
}
