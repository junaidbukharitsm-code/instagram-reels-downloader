using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ReelSaver
{
    /// <summary>
    /// Remembers which reels of a page are done, so "next 50" knows where to go on, even if the videos were moved away.
    /// Kept with the app's own data, not in the download folder. One line per reel: code, tab, file name.
    /// </summary>
    internal class History
    {
        private const string Unavailable = "", FailedBefore = "?";
        private readonly string _file, _folder;
        private readonly Dictionary<string, string> _done = new Dictionary<string, string>(StringComparer.Ordinal);

        public History(string dataFolder, string page, string downloadFolder)
        {
            _file = Path.Combine(dataFolder, "pages", Engine.FolderName(page) + ".tsv");
            _folder = downloadFolder;
            if (!File.Exists(_file)) return;
            foreach (string line in File.ReadAllLines(_file))
            {
                int tab = line.IndexOf('\t');
                if (tab > 0) _done[line.Substring(0, tab)] = line.Substring(tab + 1);
            }
        }

        public bool IsDone(string code) { string f; return _done.TryGetValue(code, out f) && f != FailedBefore; }
        public bool HasFailed(string code) { string f; return _done.TryGetValue(code, out f) && f == FailedBefore; }
        public int Saved { get { return _done.Values.Count(f => f != Unavailable && f != FailedBefore); } }
        /// <summary>Includes videos from version 1.0 and 1.1 that have not been taken over yet.</summary>
        public int SavedWithOld { get { return Saved + OldFiles().Count(p => !IsDone(p.Key)); } }

        public void AddSaved(string code, string fileName) { Set(code, fileName); }
        public void AddUnavailable(string code) { Set(code, Unavailable); }
        public void AddFailed(string code) { Set(code, FailedBefore); }

        private void Set(string code, string value)
        {
            _done[code] = value;
            Directory.CreateDirectory(Path.GetDirectoryName(_file));
            File.AppendAllText(_file, code + "\t" + value + "\n", new UTF8Encoding(false));
        }

        /// <summary>Start again from reel 1: forget every reel whose video is no longer in the folder.</summary>
        public void ForgetMissing()
        {
            foreach (string code in _done.Keys.ToList())
                if (_done[code] == Unavailable || _done[code] == FailedBefore || !File.Exists(Path.Combine(_folder, _done[code]))) _done.Remove(code);
            if (File.Exists(_file)) File.WriteAllLines(_file, _done.Select(p => p.Key + "\t" + p.Value), new UTF8Encoding(false));
        }

        // Versions 1.0 and 1.1 named videos 2026-12-20_CODE.mp4, with the caption in a .txt next to them.
        private Dictionary<string, string> OldFiles()
        {
            var found = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!Directory.Exists(_folder)) return found;
            foreach (string f in Directory.GetFiles(_folder, "*.mp4"))
            {
                Match m = Regex.Match(Path.GetFileName(f), @"^\d{4}-\d\d-\d\d_([A-Za-z0-9_-]{8,})\.mp4$");
                if (m.Success) found[m.Groups[1].Value] = f;
            }
            return found;
        }

        /// <summary>Counts older downloads as done and names them after their caption. The old .txt files stay.</summary>
        public int TakeOverOldFiles()
        {
            int n = 0;
            foreach (var p in OldFiles())
            {
                string text = Path.ChangeExtension(p.Value, ".txt"), name = Path.GetFileName(p.Value);
                try
                {
                    string caption = File.Exists(text) ? File.ReadAllText(text) : "";
                    string target = Names.FreePath(_folder, caption, DateTime.ParseExact(name.Substring(0, 10), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                    File.Move(p.Value, target);
                    name = Path.GetFileName(target);
                    n++;
                }
                catch (IOException) { } // open in a player: still counts as done, keeps its old name for now
                catch (UnauthorizedAccessException) { }
                AddSaved(p.Key, name);
            }
            return n;
        }
    }
}
