// Nolagi.exe - «Разбор матча» без интерфейса: замечает игру, раз в секунду записывает нагрузку и связь,
// а после игры сопоставляет их с длинными кадрами. Ничего не меняет в Windows и никуда не отправляет. C# 5.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Pckit
{
    /// Все процессы одним системным вызовом (около 3 мс): процессор и файлы каждой программы, без открытия чужих процессов.
    public sealed class ProcessTable
    {
        public struct Row { public int Pid, Session; public string Name; public long Cpu100ns, IoBytes; }

        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int need);

        public static List<Row> Snapshot()
        {
            var rows = new List<Row>(400);
            if (IntPtr.Size != 8) return rows;   // смещения ниже — для 64-битной Windows
            int len = 1 << 20;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                IntPtr buf = Marshal.AllocHGlobal(len);
                try
                {
                    int need;
                    int st = NtQuerySystemInformation(5, buf, len, out need);   // SystemProcessInformation
                    if (st == unchecked((int)0xC0000004)) { len = Math.Max(len * 2, need + 65536); continue; }
                    if (st != 0) return rows;
                    long at = 0;
                    while (true)
                    {
                        IntPtr p = new IntPtr(buf.ToInt64() + at);
                        int bytes = (ushort)Marshal.ReadInt16(p, 56);
                        IntPtr name = Marshal.ReadIntPtr(p, 64);
                        rows.Add(new Row
                        {
                            Pid = (int)Marshal.ReadInt64(p, 80), Session = Marshal.ReadInt32(p, 100),
                            Name = bytes > 0 && name != IntPtr.Zero ? Marshal.PtrToStringUni(name, bytes / 2) : "",
                            Cpu100ns = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48),
                            IoBytes = Marshal.ReadInt64(p, 232) + Marshal.ReadInt64(p, 240)
                        });
                        int next = Marshal.ReadInt32(p, 0);
                        if (next == 0) break;
                        at += next;
                    }
                    return rows;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return rows;
        }
    }

    /// Что происходило на ПК за одну секунду игры.
    public sealed class MatchSample
    {
        public long Tick;
        public double Cpu = -1, GpuTemp = -1, AvailGb = -1;
        public long GpuReasons = -1;
        public Dictionary<string, double> CpuBy = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);    // программа -> % всего процессора
        public Dictionary<string, double> DiskBy = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);   // программа -> МБ/с
        public double RouterMs = double.NaN, NetMs = double.NaN;   // NaN — не измеряли, -1 — ответа нет
    }

    public sealed class MatchCause
    {
        public string Key = "", Text = "", Advice = "", Fix = "";
        public int Count;           // со сколькими фризами совпало
        public bool Constant;       // длилось большую часть игры: связь с отдельными фризами не проверить
    }

    public sealed class MatchReport
    {
        public string Game = "", NetState = "", NetText = "";
        public DateTime At;
        public double Seconds, Avg, Low1, LongestMs;
        public int Freezes, Unexplained;
        public double[] Fps = new double[0];      // средний FPS по отрезкам
        public double BinSeconds = 1;
        public double[] Marks = new double[0];    // секунды от начала, когда были фризы
        public List<MatchCause> Causes = new List<MatchCause>();

        public Dictionary<string, object> ToJson()
        {
            return new Dictionary<string, object> {
                { "game", Game }, { "at", At.ToString("o", CultureInfo.InvariantCulture) }, { "sec", Math.Round(Seconds, 1) }, { "avg", Math.Round(Avg, 1) }, { "low1", Math.Round(Low1, 1) },
                { "longest", Math.Round(LongestMs) }, { "freezes", Freezes }, { "unexplained", Unexplained }, { "netState", NetState }, { "netText", NetText },
                { "bin", BinSeconds }, { "fps", Fps.Select(x => (object)Math.Round(x)).ToArray() }, { "marks", Marks.Select(x => (object)Math.Round(x, 1)).ToArray() },
                { "causes", Causes.Select(c => (object)new Dictionary<string, object> { { "key", c.Key }, { "text", c.Text }, { "advice", c.Advice }, { "fix", c.Fix }, { "count", c.Count }, { "constant", c.Constant } }).ToArray() } };
        }

        public static MatchReport FromJson(Dictionary<string, object> d)
        {
            Func<string, double[]> nums = k => { var a = J.Get(d, k) as object[]; return a == null ? new double[0] : a.Select(x => Convert.ToDouble(x, CultureInfo.InvariantCulture)).ToArray(); };
            DateTime at;
            DateTime.TryParse(J.S(d, "at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out at);
            return new MatchReport {
                Game = J.S(d, "game"), At = at, Seconds = J.N(d, "sec"), Avg = J.N(d, "avg"), Low1 = J.N(d, "low1"), LongestMs = J.N(d, "longest"),
                Freezes = (int)J.N(d, "freezes"), Unexplained = (int)J.N(d, "unexplained"), NetState = J.S(d, "netState"), NetText = J.S(d, "netText"),
                BinSeconds = Math.Max(1, J.N(d, "bin")), Fps = nums("fps"), Marks = nums("marks"),
                Causes = J.A(d, "causes").Select(c => new MatchCause { Key = J.S(c, "key"), Text = J.S(c, "text"), Advice = J.S(c, "advice"), Fix = J.S(c, "fix"), Count = (int)J.N(c, "count"), Constant = J.B(c, "constant") }).ToList() };
        }
    }

    public static class MatchAnalyzer
    {
        public const double FreezeMs = 50, PauseMs = 2000, MinSeconds = 120;

        sealed class Freeze { public long From, To; public double Ms; }

        /// focus: моменты, когда игра становилась активным окном (true) или переставала им быть (false).
        /// null — игры было слишком мало, разбирать нечего.
        public static MatchReport Analyze(string game, long[] ticks, long freq, IList<KeyValuePair<long, bool>> focus, IList<MatchSample> samples, int cpuThreads)
        {
            if (ticks == null || ticks.Length < 2000) return null;
            double toMs = 1000.0 / freq;
            // промежутки, когда игра не на экране, с запасом: переключение окна замечаем с точностью до секунды
            long pad = (long)(1.5 * freq);
            var away = new List<KeyValuePair<long, long>>();
            long? off = null;
            foreach (var f in focus)
            {
                if (!f.Value && off == null) off = f.Key;
                else if (f.Value && off != null) { away.Add(new KeyValuePair<long, long>(off.Value - pad, f.Key + pad)); off = null; }
            }
            if (off != null) away.Add(new KeyValuePair<long, long>(off.Value - pad, long.MaxValue));

            long t0 = ticks[0], quiet = t0 + 20 * freq;   // запуск и загрузка меню — не игра
            var kept = new List<double>(ticks.Length);
            var freezes = new List<Freeze>();
            var pauses = new List<long>();
            var window = new double[100];                 // последние кадры: обычное время кадра здесь и сейчас
            int seen = 0, a = 0;
            double usual = 0, playedMs = 0;
            var bins = new Dictionary<int, double[]>();
            long prev = ticks[0];
            for (int i = 1; i < ticks.Length; i++)
            {
                double ms = (ticks[i] - prev) * toMs;
                if (ms < 0.2) continue;                   // дубль того же кадра
                long from = prev, to = ticks[i];
                prev = to;
                while (a < away.Count && away[a].Value < from) a++;
                if (a < away.Count && away[a].Key < to) continue;
                if (ms > PauseMs) { pauses.Add(from); pauses.Add(to); continue; }   // загрузка карты, а не фриз
                kept.Add(ms); playedMs += ms;
                int sec = (int)((from - t0) / freq);
                double[] b;
                if (!bins.TryGetValue(sec, out b)) bins[sec] = b = new double[2];
                b[0]++; b[1] += ms;
                if (seen >= window.Length && seen % 25 == 0) { var s = (double[])window.Clone(); Array.Sort(s); usual = s[s.Length / 2]; }
                window[seen++ % window.Length] = ms;
                if (usual > 0 && ms >= FreezeMs && ms >= usual * 3 && from > quiet)
                {
                    var last = freezes.Count > 0 ? freezes[freezes.Count - 1] : null;
                    if (last != null && from - last.To < freq) { last.To = to; last.Ms = Math.Max(last.Ms, ms); }
                    else freezes.Add(new Freeze { From = from, To = to, Ms = ms });
                }
            }
            if (kept.Count < 2000 || playedMs < MinSeconds * 1000) return null;
            // рядом с загрузкой карты рывки обычны и ни о чём не говорят
            freezes.RemoveAll(f => pauses.Any(p => Math.Abs(p - f.From) < 10 * freq));

            var r = new MatchReport { Game = game, At = DateTime.Now, Seconds = playedMs / 1000, Avg = kept.Count * 1000 / playedMs, Freezes = freezes.Count };
            kept.Sort();
            double p99 = kept[Math.Min(kept.Count - 1, (int)Math.Ceiling(kept.Count * 0.99) - 1)];
            r.Low1 = Math.Min(r.Avg, 1000 / p99);
            r.LongestMs = freezes.Count > 0 ? freezes.Max(f => f.Ms) : 0;
            r.Marks = freezes.Select(f => (f.From - t0) / (double)freq).ToArray();
            int total = bins.Keys.Max() + 1;
            r.BinSeconds = Math.Max(1, (int)Math.Ceiling(total / 240.0));
            r.Fps = Enumerable.Range(0, (int)Math.Ceiling(total / r.BinSeconds)).Select(n =>
            {
                double c = 0, m = 0; double[] b;
                for (int s = 0; s < (int)r.BinSeconds; s++) if (bins.TryGetValue(n * (int)r.BinSeconds + s, out b)) { c += b[0]; m += b[1]; }
                return m > 0 ? c * 1000 / m : 0;
            }).ToArray();

            var inGame = samples.Where(s => s.Tick >= t0 && s.Tick <= prev && !away.Any(w => s.Tick >= w.Key && s.Tick <= w.Value)).OrderBy(s => s.Tick).ToList();
            Explain(r, freezes, inGame, freq, cpuThreads);
            Network(r, inGame);
            return r;
        }

        static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "msmpeng", "Защитник Windows" }, { "searchindexer", "Поиск Windows" }, { "searchprotocolhost", "Поиск Windows" }, { "tiworker", "Обновление Windows" }, { "trustedinstaller", "Обновление Windows" },
            { "mousocoreworker", "Обновление Windows" }, { "compattelrunner", "Телеметрия Windows" }, { "svchost", "Службы Windows" }, { "system", "Ядро Windows и драйверы" }, { "dwm", "Рабочий стол Windows" },
            { "chrome", "Chrome" }, { "msedge", "Edge" }, { "firefox", "Firefox" }, { "browser", "Яндекс Браузер" }, { "opera", "Opera" }, { "discord", "Discord" }, { "steam", "Steam" }, { "steamwebhelper", "Steam" },
            { "fossilize_replay", "Steam: подготовка шейдеров" }, { "onedrive", "OneDrive" }, { "obs64", "OBS" }, { "telegram", "Telegram" }, { "spotify", "Spotify" }, { "qbittorrent", "qBittorrent" },
            { "epicgameslauncher", "Epic Games" }, { "nolagi", "Nolagi" }
        };
        static readonly HashSet<string> WindowsOwn = new HashSet<string> { "Защитник Windows", "Поиск Windows", "Обновление Windows", "Телеметрия Windows", "Службы Windows", "Ядро Windows и драйверы", "Рабочий стол Windows" };

        public static string Friendly(string exe)
        {
            string n = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe.Substring(0, exe.Length - 4) : exe, f;
            return Names.TryGetValue(n, out f) ? f : n;
        }

        static string ProgramAdvice(string name)
        {
            if (name == "Защитник Windows") return "Проверка файлов обычно идёт сама и заканчивается. Не выключайте Защитник, просто не ставьте большие загрузки во время игры.";
            if (name == "Обновление Windows") return "Дайте обновлению закончиться до игры и перезагрузите ПК.";
            if (name == "Steam: подготовка шейдеров") return "Steam готовит шейдеры в фоне. Подождите, пока он закончит, и запускайте игру после этого.";
            if (name == "Ядро Windows и драйверы") return "Чаще всего это драйвер сети, звука или видеокарты. Обновите их.";
            if (WindowsOwn.Contains(name)) return "Это часть Windows. Если повторяется каждую игру, перезагрузите ПК и посмотрите «Компьютер», «Проверка».";
            if (name == "Nolagi") return "Пожалуйста, напишите автору: программа не должна мешать игре.";
            return "Закройте программу перед игрой или поручите это игровому режиму.";
        }

        static void Explain(MatchReport r, List<Freeze> freezes, List<MatchSample> samples, long freq, int threads)
        {
            if (samples.Count < 30) { r.Unexplained = freezes.Count; return; }
            // «заметно занимает процессор» — примерно одно ядро целиком
            double loud = Math.Max(6, 80.0 / Math.Max(1, threads));
            Func<MatchSample, IEnumerable<string>> flags = s =>
            {
                var f = new List<string>();
                f.AddRange(s.CpuBy.Where(x => x.Value >= loud).Select(x => "cpu:" + x.Key));
                f.AddRange(s.DiskBy.Where(x => x.Value >= 40).Select(x => "disk:" + x.Key));
                if (s.GpuReasons > 0 && (s.GpuReasons & 0x60) != 0) f.Add("heat");
                if (s.GpuReasons > 0 && (s.GpuReasons & 0x88) != 0) f.Add("power");
                if (s.AvailGb >= 0 && s.AvailGb < 0.7) f.Add("ram");
                if (s.Cpu >= 95) f.Add("full");
                return f;
            };
            var marked = samples.Select(s => new KeyValuePair<long, HashSet<string>>(s.Tick, new HashSet<string>(flags(s)))).ToList();
            var share = marked.SelectMany(m => m.Value).GroupBy(k => k).ToDictionary(g => g.Key, g => g.Count() / (double)marked.Count);
            // отсчёт в момент t описывает предыдущую секунду, поэтому берём отсчёты от начала фриза и ещё секунду после
            var near = freezes.Select(f => new HashSet<string>(marked.Where(m => m.Key >= f.From && m.Key <= f.To + (long)(1.2 * freq)).SelectMany(m => m.Value))).ToList();

            var picked = new HashSet<string>();
            foreach (var kv in share.OrderByDescending(x => near.Count(n => n.Contains(x.Key))))
            {
                int hits = near.Count(n => n.Contains(kv.Key));
                bool constant = kv.Value >= 0.5;
                // совпадение считаем причиной-кандидатом, только если во время фризов оно встречается заметно чаще, чем в остальной игре
                bool linked = !constant && hits >= 2 && hits / (double)freezes.Count >= kv.Value * 2;
                if (!linked && !constant) continue;
                if (constant && kv.Key == "full" && share.Any(x => x.Key.StartsWith("cpu:") && x.Value >= 0.5)) continue;
                var c = Describe(kv.Key);
                c.Count = hits; c.Constant = constant;
                r.Causes.Add(c);
                if (linked) picked.Add(kv.Key);
            }
            r.Causes = r.Causes.OrderBy(c => c.Constant).ThenByDescending(c => c.Count).Take(5).ToList();
            r.Unexplained = near.Count(n => !n.Overlaps(picked));
        }

        static MatchCause Describe(string key)
        {
            var c = new MatchCause { Key = key };
            if (key.StartsWith("cpu:") || key.StartsWith("disk:"))
            {
                string name = key.Substring(key.IndexOf(':') + 1);
                c.Text = key[0] == 'c' ? "Процессор занимала программа: " + name : "Диск и файлы нагружала программа: " + name;
                c.Advice = ProgramAdvice(name);
                c.Fix = WindowsOwn.Contains(name) || name == "Nolagi" || name.StartsWith("Steam", StringComparison.Ordinal) ? "" : "gamemode";
            }
            else if (key == "heat") { c.Text = "Видеокарта снижала частоту из-за нагрева"; c.Advice = "Почистите от пыли видеокарту и корпус, проверьте, крутятся ли вентиляторы."; c.Fix = "monitor"; }
            else if (key == "power") { c.Text = "Видеокарта аварийно снижала частоту"; c.Advice = "Обычно это перегрев или слабое питание. Проверьте кабель питания видеокарты и блок питания."; c.Fix = "monitor"; }
            else if (key == "ram") { c.Text = "Заканчивалась оперативная память"; c.Advice = "Закройте лишнее перед игрой: браузер, лаунчеры. Посмотрите, что стартует вместе с Windows."; c.Fix = "startup"; }
            else { c.Text = "Процессор был загружен полностью"; c.Advice = "Закройте фоновые программы и ограничьте FPS в игре на 5–10% ниже обычного."; c.Fix = "gamemode"; }
            return c;
        }

        static void Network(MatchReport r, List<MatchSample> samples)
        {
            var router = samples.Where(s => !double.IsNaN(s.RouterMs)).Select(s => s.RouterMs).ToList();
            var net = samples.Where(s => !double.IsNaN(s.NetMs)).Select(s => s.NetMs).ToList();
            bool routerAnswers = router.Count(x => x >= 0) >= router.Count * 0.5 && router.Count >= 60;
            bool netAnswers = net.Count(x => x >= 0) >= net.Count * 0.5 && net.Count >= 60;
            Func<List<double>, double> loss = l => 100.0 * l.Count(x => x < 0) / l.Count;
            Func<List<double>, double> median = l => { var s = l.Where(x => x >= 0).OrderBy(x => x).ToList(); return s[s.Count / 2]; };
            Func<List<double>, double, double> spikes = (l, over) => 100.0 * l.Count(x => x >= over) / l.Count;
            Func<double, string> pct = x => x.ToString(x < 10 ? "0.#" : "0", CultureInfo.GetCultureInfo("ru-RU")) + "%";
            if (routerAnswers && (loss(router) >= 1 || spikes(router, 30) >= 2))
            {
                r.NetState = "home";
                r.NetText = "Связь рвётся дома, между ПК и роутером: потеряно " + pct(loss(router)) + ", медленных ответов " + pct(spikes(router, 30)) + ". Подключитесь кабелем или пересядьте ближе к роутеру.";
            }
            else if (netAnswers && (loss(net) >= 1 || spikes(net, median(net) + 50) >= 2))
            {
                r.NetState = "provider";
                r.NetText = "Интернет был нестабилен: потеряно " + pct(loss(net)) + ", скачков пинга " + pct(spikes(net, median(net) + 50)) + ". "
                    + (routerAnswers ? "До роутера всё хорошо, проблема у провайдера или дальше." : "Роутер не отвечает на проверку, поэтому дома или у провайдера — не видно.");
            }
            else if (netAnswers)
            {
                r.NetState = "ok";
                r.NetText = "Интернет был в порядке: обычный ответ " + Math.Round(median(net)) + " мс, потеряно " + pct(loss(net)) + ". Это проверка вашей связи, а не сервера игры.";
            }
            else { r.NetState = "unknown"; r.NetText = "Связь проверить не удалось: сеть не отвечает на пинг. На игру это не влияет."; }
        }
    }

    public static class MatchStore
    {
        public static string FilePath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), App.DataName, "matches.json"); } }

        public static List<MatchReport> Read(string path)
        {
            try { return File.Exists(path) ? J.A(J.Parse(File.ReadAllText(path, Encoding.UTF8)), "matches").Select(MatchReport.FromJson).ToList() : new List<MatchReport>(); }
            catch { return new List<MatchReport>(); }
        }

        public static void Add(string path, MatchReport r)
        {
            var list = Read(path);
            list.Insert(0, r);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".tmp";
            File.WriteAllText(temp, J.Write(new Dictionary<string, object> { { "matches", list.Take(20).Select(x => (object)x.ToJson()).ToArray() } }), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
    }

    /// Ждёт игру и записывает её. Работает в своём потоке с пониженным приоритетом.
    public sealed class MatchWatcher : IDisposable
    {
        readonly Func<HashSet<string>> games;      // exe игр
        readonly Action<MatchReport> done;
        readonly Action changed;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        Thread thread;
        static readonly int MySession = Process.GetCurrentProcess().SessionId;

        public volatile string Status = "Ждёт запуска игры.";
        public volatile bool InGame;
        public static volatile bool Paused;   // идёт «Проверка одной кнопкой»: это не игра человека

        public MatchWatcher(Func<HashSet<string>> games, Action<MatchReport> done, Action changed) { this.games = games; this.done = done; this.changed = changed; }

        public void Start()
        {
            if (thread != null) return;
            thread = new Thread(Loop) { IsBackground = true, Name = "NolagiMatch", Priority = ThreadPriority.BelowNormal };
            thread.Start();
        }

        void Set(string status, bool inGame)
        {
            if (Status == status && InGame == inGame) return;
            Status = status; InGame = inGame;
            changed();
        }

        void Loop()
        {
            int skipPid = 0;   // игра, которую записать не вышло: не пробуем её снова каждые пять секунд
            while (!stop.WaitOne(5000))
            {
                try
                {
                    if (Paused) continue;
                    var g = games();
                    var row = ProcessTable.Snapshot().FirstOrDefault(p => p.Session == MySession && g.Contains(p.Name));
                    if (row.Name == null || row.Pid == skipPid) continue;
                    skipPid = row.Pid;
                    Record(row.Pid, row.Name);
                }
                catch (Exception ex) { Telemetry.Error("match", ex.GetType().Name + ": " + ex.Message); Set("Ждёт запуска игры.", false); }
            }
        }

        void Record(int pid, string exe)
        {
            string title;
            if (!GameRules.BuiltInGames.TryGetValue(exe, out title)) title = Path.GetFileNameWithoutExtension(exe);
            var samples = new List<MatchSample>();
            long[] ticks; List<KeyValuePair<long, bool>> focus;
            using (var tracker = new FrameTracker())
            using (var net = new NetProbe())
            {
                if (!tracker.Start()) { Set("Не удалось записать игру: " + tracker.LastError, false); return; }
                Set("Идёт запись: " + title + ".", true);
                tracker.BeginRecording(Path.GetFileNameWithoutExtension(exe));
                var last = new Dictionary<int, ProcessTable.Row>();
                long lastAt = 0;
                bool alive = true;
                while (alive && !stop.WaitOne(1000))
                {
                    tracker.FollowForeground();
                    var rows = ProcessTable.Snapshot();
                    alive = rows.Any(p => p.Pid == pid && string.Equals(p.Name, exe, StringComparison.OrdinalIgnoreCase));
                    long now = Stopwatch.GetTimestamp();
                    if (alive && lastAt != 0 && samples.Count < 36000) samples.Add(Take(rows, last, now, (now - lastAt) / (double)Stopwatch.Frequency, pid, net));
                    last = rows.ToDictionary(p => p.Pid);
                    lastAt = now;
                }
                tracker.EndRaw(out ticks, out focus);
            }
            Set("Ждёт запуска игры.", false);
            if (stop.WaitOne(0)) return;   // Nolagi закрывают посреди игры
            var report = MatchAnalyzer.Analyze(title, ticks, Stopwatch.Frequency, focus, samples, Environment.ProcessorCount);
            if (report == null) return;
            MatchStore.Add(MatchStore.FilePath, report);
            done(report);
        }

        static MatchSample Take(List<ProcessTable.Row> rows, Dictionary<int, ProcessTable.Row> last, long now, double secs, int gamePid, NetProbe net)
        {
            var s = new MatchSample { Tick = now, AvailGb = LiveMonitor.AvailableGb() };
            double all = secs * 1e7 * Environment.ProcessorCount, busy = 0;
            foreach (var p in rows)
            {
                ProcessTable.Row was;
                if (p.Pid == 0 || !last.TryGetValue(p.Pid, out was) || was.Name != p.Name) continue;
                double cpu = Math.Max(0, (p.Cpu100ns - was.Cpu100ns) / all * 100), mb = Math.Max(0, (p.IoBytes - was.IoBytes) / 1048576.0 / secs);
                busy += cpu;
                if (p.Pid == gamePid) continue;
                string name = MatchAnalyzer.Friendly(p.Name);
                double v;
                if (cpu >= 0.5) { s.CpuBy.TryGetValue(name, out v); s.CpuBy[name] = v + cpu; }
                if (mb >= 5) { s.DiskBy.TryGetValue(name, out v); s.DiskBy[name] = v + mb; }
            }
            s.Cpu = Math.Min(100, busy);
            var gpu = new MonSample();
            if (Nvml.Read(gpu)) { s.GpuTemp = gpu.GpuTemp; s.GpuReasons = gpu.GpuReasons; }
            net.Read(s);
            return s;
        }

        public void Dispose()
        {
            stop.Set();
            if (thread != null) thread.Join(4000);   // ETW-сессия не должна остаться после выхода
            thread = null;
        }
    }

    /// Раз в секунду пинг до роутера и до Cloudflare/Google: видно, где рвётся связь. Содержимого в пакетах нет.
    public sealed class NetProbe : IDisposable
    {
        static readonly IPAddress[] Outside = { IPAddress.Parse("1.1.1.1"), IPAddress.Parse("8.8.8.8") };
        readonly IPAddress router;
        IPAddress outside = Outside[0];
        int misses;
        bool answered;
        Task<double> r, n;

        public NetProbe()
        {
            try
            {
                router = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(i => i.OperationalStatus == OperationalStatus.Up && i.NetworkInterfaceType != NetworkInterfaceType.Loopback && i.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                    .SelectMany(i => i.GetIPProperties().GatewayAddresses).Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            }
            catch { }
        }

        static async Task<double> One(IPAddress a)
        {
            try { using (var p = new Ping()) { var x = await p.SendPingAsync(a, 900).ConfigureAwait(false); return x.Status == IPStatus.Success ? x.RoundtripTime : -1; } }
            catch { return -1; }
        }

        /// Забирает ответ на прошлый запрос и отправляет новый: ожидание сети не задерживает запись.
        public void Read(MatchSample s)
        {
            if (r != null && r.IsCompleted) { s.RouterMs = r.Result; r = null; }
            if (n != null && n.IsCompleted)
            {
                s.NetMs = n.Result; n = null;
                if (s.NetMs >= 0) { answered = true; misses = 0; }
                else if (!answered && ++misses == 5) { outside = outside == Outside[0] ? Outside[1] : Outside[0]; misses = 0; s.NetMs = double.NaN; }
                else if (!answered) s.NetMs = double.NaN;   // адрес может быть закрыт провайдером: это не потери
            }
            if (r == null && router != null) r = One(router);
            if (n == null) n = One(outside);
        }

        public void Dispose() { }
    }
}
