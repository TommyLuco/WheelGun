using System;
using System.IO;

namespace CrewChiefV4
{
    /// <summary>
    /// The handful of upstream Utilities helpers the core data path needs. The real
    /// Utilities.cs pulls in WinForms, WebSocketSharp and the audio stack, which are
    /// replaced by Linux implementations in later port stages.
    /// </summary>
    public static class Utilities
    {
        public static string ResolveDataFile(string dataFilesPath, string fileNameToResolve)
        {
            if (string.IsNullOrEmpty(fileNameToResolve))
            {
                return null;
            }
            if (Path.IsPathRooted(fileNameToResolve))
            {
                return fileNameToResolve;
            }
            var basePath = string.IsNullOrEmpty(dataFilesPath) ? Directory.GetCurrentDirectory() : dataFilesPath;
            return Path.Combine(basePath, fileNameToResolve);
        }

        public static void writeToFile(string path, string text, bool append = false)
        {
            if (append)
            {
                File.AppendAllText(path, text);
            }
            else
            {
                File.WriteAllText(path, text);
            }
        }

        public static string getFileContents(string path)
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }

        public static string getStringFromBytes(byte[] bytes)
        {
            if (bytes == null)
            {
                return string.Empty;
            }
            var length = Array.IndexOf(bytes, (byte)0);
            if (length < 0)
            {
                length = bytes.Length;
            }
            return System.Text.Encoding.UTF8.GetString(bytes, 0, length).Trim();
        }
    }
}
