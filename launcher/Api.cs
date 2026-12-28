// Praxis - ce que l'application demande au lanceur, en plus de se mettre à jour :
//  - le compte : identifiant Steam et clés Leetify / FACEIT du joueur. Les clés sont rangées chiffrées
//    pour ce compte Windows (DPAPI), ne ressortent jamais du lanceur, et ne partent que vers Leetify et FACEIT ;
//  - le dossier du jeu : le trouver, lire les fichiers de réglages, écrire praxis.cfg, lister les démos, lancer une carte.
// Le lanceur ne touche à aucun fichier existant du joueur : il n'écrit que praxis.cfg et praxis_practice.cfg.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Praxis
{
    public static class Api
    {
        const string Leetify = "https://api-public.cs-prod.leetify.com";
        const string Faceit = "https://open.faceit.com/data/v4/players?game=cs2&game_player_id=";
        static readonly Regex SteamRe = new Regex("^7656119[0-9]{10}$");
        static readonly Regex KeyRe = new Regex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$");
        static readonly Regex MapRe = new Regex("^[a-z0-9_]{1,40}$");
        static readonly Regex WorkshopRe = new Regex("^[0-9]{6,12}$");
        static readonly string[] CfgFiles = { "cs2_user_convars_0_slot0.vcfg", "cs2_user_keys_0_slot0.vcfg", "cs2_machine_convars.vcfg", "cs2_video.txt" };
        static readonly object Lock = new object();

        static string AccountFile { get { return Path.Combine(Program.DataDir, "compte.bin"); } }

        class Account { public string Steam = ""; public string Key = ""; public string Faceit = ""; }

        public static Dictionary<string, string> Form(string s)
        {
            var d = new Dictionary<string, string>();
            foreach (string part in (s ?? "").Split('&'))
            {
                int i = part.IndexOf('=');
                if (i <= 0) continue;
                try { d[Uri.UnescapeDataString(part.Substring(0, i))] = Uri.UnescapeDataString(part.Substring(i + 1).Replace("+", " ")); } catch { }
            }
            return d;
        }

        static string Get(Dictionary<string, string> d, string k) { string v; return d.TryGetValue(k, out v) ? (v ?? "") : ""; }

        /// Texte JSON complet (retours à la ligne et caractères de contrôle compris).
        public static string Str(string s)
        {
            var b = new StringBuilder("\"");
            foreach (char c in s ?? "")
            {
                if (c == '"') b.Append("\\\"");
                else if (c == '\\') b.Append("\\\\");
                else if (c == '\n') b.Append("\\n");
                else if (c == '\r') b.Append("\\r");
                else if (c == '\t') b.Append("\\t");
                else if (c < ' ' || c == '\u2028' || c == '\u2029') b.Append("\\u").Append(((int)c).ToString("x4"));
                else b.Append(c);
            }
            return b.Append('"').ToString();
        }

        static string Err(string s) { return "{\"error\":" + Str(s) + "}"; }

        // ---------- compte ----------

        static Account Load()
        {
            var a = new Account();
            try
            {
                byte[] raw = ProtectedData.Unprotect(File.ReadAllBytes(AccountFile), null, DataProtectionScope.CurrentUser);
                var f = Form(Encoding.UTF8.GetString(raw));
                if (SteamRe.IsMatch(Get(f, "steam"))) a.Steam = Get(f, "steam");
                if (KeyRe.IsMatch(Get(f, "key"))) a.Key = Get(f, "key");
                if (KeyRe.IsMatch(Get(f, "faceit"))) a.Faceit = Get(f, "faceit");
            }
            catch { }
            return a;
        }

        static void Save(Account a)
        {
            Directory.CreateDirectory(Program.DataDir);
            byte[] raw = Encoding.UTF8.GetBytes("steam=" + a.Steam + "&key=" + a.Key + "&faceit=" + a.Faceit);
            File.WriteAllBytes(AccountFile, ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser));
        }

        static string AccountJson(Account a)
        {
            // les clés ne ressortent jamais : seulement « présente » ou non
            return "{\"steam\":" + Str(a.Steam) + ",\"key\":" + (a.Key != "" ? "true" : "false") + ",\"faceit\":" + (a.Faceit != "" ? "true" : "false") + ",\"guess\":" + Str(GuessSteam()) + "}";
        }

        static string SetAccount(Dictionary<string, string> f)
        {
            lock (Lock)
            {
                Account a = Load();
                if (f.ContainsKey("steam"))
                {
                    if (!SteamRe.IsMatch(Get(f, "steam"))) return Err("identifiant Steam invalide");
                    a.Steam = Get(f, "steam");
                }
                if (f.ContainsKey("key"))
                {
                    if (Get(f, "key") != "" && !KeyRe.IsMatch(Get(f, "key"))) return Err("clé Leetify invalide");
                    a.Key = Get(f, "key");
                }
                if (f.ContainsKey("faceit"))
                {
                    if (Get(f, "faceit") != "" && !KeyRe.IsMatch(Get(f, "faceit"))) return Err("clé FACEIT invalide");
                    a.Faceit = Get(f, "faceit");
                }
                try { Save(a); } catch (Exception e) { return Err("le compte n'a pas pu être rangé : " + e.Message); }
                return AccountJson(a);
            }
        }

        static string Fetch(string url, string header, string value)
        {
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET"; req.Timeout = 25000; req.ReadWriteTimeout = 25000;
                req.UserAgent = "Praxis-Launcher/" + Program.LauncherVersion;
                req.Accept = "application/json";
                req.Headers[header] = value;
                using (var res = (HttpWebResponse)req.GetResponse())
                using (var rd = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
                {
                    var buf = new char[8192]; var b = new StringBuilder(); int n;
                    while ((n = rd.Read(buf, 0, buf.Length)) > 0) { b.Append(buf, 0, n); if (b.Length > 12000000) return Err("réponse trop longue"); }
                    string text = b.ToString().TrimStart();
                    if (!text.StartsWith("{") && !text.StartsWith("[")) return Err("réponse inattendue");
                    return text;
                }
            }
            catch (WebException e)
            {
                var r = e.Response as HttpWebResponse;
                int code = r != null ? (int)r.StatusCode : 0;
                return Err(code == 401 || code == 403 ? "clé refusée (" + code + ")" : code == 404 ? "profil introuvable (404)" : code == 429 ? "trop de demandes, réessaie dans une minute (429)" : code != 0 ? "réponse " + code : "pas de réponse : " + e.Status);
            }
            catch (Exception e) { return Err(e.Message); }
        }

        static string CallLeetify(Dictionary<string, string> q)
        {
            Account a = Load();
            string steam = q.ContainsKey("steam") ? Get(q, "steam") : a.Steam; // un autre joueur, pour s'y comparer
            if (a.Key == "" || !SteamRe.IsMatch(steam)) return Err("compte incomplet");
            string what = Get(q, "what");
            if (what != "profile" && what != "matches") return null;
            return Fetch(Leetify + (what == "profile" ? "/v3/profile" : "/v3/profile/matches") + "?steam64_id=" + steam, "_leetify_key", a.Key);
        }

        static string CallFaceit()
        {
            Account a = Load();
            if (a.Faceit == "" || a.Steam == "") return Err("compte incomplet");
            return Fetch(Faceit + a.Steam, "Authorization", "Bearer " + a.Faceit);
        }

        // ---------- Steam et le dossier du jeu ----------

        static string SteamDir()
        {
            try
            {
                string s = Registry.GetValue("HKEY_CURRENT_USER\\Software\\Valve\\Steam", "SteamPath", null) as string;
                if (!string.IsNullOrEmpty(s) && Directory.Exists(s)) return Path.GetFullPath(s);
            }
            catch { }
            foreach (string p in new[] { "C:\\Program Files (x86)\\Steam", "C:\\Program Files\\Steam" }) if (Directory.Exists(p)) return p;
            return "";
        }

        static List<string> Accounts(string steam)
        {
            var ids = new List<string>();
            try
            {
                foreach (string d in Directory.GetDirectories(Path.Combine(steam, "userdata")))
                {
                    long n;
                    if (long.TryParse(Path.GetFileName(d), out n) && n > 0) ids.Add(n.ToString());
                }
            }
            catch { }
            return ids;
        }

        static string GuessSteam()
        {
            string steam = SteamDir();
            if (steam == "") return "";
            List<string> ids = Accounts(steam);
            return ids.Count == 1 ? (76561197960265728L + long.Parse(ids[0])).ToString() : "";
        }

        /// Dossier « userdata » du compte : celui de l'identifiant enregistré, sinon le seul qui existe.
        static string UserDir()
        {
            string steam = SteamDir();
            if (steam == "") return "";
            Account a = Load();
            if (a.Steam != "")
            {
                string d = Path.Combine(steam, "userdata", (long.Parse(a.Steam) - 76561197960265728L).ToString());
                if (Directory.Exists(d)) return d;
            }
            List<string> ids = Accounts(steam);
            return ids.Count == 1 ? Path.Combine(steam, "userdata", ids[0]) : "";
        }

        static string GameDir()
        {
            string steam = SteamDir();
            if (steam == "") return "";
            var libs = new List<string> { steam };
            try
            {
                string vdf = File.ReadAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"));
                foreach (Match m in Regex.Matches(vdf, "\"path\"\\s+\"([^\"]+)\"")) libs.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
            }
            catch { }
            foreach (string lib in libs)
            {
                try
                {
                    string g = Path.Combine(lib, "steamapps", "common", "Counter-Strike Global Offensive", "game", "csgo");
                    if (Directory.Exists(g)) return g;
                }
                catch { }
            }
            return "";
        }

        /// Options de lancement de CS2, lues dans localconfig.vdf (lecture seule ; on n'en sort que cette ligne).
        static string LaunchOptions(string user)
        {
            try
            {
                string text = File.ReadAllText(Path.Combine(user, "config", "localconfig.vdf"));
                int apps = text.IndexOf("\"apps\"", StringComparison.OrdinalIgnoreCase);
                if (apps < 0) return "";
                Match start = new Regex("\"730\"\\s*\\{").Match(text, apps);
                if (!start.Success) return "";
                int depth = 1; int i = start.Index + start.Length; int end = i;
                bool inText = false;
                for (; i < text.Length && depth > 0; i++)
                {
                    char c = text[i];
                    if (inText) { if (c == '\\') i++; else if (c == '"') inText = false; }
                    else if (c == '"') inText = true;
                    else if (c == '{') depth++;
                    else if (c == '}') depth--;
                    end = i;
                }
                string block = text.Substring(start.Index, end - start.Index);
                Match lo = Regex.Match(block, "\"LaunchOptions\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase);
                return lo.Success ? lo.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\") : "";
            }
            catch { return ""; }
        }

        static string Game()
        {
            string steam = SteamDir(); string game = GameDir(); string user = UserDir();
            string cfg = user == "" ? "" : Path.Combine(user, "730", "local", "cfg");
            bool running = false;
            try { running = Process.GetProcessesByName("cs2").Length > 0; } catch { }
            return "{\"steam\":" + Str(steam) + ",\"game\":" + Str(game) + ",\"cfg\":" + Str(cfg != "" && Directory.Exists(cfg) ? cfg : "")
                + ",\"launch\":" + Str(user == "" ? "" : LaunchOptions(user)) + ",\"running\":" + (running ? "true" : "false") + "}";
        }

        static string ReadSmall(string file)
        {
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > 600000) return null;
                return File.ReadAllText(file, Encoding.UTF8);
            }
            catch { return null; }
        }

        static string Config()
        {
            var parts = new List<string>();
            string user = UserDir(); string game = GameDir();
            if (user != "")
            {
                foreach (string name in CfgFiles)
                {
                    string t = ReadSmall(Path.Combine(user, "730", "local", "cfg", name));
                    if (t != null) parts.Add("{\"name\":" + Str(name) + ",\"text\":" + Str(t) + "}");
                }
            }
            if (game != "")
            {
                string t = ReadSmall(Path.Combine(game, "cfg", "autoexec.cfg"));
                if (t != null) parts.Add("{\"name\":\"autoexec.cfg\",\"text\":" + Str(t) + "}");
            }
            return "{\"files\":[" + string.Join(",", parts.ToArray()) + "]}";
        }

        static string WriteCfg(Dictionary<string, string> q, string body)
        {
            string name = Get(q, "name");
            if (name != "praxis" && name != "praxis_practice") return Err("nom de fichier refusé");
            if (body == null || body.Length == 0 || body.Length > 64000) return Err("fichier vide ou trop long");
            string game = GameDir();
            if (game == "") return Err("dossier du jeu introuvable");
            try
            {
                string dir = Path.Combine(game, "cfg");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, name + ".cfg");
                File.WriteAllText(file, body, new UTF8Encoding(false));
                return "{\"ok\":true,\"path\":" + Str(file) + "}";
            }
            catch (Exception e) { return Err(e.Message); }
        }

        static string Demos()
        {
            string game = GameDir();
            if (game == "") return "{\"demos\":[],\"game\":\"\"}";
            var files = new List<FileInfo>();
            foreach (string dir in new[] { game, Path.Combine(game, "replays") })
            {
                try { if (Directory.Exists(dir)) foreach (string f in Directory.GetFiles(dir, "*.dem")) files.Add(new FileInfo(f)); } catch { }
            }
            files.Sort(delegate (FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
            var parts = new List<string>();
            for (int i = 0; i < files.Count && i < 200; i++)
            {
                FileInfo f = files[i];
                string rel = f.DirectoryName.Length > game.Length ? "replays/" + Path.GetFileNameWithoutExtension(f.Name) : Path.GetFileNameWithoutExtension(f.Name);
                parts.Add("{\"name\":" + Str(f.Name) + ",\"play\":" + Str(rel) + ",\"size\":" + f.Length + ",\"date\":" + Str(f.LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ")) + "}");
            }
            return "{\"demos\":[" + string.Join(",", parts.ToArray()) + "],\"game\":" + Str(game) + "}";
        }

        const int NetconPort = 2121;

        /// Envoie une ligne à la console réseau de CS2 (lancé avec -netconport). Renvoie "" si c'est parti, sinon la raison.
        static string Netcon(string line)
        {
            try
            {
                using (var c = new System.Net.Sockets.TcpClient())
                {
                    IAsyncResult r = c.BeginConnect("127.0.0.1", NetconPort, null, null);
                    if (!r.AsyncWaitHandle.WaitOne(1200)) return "le port " + NetconPort + " ne répond pas";
                    c.EndConnect(r);
                    byte[] b = Encoding.ASCII.GetBytes(line + "\n");
                    var st = c.GetStream();
                    st.Write(b, 0, b.Length); st.Flush();
                    System.Threading.Thread.Sleep(300);
                    return "";
                }
            }
            catch (Exception) { return "le port " + NetconPort + " est fermé"; }
        }

        /// Lance CS2 sur une carte, par Steam. Seules deux formes sont acceptées : +map nom, +map_workshop numéro.
        static string Run(Dictionary<string, string> q)
        {
            string args;
            if (WorkshopRe.IsMatch(Get(q, "workshop"))) args = "+map_workshop " + Get(q, "workshop");
            else if (MapRe.IsMatch(Get(q, "map")))
            {
                // mode de jeu hors ligne avec bots : mêmes valeurs que le menu Entraînement du jeu
                string mode = Get(q, "mode");
                string pre = mode == "casual" ? "+game_type 0 +game_mode 0 " : mode == "competitive" ? "+game_type 0 +game_mode 1 " : mode == "deathmatch" ? "+game_type 1 +game_mode 2 " : mode == "" ? "" : null;
                if (pre == null) return Err("mode refusé");
                args = pre + "+map " + Get(q, "map");
            }
            else return Err("carte refusée");
            try
            {
                bool running = false;
                try { running = Process.GetProcessesByName("cs2").Length > 0; } catch { }
                string via = Get(q, "via"); // "" (au mieux), url, exe, netcon, boot
                string line = args.Substring(1).Replace(" +", "; ");
                string steam = SteamDir();
                string exe = steam == "" ? "" : Path.Combine(steam, "steam.exe");
                bool hasExe = exe != "" && File.Exists(exe);
                string how; string note = "";
                if (via == "boot")
                {
                    // redémarrer le jeu avec sa console réseau ouverte : seulement quand il est fermé
                    if (running) return "{\"ok\":false,\"running\":true,\"how\":\"boot\",\"command\":" + Str(line) + "}";
                    if (!hasExe) return Err("steam.exe introuvable");
                    Process.Start(new ProcessStartInfo(exe, "-applaunch 730 -netconport " + NetconPort + " " + args) { UseShellExecute = false });
                    how = "steam.exe -applaunch 730 -netconport " + NetconPort;
                }
                else
                {
                    // jeu ouvert : sa console réseau si elle répond, sinon l'adresse steam://, la voie que Steam prévoit pour un jeu déjà lancé.
                    // jeu fermé : steam.exe -applaunch, sinon l'adresse.
                    string sent = (via == "netcon" || (via == "" && running)) ? Netcon(line) : "non essayée";
                    if (sent == "") how = "console réseau, port " + NetconPort;
                    else if (via == "netcon") return "{\"ok\":false,\"running\":" + (running ? "true" : "false") + ",\"how\":\"netcon\",\"note\":" + Str(sent) + ",\"command\":" + Str(line) + "}";
                    else
                    {
                        if (via == "" && running) note = "console réseau : " + sent;
                        bool useExe = via == "exe" || (via == "" && !running && hasExe);
                        if (useExe && !hasExe) return Err("steam.exe introuvable");
                        if (useExe)
                        {
                            Process.Start(new ProcessStartInfo(exe, "-applaunch 730 " + args) { UseShellExecute = false });
                            how = "steam.exe -applaunch 730";
                        }
                        else
                        {
                            // les « + » restent tels quels : ce sont eux que le jeu lit comme des commandes
                            Process.Start(new ProcessStartInfo("steam://run/730//" + Uri.EscapeDataString(args).Replace("%2B", "+") + "/") { UseShellExecute = true });
                            how = "steam://run/730";
                        }
                    }
                }
                return "{\"ok\":true,\"running\":" + (running ? "true" : "false") + ",\"how\":" + Str(how) + ",\"note\":" + Str(note) + ",\"command\":" + Str(line) + "}";
            }
            catch (Exception e) { return Err(e.Message); }
        }

        /// Renvoie le JSON de réponse, ou null si l'adresse n'existe pas.
        public static string Handle(string method, string path, Dictionary<string, string> q, string body)
        {
            bool post = method == "POST";
            if (path == "/__praxis/account") return post ? SetAccount(Form(body)) : AccountJson(Load());
            if (path == "/__praxis/leetify" && !post) return CallLeetify(q);
            if (path == "/__praxis/faceit" && !post) return CallFaceit();
            if (path == "/__praxis/game" && !post) return Game();
            if (path == "/__praxis/game/config" && !post) return Config();
            if (path == "/__praxis/game/demos" && !post) return Demos();
            if (path == "/__praxis/game/cfg" && post) return WriteCfg(q, body);
            if (path == "/__praxis/game/run" && post) return Run(q);
            return null;
        }
    }
}
