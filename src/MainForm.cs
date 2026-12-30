using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ReelSaver
{
    internal interface IBrowserPane : IBrowser
    {
        Control Control { get; }
        Task Start(string dataFolder, string loaderFolder);
        void OpenSignIn();
        void SignOut();
    }

    internal class BrowserMissingException : Exception { }

    internal class MainForm : Form
    {
        private static readonly Color Ink = Color.FromArgb(28, 33, 40), Soft = Color.FromArgb(94, 103, 115),
            Paper = Color.FromArgb(247, 248, 250), Accent = Color.FromArgb(15, 98, 106);

        private readonly IBrowserPane _browser;
        private readonly string _dataFolder, _loaderFolder;
        private readonly Settings _settings;
        private readonly TextBox _link = new TextBox();
        private readonly Button _go = new Button(), _stop = new Button(), _open = new Button();
        private readonly LinkLabel _account = new LinkLabel();
        private readonly Label _status = new Label(), _count = new Label();
        private readonly ProgressBar _bar = new ProgressBar();
        private readonly ListBox _log = new ListBox();
        private CancellationTokenSource _job;
        private string _folder;
        private bool _ready, _signedIn;
        private readonly LinkLabel _copy = new LinkLabel(), _again = new LinkLabel();
        private readonly NumericUpDown _howMany = new NumericUpDown();
        private Engine _engine;

        public MainForm(IBrowserPane browser, Settings settings, string dataFolder, string loaderFolder)
        {
            _browser = browser; _settings = settings; _dataFolder = dataFolder; _loaderFolder = loaderFolder;
            _folder = settings.DownloadsFolder;
            BuildWindow();
            Shown += async (s, e) => await StartBrowser();
            FormClosing += (s, e) => { if (_job != null) _job.Cancel(); };
        }

        private void BuildWindow()
        {
            SuspendLayout();
            Text = "Reel Saver";
            Font = new Font("Segoe UI", 10f);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1180, 740);
            MinimumSize = new Size(900, 560);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Paper; ForeColor = Ink;

            var side = new TableLayoutPanel { Dock = DockStyle.Left, Width = 380, Padding = new Padding(22, 20, 22, 20), ColumnCount = 1, BackColor = Paper };
            side.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            Add(side, new Label { Text = "Reel Saver", Font = new Font("Segoe UI Semibold", 18f), AutoSize = true, Margin = new Padding(0, 0, 0, 2) });
            _account.AutoSize = true; _account.LinkColor = Accent; _account.ActiveLinkColor = Ink; _account.ForeColor = Soft;
            _account.Margin = new Padding(0, 0, 0, 22);
            _account.LinkClicked += (s, e) => { if (_signedIn) SignOut(); else if (_ready) _browser.OpenSignIn(); };
            SetAccount("Starting", null);
            Add(side, _account);

            Add(side, new Label { Text = "Instagram page link", AutoSize = true, Margin = new Padding(0, 0, 0, 5) });
            _link.Dock = DockStyle.Fill; _link.Font = new Font("Segoe UI", 11f); _link.Margin = new Padding(0, 0, 0, 12);
            _link.KeyDown += async (s, e) => { if (e.KeyCode == Keys.Enter && _go.Enabled) { e.SuppressKeyPress = true; await Download(); } };
            Add(side, _link);

            var many = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 12) };
            many.Controls.Add(new Label { Text = "How many at a time", AutoSize = true, Margin = new Padding(0, 4, 10, 0) });
            _howMany.Minimum = 1; _howMany.Maximum = 5000; _howMany.Value = 50; _howMany.Increment = 10; _howMany.Width = 80; _howMany.Margin = Padding.Empty;
            _howMany.ValueChanged += (s, e) => ShowNext();
            many.Controls.Add(_howMany);
            Add(side, many);
            _link.TextChanged += (s, e) => ShowNext();

            Style(_go, "Download first 50", true);
            _go.Click += async (s, e) => await Download();
            Add(side, _go);

            var pair = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 0, 0, 24) };
            pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f)); pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            Style(_stop, "Stop", false); _stop.Margin = new Padding(0, 0, 5, 0); _stop.Enabled = false;
            _stop.Click += (s, e) => { if (_job != null) { _job.Cancel(); _stop.Enabled = false; _status.Text = "Stopping"; } };
            Style(_open, "Open folder", false); _open.Margin = new Padding(5, 0, 0, 0);
            _open.Click += (s, e) => OpenFolder();
            pair.Controls.Add(_stop, 0, 0); pair.Controls.Add(_open, 1, 0);
            Add(side, pair);

            _status.AutoSize = true; _status.Font = new Font("Segoe UI Semibold", 11f); _status.Margin = new Padding(0, 0, 0, 3);
            _status.MaximumSize = new Size(336, 0);
            Add(side, _status);
            _count.AutoSize = true; _count.ForeColor = Soft; _count.Margin = new Padding(0, 0, 0, 7); _count.MaximumSize = new Size(336, 0);
            Add(side, _count);
            _again.Text = "Start this page again from reel 1"; _again.AutoSize = true; _again.LinkColor = Accent; _again.Visible = false;
            _again.Margin = new Padding(0, 0, 0, 9); _again.LinkClicked += (s, e) => StartAgain();
            Add(side, _again);
            _bar.Dock = DockStyle.Fill; _bar.Height = 8; _bar.Margin = new Padding(0, 0, 0, 14); _bar.MarqueeAnimationSpeed = 30;
            Add(side, _bar);
            _log.Dock = DockStyle.Fill; _log.BorderStyle = BorderStyle.FixedSingle; _log.IntegralHeight = false; _log.HorizontalScrollbar = true;
            _log.Font = new Font("Segoe UI", 9f); _log.ForeColor = Soft; _log.BackColor = Color.White; _log.Margin = Padding.Empty;
            side.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            side.Controls.Add(_log, 0, side.RowCount++);
            _copy.Text = "Copy report"; _copy.AutoSize = true; _copy.LinkColor = Accent; _copy.Margin = new Padding(0, 8, 0, 0);
            _copy.LinkClicked += (s, e) => { try { Clipboard.SetText(LogFile.Recent()); _copy.Text = "Report copied. Paste it in the chat"; } catch (Exception ex) { _copy.Text = ex.Message; } };
            Add(side, _copy);

            _browser.Control.Dock = DockStyle.Fill;
            var line = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Color.FromArgb(214, 219, 225) };
            Controls.Add(_browser.Control); Controls.Add(line); Controls.Add(side);
            _status.Text = "Starting"; _go.Enabled = false;
            ResumeLayout(true);
        }

        private static void Add(TableLayoutPanel t, Control c)
        {
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.Controls.Add(c, 0, t.RowCount++);
        }

        private static void Style(Button b, string text, bool main)
        {
            b.Text = text; b.Dock = DockStyle.Fill; b.Height = main ? 42 : 34; b.FlatStyle = FlatStyle.Flat;
            b.Margin = new Padding(0, 0, 0, 10); b.Cursor = Cursors.Hand;
            b.BackColor = main ? Accent : Color.White; b.ForeColor = main ? Color.White : Ink;
            b.FlatAppearance.BorderColor = main ? Accent : Color.FromArgb(200, 206, 214);
            if (main) b.EnabledChanged += (s, e) => { b.BackColor = b.Enabled ? Accent : Color.FromArgb(205, 214, 218); b.FlatAppearance.BorderColor = b.BackColor; };
        }

        private void SetAccount(string text, string link)
        {
            _account.Text = link == null ? text : text + "  " + link;
            _account.LinkArea = link == null ? new LinkArea(0, 0) : new LinkArea(text.Length + 2, link.Length);
        }

        // ---------- Sign-in ----------

        private async Task StartBrowser()
        {
            try
            {
                await _browser.Start(_dataFolder, _loaderFolder);
                _ready = true;
                _go.Enabled = true;
                _status.Text = "Ready";
                _link.Focus();
                await RefreshAccount();
                if (!_signedIn) { _browser.OpenSignIn(); _status.Text = "Sign in to Instagram on the right"; }
                var timer = new System.Windows.Forms.Timer { Interval = 2000 };
                timer.Tick += async (s, e) => { if (_job == null) await RefreshAccount(); };
                timer.Start();
            }
            catch (BrowserMissingException)
            {
                _status.Text = "One Windows part is missing";
                if (MessageBox.Show(this, "This computer needs Microsoft's free WebView2 Runtime.\n\nOpen Microsoft's download page now? Choose the Evergreen Bootstrapper, install it, then start Reel Saver again.",
                    "Reel Saver", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    Process.Start(new ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _status.Text = "The Instagram window could not start";
                LogFile.Write(ex.ToString());
                Log(ex.Message);
            }
        }

        private async Task RefreshAccount()
        {
            bool now;
            try { now = await _browser.SignedIn(); }
            catch (Exception ex) { Debug.WriteLine(ex); return; } // window closing
            if (now && !_signedIn && _job == null && _status.Text.StartsWith("Sign in")) _status.Text = "Ready";
            _signedIn = now;
            if (_job == null) SetAccount(now ? "Signed in to Instagram." : "Not signed in.", now ? "Sign out" : "Sign in");
        }

        private void SignOut()
        {
            if (_job != null) return;
            _browser.SignOut();
            _signedIn = false;
            SetAccount("Not signed in.", "Sign in");
        }

        // ---------- Download ----------

        private History PageHistory(string page)
        {
            return new History(_settings.DataFolder, page, Path.Combine(_settings.DownloadsFolder, Engine.FolderName(page)));
        }

        /// <summary>Sets the button to "first 50" or "next 50", depending on what this page already has.</summary>
        private void ShowNext()
        {
            if (_job != null) return;
            string page = Engine.ParsePageName(_link.Text);
            int saved = page == null ? 0 : PageHistory(page).SavedWithOld;
            _go.Text = "Download " + (saved > 0 ? "next " : "first ") + _howMany.Value;
            _again.Visible = saved > 0;
            _count.Text = saved > 0 ? saved + " reels saved from this page so far" : "";
        }

        private void StartAgain()
        {
            string page = Engine.ParsePageName(_link.Text);
            if (page == null || _job != null) return;
            if (MessageBox.Show(this, "Start @" + page + " again from reel 1?\n\nVideos that are still in its folder are kept and skipped. Any you moved or deleted will be downloaded again.",
                "Reel Saver", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            PageHistory(page).ForgetMissing();
            ShowNext();
            _status.Text = "Ready";
        }

        private async Task Download()
        {
            string page = Engine.ParsePageName(_link.Text);
            if (page == null)
            {
                _status.Text = "That is not a page link";
                _count.Text = "Example: https://www.instagram.com/pagename/";
                _link.Focus(); _link.SelectAll();
                return;
            }
            await RefreshAccount();
            if (!_signedIn)
            {
                _browser.OpenSignIn();
                _status.Text = "Sign in to Instagram on the right";
                _count.Text = "Then press " + _go.Text + ".";
                return;
            }

            _job = new CancellationTokenSource();
            _go.Enabled = _link.Enabled = _howMany.Enabled = _again.Enabled = _account.Enabled = false; _stop.Enabled = true;
            _log.Items.Clear(); _count.Text = ""; _bar.Style = ProgressBarStyle.Marquee;
            _folder = Path.Combine(_settings.DownloadsFolder, Engine.FolderName(page));
            StayAwake(true);
            string summary = null;
            LogFile.Write("---- Start " + page + ", version " + Application.ProductVersion);
            _copy.Text = "Copy report";
            try
            {
                if (_engine == null) _engine = new Engine(_browser, _settings, Show);
                Result r = await _engine.Run(page, (int)_howMany.Value, _job.Token);
                _status.Text = r.EndReached && r.Saved == 0 ? "Every reel on this page is saved"
                    : r.Saved + (r.Saved == 1 ? " reel" : " reels") + " saved" + (r.Failed > 0 ? ", " + r.Failed + " failed" : "");
                summary = r.SavedInTotal + " saved from this page so far" + (r.EndReached ? ". That is all of them." : "");
                if (r.ListIncomplete) Log("Instagram stopped listing reels early. Try again later to get the rest.");
                else if (!r.EndReached) Log("Press the button again for the next " + _howMany.Value + ".");
                Log("Folder: " + r.Folder);
            }
            catch (OperationCanceledException) { _status.Text = "Stopped"; Log("Stopped. Press the button to continue where it left off."); }
            catch (UserException ex) { _status.Text = "Stopped"; Log(ex.Message); summary = ex.Message; }
            catch (Exception ex) { LogFile.Write(ex.ToString()); _status.Text = "Something went wrong"; Log(ex.GetType().Name + ": " + ex.Message); summary = ex.Message; }
            StayAwake(false);
            _job.Dispose(); _job = null;
            if (IsDisposed) return;
            if (_bar.Style == ProgressBarStyle.Marquee) { _bar.Style = ProgressBarStyle.Continuous; _bar.Value = 0; }
            _go.Enabled = _link.Enabled = _howMany.Enabled = _again.Enabled = _account.Enabled = true; _stop.Enabled = false;
            ShowNext();
            if (summary != null) _count.Text = summary;
        }

        private void Show(Progress p)
        {
            if (IsDisposed) return;
            if (p.Status != null) _status.Text = p.Status;
            if (p.Log != null) Log(p.Log);
            if (p.Detail != null) LogFile.Write(p.Detail);
            if (p.Total > 0 && p.Done >= 0)
            {
                _bar.Style = ProgressBarStyle.Continuous;
                _bar.Maximum = p.Total; _bar.Value = Math.Min(p.Done, p.Total);
                _count.Text = p.Done + " of " + p.Total + " done";
            }
        }

        private void Log(string text)
        {
            if (IsDisposed) return;
            LogFile.Write(text);
            _log.Items.Add(DateTime.Now.ToString("HH:mm") + "  " + text);
            _log.TopIndex = _log.Items.Count - 1;
        }

        private void OpenFolder()
        {
            string f = Directory.Exists(_folder) ? _folder : _settings.DownloadsFolder;
            Process.Start(new ProcessStartInfo(f) { UseShellExecute = true });
        }

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);

        private static void StayAwake(bool on)
        {
            if (Environment.OSVersion.Platform == PlatformID.Win32NT) SetThreadExecutionState(on ? 0x80000001u : 0x80000000u);
        }
    }
}
