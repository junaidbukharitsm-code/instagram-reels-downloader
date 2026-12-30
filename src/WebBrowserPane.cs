using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ReelSaver
{
    /// <summary>The Instagram window: Microsoft Edge WebView2, with its own sign-in kept on this computer only.</summary>
    internal class WebBrowserPane : IBrowserPane
    {
        private const string Home = "https://www.instagram.com/";
        private readonly WebView2 _view = new WebView2();

        public Control Control { get { return _view; } }
        public bool? HasMoreReels { get; private set; }
        public bool RateLimited { get; set; }

        public async Task Start(string dataFolder, string loaderFolder)
        {
            CoreWebView2Environment.SetLoaderDllFolderPath(loaderFolder);
            // Keep the page loading while the window is covered or minimised.
            var options = new CoreWebView2EnvironmentOptions(
                "--disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-background-timer-throttling --disable-features=CalculateNativeWinOcclusion");
            CoreWebView2Environment env;
            try { env = await CoreWebView2Environment.CreateAsync(null, dataFolder, options); }
            catch (WebView2RuntimeNotFoundException) { throw new BrowserMissingException(); }
            await _view.EnsureCoreWebView2Async(env);
            _view.CoreWebView2.IsMuted = true;
            _view.CoreWebView2.WebResourceResponseReceived += OnResponse;
            _view.CoreWebView2.Navigate(Home);
        }

        // Only looks at how Instagram answers its own page: is there more to list, or are we going too fast?
        private async void OnResponse(object sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            try
            {
                if (!e.Request.Uri.StartsWith(Home, StringComparison.OrdinalIgnoreCase)) return;
                string name = e.Request.Headers.Contains("X-FB-Friendly-Name") ? e.Request.Headers.GetHeader("X-FB-Friendly-Name") : "";
                bool isList = name.IndexOf("ProfileReelsTab", StringComparison.Ordinal) >= 0 || e.Request.Uri.Contains("/clips/user/");
                if (!isList) return;
                if (e.Response.StatusCode == 429) { RateLimited = true; return; }
                Stream body = await e.Response.GetContentAsync();
                if (body == null) return;
                using (var reader = new StreamReader(body))
                {
                    // The list's own marker is the last one in the reply.
                    MatchCollection all = Regex.Matches(await reader.ReadToEndAsync(), "\"(?:has_next_page|more_available)\"\\s*:\\s*(true|false)");
                    if (all.Count > 0) HasMoreReels = all[all.Count - 1].Groups[1].Value == "true";
                }
            }
            catch (Exception ex) { Debug.WriteLine(ex); } // this is only a hint; listing still works without it
        }

        public async Task Navigate(string url)
        {
            HasMoreReels = null;
            var done = new TaskCompletionSource<bool>();
            ulong latest = 0;
            // Follow the newest navigation, so an earlier page finishing late (or a redirect) isn't mistaken for ours.
            EventHandler<CoreWebView2NavigationStartingEventArgs> started = (s, e) => latest = e.NavigationId;
            EventHandler<CoreWebView2NavigationCompletedEventArgs> completed = (s, e) =>
            {
                if (e.NavigationId != latest || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                done.TrySetResult(e.IsSuccess || e.HttpStatusCode > 0);
            };
            _view.CoreWebView2.NavigationStarting += started;
            _view.CoreWebView2.NavigationCompleted += completed;
            bool ok;
            try
            {
                _view.CoreWebView2.Navigate(url);
                ok = await Task.WhenAny(done.Task, Task.Delay(45000)) == done.Task && done.Task.Result;
            }
            finally
            {
                _view.CoreWebView2.NavigationStarting -= started;
                _view.CoreWebView2.NavigationCompleted -= completed;
            }
            if (!ok) throw new IOException("Instagram did not open");
        }

        public async Task<string> Eval(string script)
        {
            Uri at;
            if (!Uri.TryCreate(_view.CoreWebView2.Source, UriKind.Absolute, out at) || at.Host != "www.instagram.com")
                throw new InvalidOperationException("the window left Instagram");
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            string args = json.Serialize(new Dictionary<string, object> {
                { "expression", script }, { "awaitPromise", true }, { "returnByValue", true } });
            var reply = json.Deserialize<Dictionary<string, object>>(
                await _view.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate", args));
            object value;
            var res = (Dictionary<string, object>)reply["result"];
            if (reply.ContainsKey("exceptionDetails") || !res.TryGetValue("value", out value) || !(value is string))
                throw new InvalidOperationException("Instagram's page did not answer as expected");
            return (string)value;
        }

        public async Task<bool> SignedIn()
        {
            var cookies = await _view.CoreWebView2.CookieManager.GetCookiesAsync(Home);
            return cookies.Any(c => c.Name == "sessionid" && c.Value.Length > 0);
        }

        public void OpenSignIn() { _view.CoreWebView2.Navigate(Home + "accounts/login/"); }

        public void SignOut()
        {
            _view.CoreWebView2.CookieManager.DeleteAllCookies();
            OpenSignIn();
        }
    }
}
