using System;
using System.Runtime.InteropServices;

namespace DropWheel
{
    // Microsoft Word takes a long time to start, and longer to save its first PDF,
    // so one hidden copy is kept ready between conversions and closed when idle.
    // Use from one thread only.
    static class WordSession
    {
        public const int IdleMs = 90000;

        static object instance;

        public static void Export(string input, string output, string target)
        {
            if (!Usable()) Start();
            dynamic word = (dynamic)instance;
            string step = "preparing";
            try
            {
                word.DisplayAlerts = 0;
                word.AutomationSecurity = 3; // never run macros from converted files
                step = "opening the file";
                // Arguments: name, confirm conversions, read only, add to recent, password.
                // The dummy password makes a protected file fail instead of waiting on a hidden prompt.
                dynamic doc = word.Documents.Open(input, false, true, false, "?");
                try
                {
                    step = "saving";
                    object none = Type.Missing;
                    if (target == "txt") // plain text, written as UTF-8
                        doc.SaveAs2(output, 2, none, none, false, none, none, none, none, none, none, 65001);
                    else if (target == "pdf") doc.ExportAsFixedFormat(output, 17); // much faster than "Save as"
                    else doc.SaveAs2(output, 16);
                }
                finally { doc.Close(false); }
            }
            catch (COMException ex)
            {
                Close(); // start afresh next time
                throw new InvalidOperationException("Microsoft Word failed while " + step + ". " + ex.Message.Trim(), ex);
            }
            finally
            {
                // This copy of Word may be borrowed by the user, so turn its warnings back on.
                if (instance != null)
                    try { word.DisplayAlerts = -1; }
                    catch (COMException) { }
            }
        }

        // Quits Word, unless the user has since started working in it.
        public static void Close()
        {
            if (instance == null) return;
            try
            {
                if (Unused()) ((dynamic)instance).Quit(false);
            }
            catch (COMException) { }
            Release();
        }

        static bool Usable()
        {
            if (instance == null) return false;
            try
            {
                if (Unused()) return true;
            }
            catch (COMException) { }
            Release(); // gone, or now the user's: leave it alone
            return false;
        }

        // Hidden and empty means it is still only ours.
        static bool Unused()
        {
            dynamic word = (dynamic)instance;
            bool visible = word.Visible;
            int open = word.Documents.Count;
            return !visible && open == 0;
        }

        static void Start()
        {
            Type type = Type.GetTypeFromProgID("Word.Application");
            if (type == null) throw new InvalidOperationException("This conversion needs Microsoft Word.");
            instance = Activator.CreateInstance(type);
            ((dynamic)instance).Visible = false;
        }

        static void Release()
        {
            // "instance" is typed as object on purpose: a dynamic call here would touch a Word that has quit.
            object handle = instance;
            instance = null;
            Marshal.FinalReleaseComObject(handle);
        }
    }
}
