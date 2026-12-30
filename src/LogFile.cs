using System;
using System.IO;
using System.Text;

namespace ReelSaver
{
    /// <summary>Keeps what happened, so a stop can be explained afterwards. Holds no passwords or cookies.</summary>
    internal static class LogFile
    {
        public static string Folder;
        private static string FilePath { get { return Path.Combine(Folder, "log.txt"); } }

        public static void Write(string text)
        {
            if (Folder == null) return;
            try
            {
                Directory.CreateDirectory(Folder);
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 2000000) File.Delete(FilePath);
                File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + "\r\n", Encoding.UTF8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>The last part of the log, short enough to paste.</summary>
        public static string Recent()
        {
            string all = File.ReadAllText(FilePath);
            return all.Length <= 6000 ? all : all.Substring(all.Length - 6000);
        }
    }
}
