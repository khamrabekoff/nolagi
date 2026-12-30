// pckit.exe - core: payload extraction, engine bridge, settings, telemetry. C# 5 / .NET Framework 4.8.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// the server reads this from the uploaded exe and refuses a release whose number doesn't match
[assembly: AssemblyFileVersion(Pckit.App.Version)]
[assembly: AssemblyProduct("Nolagi")]

namespace Pckit
{
    public static class J
    {
        static readonly JavaScriptSerializer Ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public static Dictionary<string, object> Parse(string s)
        {
            return Ser.DeserializeObject(s) as Dictionary<string, object>;
        }
        public static string Write(object o) { return Ser.Serialize(o); }

        public static object Get(Dictionary<string, object> d, string k)
        {
            object v;
            return (d != null && d.TryGetValue(k, out v)) ? v : null;
        }
        public static string S(Dictionary<string, object> d, string k)
        {
            object v = Get(d, k);
            return v == null ? "" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
        }
        public static bool B(Dictionary<string, object> d, string k)
        {
            object v = Get(d, k);
            return v is bool && (bool)v;
        }
        public static double N(Dictionary<string, object> d, string k)
        {
            object v = Get(d, k);
            if (v == null) return 0;
            try { return Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture); } catch { return 0; }
        }
        public static Dictionary<string, object> O(Dictionary<string, object> d, string k)
        {
            return Get(d, k) as Dictionary<string, object>;
        }
        public static List<Dictionary<string, object>> A(Dictionary<string, object> d, string k)
        {
            var res = new List<Dictionary<string, object>>();
            var arr = Get(d, k) as object[];
            if (arr == null)
            {
                var one = Get(d, k) as Dictionary<string, object>;
                if (one != null) res.Add(one);
                return res;
            }
            foreach (var x in arr) { var dx = x as Dictionary<string, object>; if (dx != null) res.Add(dx); }
            return res;
        }
    }

    public static class Hash
    {
        public static string Sha256(Stream s)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }
        public static string Sha256(byte[] b) { using (var ms = new MemoryStream(b)) return Sha256(ms); }
        public static string Sha256File(string path) { using (var f = File.OpenRead(path)) return Sha256(f); }
    }

    /// Where Nolagi keeps the scripts it runs as administrator. Elevated: %ProgramData%\Nolagi, locked so that
    /// only Administrators/SYSTEM can write (a non-admin process must not be able to swap code we later run elevated).
    public static class SafeDir
    {
        public static bool Elevated
        {
            get { return new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
        }

        public static string Base
        {
            get
            {
                if (!Elevated) return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), App.DataName); // dev build only
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), App.DataName);
                Directory.CreateDirectory(dir);
                Lock(dir);
                return dir;
            }
        }

        // owner = Administrators; SYSTEM/Administrators full control, Users read+execute; inheritance from ProgramData cut off
        static void Lock(string dir)
        {
            var admins = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null);
            var users = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null);
            var inh = System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit;
            var prop = System.Security.AccessControl.PropagationFlags.None;
            var acl = new System.Security.AccessControl.DirectorySecurity();
            acl.SetOwner(admins);
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(admins, System.Security.AccessControl.FileSystemRights.FullControl, inh, prop, System.Security.AccessControl.AccessControlType.Allow));
            acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(system, System.Security.AccessControl.FileSystemRights.FullControl, inh, prop, System.Security.AccessControl.AccessControlType.Allow));
            acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(users, System.Security.AccessControl.FileSystemRights.ReadAndExecute, inh, prop, System.Security.AccessControl.AccessControlType.Allow));
            Directory.SetAccessControl(dir, acl);
        }
    }

    /// Unpacks engine + data + bridge from the exe into <SafeDir>\app-<hash>, and re-checks every file on each start.
    public static class Payload
    {
        public static string Root;

        public static void Extract()
        {
            var asm = Assembly.GetExecutingAssembly();
            byte[] zip;
            using (var s = asm.GetManifestResourceStream("payload.zip"))
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                zip = ms.ToArray();
            }
            string baseDir = SafeDir.Base;
            if (!App.Dev) LegacyState.MigrateInstalled(baseDir);
            Root = Path.Combine(baseDir, "app-" + Hash.Sha256(zip).Substring(0, 10));
            if (!Intact(zip))
            {
                if (Directory.Exists(Root)) Directory.Delete(Root, true);
                Directory.CreateDirectory(Root);
                using (var ms = new MemoryStream(zip))
                using (var za = new ZipArchive(ms, ZipArchiveMode.Read))
                    za.ExtractToDirectory(Root);
            }
            // old versions are not needed
            try
            {
                foreach (var d in Directory.GetDirectories(baseDir, "app-*"))
                    if (!string.Equals(d, Root, StringComparison.OrdinalIgnoreCase)) { try { Directory.Delete(d, true); } catch { } }
            }
            catch { }
        }

        // every file on disk must match the copy inside the exe
        static bool Intact(byte[] zip)
        {
            if (!Directory.Exists(Root)) return false;
            using (var ms = new MemoryStream(zip))
            using (var za = new ZipArchive(ms, ZipArchiveMode.Read))
            {
                foreach (var en in za.Entries)
                {
                    if (string.IsNullOrEmpty(en.Name)) continue;
                    string path = Path.Combine(Root, en.FullName.Replace('/', '\\'));
                    if (!File.Exists(path) || new FileInfo(path).Length != en.Length) return false;
                    string want;
                    using (var s = en.Open()) want = Hash.Sha256(s);
                    if (Hash.Sha256File(path) != want) return false;
                }
            }
            return true;
        }
    }

    /// Ошибка моста с машинным кодом: окно решает, что предложить пользователю.
    public class BridgeException : Exception
    {
        public readonly string Code;
        public BridgeException(string message, string code) : base(message) { Code = code ?? ""; }
    }

    /// Runs one bridge.ps1 command in a hidden PowerShell and streams its JSON lines.
    public static class Bridge
    {
        public static Task<Dictionary<string, object>> Run(string cmd, IEnumerable<string> ids, Action<Dictionary<string, object>> onMsg)
        {
            return Task.Run(() =>
            {
                string script = Path.Combine(Payload.Root, "app", "bridge.ps1");
                string args = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + script + "\" -Cmd " + cmd;
                // ids go through a JSON file: startup entry names may contain commas, quotes, any characters
                string idsFile = null;
                if (ids != null)
                {
                    idsFile = Path.Combine(Payload.Root, "ids-" + Guid.NewGuid().ToString("N") + ".json");
                    File.WriteAllText(idsFile, J.Write(ids.ToArray()), new UTF8Encoding(false));
                    args += " -IdsFile \"" + idsFile + "\"";
                }
                try { return RunProcess(cmd.Split(' ')[0], args, onMsg); }
                finally { if (idsFile != null) try { File.Delete(idsFile); } catch { } }
            });
        }

        public static Func<string, bool> ConfirmStop;

        internal static int TimeoutMs(string command, out bool writing)
        {
            writing = false;
            switch (command)
            {
                case "scan": case "state": case "health": return 90000;
                case "fps-status": case "bench-check": case "bios-info":
                case "startup-list": case "prio-list": case "steam-accounts": return 45000;
                case "diag": case "history": case "dns-adapters": case "clean-list": case "dns-bench": case "apps-list": return 180000;
                default: // Для новых команд по умолчанию нужна явная остановка.
                    writing = true;
                    return command == "repair-system" ? 7200000 : 600000;
            }
        }

        static Dictionary<string, object> RunProcess(string command, string args, Action<Dictionary<string, object>> onMsg)
        {
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = new UTF8Encoding(false),
                    WorkingDirectory = Payload.Root
                };
                Dictionary<string, object> result = null;
                string error = null, errorCode = "";
                var err = new StringBuilder();
                using (var p = Process.Start(psi))
                {
                    var output = new TaskCompletionSource<bool>();
                    var stderr = new TaskCompletionSource<bool>();
                    string step = "Ожидаем ответ Windows";
                    p.ErrorDataReceived += (s, e) => {
                        if (e.Data == null) stderr.TrySetResult(true);
                        else lock (err) { if (err.Length < 8192) err.AppendLine(e.Data); }
                    };
                    p.OutputDataReceived += (s, e) => {
                        if (e.Data == null) { output.TrySetResult(true); return; }
                        string line = e.Data.Trim();
                        if (!line.StartsWith("{")) return;
                        Dictionary<string, object> m;
                        try { m = J.Parse(line); } catch { return; }
                        if (m == null) return;
                        string t = J.S(m, "t");
                        if (t == "result") result = m;
                        else if (t == "error") { error = J.S(m, "msg"); errorCode = J.S(m, "code"); }
                        else
                        {
                            if (J.S(m, "text").Length > 0) System.Threading.Interlocked.Exchange(ref step, J.S(m, "text"));
                            try { if (onMsg != null) onMsg(m); } catch (Exception ex) { Log.Write("progress", ex.Message); }
                        }
                    };
                    p.BeginErrorReadLine();
                    p.BeginOutputReadLine();
                    bool writing;
                    int timeout = TimeoutMs(command, out writing);
                    while (!p.WaitForExit(timeout))
                    {
                        if (writing)
                        {
                            var ask = ConfirmStop;
                            if (ask == null || !ask(System.Threading.Volatile.Read(ref step))) continue;
                        }
                        if (p.HasExited) break;
                        try { p.Kill(); } catch (InvalidOperationException) { if (p.HasExited) break; throw; }
                        p.WaitForExit(5000);
                        throw new BridgeException(writing
                            ? "Операция остановлена. Часть изменений могла сохраниться. Проверьте «Историю» перед повтором. Системные службы могут ещё работать."
                            : "Проверка не ответила вовремя. Настройки не менялись. Повторите проверку.", "timeout");
                    }
                    // Дочерняя служба может удерживать дескриптор канала даже после выхода PowerShell.
                    if (!Task.WaitAll(new Task[] { output.Task, stderr.Task }, 5000))
                        throw new BridgeException("Не удалось получить весь ответ Windows. Проверьте результат перед повтором.", "timeout");
                }
                if (error != null) { Log.Write("bridge", error); throw new BridgeException(error, errorCode); }
                if (result == null)
                {
                    string e = err.ToString().Trim();
                    Log.Write("bridge", "нет результата. " + e);
                    throw new Exception(e.Length > 0 ? e : "Проверка не ответила. Возможно, антивирус заблокировал PowerShell. Подробности в журнале: «Параметры», «Папка с журналом».");
                }
                return result;
            }
        }
    }

    public class Settings
    {
        public string Id = "";
        public string Nick = "";
        public volatile bool Consent;
        public bool Asked;                                   // приветствие показано
        public bool ConsentAsked, Useful, AutostartAsked;    // спросили о статистике; уже был полезный результат; предлагали автозапуск
        public string Concern = "";                          // ответ на «Что вас беспокоит?»: stutter / fps / ping, с ПК не уходит
        public string Roll = "";                             // случайное число для поэтапной выдачи обновлений. Никуда не отправляется
        public bool Tester;                                  // «Получать пробные версии»
        public Dictionary<string, object> Loop;              // какое изменение сейчас проверяем матчами
        public double RebootFor;                             // при каком включении ПК изменили то, что ждёт перезагрузки
        public List<int> SeenNews = new List<int>();
        public bool OverlayOn;
        public int OverlayCorner = 1;   // 0 слева сверху, 1 справа сверху, 2 слева снизу, 3 справа снизу
        public bool GameModeOn, MatchOn;
        public List<string> Watched = new List<string>();   // настройки, включённые через Nolagi: за ними следит «Сторож»
        public string LastVersion = "", NewsFrom;             // версия при прошлом запуске; с какой версии ещё не показано «Что нового» (null — всё показано)
        public bool NoticeAgain;                             // уведомления Windows включили только что: повторить «обновилась» при следующем запуске
        public string LastBuild = "";                       // сборка Windows при прошлом запуске
        public bool MemCleanOn;
        public bool NotifyUpdates = true, AutoUpdate = true, Expert;
        public string ThemeMode = "system";   // system / light / dark
        public bool Dark { get { return ThemeMode == "dark" || (ThemeMode == "system" && SystemDark); } }

        public static bool SystemDark
        {
            get
            {
                try
                {
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                        return k != null && Convert.ToInt32(k.GetValue("AppsUseLightTheme", 1)) == 0;
                }
                catch { return false; }
            }
        }

        public string NotifiedVersion = "";
        public List<Dictionary<string, object>> Changes = new List<Dictionary<string, object>>();

        public void RecordChanges(string command, IEnumerable<KeyValuePair<string, bool>> outcomes)
        {
            var rows = outcomes.Select(o => new Dictionary<string, object> { { "id", o.Key }, { "ok", o.Value } }).ToArray();
            if (rows.Length == 0) return;
            Changes.Insert(0, new Dictionary<string, object> {
                { "at", DateTime.Now.ToString("dd.MM.yyyy HH:mm") }, { "command", command }, { "rows", rows }
            });
            if (Changes.Count > 30) Changes.RemoveRange(30, Changes.Count - 30);
        }

        /// То, что вернуть нельзя: очистка, удалённые приложения. В истории показываем отдельной подписью.
        public void RecordNote(string command, string title, IEnumerable<string> names)
        {
            var rows = names.Select(n => new KeyValuePair<string, bool>(n, true)).ToList();
            if (rows.Count == 0) return;
            RecordChanges(command, rows);
            Changes[0]["title"] = title;
        }

        public bool TrayHintShown;
        public List<string> Games = new List<string>();   // свои игры (exe); CS2 и Dota 2 узнаются всегда
        public Dictionary<string, string> GameRules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // exe -> close / low / keep

        public Dictionary<string, Dictionary<string, string>> Profiles = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        public static Dictionary<string, string> ParseRules(Dictionary<string, object> raw)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (raw != null) foreach (var pair in raw)
            {
                string rule = pair.Value as string;
                if (pair.Key.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && (rule == "close" || rule == "low" || rule == "keep"))
                    result[pair.Key] = rule;
            }
            return result;
        }

        static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), App.DataName, "client.json"); }
        }

        /// До 2.2.1 версия не записывалась. Узнаём её по ключам, которые появились в 2.1.0 и 2.2.0; всё, что старше, считаем за 2.0.1.
        public static string VersionBefore(Dictionary<string, object> d)
        {
            return J.Get(d, "matchReport") != null ? "2.2.0" : J.Get(d, "autoUpdate") != null ? "2.1.0" : "2.0.1";
        }

        // The helper reads the persisted choice again after the UI exits. Malformed settings never count as permission.
        public static bool AllowsUpdate()
        {
            try
            {
                if (!File.Exists(FilePath)) return false;
                var d = J.Parse(File.ReadAllText(FilePath, Encoding.UTF8));
                return d != null && (!d.ContainsKey("autoUpdate") || J.B(d, "autoUpdate"));
            }
            catch { return false; }
        }

        public static Settings Load()
        {
            var s = new Settings();
            bool read = false;
            try
            {
                if (File.Exists(FilePath))
                {
                    var d = J.Parse(File.ReadAllText(FilePath, Encoding.UTF8));
                    s.Id = J.S(d, "id"); s.Nick = J.S(d, "nick"); s.Consent = J.B(d, "consent"); s.Asked = J.B(d, "asked");
                    // до 3.0 о статистике спрашивали в приветствии: ответившим второй вопрос не нужен
                    s.ConsentAsked = J.Get(d, "consentAsked") == null ? s.Asked : J.B(d, "consentAsked");
                    s.Useful = J.B(d, "useful"); s.AutostartAsked = J.B(d, "autostartAsked");
                    s.Concern = J.S(d, "concern"); s.RebootFor = J.N(d, "rebootFor");
                    s.Roll = J.S(d, "roll"); s.Tester = J.B(d, "tester"); s.Loop = J.O(d, "loop");
                    s.OverlayOn = J.B(d, "overlay");
                    if (J.Get(d, "overlayCorner") != null) s.OverlayCorner = Math.Max(0, Math.Min(3, (int)J.N(d, "overlayCorner")));
                    s.Changes = J.A(d, "changes").Take(30).ToList();
                    // до 2.1 была только галочка: у тех, кто уже пользуется программой, вид не меняем
                    string theme = J.S(d, "theme");
                    s.ThemeMode = theme == "light" || theme == "dark" || theme == "system" ? theme : J.B(d, "dark") ? "dark" : "light";
                    s.AutoUpdate = J.Get(d, "autoUpdate") == null || J.B(d, "autoUpdate");
                    s.Expert = J.B(d, "expert");
                    s.NotifyUpdates = J.Get(d, "notifyUpdates") == null || J.B(d, "notifyUpdates");
                    s.NotifiedVersion = J.S(d, "notifiedVersion");
                    s.GameModeOn = J.B(d, "gameMode");
                    s.MatchOn = J.B(d, "matchReport");
                    s.LastBuild = J.S(d, "lastBuild");
                    s.LastVersion = J.Get(d, "lastVersion") == null ? VersionBefore(d) : J.S(d, "lastVersion");
                    s.NoticeAgain = J.B(d, "noticeAgain");
                    s.NewsFrom = J.Get(d, "newsFrom") as string;
                    var watched = J.Get(d, "watched") as object[];
                    if (watched != null) s.Watched = watched.OfType<string>().Distinct().ToList();
                    if (J.Get(d, "memClean") != null) s.MemCleanOn = J.B(d, "memClean");
                    s.TrayHintShown = J.B(d, "trayHint");
                    var games = J.Get(d, "games") as object[];
                    if (games != null) foreach (var x in games) { string g = Convert.ToString(x).Trim().ToLowerInvariant(); if (g.EndsWith(".exe") && !s.Games.Contains(g)) s.Games.Add(g); }
                    s.GameRules = ParseRules(J.O(d, "gameRules"));
                    var profiles = J.O(d, "profiles");
                    if (profiles != null) foreach (var profile in profiles)
                        if (s.Games.Contains(profile.Key) || Pckit.GameRules.BuiltInGames.ContainsKey(profile.Key))
                            s.Profiles[profile.Key] = ParseRules(profile.Value as Dictionary<string, object>);
                    var seen = J.Get(d, "seenNews") as object[];
                    if (seen != null) foreach (var x in seen) { try { s.SeenNews.Add(Convert.ToInt32(x)); } catch { } }
                    read = d != null;
                }
            }
            catch { }
            if (string.IsNullOrEmpty(s.Id)) s.Id = Guid.NewGuid().ToString();
            // число должно быть одним и тем же у окна и у помощника обновления, поэтому сохраняем сразу
            if (s.Roll.Length == 0) { s.Roll = Guid.NewGuid().ToString("N"); if (read) s.Save(); }   // испорченный файл не перезаписываем: он не должен превратиться в согласие на обновления
            return s;
        }

        public bool Save()
        {
            string temp = null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, J.Write(new Dictionary<string, object> { { "id", Id }, { "nick", Nick }, { "consent", Consent }, { "asked", Asked }, { "consentAsked", ConsentAsked }, { "useful", Useful }, { "autostartAsked", AutostartAsked }, { "concern", Concern }, { "rebootFor", RebootFor }, { "roll", Roll }, { "tester", Tester }, { "loop", Loop }, { "seenNews", SeenNews.ToArray() }, { "overlay", OverlayOn }, { "overlayCorner", OverlayCorner },
                    { "changes", Changes }, { "dark", Dark }, { "theme", ThemeMode }, { "autoUpdate", AutoUpdate }, { "expert", Expert }, { "notifyUpdates", NotifyUpdates }, { "notifiedVersion", NotifiedVersion },
                    { "gameMode", GameModeOn }, { "matchReport", MatchOn }, { "watched", Watched.ToArray() }, { "lastBuild", LastBuild }, { "lastVersion", LastVersion }, { "newsFrom", NewsFrom }, { "noticeAgain", NoticeAgain }, { "memClean", MemCleanOn }, { "trayHint", TrayHintShown }, { "games", Games.ToArray() },
                    { "profiles", Profiles }, { "gameRules", GameRules.ToDictionary(kv => kv.Key, kv => (object)kv.Value) } }), new UTF8Encoding(false));
                if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
                else File.Move(temp, FilePath);
                return true;
            }
            catch { return false; }
            finally { if (temp != null) try { File.Delete(temp); } catch { } }
        }
    }

    public static class UpdateNotice
    {
        public static bool Newer(string current, string version)
        {
            Version installed, available;
            return Version.TryParse(current, out installed) && Version.TryParse(version, out available)
                && available > installed;
        }

        public static bool ShouldNotify(Settings settings, string version, bool hidden)
        {
            return hidden && settings.NotifyUpdates && Newer(App.Version, version)
                && !Newer(version, settings.NotifiedVersion) && version != settings.NotifiedVersion;
        }
    }

    public static class SettingResult
    {
        public static bool Confirmed(string cmd, bool succeeded, Dictionary<string, object> row, ref string message)
        {
            if (!succeeded) return false;
            if (row == null || J.S(row, "status").Length == 0)
                message = "Не удалось проверить состояние после операции.";
            else if (cmd == "apply" && J.S(row, "status") != "applied")
            {
                message = J.S(row, "checkDetail");
                if (message.Length == 0) message = "Часть изменений не подтверждена. Проверьте состояние после перезагрузки.";
            }
            else if (cmd == "undo" && J.B(row, "undoable"))
                message = "Часть изменений этой настройки ещё не вернули.";
            else return true;
            return false;
        }
    }

    /// Usage report to the owner's server - only with the user's consent.
    public static class Telemetry
    {
        public const string Base = "https://api.nolagi.dpdns.org";
        // прежний адрес: сервер мог выдать ссылку на скачивание с него (его ещё слушают копии 1.0.0)
        public const string OldBase = "https://158-101-202-7.sslip.io";
        public static string Key = "";

        // домен бесплатный: если он перестанет открываться, программа всё равно дойдёт до сервера по старому адресу
        static T WithFallback<T>(Func<string, T> call)
        {
            try { return call(Base); }
            catch (WebException) { return call(OldBase); }
        }
        public static Settings Cfg;
        public static Dictionary<string, object> Hw;

        public static void Send(string evt, IEnumerable<KeyValuePair<string, bool>> tweaks, Dictionary<string, object> scan = null)
        {
            if (Cfg == null || !Cfg.Consent || string.IsNullOrEmpty(Key)) return;
            var body = new Dictionary<string, object>
            {
                { "client_id", Cfg.Id }, { "nick", Cfg.Nick }, { "version", App.Version }, { "event", evt }, { "report_id", Guid.NewGuid().ToString("N") }
            };
            if (Hw != null)
                body["hw"] = new Dictionary<string, object> {
                    { "cpu", J.S(Hw, "cpu") }, { "gpu", J.S(Hw, "gpu") }, { "ram_gb", J.N(Hw, "ramGb") }, { "os", J.S(Hw, "os") } };
            if (tweaks != null)
                body["tweaks"] = tweaks.Select(t => (object)new Dictionary<string, object> { { "id", t.Key }, { "ok", t.Value } }).ToArray();
            if (scan != null) body["scan"] = scan;
            string json = J.Write(body);
            Task.Run(() => { try { WithFallback(b => Cfg.Consent ? Post(b + "/api/v1/report", json) : null); } catch { } });
        }

        sealed class NetworkClient : WebClient
        {
            protected override WebRequest GetWebRequest(Uri address)
            {
                WebRequest request = base.GetWebRequest(address);
                request.Timeout = 12000;
                var http = request as HttpWebRequest;
                if (http != null) { http.ReadWriteTimeout = 12000; http.AllowAutoRedirect = false; }
                return request;
            }
        }

        static WebClient Client()
        {
            if (App.Dev) throw new InvalidOperationException("В тестовой сборке сеть отключена.");
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var wc = new NetworkClient { Encoding = Encoding.UTF8 };
            wc.Headers["X-Pckit-Key"] = Key;
            wc.Headers[HttpRequestHeader.UserAgent] = "Nolagi/" + App.Version;
            return wc;
        }

        static string Post(string url, string json)
        {
            using (var wc = Client())
            {
                wc.Headers[HttpRequestHeader.ContentType] = "application/json; charset=utf-8";
                return wc.UploadString(url, json);
            }
        }

        public static string CleanError(string message)
        {
            var options = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
            message = System.Text.RegularExpressions.Regex.Replace(message,
                @"[a-z]:[\\/]+Users[\\/]+[^\\/\r\n""<>:]+", @"C:\Users\[user]", options);
            foreach (string name in new[] { Environment.UserName, Environment.MachineName })
                if (!string.IsNullOrEmpty(name))
                    message = System.Text.RegularExpressions.Regex.Replace(message,
                        @"(?<![\p{L}\d])" + System.Text.RegularExpressions.Regex.Escape(name) + @"(?![\p{L}\d])", "[local]", options);
            return message.Length > 1900 ? message.Substring(0, 1900) : message;
        }

        /// What went wrong on a user's PC: shows up in the panel's «Ошибки» tab. Only with consent.
        /// One request per operation (all failed items joined), so a bad run can't eat the server's rate limit.
        public static void Error(string where, string message)
        {
            if (!string.IsNullOrEmpty(message)) Log.Write(where, message);
            if (Cfg == null || !Cfg.Consent || string.IsNullOrEmpty(Key) || string.IsNullOrEmpty(message)) return;
            string json = J.Write(new Dictionary<string, object> {
                { "client_id", Cfg.Id }, { "version", App.Version }, { "where", where }, { "message", CleanError(message) } });
            Task.Run(() => { try { WithFallback(b => Cfg.Consent ? Post(b + "/api/v1/error", json) : null); } catch { } });
        }

        /// «Написать автору»: явное действие человека, поэтому без согласия на статистику. Постоянный номер установки не передаётся.
        public static Task Deliver(ReportDraft draft)
        {
            return Task.Run(() => draft.Send((path, body) => { string json = J.Write(body); return J.Parse(WithFallback(b => Post(b + path, json))); }));
        }

        /// Чем закончилась проверка ПК, одним словом без личных данных.
        public static string ScanReason(string problem)
        {
            string p = (problem ?? "").ToLowerInvariant();
            return p.Contains("останов") || p.Contains("врем") ? "timeout" : p.Contains("антивирус") || p.Contains("powershell") ? "powershell" : p.Contains("журнал") || p.Contains("истори") ? "journal" : "other";
        }

        /// Все копии не должны спрашивать сервер одновременно: сдвиг на случайное время.
        public static TimeSpan Spread(double maxSeconds)
        {
            var b = new byte[4];
            using (var r = RandomNumberGenerator.Create()) r.GetBytes(b);
            return TimeSpan.FromSeconds(new Uri(Base).IsLoopback ? 0 : maxSeconds * BitConverter.ToUInt32(b, 0) / uint.MaxValue);
        }

        /// New version + announcements. Sends only the version number.
        public static Task<Dictionary<string, object>> CheckUpdate()
        {
            if (App.Dev) return Task.FromResult<Dictionary<string, object>>(null);
            // Offline CI builds have no service key. The disposable update test uses its own loopback server.
            if (string.IsNullOrEmpty(Key) && !new Uri(Base).IsLoopback)
                return Task.FromResult<Dictionary<string, object>>(null);
            return Task.Run(() =>
            {
                try
                {
                    return WithFallback(b =>
                    {
                        using (var wc = Client())
                            return J.Parse(wc.DownloadString(b + "/api/v1/update?v=" + Uri.EscapeDataString(App.Version)));
                    });
                }
                catch { return null; }
            });
        }
    }

    /// Подпись обновлений. Закрытый ключ хранится у автора вне сервера и репозитория, поэтому даже взломанный сервер
    /// не сможет раздать чужой exe: программа проверит подпись открытым ключом и откажется его ставить.
    public static class UpdateSignature
    {
        public static string PublicKey = "<RSAKeyValue><Modulus>3ZTNGQn68CqeOceilAv3Fwo8G7AQk7Bw91NCPLZ60nnexp6cka3O3KgVJ/P+Ty8tcVxcCjRAytGIuDo2eDFv1CUizNjSRkipNM4UEVM57Uf1u9xncjB+HaiHAsh6L8FPQKFLfp5RGN104nh9EesopYL2TXtbD6sYV8SzHGlSymA68xfUzFZOVC/amMx3adGgtR3g234uQjO7Po1YUZ08F42IAvhbY8qK5PK1Q3UQKyUI0DaI/GGv5WioA6CAabvNRETbDqUqzDKCvOfmkQfaVgWAcY/g75PF6W9uUbt6XOstaJlmCMIreAssoQV+6KIM/akqMAtlh4oBj1Ao2Or0JV8WJHBJ2Npu6SY/QXZiodiwiyPFWK53EwX1Yd1lptCXYC9a08t0vEUAG0mSRmb98kkDbLbDkmyHNhAvRX5BYBxXrhDP1+AS6SE98gglDLHxNkQGYEF+X/tAPjqB97MLqlXLMJlcYfVOpSqgo2DK6tA46hS8icTycXa41O/VU9Ph</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

        /// Подписывается и номер версии: иначе старый подписанный файл можно было бы выдать за новую версию.
        public static byte[] Payload(string version, string sha256)
        {
            return Encoding.UTF8.GetBytes("nolagi-update|" + (version ?? "").Trim() + "|" + (sha256 ?? "").Trim().ToLowerInvariant());
        }

        public static bool Valid(string version, string sha256, string signature)
        {
            if (string.IsNullOrEmpty(signature)) return false;
            try
            {
                using (var rsa = new RSACryptoServiceProvider())
                {
                    rsa.PersistKeyInCsp = false;
                    rsa.FromXmlString(PublicKey);
                    return rsa.VerifyData(Payload(version, sha256), "SHA256", Convert.FromBase64String(signature));
                }
            }
            catch { return false; }
        }
    }

    /// Обновление: скачать, проверить подпись и SHA-256, поменять exe местами (без PowerShell и сторонних скриптов).
    /// Файл лежит в папке, куда пишут только администраторы, и хеш проверяется ещё раз прямо перед заменой.
    public static partial class Updater
    {
        public static Task<string> Download(Dictionary<string, object> release, Action<int> progress)
        {
            if (App.Dev) throw new InvalidOperationException("В тестовой сборке сеть отключена.");
            string url = J.S(release, "url"), sha256 = J.S(release, "sha256"), version = J.S(release, "version");
            if (url.StartsWith("/download/", StringComparison.Ordinal)) url = Telemetry.Base + url;   // относительная ссылка
            if (!(url.StartsWith(Telemetry.Base + "/download/", StringComparison.OrdinalIgnoreCase) ||
                  url.StartsWith(Telemetry.OldBase + "/download/", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("адрес обновления не с сервера Nolagi");
            if (!UpdateSignature.Valid(version, sha256, J.S(release, "sig")))
                throw new Exception("у обновления нет подписи автора. Скачайте новую версию с сайта nolagiapp.com");
            return Task.Run(() =>
            {
                string dir = Path.Combine(SafeDir.Base, "update");
                Directory.CreateDirectory(dir);
                string tmp = Path.Combine(dir, "Nolagi-update-" + Guid.NewGuid().ToString("N") + ".exe");
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.Timeout = 30000; req.ReadWriteTimeout = 30000; req.AllowAutoRedirect = false;
                    req.UserAgent = "Nolagi/" + App.Version;
                    using (var response = (HttpWebResponse)req.GetResponse())
                    using (var input = response.GetResponseStream())
                    using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        if (response.StatusCode != HttpStatusCode.OK) throw new IOException("Сервер не выдал файл.");
                        byte[] buffer = new byte[65536];
                        int count; long total = 0;
                        while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            total += count;
                            if (total > 64L * 1024 * 1024) throw new IOException("Файл больше допустимого размера.");
                            output.Write(buffer, 0, count);
                            if (progress != null && response.ContentLength > 0) progress((int)(total * 100 / response.ContentLength));
                        }
                    }
                    UpdateFiles.Verify(tmp, sha256);
                    return tmp;
                }
                catch { UpdateFiles.Discard(tmp); throw; }
            });
        }
    }

    public static class Logo
    {
        // N whose diagonal is a lightning bolt (120x120 design grid)
        public const string Data = "M32,92 L32,28 L66,60 L52,64 L88,92 L88,28";
    }
}
