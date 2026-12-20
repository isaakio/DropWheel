using System;
using System.Runtime.InteropServices;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace DropWheel
{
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
