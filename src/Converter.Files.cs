using System;
using System.IO;

namespace DropWheel
{
    static partial class Converter
    {
        static string ViaWord(string source, string input, string target)
        {
            string temp = TempFile(target);
            try
            {
                WordSession.Export(input, temp, target);
                return MoveToFree(temp, Path.GetDirectoryName(source), Path.GetFileNameWithoutExtension(source), target);
            }
            finally { TryDelete(temp); }
        }

        static string TempFile(string ext)
        {
            return Path.Combine(Path.GetTempPath(), "DropWheel-" + Guid.NewGuid().ToString("N") + "." + ext);
        }

        static string FreeName(string dir, string stem, string ext)
        {
            string candidate = Path.Combine(dir, stem + ext);
            for (int n = 2; File.Exists(candidate) || Directory.Exists(candidate); n++)
                candidate = Path.Combine(dir, stem + " (" + n + ")" + ext);
            return candidate;
        }

        static string MoveToFree(string temp, string dir, string stem, string ext)
        {
            string final = FreeName(dir, stem, "." + ext);
            File.Move(temp, final);
            return final;
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
        }
    }
}
