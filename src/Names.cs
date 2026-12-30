using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ReelSaver
{
    /// <summary>Turns a caption into a file name that Windows accepts.</summary>
    internal static class Names
    {
        public static string FromCaption(string caption, DateTime when, int max)
        {
            var sb = new StringBuilder();
            foreach (char c in caption ?? "")
            {
                if (c == '"') sb.Append('\'');
                else if (c == ':' || c == '/' || c == '\\' || c == '|') sb.Append('-');
                else if (c == '?' || c == '*' || c == '<' || c == '>') continue;
                else if (c == '\uFEFF' || c == '\u200E' || c == '\u200F' || (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069')) continue; // hidden direction marks
                else if (char.IsControl(c) || char.IsWhiteSpace(c)) sb.Append(' ');
                else sb.Append(c);
            }
            string s = Regex.Replace(sb.ToString(), @"(?<=^| )(?:[.\u2022_]+|-{2,})(?= |$)", " "); // spacer lines such as "." or "---"
            s = Regex.Replace(s, " +", " ").Trim(' ', '.');
            if (s.Length > max)
            {
                int cut = s.LastIndexOf(' ', max);
                if (cut < max * 6 / 10) cut = char.IsLowSurrogate(s[max]) ? max - 1 : max;
                s = s.Substring(0, cut).TrimEnd(' ', '.', ',', '-', '\u200D');
            }
            if (s.Length == 0) s = "No caption " + when.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (Regex.IsMatch(s, @"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase)) s = "_" + s;
            return s;
        }

        /// <summary>A free path in the folder: "Caption.mp4", then "Caption (2).mp4" and so on.</summary>
        public static string FreePath(string folder, string caption, DateTime when)
        {
            // Windows paths stop at 259 characters; leave room for " (999).mp4".
            int max = Math.Max(20, Math.Min(150, 259 - folder.Length - 1 - 10));
            string name = FromCaption(caption, when, max);
            string path = Path.Combine(folder, name + ".mp4");
            for (int n = 2; File.Exists(path); n++) path = Path.Combine(folder, name + " (" + n + ").mp4");
            return path;
        }
    }
}
