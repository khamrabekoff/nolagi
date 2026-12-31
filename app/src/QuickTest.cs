// Nolagi.exe - «Проверка одной кнопкой»: сам запускает карту «CS2 FPS Benchmark» до и после настроек и сравнивает. C# 5.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Pckit
{
    public sealed class BenchResult { public double Avg, Low1; }

    /// Ход проверки хранится в файле: между «до» и «после» компьютер обычно перезагружают.
    public sealed class QuickTestState
    {
        public string Stage = "";      // "" — не начата, before — есть замер «до», done — есть оба
        public DateTime At;
        public List<BenchResult> Before = new List<BenchResult>(), After = new List<BenchResult>();
        public List<string> SetBefore = new List<string>(), SetAfter = new List<string>();   // что было включено во время замеров

        public static string FilePath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), App.DataName, "quicktest.json"); } }

        public static QuickTestState Load(string path)
        {
            var s = new QuickTestState();
            try
            {
                if (!File.Exists(path)) return s;
                var d = J.Parse(File.ReadAllText(path, Encoding.UTF8));
                Func<string, List<BenchResult>> runs = k => J.A(d, k).Select(x => new BenchResult { Avg = J.N(x, "avg"), Low1 = J.N(x, "low1") }).ToList();
                Func<string, List<string>> ids = k => { var a = J.Get(d, k) as object[]; return a == null ? new List<string>() : a.OfType<string>().ToList(); };
                DateTime at;
                DateTime.TryParse(J.S(d, "at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out at);
                var r = new QuickTestState { Stage = J.S(d, "stage"), At = at, Before = runs("before"), After = runs("after"), SetBefore = ids("setBefore"), SetAfter = ids("setAfter") };
                bool whole = r.Stage == "before" ? r.Before.Count >= 2 : r.Stage == "done" && r.Before.Count >= 2 && r.After.Count >= 2;
                return whole ? r : s;
            }
            catch { return s; }
        }

        public void Save(string path)
        {
            Func<List<BenchResult>, object[]> runs = l => l.Select(x => (object)new Dictionary<string, object> { { "avg", x.Avg }, { "low1", x.Low1 } }).ToArray();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, J.Write(new Dictionary<string, object> { { "stage", Stage }, { "at", At.ToString("o", CultureInfo.InvariantCulture) }, { "before", runs(Before) }, { "after", runs(After) },
                { "setBefore", SetBefore.ToArray() }, { "setAfter", SetAfter.ToArray() } }), new UTF8Encoding(false));
        }
    }

    public sealed class QuickVerdict { public string State = "", Head = "", Text = ""; public double AvgPct, LowPct; }

    public static class QuickTest
    {
        public const string Map = "3240880604";
        public const int Runs = 3;                 // первый прогон — прогрев: шейдеры и карта ещё подгружаются, он всегда хуже
        static readonly Regex Line = new Regex(@"FPS\s*:?\s*Avg\s*[=:]\s*(?<avg>\d+(?:[.,]\d+)?)\s*,?\s*(?:P1|1%\s*low|1%)\s*[=:]\s*(?<p1>\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase);

        public static BenchResult Parse(string text)
        {
            var m = Line.Matches(text ?? "").Cast<Match>().LastOrDefault();
            if (m == null) return null;
            Func<string, double> n = g => double.Parse(m.Groups[g].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            return n("avg") > 0 && n("p1") > 0 ? new BenchResult { Avg = n("avg"), Low1 = n("p1") } : null;
        }

        /// Прогоны без прогревочного.
        public static List<BenchResult> Counted(List<BenchResult> runs) { return runs.Count > 1 ? runs.Skip(1).ToList() : runs; }

        public static QuickVerdict Compare(List<BenchResult> before, List<BenchResult> after)
        {
            var a = Counted(before); var b = Counted(after);
            var v = new QuickVerdict { AvgPct = (b.Average(x => x.Avg) / a.Average(x => x.Avg) - 1) * 100, LowPct = (b.Average(x => x.Low1) / a.Average(x => x.Low1) - 1) * 100 };
            // разница настоящая, только если худший прогон одной серии лучше лучшего прогона другой
            Func<Func<BenchResult, double>, double, int> side = (f, need) =>
            {
                double pct = (b.Average(f) / a.Average(f) - 1) * 100;
                if (pct >= need && b.Min(f) > a.Max(f)) return 1;
                if (pct <= -need && b.Max(f) < a.Min(f)) return -1;
                return 0;
            };
            int avg = side(x => x.Avg, 3), low = side(x => x.Low1, 5);
            Func<List<BenchResult>, bool> spread = runs =>
                runs.Max(x => x.Avg) > 1.08 * runs.Min(x => x.Avg) ||
                runs.Max(x => x.Low1) > 1.12 * runs.Min(x => x.Low1);
            if (spread(a) || spread(b) || (low == 0 && Math.Abs(v.LowPct) >= 5)
                || (avg == 0 && Math.Abs(v.AvgPct) >= 3))
            {
                v.State = "unstable"; v.Head = "Результат нестабилен, повторите замер";
                v.Text = "Разброс слишком велик или результаты перекрываются. Повторите на той же карте, закройте фоновые программы.";
            }
            else if (avg + low > 0 && avg >= 0 && low >= 0) { v.State = "better"; v.Head = "Стало лучше"; v.Text = "Все прогоны после настроек лучше, чем до них. В матчах разница может быть другой: там ещё игроки, дым и сервер."; }
            else if (avg + low < 0 && avg <= 0 && low <= 0) { v.State = "worse"; v.Head = "Стало хуже"; v.Text = "Все прогоны после настроек хуже, чем до них. Верните настройки и проверьте ещё раз."; }
            else if (avg != 0 && low != 0) { v.State = "mixed"; v.Head = "Результат спорный"; v.Text = "Один показатель вырос, другой упал. Для плавности важнее 1% low."; }
            else { v.State = "same"; v.Head = "Заметной разницы нет"; v.Text = "Разница меньше обычного разброса между прогонами. Так бывает, если ПК уже был хорошо настроен. Настройки могут помогать в другом: меньше фоновой работы и случайных окон."; }
            return v;
        }

        /// Новые строки консоли с позиции pos. Если игра начала файл заново, читаем с начала.
        public static string ReadNew(string file, ref long pos)
        {
            try
            {
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length < pos) pos = 0;
                    fs.Seek(pos, SeekOrigin.Begin);
                    // считаем в байтах: в консоли бывают ники не в UTF-8. За раз не больше 16 МБ
                    var buf = new byte[(int)Math.Min(16 << 20, fs.Length - pos)];
                    int got = 0, n;
                    while (got < buf.Length && (n = fs.Read(buf, got, buf.Length - got)) > 0) got += n;
                    int cut = got == 0 ? -1 : Array.LastIndexOf(buf, (byte)10, got - 1);
                    if (cut < 0) return "";                 // недописанную строку оставляем на следующий раз
                    pos += cut + 1;
                    return Encoding.UTF8.GetString(buf, 0, cut + 1);
                }
            }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }

        static bool Alive(string name) { var p = Process.GetProcessesByName(name); foreach (var x in p) x.Dispose(); return p.Length > 0; }
        public static bool GameOpen { get { return Alive("cs2"); } }

        public static string SteamExe()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    string exe = k == null ? "" : Convert.ToString(k.GetValue("SteamExe")).Replace('/', '\\');
                    return exe.Length > 0 && exe.IndexOf('"') < 0 && File.Exists(exe) ? exe : null;
                }
            }
            catch { return null; }
        }

        /// Один прогон: запустить карту, дождаться строки с результатом, попросить игру закрыться. Бросает исключение с понятным текстом.
        public static async Task<BenchResult> RunOnce(string steam, string log, Action<string> say, Func<bool> stopped)
        {
            long pos = File.Exists(log) ? new FileInfo(log).Length : 0;
            say("запускаю CS2");
            // с обычными правами: игра не должна получить права администратора от Nolagi
            Unelevated.Start("\"" + steam + "\" -applaunch 730 -condebug +map_workshop " + Map);
            var sw = Stopwatch.StartNew();
            while (!GameOpen)
            {
                if (stopped()) return null;
                if (sw.Elapsed.TotalMinutes > 4) throw new Exception("CS2 не запустилась за 4 минуты. Если Steam спрашивал разрешение на запуск с параметрами, согласитесь и начните снова.");
                await Task.Delay(1000);
            }
            say("идёт прогон, не трогайте мышь и клавиатуру");
            sw.Restart();
            BenchResult found = null;
            while (found == null)
            {
                if (stopped()) return null;
                if (!GameOpen) throw new Exception("CS2 закрылась раньше, чем карта показала результат.");
                if (sw.Elapsed.TotalMinutes > 10) throw new Exception("Карта не показала результат за 10 минут. Проверьте, что в Мастерской Steam есть подписка на «CS2 FPS Benchmark».");
                await Task.Delay(2000);
                found = Parse(ReadNew(log, ref pos));
            }
            say("закрываю CS2");
            await Task.Delay(1500);
            foreach (var p in Process.GetProcessesByName("cs2")) using (p) { try { p.CloseMainWindow(); } catch { } }
            sw.Restart();
            while (GameOpen)
            {
                if (stopped()) return found;
                if (sw.Elapsed.TotalSeconds > 20) say("закройте CS2 сами, чтобы продолжить");   // силой не завершаем
                await Task.Delay(1000);
            }
            await Task.Delay(8000);   // Steam отмечает выход из игры не сразу
            return found;
        }
    }

    public partial class MainWindow
    {
        bool quickRunning, quickStop;
        string quickText = "", quickError;
        TextBlock quickLabel;

        async void RunQuick(bool after)
        {
            if (quickRunning) return;
            var bench = J.O(fpsStatus, "bench");
            string log = J.S(bench, "log"), steam = QuickTest.SteamExe();
            if (steam == null || log.Length == 0) { Tell("Не найден Steam или CS2", "Запустите CS2 один раз через Steam и откройте вкладку снова."); return; }
            if (QuickTest.GameOpen) { Tell("Сначала закройте CS2", "Nolagi запустит игру сам."); return; }
            if (tracker != null && tracker.Recording) { Tell("Идёт запись замера", "Остановите её и начните проверку снова."); return; }
            if (!Ask(after ? "Замер после настроек" : "Замер до настроек",
                "Nolagi трижды запустит CS2 на карте «CS2 FPS Benchmark» и сам закроет игру. Это займёт около 10 минут, в это время ПК лучше не трогать.\n\nНужна подписка на карту в Мастерской Steam. Если Steam спросит, запустить ли игру с параметрами, согласитесь. Графику в игре между замерами не меняйте.",
                "Начать")) return;
            quickRunning = true; quickStop = false; quickError = null; MatchWatcher.Paused = true;
            RenderFpsIdle();
            var got = new List<BenchResult>();
            try
            {
                for (int i = 1; i <= QuickTest.Runs; i++)
                {
                    int n = i;
                    var r = await QuickTest.RunOnce(steam, log, t => { quickText = "Прогон " + n + " из " + QuickTest.Runs + ": " + t + "."; if (quickLabel != null) quickLabel.Text = quickText; }, () => quickStop || reallyExit);
                    if (r == null || quickStop) break;
                    got.Add(r);
                }
                if (got.Count == QuickTest.Runs)
                {
                    var on = items.Where(i => i.Applied).Select(i => i.Id).ToList();
                    var s = after ? QuickTestState.Load(QuickTestState.FilePath) : new QuickTestState();
                    if (after) { s.After = got; s.SetAfter = on; s.Stage = "done"; } else { s.Before = got; s.SetBefore = on; s.Stage = "before"; }
                    s.At = DateTime.Now;
                    s.Save(QuickTestState.FilePath);
                    try { TakeBench(J.O(await Bridge.Run("bench-check", null, null), "bench"), false); } catch { }   // те же прогоны — в общую историю
                }
            }
            catch (Exception ex) { quickError = ex.Message; Log.Write("quicktest", ex.Message); }
            finally { quickRunning = false; MatchWatcher.Paused = false; }
            if (reallyExit) return;
            ShowFromTray();
            navFps.IsChecked = true;
            if (FpsPageOpen) RenderFpsIdle();
        }

        Border QuickCard()
        {
            var s = QuickTestState.Load(QuickTestState.FilePath);
            var c = new StackPanel();
            c.Children.Add(T("Помогли ли настройки: проверка одной кнопкой", 16, "Txt", FontWeights.SemiBold));
            Action<string> say = text => { var t = T(text, 13.5, "Mut"); t.Margin = new Thickness(0, 5, 0, 0); c.Children.Add(t); };
            var row = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            Action<string, string, Action> put = (text, style, act) => { var b = Btn(text, style); b.Margin = new Thickness(0, 0, 8, 6); b.Click += (o, e) => act(); row.Children.Add(b); };
            Action reset = () =>
            {
                if (!Ask("Начать проверку заново?", "Сохранённые замеры этой проверки удалятся. Настройки Windows не изменятся.", "Начать заново")) return;
                try { File.Delete(QuickTestState.FilePath); } catch { }
                RenderFpsIdle();
            };
            if (quickError != null) { var n = Note(quickError, "Bad", "BadSoft"); n.Margin = new Thickness(0, 10, 0, 0); c.Children.Add(n); quickError = null; }

            quickLabel = null;
            if (quickRunning)
            {
                quickLabel = T(quickText.Length > 0 ? quickText : "Готовлюсь…", 14, "Acc", FontWeights.SemiBold); quickLabel.Margin = new Thickness(0, 8, 0, 0);
                c.Children.Add(quickLabel);
                say("Замер считается, только если пройдут все три прогона.");
                put("Остановить", "Btn", () => { quickStop = true; quickLabel.Text = "Останавливаю. CS2 можно закрыть."; });
            }
            else if (s.Stage == "before")
            {
                var b = QuickTest.Counted(s.Before);
                say("Шаг 1 готов: до настроек " + Math.Round(b.Average(x => x.Avg)) + " FPS, 1% low " + Math.Round(b.Average(x => x.Low1)) + " (" + When(s.At.ToString("s")) + ").");
                var rec = items.Where(CanSelectRecommendation).ToList();
                var changed = items.Where(i => i.Applied != s.SetBefore.Contains(i.Id)).ToList();
                if (changed.Count == 0)
                {
                    say(rec.Count > 0 ? "Шаг 2: примените рекомендации, перезагрузите ПК и вернитесь сюда." : "Шаг 2: включите настройки, которые хотите проверить, перезагрузите ПК и вернитесь сюда.");
                    if (rec.Count > 0) put("Посмотреть рекомендации", "Primary", ApplyRecommendations);
                    else put("Открыть «Настройки»", "Primary", () => navSet.IsChecked = true);
                }
                else
                {
                    say("Шаг 3: изменено настроек — " + changed.Count + ". Если ещё не перезагружали ПК, сделайте это, затем запустите второй замер.");
                    put("Замерить после настроек", "Primary", () => RunQuick(true));
                }
                put("Начать заново", "Btn", reset);
            }
            else if (s.Stage == "done")
            {
                var v = QuickTest.Compare(s.Before, s.After);
                var a = QuickTest.Counted(s.Before); var b = QuickTest.Counted(s.After);
                var h = T(v.Head, 20, v.State == "better" ? "Ok" : v.State == "worse" ? "Bad" : "Txt", FontWeights.SemiBold); h.Margin = new Thickness(0, 8, 0, 4);
                c.Children.Add(h);
                var nums = new WrapPanel();
                nums.Children.Add(Metric("Средний FPS", b.Average(x => x.Avg), a.Average(x => x.Avg)));
                nums.Children.Add(Metric("1% low", b.Average(x => x.Low1), a.Average(x => x.Low1)));
                c.Children.Add(nums);
                say("Было: " + Math.Round(a.Average(x => x.Avg)) + " FPS, 1% low " + Math.Round(a.Average(x => x.Low1)) + ". " + v.Text);
                var added = items.Where(i => s.SetAfter.Contains(i.Id) && !s.SetBefore.Contains(i.Id) && i.Undoable && i.Applied).ToList();
                if ((v.State == "worse" || v.State == "mixed") && added.Count > 0)
                    put("Вернуть настройки", "Danger", async () => { var chosen = ReviewChanges(added, true); if (chosen != null) await RunWithOverlay("Откатываю настройки", "undo", chosen.Select(i => i.Id).ToList()); });
                put("Проверить ещё раз", "Btn", reset);
            }
            else
            {
                say("Nolagi сам запустит карту «CS2 FPS Benchmark» до настроек и после них, сравнит и честно скажет, есть ли разница. Два захода примерно по 10 минут.");
                put("Начать", "Primary", () => RunQuick(false));
                put("Карта в Мастерской Steam", "Btn", () => Links.Open("https://steamcommunity.com/sharedfiles/filedetails/?id=" + QuickTest.Map));
            }
            c.Children.Add(row);
            var card = Card(c);
            card.Margin = new Thickness(0, 0, 0, 12);
            return card;
        }
    }
}
