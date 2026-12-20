using System;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace DropWheel
{
    static class Settings
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        // The file's presence means "on", so notifications are off unless chosen.
        static readonly string NotificationsFlag = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "notifications.on");
        static bool notifications = File.Exists(NotificationsFlag);

        public static bool Notifications
        {
            get { return notifications; }
            set
            {
                notifications = value;
                try
                {
                    if (value) File.WriteAllText(NotificationsFlag, "");
                    else File.Delete(NotificationsFlag);
                }
                catch (Exception ex) { Log.Write("Couldn't save the notification setting: " + ex.Message); }
            }
        }

        static string Command { get { return "\"" + Assembly.GetExecutingAssembly().Location + "\""; } }

        public static bool StartsWithWindows
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key != null && (key.GetValue("DropWheel") as string) == Command;
            }
            set
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) key.SetValue("DropWheel", Command);
                    else key.DeleteValue("DropWheel", false);
                }
            }
        }
    }
}
