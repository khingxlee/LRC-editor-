// LRC Editor for PC - one single exe.
// The interface (index.html) and the WebView2 helper libraries are packed inside this exe.
// On first run they are unpacked to %LOCALAPPDATA%\LRCEditor (a hidden per-user folder),
// so nothing ever has to sit next to the exe. The window uses the Microsoft Edge WebView2
// engine that is already installed on Windows 10/11, and has a fixed (non-resizable) size.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LRCEditor
{
    static class Program
    {
        /// <summary>Folder where the embedded files were unpacked.</summary>
        public static string AppDir;

        [STAThread]
        static void Main()
        {
            try
            {
                Unpack();
                AppDomain.CurrentDomain.AssemblyResolve += OnResolve;
                Run();   // separate method so WebView2 types aren't loaded before the resolver exists
            }
            catch (Exception ex)
            {
                MessageBox.Show("LRC Editor could not start.\n\n" + ex.Message,
                    "LRC Editor", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Run()
        {
            CoreWebView2Environment.SetLoaderDllFolderPath(AppDir);   // where WebView2Loader.dll lives
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }

        static void Unpack()
        {
            Assembly me = typeof(Program).Assembly;
            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LRCEditor");
            AppDir = Path.Combine(root, "app-" + me.ManifestModule.ModuleVersionId.ToString("N"));
            string marker = Path.Combine(AppDir, ".ok");
            if (File.Exists(marker)) return;   // already unpacked by this exact version

            Directory.CreateDirectory(Path.Combine(AppDir, "ui"));
            Extract(me, "Microsoft.Web.WebView2.Core.dll", Path.Combine(AppDir, "Microsoft.Web.WebView2.Core.dll"));
            Extract(me, "Microsoft.Web.WebView2.WinForms.dll", Path.Combine(AppDir, "Microsoft.Web.WebView2.WinForms.dll"));
            Extract(me, IntPtr.Size == 8 ? "WebView2Loader.x64.dll" : "WebView2Loader.x86.dll",
                    Path.Combine(AppDir, "WebView2Loader.dll"));
            Extract(me, "index.html", Path.Combine(AppDir, "ui", "index.html"));
            File.WriteAllText(marker, "ok");

            try   // tidy up folders left by older versions of the app
            {
                foreach (string d in Directory.GetDirectories(root, "app-*"))
                    if (!string.Equals(d, AppDir, StringComparison.OrdinalIgnoreCase))
                        try { Directory.Delete(d, true); } catch { }
            }
            catch { }
        }

        static void Extract(Assembly a, string resource, string dest)
        {
            using (Stream src = a.GetManifestResourceStream(resource))
            {
                if (src == null) throw new FileNotFoundException("Missing embedded file: " + resource);
                using (FileStream dst = File.Create(dest)) src.CopyTo(dst);
            }
        }

        static Assembly OnResolve(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            if (name.StartsWith("Microsoft.Web.WebView2.", StringComparison.Ordinal))
            {
                string path = Path.Combine(AppDir, name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        }
    }

    class MainForm : Form
    {
        // ---- window size: change these numbers if you want a different size ----
        const double WidthFraction = 0.50;   // 50% of the screen width
        const double HeightFraction = 0.85;  // 85% of the screen height
        const int MinW = 780, MinH = 600;    // never smaller than this (scaled for display zoom)

        const string Host = "lrc.local";
        readonly WebView2 web = new WebView2();
        bool allowClose;
        string lastDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        public MainForm()
        {
            Text = "LRC Editor";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;   // cannot be resized
            MaximizeBox = false;                             // cannot be maximized
            StartPosition = FormStartPosition.CenterScreen;

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            float scale;
            using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;   // display zoom (100% = 1.0)
            int w = (int)Math.Min(wa.Width - 20, Math.Max(MinW * scale, wa.Width * WidthFraction));
            int h = (int)Math.Min(wa.Height - 40, Math.Max(MinH * scale, wa.Height * HeightFraction));
            ClientSize = new Size(w, h);

            web.Dock = DockStyle.Fill;
            Controls.Add(web);

            Load += async (s, e) => await InitWeb();
            FormClosing += OnClosing;
        }

        async Task InitWeb()
        {
            try
            {
                string data = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LRCEditor", "webdata");
                Directory.CreateDirectory(data);
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, data);
                await web.EnsureCoreWebView2Async(env);
            }
            catch (Exception ex)
            {
                DialogResult r = MessageBox.Show(
                    "LRC Editor needs the Microsoft Edge WebView2 Runtime, which was not found.\n\n" +
                    "Open the download page now?\n\n(" + ex.Message + ")",
                    "LRC Editor", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (r == DialogResult.Yes)
                    Process.Start("https://developer.microsoft.com/microsoft-edge/webview2/");
                allowClose = true;
                Close();
                return;
            }

            CoreWebView2 core = web.CoreWebView2;
            string ui = Path.Combine(Program.AppDir, "ui");
            core.SetVirtualHostNameToFolderMapping(
                Host, ui, CoreWebView2HostResourceAccessKind.Allow);

            try
            {
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;  // no F5 reload etc.
            }
            catch { /* older WebView2 runtimes may not support every setting */ }

            core.NewWindowRequested += (s, e) => { e.Handled = true; };
            core.NavigationStarting += (s, e) =>
            {
                if (!e.Uri.StartsWith("https://" + Host + "/", StringComparison.OrdinalIgnoreCase))
                    e.Cancel = true;
            };
            core.WebMessageReceived += OnMessage;

            core.Navigate("https://" + Host + "/index.html");
            web.Focus();
        }

        // Messages from the page. Format:  SAVE <TAB> id <TAB> file name <NEWLINE> file text
        void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string msg;
            try { msg = e.TryGetWebMessageAsString(); }
            catch { return; }
            if (msg == null || !msg.StartsWith("SAVE\t", StringComparison.Ordinal)) return;

            int nl = msg.IndexOf('\n');
            if (nl < 0) return;
            string[] head = msg.Substring(0, nl).Split('\t');
            string id = head.Length > 1 ? head[1] : "0";
            string name = head.Length > 2 && head[2].Length > 0 ? head[2] : "lyrics.lrc";
            string text = msg.Substring(nl + 1);

            string reply;
            try
            {
                using (var dlg = new SaveFileDialog())
                {
                    dlg.Title = "Save LRC file";
                    dlg.Filter = "LRC lyrics (*.lrc)|*.lrc|All files (*.*)|*.*";
                    dlg.DefaultExt = "lrc";
                    dlg.AddExtension = true;
                    dlg.FileName = name;
                    dlg.InitialDirectory = lastDir;
                    dlg.OverwritePrompt = true;
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        File.WriteAllText(dlg.FileName, text, new UTF8Encoding(false));
                        lastDir = Path.GetDirectoryName(dlg.FileName);
                        reply = "SAVED\t" + id + "\t" + dlg.FileName;
                    }
                    else
                    {
                        reply = "SAVED\t" + id + "\t";   // cancelled
                    }
                }
            }
            catch (Exception ex)
            {
                reply = "ERROR\t" + id + "\t" + ex.Message.Replace('\t', ' ').Replace('\n', ' ');
            }
            web.CoreWebView2.PostWebMessageAsString(reply);
        }

        // Ask before closing only when there is unsaved work (it is auto-saved either way).
        async void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (allowClose || web.CoreWebView2 == null) return;
            e.Cancel = true;

            bool dirty = false;
            try
            {
                string r = await web.CoreWebView2.ExecuteScriptAsync(
                    "(function(){var l=window.__lrc;if(!l)return false;l.flush();return l.dirty;})()");
                dirty = r == "true";
            }
            catch { }

            if (dirty)
            {
                DialogResult ans = MessageBox.Show(this,
                    "You have changes that are not saved to a .lrc file.\n" +
                    "They are kept automatically and can be restored from the home screen.\n\n" +
                    "Close LRC Editor?",
                    "LRC Editor", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (ans != DialogResult.Yes) return;
            }
            allowClose = true;
            Close();
        }
    }
}
