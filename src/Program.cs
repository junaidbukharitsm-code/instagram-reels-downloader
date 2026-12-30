using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Reel Saver")]
[assembly: AssemblyProduct("Reel Saver")]
[assembly: AssemblyVersion("1.2.1.0")]
[assembly: AssemblyFileVersion("1.2.1.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.6.2", FrameworkDisplayName = ".NET Framework 4.6.2")]

namespace ReelSaver
{
    internal static class Program
    {
        private static readonly string[] Parts = { "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll", "WebView2Loader.dll" };

        [STAThread]
        private static void Main()
        {
            bool first;
            using (new Mutex(true, "ReelSaver.SingleWindow", out first))
            {
                SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                if (!first) { MessageBox.Show("Reel Saver is already open.", "Reel Saver"); return; }

                string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReelSaver");
                string bin = Path.Combine(home, "bin", Assembly.GetExecutingAssembly().ManifestModule.ModuleVersionId.ToString("N"));
                LogFile.Folder = home;
                Application.ThreadException += (s, e) =>
                {
                    LogFile.Write("Unexpected: " + e.Exception);
                    MessageBox.Show("Something unexpected happened, but the app is still open.\n\n" + e.Exception.Message, "Reel Saver");
                };
                AppDomain.CurrentDomain.UnhandledException += (s, e) => LogFile.Write("Crash: " + e.ExceptionObject);
                UnpackParts(bin);
                AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
                {
                    string file = Path.Combine(bin, new AssemblyName(e.Name).Name + ".dll");
                    return File.Exists(file) ? Assembly.LoadFrom(file) : null;
                };
                OpenWindow(home, bin);
            }
        }

        /// <summary>The Microsoft browser parts travel inside the .exe, so there is only one file to copy.</summary>
        private static void UnpackParts(string bin)
        {
            Directory.CreateDirectory(bin);
            foreach (string name in Parts)
            {
                using (Stream from = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                {
                    string target = Path.Combine(bin, name);
                    if (File.Exists(target) && new FileInfo(target).Length == from.Length) continue;
                    using (var to = File.Create(target)) from.CopyTo(to);
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)] // must not load before the parts are unpacked
        private static void OpenWindow(string home, string bin)
        {
            var settings = new Settings { DownloadsFolder = DownloadsFolder(), DataFolder = home };
            using (var form = new MainForm(new WebBrowserPane(), settings, Path.Combine(home, "Browser"), bin))
            {
                form.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                Application.Run(form);
            }
        }

        private static string DownloadsFolder()
        {
            IntPtr p;
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) == 0)
            {
                string path = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                return path;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();
    }
}
