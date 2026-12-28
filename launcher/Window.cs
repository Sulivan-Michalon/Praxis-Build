// La fenêtre de Praxis : une vraie fenêtre Windows, avec le moteur d'affichage WebView2 à l'intérieur.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Praxis
{
    public class PraxisWindow : Form
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        readonly string url, dataDir, libDir, shot;
        readonly WebView2 view = new WebView2();
        public string Failure;

        public PraxisWindow(string url, string dataDir, string libDir, string shot)
        {
            this.url = url; this.dataDir = dataDir; this.libDir = libDir; this.shot = shot;
            Text = "Praxis";
            BackColor = Color.FromArgb(16, 20, 22);
            ClientSize = new Size(1500, 950);
            MinimumSize = new Size(420, 520);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            view.Dock = DockStyle.Fill;
            view.DefaultBackgroundColor = BackColor;
            Controls.Add(view);
            Load += Start;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int on = 1; DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { } // barre de titre sombre
        }

        async void Start(object sender, EventArgs e)
        {
            try
            {
                CoreWebView2Environment.SetLoaderDllFolderPath(libDir);
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, dataDir, null);
                await view.EnsureCoreWebView2Async(env);
                CoreWebView2Settings st = view.CoreWebView2.Settings;
                st.AreDevToolsEnabled = false;
                st.IsStatusBarEnabled = false;
                st.AreDefaultContextMenusEnabled = false;
                st.IsZoomControlEnabled = false;
                // un lien vers l'extérieur s'ouvre dans le navigateur de l'ordinateur, pas dans Praxis
                view.CoreWebView2.NewWindowRequested += delegate(object s, CoreWebView2NewWindowRequestedEventArgs a)
                {
                    a.Handled = true;
                    try { if (a.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || a.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) Process.Start(a.Uri); } catch { }
                };
                view.CoreWebView2.NavigationStarting += delegate(object s, CoreWebView2NavigationStartingEventArgs a)
                {
                    if (a.Uri.StartsWith(url, StringComparison.OrdinalIgnoreCase)) return;
                    a.Cancel = true;
                    try { if (a.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) Process.Start(a.Uri); } catch { }
                };
                view.CoreWebView2.DocumentTitleChanged += delegate { string t = view.CoreWebView2.DocumentTitle; Text = string.IsNullOrEmpty(t) || t.StartsWith("127.") ? "Praxis" : t; };
                view.CoreWebView2.Navigate(url);
                if (shot != null)
                {
                    var timer = new Timer { Interval = 9000 };
                    timer.Tick += delegate
                    {
                        timer.Stop();
                        try { using (var bmp = new Bitmap(Width, Height)) { using (Graphics g = Graphics.FromImage(bmp)) g.CopyFromScreen(Location, Point.Empty, Size); bmp.Save(shot, ImageFormat.Png); } } catch (Exception x) { Failure = "capture : " + x.Message; }
                        Close();
                    };
                    timer.Start();
                }
            }
            catch (Exception x)
            {
                Failure = x.GetType().Name + " : " + x.Message;
                Close();
            }
        }
    }
}
