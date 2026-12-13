using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Pckit
{
    public sealed class LoadSample
    {
        public long Tick;
        public double Cpu = -1, Gpu = -1, Temperature = -1, AvailableGb = -1;

        public static string Describe(FpsRun run, IEnumerable<LoadSample> samples)
        {
            if (run.Interrupted) return "";
            var data = samples.Where(x => x.Tick >= run.FirstTick && x.Tick <= run.LastTick).ToArray();
            if (data.Length < 5) return "";
            var lines = new List<string>();
            var metrics = new List<string>();
            var cpu = data.Where(x => x.Cpu >= 0).Select(x => x.Cpu).ToArray();
            var gpu = data.Where(x => x.Gpu >= 0).Select(x => x.Gpu).ToArray();
            var temps = data.Where(x => x.Temperature > 0).Select(x => x.Temperature).ToArray();
            var ram = data.Where(x => x.AvailableGb >= 0).Select(x => x.AvailableGb).ToArray();
            if (cpu.Length >= 5) metrics.Add("ЦП " + cpu.Average().ToString("0") + "% в среднем");
            if (gpu.Length >= 5) metrics.Add("GPU " + gpu.Average().ToString("0") + "% в среднем");
            if (temps.Length >= 5) metrics.Add("GPU до " + temps.Max().ToString("0") + " °C");
            if (ram.Length >= 5) metrics.Add("Доступно ОЗУ от " + ram.Min().ToString("0.0") + " ГБ");
            if (metrics.Count == 0) return "";
            lines.Add(string.Join("   ·   ", metrics));
            if (ram.Count(x => x < 1) >= 5)
                lines.Add("Несколько раз оставалось меньше 1 ГБ ОЗУ. Закройте ненужные приложения и повторите замер.");
            if (gpu.Length >= 5 && gpu.Count(x => x >= 95) >= gpu.Length * 0.7)
                lines.Add("GPU почти всё время загружен. Сравните тот же маршрут с меньшим разрешением рендера.");
            if (cpu.Length >= 5 && cpu.Count(x => x >= 90) >= cpu.Length * 0.7)
                lines.Add("Высокая общая загрузка ЦП. Повторите тест без фоновой записи и загрузок.");
            return string.Join("\n", lines);
        }
    }

    public static class RunHistory
    {
        public static bool Ready(FpsRun r)
        {
            return r != null && !r.Interrupted && !String.IsNullOrEmpty(r.Game) && !String.IsNullOrEmpty(r.Source)
                && r.Seconds >= 60 && !double.IsInfinity(r.Seconds) && r.Frames >= 1000 && r.Avg > 0 && !double.IsInfinity(r.Avg) && r.Low1 > 0 && !double.IsInfinity(r.Low1);
        }

        public static FpsRun Reference(FpsRun run, IEnumerable<FpsRun> older)
        {
            if (!Ready(run) || run.Baseline) return null;
            var candidates = older.Where(r => Ready(r) && SameScene(run, r) && r.At < run.At).OrderByDescending(r => r.At).ToList();
            var pinned = candidates.FirstOrDefault(r => r.Baseline);
            if (pinned != null) return SimilarLength(run, pinned) ? pinned : null;
            return candidates.FirstOrDefault(r => SimilarLength(run, r));
        }

        public static bool SameScene(FpsRun a, FpsRun b)
        {
            return String.Equals(a.Game, b.Game, StringComparison.OrdinalIgnoreCase) && a.Source == b.Source
                && String.Equals(a.Scene, b.Scene, StringComparison.OrdinalIgnoreCase);
        }

        public static bool SimilarLength(FpsRun a, FpsRun b)
        {
            return Math.Max(a.Seconds, b.Seconds) <= 1.25 * Math.Min(a.Seconds, b.Seconds);
        }

        public static string Summary(FpsRun run, FpsRun prev)
        {
            if (run.Interrupted) return "Запись прерывалась или достигла лимита. Повторите без переключения окон.";
            if (String.IsNullOrEmpty(run.Source)) return "Архивный замер без данных об источнике. Запишите новый исходный результат.";
            if (!Ready(run)) return "Для сравнения запишите хотя бы 60 секунд и 1 000 кадров без переключения окон.";
            if (run.Baseline) return "Исходный замер закреплён. Повторите маршрут после изменения одной настройки.";
            if (prev == null) return "Нет сопоставимой записи. Повторите ту же сцену с тем же источником и близкой длительностью (разница до 25%).";
            double avg = run.Avg / prev.Avg, low = run.Low1 / prev.Low1;
            if (low <= 0.95) return (avg >= 1.03 ? "Средний FPS вырос, но " : "") + "1% low снизился. Повторите сцену. Если просадка повторится, попробуйте откатить последнее изменение.";
            if (avg <= 0.97) return low >= 1.05 ? "1% low вырос, но средний FPS снизился. Повторите сцену." : "Средний FPS снизился. Проверьте результат ещё раз в той же сцене.";
            if (low >= 1.05) return "1% low вырос. Повторите замер, чтобы проверить, сохраняется ли разница.";
            if (avg >= 1.03) return "Средний FPS вырос. Разница в 1% low меньше 5%.";
            return "Разница небольшая. Средний FPS изменился менее чем на 3%, а 1% low — менее чем на 5%.";
        }

        public static List<FpsRun> Read(string path)
        {
            var list = new List<FpsRun>();
            if (!File.Exists(path)) return list;
            var d = J.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (!(J.Get(d, "runs") is object[])) throw new InvalidDataException();
            foreach (var r in J.A(d, "runs"))
            {
                DateTime at;
                if (!DateTime.TryParse(J.S(r, "at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out at)) throw new InvalidDataException();
                var settings = J.Get(r, "settings") as object[];
                list.Add(new FpsRun {
                    Scene = J.S(r, "scene"), Game = J.S(r, "game"), At = at, Seconds = J.N(r, "sec"), Avg = J.N(r, "avg"),
                    Low1 = J.N(r, "low1"), Low01 = J.N(r, "low01"), Frames = (int)J.N(r, "frames"),
                    LoadSummary = J.S(r, "loadSummary"),
                    MaxFrameMs = J.N(r, "maxMs"), LongIntervals = (int)J.N(r, "longIntervals"),
                    Interrupted = J.B(r, "interrupted"), Baseline = J.B(r, "baseline"), Source = J.S(r, "source"),
                    Settings = settings == null ? null : settings.OfType<string>().ToArray()
                });
            }
            return list;
        }

        public static void Save(string path, List<FpsRun> list)
        {
            // Keep at most 50 recent runs plus up to 20 older references.
            var rows = list.Take(50).Concat(list.Skip(50).Where(r => r.Baseline).Take(20)).Select(r => new {
                game = r.Game, scene = r.Scene, at = r.At.ToString("o", CultureInfo.InvariantCulture), sec = r.Seconds,
                avg = r.Avg, low1 = r.Low1, low01 = r.Low01, frames = r.Frames, maxMs = r.MaxFrameMs,
                loadSummary = r.LoadSummary, longIntervals = r.LongIntervals, interrupted = r.Interrupted, baseline = r.Baseline,
                source = r.Source, settings = r.Settings
            }).ToArray();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, J.Write(new { runs = rows }), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
