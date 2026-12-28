// Praxis - le lanceur. Il va chercher la dernière version de l'application dans le dépôt PUBLIC
// des versions (aucune clé, aucun jeton), l'installe à côté de lui, la sert sur cette machine
// seulement (127.0.0.1) et l'affiche dans SA fenêtre (moteur WebView2, livré avec Windows 10 et 11).
// Si ce moteur manque, il se rabat sur une fenêtre d'application Edge ou Chrome.
// Tant que la fenêtre est ouverte il revérifie toutes les 30 minutes ; l'application peut aussi
// lui demander une mise à jour tout de suite (bouton « Mettre à jour maintenant »).
// Hors ligne, il ouvre la version déjà installée.
//
// Compilé avec le compilateur C# livré avec Windows (.NET Framework 4) : build.bat. C# 5 seulement.
//
// Options : --no-open (met à jour et sert, sans ouvrir de fenêtre : pour les essais).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Praxis
{
    public static class Program
    {
        public const string LauncherVersion = "1.2.4"; // 1.2.4 : jeu déjà ouvert : console réseau si elle répond, sinon adresse steam://. 1.2.3 : lancement par steam.exe -applaunch, tenté même si CS2 est ouvert. 1.2.2 : lancer une carte dans un mode de jeu (occasionnel, compétitif, match à mort). 1.2.1 : icône du logo de l'auteur. 1.2.0 : compte (Leetify, FACEIT) et dossier du jeu, voir Api.cs. 1.1.0 : vraie fenêtre Praxis (WebView2), le lanceur se met à jour lui-même
        public const string Owner = "Sulivan-Michalon";
        public const string Repo = "Praxis-Build";
        public const string Branch = "main";
        public const int Port = 47810; // fixe : les données du joueur sont rangées par adresse, elle ne doit pas changer

        static string Root { get { return AppDomain.CurrentDomain.BaseDirectory; } }
        static string AppDir { get { return Path.Combine(Root, "app"); } }
        internal static string DataDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Praxis"); } }
        static string LogFile { get { return Path.Combine(Root, "praxis.log"); } }
        static readonly object Gate = new object();
        static string lastCheck = "";
        static string lastError = "";

        static void Log(string s)
        {
            try { File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + Environment.NewLine); } catch { }
        }

        static string Installed()
        {
            try { return File.ReadAllText(Path.Combine(AppDir, "version.txt")).Trim(); } catch { return ""; }
        }

        static WebClient Web()
        {
            var web = new WebClient { Encoding = Encoding.UTF8 };
            web.Headers[HttpRequestHeader.UserAgent] = "Praxis-Launcher/" + LauncherVersion;
            web.Headers[HttpRequestHeader.CacheControl] = "no-cache";
            return web;
        }

        static string Published()
        {
            using (var web = Web())
                return web.DownloadString(string.Format("https://raw.githubusercontent.com/{0}/{1}/{2}/app/version.txt?t={3}", Owner, Repo, Branch, DateTime.UtcNow.Ticks)).Trim();
        }

        // Télécharge le dépôt des versions, en sort le dossier app/ et le met à la place de l'ancien.
        // Renvoie true si une nouvelle version a été installée.
        static bool Update()
        {
            lock (Gate)
            {
                lastCheck = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                try
                {
                    string published = Published();
                    if (published.Length == 0 || published.Length > 40) throw new Exception("numéro de version illisible");
                    if (published == Installed()) { lastError = ""; return false; }
                    string temp = Path.Combine(Path.GetTempPath(), "praxis-" + Guid.NewGuid().ToString("N"));
                    string zip = temp + ".zip";
                    using (var web = Web())
                        web.DownloadFile(string.Format("https://github.com/{0}/{1}/archive/refs/heads/{2}.zip", Owner, Repo, Branch), zip);
                    ZipFile.ExtractToDirectory(zip, temp);
                    string fresh = null;
                    foreach (string d in Directory.GetDirectories(temp))
                        if (File.Exists(Path.Combine(d, "app", "index.html"))) fresh = Path.Combine(d, "app");
                    if (fresh == null) throw new Exception("archive sans dossier app");
                    string old = AppDir + ".old";
                    if (Directory.Exists(old)) Directory.Delete(old, true);
                    if (Directory.Exists(AppDir)) Directory.Move(AppDir, old);
                    CopyDir(fresh, AppDir);
                    try { Directory.Delete(temp, true); File.Delete(zip); if (Directory.Exists(old)) Directory.Delete(old, true); } catch { }
                    Log("version installée : " + Installed());
                    lastError = "";
                    return true;
                }
                catch (Exception e)
                {
                    lastError = e.Message;
                    Log("mise à jour impossible : " + e.Message);
                    // une installation interrompue : on remet l'ancienne
                    try { string old = AppDir + ".old"; if (!File.Exists(Path.Combine(AppDir, "index.html")) && Directory.Exists(old)) { if (Directory.Exists(AppDir)) Directory.Delete(AppDir, true); Directory.Move(old, AppDir); } } catch { }
                    return false;
                }
            }
        }

        static void CopyDir(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
            foreach (string d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
        }

        // ---------- petit serveur de fichiers, pour cette machine seulement ----------

        static readonly Dictionary<string, string> Types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { ".html", "text/html; charset=utf-8" }, { ".js", "text/javascript; charset=utf-8" }, { ".css", "text/css; charset=utf-8" }, { ".json", "application/json; charset=utf-8" },
            { ".webp", "image/webp" }, { ".png", "image/png" }, { ".jpg", "image/jpeg" }, { ".jpeg", "image/jpeg" }, { ".svg", "image/svg+xml" }, { ".ico", "image/x-icon" }, { ".txt", "text/plain; charset=utf-8" },
            { ".woff2", "font/woff2" }, { ".woff", "font/woff" },
        };

        static void Serve(TcpListener server)
        {
            while (true)
            {
                TcpClient client;
                try { client = server.AcceptTcpClient(); } catch { return; }
                ThreadPool.QueueUserWorkItem(delegate { try { Handle(client); } catch { } finally { try { client.Close(); } catch { } } });
            }
        }

        static void Handle(TcpClient client)
        {
            client.ReceiveTimeout = 5000; client.SendTimeout = 15000;
            NetworkStream stream = client.GetStream();
            var head = new StringBuilder();
            var one = new byte[1];
            while (head.Length < 16384)
            {
                if (stream.Read(one, 0, 1) != 1) return;
                head.Append((char)one[0]);
                int n = head.Length;
                if (n >= 4 && head[n - 4] == '\r' && head[n - 3] == '\n' && head[n - 2] == '\r' && head[n - 1] == '\n') break;
            }
            string[] lines = head.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] first = lines[0].Split(' ');
            if (first.Length < 2) return;
            string host = "";
            foreach (string l in lines) if (l.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) host = l.Substring(5).Trim();
            // seule l'adresse locale est acceptée : une page d'un autre site ne peut pas se faire passer pour l'application
            if (host != "127.0.0.1:" + Port && host != "localhost:" + Port) { Send(stream, "403 Forbidden", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("refusé")); return; }
            string path = Uri.UnescapeDataString(first[1].Split('?')[0]);
            if (first[0] != "GET" && first[0] != "POST") { Send(stream, "405 Method Not Allowed", "text/plain; charset=utf-8", new byte[0]); return; }
            if (path == "/__praxis/version") { Send(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(State(false))); return; }
            if (path.StartsWith("/__praxis/") && path != "/__praxis/update")
            {
                // Le compte et le dossier du jeu : réservés à l'application elle-même. Une page d'un autre site ne peut ni poser
                // l'en-tête X-Praxis sans autorisation préalable (que le lanceur ne donne jamais), ni venir d'une autre origine.
                string origin = Header(lines, "Origin");
                bool same = origin == "" || origin == "http://127.0.0.1:" + Port || origin == "http://localhost:" + Port;
                if (!same || Header(lines, "X-Praxis") != "1") { Send(stream, "403 Forbidden", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("refusé")); return; }
                int length; int.TryParse(Header(lines, "Content-Length"), out length);
                if (length > 262144) { Send(stream, "413 Payload Too Large", "text/plain; charset=utf-8", new byte[0]); return; }
                string payload = "";
                if (first[0] == "POST" && length > 0)
                {
                    var buf = new byte[length]; int got = 0;
                    while (got < length) { int n = stream.Read(buf, got, length - got); if (n <= 0) break; got += n; }
                    payload = Encoding.UTF8.GetString(buf, 0, got);
                }
                int mark = first[1].IndexOf('?');
                string answer;
                try { answer = Api.Handle(first[0], path, Api.Form(mark < 0 ? "" : first[1].Substring(mark + 1)), payload); }
                catch (Exception e) { Log("api " + path + " : " + e.Message); answer = "{\"error\":\"erreur du lanceur\"}"; }
                if (answer == null) { Send(stream, "404 Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("introuvable")); return; }
                Send(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(answer));
                return;
            }
            if (path == "/__praxis/update")
            {
                if (first[0] != "POST") { Send(stream, "405 Method Not Allowed", "text/plain; charset=utf-8", new byte[0]); return; }
                bool changed = Update();
                Send(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(State(changed)));
                return;
            }
            if (first[0] != "GET") { Send(stream, "405 Method Not Allowed", "text/plain; charset=utf-8", new byte[0]); return; }
            if (path == "/" || path == "") path = "/index.html";
            string root = Path.GetFullPath(AppDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string file;
            try { file = Path.GetFullPath(Path.Combine(root, path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar))); } catch { file = null; }
            if (file == null || !file.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) { Send(stream, "404 Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("introuvable")); return; }
            string type;
            if (!Types.TryGetValue(Path.GetExtension(file), out type)) type = "application/octet-stream";
            byte[] body;
            lock (Gate) body = File.ReadAllBytes(file);
            Send(stream, "200 OK", type, body);
        }

        static string Header(string[] lines, string name)
        {
            foreach (string l in lines) if (l.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)) return l.Substring(name.Length + 1).Trim();
            return "";
        }

        static string Json(string s) { return "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ") + "\""; }

        static string State(bool changed)
        {
            return "{\"launcher\":" + Json(LauncherVersion) + ",\"installed\":" + Json(Installed()) + ",\"checked\":" + Json(lastCheck) + ",\"error\":" + Json(lastError) + ",\"changed\":" + (changed ? "true" : "false") + "}";
        }

        static void Send(NetworkStream stream, string status, string type, byte[] body)
        {
            byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length + "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n");
            stream.Write(head, 0, head.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        // ---------- fenêtre ----------

        static string Browser()
        {
            var places = new List<string>();
            foreach (string pf in new[] { Environment.GetEnvironmentVariable("ProgramFiles(x86)"), Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) })
            {
                if (string.IsNullOrEmpty(pf)) continue;
                places.Add(Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"));
                places.Add(Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"));
            }
            foreach (string p in places) if (File.Exists(p)) return p;
            return null;
        }

        // ---------- le lanceur se remplace lui-même quand une version plus récente est publiée ----------

        static bool Newer(string a, string b)
        {
            Version va, vb;
            return Version.TryParse(a, out va) && Version.TryParse(b, out vb) && va > vb;
        }

        static bool SelfUpdate(string[] args)
        {
            try
            {
                string published;
                using (var web = Web())
                    published = web.DownloadString(string.Format("https://raw.githubusercontent.com/{0}/{1}/{2}/launcher/version.txt?t={3}", Owner, Repo, Branch, DateTime.UtcNow.Ticks)).Trim();
                if (!Newer(published, LauncherVersion)) return false;
                string exe = Application.ExecutablePath;
                string fresh = exe + ".new", old = exe + ".old";
                using (var web = Web())
                    web.DownloadFile(string.Format("https://github.com/{0}/{1}/releases/download/launcher-v{2}/Praxis.exe", Owner, Repo, published), fresh);
                if (new FileInfo(fresh).Length < 8000) throw new Exception("lanceur téléchargé incomplet");
                if (File.Exists(old)) File.Delete(old);
                File.Move(exe, old);
                File.Move(fresh, exe);
                Log("lanceur mis à jour : " + LauncherVersion + " -> " + published);
                Process.Start(new ProcessStartInfo(exe, "--restarted " + string.Join(" ", args)) { UseShellExecute = false, WorkingDirectory = Root });
                return true;
            }
            catch (Exception e) { Log("mise à jour du lanceur impossible : " + e.Message); return false; }
        }

        // ---------- le moteur d'affichage, rangé dans l'exe ----------

        static string LibDir { get { return Path.Combine(DataDir, "lib-" + LauncherVersion); } }

        static void ExtractLibs()
        {
            Directory.CreateDirectory(LibDir);
            Assembly me = Assembly.GetExecutingAssembly();
            foreach (string name in me.GetManifestResourceNames())
            {
                if (!name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                string to = Path.Combine(LibDir, name);
                using (Stream src = me.GetManifestResourceStream(name))
                {
                    if (File.Exists(to) && new FileInfo(to).Length == src.Length) continue;
                    using (FileStream dst = File.Create(to)) src.CopyTo(dst);
                }
            }
        }

        static Assembly Resolve(object sender, ResolveEventArgs e)
        {
            string file = Path.Combine(LibDir, new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool RunWindow(string url, string shot)
        {
            Application.EnableVisualStyles();
            var form = new PraxisWindow(url, Path.Combine(DataDir, "fenetre"), LibDir, shot);
            Application.Run(form);
            if (form.Failure != null) Log("fenêtre Praxis impossible : " + form.Failure);
            return form.Failure == null;
        }

        static void RunBrowser(string url, bool owner)
        {
            string browser = Browser();
            if (browser == null)
            {
                try { Process.Start(url); } catch { }
                if (owner) MessageBox.Show("Praxis est ouvert dans ton navigateur.\n\nLaisse cette fenêtre ouverte tant que tu t'en sers, puis clique OK pour fermer Praxis.", "Praxis", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var info = new ProcessStartInfo(browser, "--app=" + url + " --user-data-dir=\"" + Path.Combine(DataDir, "profil") + "\" --no-first-run --no-default-browser-check --window-size=1500,950") { UseShellExecute = false };
            try { using (Process p = Process.Start(info)) { if (owner && p != null) p.WaitForExit(); } }
            catch (Exception e) { Log("fenêtre de secours impossible : " + e.Message); }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            bool noOpen = Array.IndexOf(args, "--no-open") >= 0;
            bool restarted = Array.IndexOf(args, "--restarted") >= 0;
            string shot = null;
            for (int k = 0; k + 1 < args.Length; k++) if (args[k] == "--screenshot") shot = args[k + 1];
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { } // TLS 1.2
            Directory.CreateDirectory(DataDir);
            string url = "http://127.0.0.1:" + Port + "/";
            TcpListener server = null;
            try { server = new TcpListener(IPAddress.Loopback, Port); server.Start(); }
            catch { server = null; }
            if (server == null)
            {
                MessageBox.Show("Praxis est déjà ouvert.", "Praxis", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            if (!restarted && !noOpen && shot == null)
            {
                server.Stop();
                if (SelfUpdate(args)) return 0;
                server = new TcpListener(IPAddress.Loopback, Port); server.Start();
            }
            try { string old = Application.ExecutablePath + ".old"; if (File.Exists(old)) File.Delete(old); } catch { }
            Update();
            if (!File.Exists(Path.Combine(AppDir, "index.html")))
            {
                MessageBox.Show("Praxis n'a pas pu télécharger l'application.\n\n" + (lastError.Length > 0 ? lastError + "\n\n" : "") + "Vérifie ta connexion Internet, puis relance Praxis.", "Praxis", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
            new Thread(delegate() { Serve(server); }) { IsBackground = true }.Start();
            new Thread(delegate() { while (true) { Thread.Sleep(30 * 60 * 1000); Update(); } }) { IsBackground = true }.Start();
            if (noOpen) { Thread.Sleep(Timeout.Infinite); return 0; }
            bool shown = false;
            try
            {
                ExtractLibs();
                AppDomain.CurrentDomain.AssemblyResolve += Resolve;
                shown = RunWindow(url, shot);
            }
            catch (Exception e) { Log("fenêtre Praxis impossible : " + e.Message); }
            if (!shown && shot == null) RunBrowser(url, true);
            return shown ? 0 : 2;
        }
    }
}
