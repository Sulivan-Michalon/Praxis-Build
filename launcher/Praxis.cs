// Praxis - le lanceur. Il va chercher la dernière version de l'application dans le dépôt PUBLIC
// des versions (aucune clé, aucun jeton), l'installe à côté de lui, la sert sur cette machine
// seulement (127.0.0.1) et l'ouvre dans une fenêtre d'application Edge ou Chrome.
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

namespace Praxis
{
    public static class Program
    {
        public const string LauncherVersion = "1.0.0";
        public const string Owner = "Sulivan-Michalon";
        public const string Repo = "Praxis-Build";
        public const string Branch = "main";
        public const int Port = 47810; // fixe : les données du joueur sont rangées par adresse, elle ne doit pas changer

        static string Root { get { return AppDomain.CurrentDomain.BaseDirectory; } }
        static string AppDir { get { return Path.Combine(Root, "app"); } }
        static string DataDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Praxis"); } }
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

        [STAThread]
        public static int Main(string[] args)
        {
            bool noOpen = Array.IndexOf(args, "--no-open") >= 0;
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { } // TLS 1.2
            string url = "http://127.0.0.1:" + Port + "/";
            TcpListener server = null;
            try { server = new TcpListener(IPAddress.Loopback, Port); server.Start(); }
            catch { server = null; } // déjà ouvert : on affiche seulement la fenêtre de l'application en cours
            if (server != null)
            {
                Update();
                if (!File.Exists(Path.Combine(AppDir, "index.html")))
                {
                    MessageBox.Show("Praxis n'a pas pu télécharger l'application.\n\n" + (lastError.Length > 0 ? lastError + "\n\n" : "") + "Vérifie ta connexion Internet, puis relance Praxis.", "Praxis", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 1;
                }
                new Thread(delegate() { Serve(server); }) { IsBackground = true }.Start();
                new Thread(delegate() { while (true) { Thread.Sleep(30 * 60 * 1000); Update(); } }) { IsBackground = true }.Start();
            }
            if (noOpen) { Thread.Sleep(Timeout.Infinite); return 0; }
            string browser = Browser();
            if (browser == null)
            {
                try { Process.Start(url); } catch { }
                if (server != null) MessageBox.Show("Praxis est ouvert dans ton navigateur.\n\nLaisse cette fenêtre ouverte tant que tu t'en sers, puis clique OK pour fermer Praxis.", "Praxis", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            Directory.CreateDirectory(DataDir);
            var info = new ProcessStartInfo(browser, "--app=" + url + " --user-data-dir=\"" + Path.Combine(DataDir, "profil") + "\" --no-first-run --no-default-browser-check --window-size=1500,950") { UseShellExecute = false };
            try
            {
                using (Process p = Process.Start(info)) { if (server != null && p != null) p.WaitForExit(); }
            }
            catch (Exception e) { Log("fenêtre impossible : " + e.Message); try { Process.Start(url); } catch { } if (server != null) MessageBox.Show("Praxis est ouvert dans ton navigateur. Clique OK pour le fermer.", "Praxis"); }
            return 0;
        }
    }
}
