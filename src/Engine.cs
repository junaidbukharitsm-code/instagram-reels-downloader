using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ReelSaver
{
    /// <summary>What the engine needs from a browser window that is signed in to Instagram.</summary>
    internal interface IBrowser
    {
        Task Navigate(string url);
        /// <summary>Runs a script that returns a JSON string, waits for it, and returns that string.</summary>
        Task<string> Eval(string script);
        /// <summary>What Instagram last said about there being more reels to list. Null when it hasn't said.</summary>
        bool? HasMoreReels { get; }
        /// <summary>True when Instagram answered the page's own requests with "too many requests".</summary>
        bool RateLimited { get; set; }
        Task<bool> SignedIn();
    }

    /// <summary>A problem to show to the person as it is written.</summary>
    internal class UserException : Exception
    {
        public UserException(string message) : base(message) { }
    }

    internal class Progress
    {
        public string Status;   // headline, null = unchanged
        public string Log;      // line for the activity list, null = none
        public string Detail;   // technical detail for the log file only
        public int Done, Total; // Total 0 = not known yet, Done -1 = leave the bar alone
    }

    internal class Result
    {
        public string Folder;
        public int Saved, Failed, SavedInTotal;
        public bool EndReached;     // nothing left to download on this page
        public bool ListIncomplete; // Instagram stopped listing before the end
    }

    internal class Settings
    {
        public string Root = "https://www.instagram.com";
        public string DownloadsFolder, DataFolder;
        public int ScrollWaitMs = 2000, IdleRounds = 15, IdleRoundsWhenMore = 30;
        public int EvalTimeoutMs = 120000;
        public int PauseMinMs = 2000, PauseMaxMs = 4000;
        public int[] RateLimitWaitsMs = { 5 * 60000, 15 * 60000, 30 * 60000 };
        public int[] OfflineWaitsMs = { 5000, 15000, 30000, 60000, 120000, 300000 };
        public int MaxFailuresInARow = 8;
        public Func<Uri, bool> AllowVideoUrl = DefaultAllow;

        private static bool DefaultAllow(Uri u)
        {
            return u.Scheme == "https" &&
                (u.Host.EndsWith(".cdninstagram.com", StringComparison.OrdinalIgnoreCase) ||
                 u.Host.EndsWith(".fbcdn.net", StringComparison.OrdinalIgnoreCase));
        }
    }

    internal class Engine
    {
        private readonly IBrowser _browser;
        private readonly Settings _set;
        private readonly Action<Progress> _report;
        private readonly HttpClient _http;
        private readonly Random _random = new Random();

        // The list so far, kept between batches so "next 50" goes on from where the page was left.
        private string _page;
        private readonly List<string> _codes = new List<string>();
        private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.Ordinal);
        private bool _listEnded;

        public Engine(IBrowser browser, Settings settings, Action<Progress> report)
        {
            _browser = browser; _set = settings; _report = report;
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            _http = new HttpClient();
            _http.Timeout = TimeSpan.FromSeconds(60);
        }

        // ---------- Link ----------

        private static readonly HashSet<string> NotPages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "p", "reel", "reels", "tv", "explore", "stories", "accounts", "direct", "about", "legal", "developer", "share", "s" };

        /// <summary>Gets the page name out of a link, an @name or a plain name. Null when there is none.</summary>
        public static string ParsePageName(string input)
        {
            string s = (input ?? "").Trim();
            Match m = Regex.Match(s, @"^(?:https?://)?(?:[a-z0-9-]+\.)?instagram\.com/([^/?#\s]+)", RegexOptions.IgnoreCase);
            if (m.Success) s = m.Groups[1].Value;
            else if (s.StartsWith("@")) s = s.Substring(1);
            if (!Regex.IsMatch(s, @"^[A-Za-z0-9_](?:[A-Za-z0-9_.]{0,28}[A-Za-z0-9_])?$") || NotPages.Contains(s)) return null;
            return s.ToLowerInvariant();
        }

        public static string FolderName(string page)
        {
            // Windows refuses a few old device names as folder names.
            return Regex.IsMatch(page, @"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase) ? "_" + page : page;
        }

        // ---------- Main job ----------

        /// <summary>Downloads the next reels of a page that have not been downloaded before, newest first.</summary>
        public async Task<Result> Run(string page, int howMany, CancellationToken ct)
        {
            var result = new Result();
            result.Folder = Path.Combine(_set.DownloadsFolder, FolderName(page));
            var history = new History(_set.DataFolder, page, result.Folder);
            int renamed = history.TakeOverOldFiles();
            if (renamed > 0) Say(null, "Named " + renamed + " earlier videos after their captions", -1, 0);

            await ListReels(page, howMany, history, result, ct);
            if (_codes.Count == 0)
                throw new UserException("No reels found on @" + page + ". Check the link. The page may be private, have no reels, or not exist.");

            // Reels that failed in an earlier batch wait until the others are done, so they cannot block the way.
            var todo = new List<string>();
            foreach (string code in _codes) if (todo.Count < howMany && !history.IsDone(code) && !history.HasFailed(code)) todo.Add(code);
            foreach (string code in _codes) if (todo.Count < howMany && history.HasFailed(code)) todo.Add(code);

            if (todo.Count > 0)
            {
                Directory.CreateDirectory(result.Folder);
                foreach (string part in Directory.GetFiles(result.Folder, "*.part")) TryDelete(part);
                await SaveAll(todo, history, result, ct);
            }
            result.SavedInTotal = history.Saved;
            result.EndReached = _listEnded && !result.ListIncomplete;
            foreach (string code in _codes) if (!history.IsDone(code)) result.EndReached = false;
            return result;
        }

        private async Task SaveAll(List<string> todo, History history, Result result, CancellationToken ct)
        {
            int batch = todo.Count;
            // Second pass: whatever failed the first time gets one more try at the end.
            for (int pass = 0; pass < 2 && todo.Count > 0; pass++)
            {
                if (pass == 1) Say("Retrying " + todo.Count + " that failed", "Retrying " + todo.Count + " that failed", -1, 0);
                var failed = new List<string>();
                int inARow = 0;
                for (int i = 0; i < todo.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    string code = todo[i];
                    Say("Saving reel " + (history.Saved + 1), null, result.Saved, batch);
                    string problem = null, detail = null;
                    bool permanent = false;
                    try
                    {
                        string name = await SaveReel(code, result.Folder, ct);
                        history.AddSaved(code, name);
                        result.Saved++; inARow = 0;
                        Say(null, "Saved " + name, result.Saved, batch);
                    }
                    catch (UserException) { throw; }
                    catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; problem = "it took too long"; }
                    catch (ReelException e) { problem = e.Message; permanent = e.Permanent; }
                    catch (Exception e) { problem = Deepest(e); detail = e.ToString(); } // one bad reel must not end the job
                    if (problem != null)
                    {
                        if (permanent) { result.Failed++; history.AddUnavailable(code); } else { failed.Add(code); inARow++; }
                        _report(new Progress { Log = "Could not save " + code + ": " + problem, Detail = detail, Done = -1 });
                        if (inARow >= _set.MaxFailuresInARow)
                            throw new UserException(inARow + " reels in a row failed, so the app stopped. Last reason: " + problem + ". Everything saved so far is kept.");
                    }
                    if (i < todo.Count - 1) await Task.Delay(_random.Next(_set.PauseMinMs, _set.PauseMaxMs + 1), ct);
                }
                todo = failed;
            }
            foreach (string code in todo) history.AddFailed(code);
            result.Failed += todo.Count;
        }

        private void Say(string status, string log, int done, int total)
        {
            _report(new Progress { Status = status, Log = log, Done = done, Total = total });
        }

        // ---------- Step 1: list every reel ----------

        private const string SignInAgain = "Instagram signed you out. Sign in on the right, then press the download button to continue.";
        private const string Challenge = "Instagram wants to check your account. Finish that on the right, then press the download button to continue.";

        /// <summary>Runs a page script, but never waits forever for a page that has frozen.</summary>
        private async Task<string> Eval(string script)
        {
            Task<string> t = _browser.Eval(script);
            if (await Task.WhenAny(t, Task.Delay(_set.EvalTimeoutMs)) != t) throw new TimeoutException("Instagram's page stopped answering");
            return await t;
        }

        /// <summary>Opens a page, waiting for the internet to come back if it has to.</summary>
        private async Task Open(string url, CancellationToken ct)
        {
            for (int i = 0; ; i++)
            {
                string problem;
                try { await _browser.Navigate(url); return; }
                catch (UserException) { throw; }
                catch (Exception e) { problem = Deepest(e); }
                if (i >= _set.OfflineWaitsMs.Length) throw new UserException("Instagram could not be opened (" + problem + "). Check the internet connection, close and reopen the app, then press the download button to continue.");
                Say("Instagram did not open. Trying again soon", problem + ", trying again", -1, 0);
                await Task.Delay(_set.OfflineWaitsMs[i], ct);
            }
        }

        /// <summary>Waits with a countdown, so it is clear the app is still running.</summary>
        private async Task WaitForInstagram(int ms, CancellationToken ct)
        {
            Say(null, "Instagram asked to slow down. Waiting " + Math.Max(1, ms / 60000) + " minutes, then going on by itself", -1, 0);
            DateTime until = DateTime.UtcNow.AddMilliseconds(ms);
            while (true)
            {
                TimeSpan left = until - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) break;
                Say("Paused by Instagram. Continues in " + (int)left.TotalMinutes + ":" + left.Seconds.ToString("00"), null, -1, 0);
                await Task.Delay((int)Math.Min(1000, left.TotalMilliseconds + 1), ct);
            }
            Say("Continuing", "Continuing", -1, 0);
        }

        /// <summary>Scrolls the reels page until enough new reels are listed, or the page ends.</summary>
        private async Task ListReels(string page, int need, History history, Result result, CancellationToken ct)
        {
            string path = "/" + page + "/reels/";
            if (_page != page) { _page = page; _codes.Clear(); _seen.Clear(); _listEnded = false; }
            if (_listEnded || Fresh(history) >= need) { if (Fresh(history) > 0) return; }

            bool startFresh = _listEnded; // seen to the end before: reload, in case new reels were posted
            _listEnded = false;
            Say("Looking for reels", "Opening " + _set.Root + path, 0, 0);
            _browser.RateLimited = false;
            bool goingOn = !startFresh && _codes.Count > 0 && await StillOpen(path);
            if (!goingOn) await Open(_set.Root + path, ct);

            int idle = 0, onPage = 0, reloads = 0, rateWaits = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                Dictionary<string, object> state = null;
                string trouble = null;
                try { state = Parse(await Eval(Scripts.Watch)); }
                catch (UserException) { throw; }
                catch (Exception e) { trouble = Deepest(e); }

                if (state != null)
                {
                    string at = Text(state, "path");
                    if (at.StartsWith("/challenge") || at.StartsWith("/accounts/suspended")) throw new UserException(Challenge);
                    if (at.StartsWith("/accounts/login") && !await _browser.SignedIn()) throw new UserException(SignInAgain);
                    if (!at.StartsWith("/" + page, StringComparison.OrdinalIgnoreCase)) trouble = "the window moved to " + at;
                }
                if (trouble != null)
                {
                    // Instagram reloads or redirects itself now and then: open the page again and carry on.
                    if (++reloads > 4) { if (_codes.Count == 0) throw new UserException("Instagram did not show the page @" + page + " (" + trouble + ")."); result.ListIncomplete = true; break; }
                    Say(null, "Opening the page again: " + trouble, 0, 0);
                    await Task.Delay(_set.ScrollWaitMs * reloads, ct);
                    await Open(_set.Root + path, ct);
                    onPage = 0; idle = 0;
                    continue;
                }

                foreach (object o in (System.Collections.IEnumerable)state["fresh"])
                    if (_seen.Add((string)o)) _codes.Add((string)o);
                int now = Convert.ToInt32(state["seen"], CultureInfo.InvariantCulture);
                if (now > onPage)
                {
                    onPage = now; idle = 0;
                    Say("Looking for reels: " + _codes.Count + " seen, " + Math.Min(need, Fresh(history)) + " to download", null, 0, 0);
                }
                else idle++;
                if (Fresh(history) >= need) break;

                if (_browser.RateLimited)
                {
                    if (rateWaits >= _set.RateLimitWaitsMs.Length) { result.ListIncomplete = true; break; }
                    await WaitForInstagram(_set.RateLimitWaitsMs[rateWaits++], ct);
                    _browser.RateLimited = false;
                    await Open(_set.Root + path, ct);
                    onPage = 0; idle = 0;
                    continue;
                }
                bool toldEnd = idle >= 5 && _codes.Count > 0 && _browser.HasMoreReels == false;
                if (toldEnd || idle >= (_browser.HasMoreReels == true ? _set.IdleRoundsWhenMore : _set.IdleRounds))
                {
                    if (goingOn)
                    {
                        // The page was open for a while and may have gone stale: load it fresh before believing this is the end.
                        goingOn = false; onPage = 0; idle = 0;
                        await Open(_set.Root + path, ct);
                        continue;
                    }
                    if (_browser.HasMoreReels == true) result.ListIncomplete = true; else _listEnded = true;
                    break;
                }

                try
                {
                    if (idle > 0 && idle % 3 == 0) { await Eval(Scripts.ScrollNudge); await Task.Delay(300, ct); }
                    await Eval(Scripts.ScrollDown);
                }
                catch (UserException) { throw; }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { } // the next look at the page reports it
                await Task.Delay(_set.ScrollWaitMs, ct);
            }
        }

        private int Fresh(History history)
        {
            int n = 0;
            foreach (string code in _codes) if (!history.IsDone(code) && !history.HasFailed(code)) n++;
            return n;
        }

        private async Task<bool> StillOpen(string path)
        {
            try
            {
                var state = Parse(await Eval(Scripts.IsWatching));
                return Text(state, "path").TrimEnd('/').Equals(path.TrimEnd('/'), StringComparison.OrdinalIgnoreCase) && (bool)state["watching"];
            }
            catch (UserException) { throw; }
            catch (Exception) { return false; } // then the page is simply opened again
        }

        // ---------- Step 2: save one reel ----------

        private class ReelException : Exception
        {
            public readonly bool Permanent; // true = trying again cannot help
            public ReelException(string m, bool permanent = false) : base(m) { Permanent = permanent; }
        }

        private async Task<string> SaveReel(string code, string folder, CancellationToken ct)
        {
            string lastProblem = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (attempt > 0) await Task.Delay(_set.PauseMaxMs, ct);
                Dictionary<string, object> d = await GetDetails(code, ct);
                Uri url;
                if (!Uri.TryCreate(Text(d, "video"), UriKind.Absolute, out url) || !_set.AllowVideoUrl(url))
                    throw new ReelException("the video address was not an Instagram one");

                long taken = Convert.ToInt64(d["taken"], CultureInfo.InvariantCulture);
                DateTime when = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(taken).ToLocalTime();
                string part = Path.Combine(folder, code + ".part");
                lastProblem = await TryDownload(url, part, ct);
                if (lastProblem != null) continue; // links expire, so ask for a fresh one once

                string target = Names.FreePath(folder, Text(d, "caption"), when);
                try { File.Move(part, target); }
                catch (IOException e) { TryDelete(part); lastProblem = e.Message; continue; }
                return Path.GetFileName(target);
            }
            throw new ReelException(lastProblem);
        }

        private async Task<Dictionary<string, object>> GetDetails(string code, CancellationToken ct)
        {
            int waits = 0, offline = 0, restarts = 0;
            while (true)
            {
                Dictionary<string, object> d;
                string trouble = null;
                try
                {
                    d = Parse(await Eval(Scripts.Details(code)));
                    if (Text(d, "error") == "nodata")
                    {
                        await _browser.Navigate(_set.Root + "/reel/" + code + "/");
                        d = Parse(await Eval(Scripts.DetailsFromOpenPage(code)));
                    }
                }
                catch (UserException) { throw; }
                catch (Exception e) { d = null; trouble = Deepest(e); }

                if (trouble != null)
                {
                    // The page reloaded, froze or crashed under us. Open it again and ask once more.
                    if (++restarts > 2) throw new ReelException(trouble);
                    ct.ThrowIfCancellationRequested();
                    Say(null, "Opening Instagram again: " + trouble, -1, 0);
                    await Open(_set.Root + "/", ct);
                    continue;
                }

                string error = Text(d, "error");
                // Instagram also sends people to the sign-in page when it only wants them to slow down.
                if (error == "login" && await _browser.SignedIn()) error = "rate";
                switch (error)
                {
                    case "": return d;
                    case "rate":
                        if (waits >= _set.RateLimitWaitsMs.Length)
                            throw new UserException("Instagram is still limiting this account, so the app stopped. Everything saved so far is kept. Press the download button again in a few hours to continue.");
                        await WaitForInstagram(_set.RateLimitWaitsMs[waits++], ct);
                        break;
                    case "network":
                        if (offline >= _set.OfflineWaitsMs.Length) throw new UserException("The internet connection did not come back. Everything saved so far is kept. Press the download button to continue.");
                        Say("No answer from Instagram. Trying again soon", "No answer from Instagram, trying again", -1, 0);
                        await Task.Delay(_set.OfflineWaitsMs[offline++], ct);
                        break;
                    case "login": throw new UserException(SignInAgain);
                    case "challenge": throw new UserException(Challenge);
                    case "gone": throw new ReelException("it was deleted or is not visible to you", true);
                    case "novideo": throw new ReelException("it has no video", true);
                    default: throw new ReelException("Instagram did not return its details");
                }
            }
        }

        /// <summary>Returns null on success, or what went wrong.</summary>
        private async Task<string> TryDownload(Uri url, string part, CancellationToken ct)
        {
            bool complete = false;
            try
            {
                using (HttpResponseMessage r = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    if (!r.IsSuccessStatusCode) return "the video server answered " + (int)r.StatusCode;
                    long? expected = r.Content.Headers.ContentLength;
                    long got = 0;
                    using (Stream from = await r.Content.ReadAsStreamAsync())
                    using (var to = new FileStream(part, FileMode.Create, FileAccess.Write))
                    {
                        var buffer = new byte[81920];
                        while (true)
                        {
                            Task<int> read = from.ReadAsync(buffer, 0, buffer.Length);
                            if (await Task.WhenAny(read, Task.Delay(60000, ct)) != read)
                            {
                                ct.ThrowIfCancellationRequested();
                                return "the download stalled";
                            }
                            int n = await read;
                            if (n == 0) break;
                            to.Write(buffer, 0, n);
                            got += n;
                        }
                    }
                    if (got == 0 || (expected.HasValue && got != expected.Value)) return "the download was cut off";
                }
                complete = true;
                return null;
            }
            catch (HttpRequestException e) { return Deepest(e); }
            catch (WebException e) { return e.Message; }
            catch (UnauthorizedAccessException e) { return e.Message; }
            catch (IOException e)
            {
                if (DiskFull(e)) throw new UserException("The disk is full. Free some space, then press the download button to continue.");
                return e.Message;
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested) throw;
                return "the video server took too long to answer";
            }
            finally { if (!complete) TryDelete(part); }
        }

        // ---------- Small helpers ----------

        private static bool DiskFull(IOException e)
        {
            int code = e.HResult & 0xFFFF;
            return code == 0x70 || code == 0x27;
        }

        private static void TryDelete(string f)
        {
            try { if (File.Exists(f)) File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private static string Deepest(Exception e)
        {
            while (e.InnerException != null) e = e.InnerException;
            return e.Message;
        }

        internal static Dictionary<string, object> Parse(string json)
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(json);
        }

        internal static string Text(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
        }
    }
}
