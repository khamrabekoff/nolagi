using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Pckit
{
    public sealed class SeriesAnalysis
    {
        public FpsRun Latest;
        public List<FpsRun> Current = new List<FpsRun>(), Previous = new List<FpsRun>();
        public double Avg, Low, Pauses, AvgChange, LowChange;
        public bool Compared, Regression, Unstable;
        public string Advice;
        public string[] Added = new string[0], Removed = new string[0];

        static double Median(IEnumerable<double> values)
        {
            var sorted = values.OrderBy(v => v).ToArray();
            return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
        }

        static bool Scattered(List<FpsRun> runs)
        {
            var low = Median(runs.Select(r => r.Low1));
            var avg = Median(runs.Select(r => r.Avg));
            return runs.Max(r => r.Low1) - runs.Min(r => r.Low1) > low * 0.10
                || runs.Max(r => r.Avg) - runs.Min(r => r.Avg) > avg * 0.06;
        }

        public static SeriesAnalysis Analyze(FpsRun latest, IEnumerable<FpsRun> history)
        {
            var result = new SeriesAnalysis { Latest = latest };
            if (!RunHistory.Ready(latest) || latest.Settings == null)
            {
                result.Advice = "Нужна непрерывная запись от 60 секунд и 1 000 кадров с известными настройками.";
                return result;
            }
            var active = new HashSet<string>(latest.Settings);
            HashSet<string> previous = null;
            double min = latest.Seconds, max = min;
            var times = new HashSet<DateTime>();
            // Compare adjacent configurations only. Never pool an earlier A with a later A after B.
            foreach (var r in new[] { latest }.Concat(history.Where(x => x.At < latest.At).OrderByDescending(x => x.At)))
            {
                if (!RunHistory.SameScene(latest, r) || !times.Add(r.At)) continue;
                if (r.Settings == null) break;
                if (previous == null && !active.SetEquals(r.Settings)) previous = new HashSet<string>(r.Settings);
                if (previous != null && !previous.SetEquals(r.Settings)) break;
                if (!RunHistory.Ready(r)) continue;
                var group = previous == null ? result.Current : result.Previous;
                if (group.Count == 5) continue;
                if (Math.Max(max, r.Seconds) > 1.25 * Math.Min(min, r.Seconds)) continue;
                min = Math.Min(min, r.Seconds); max = Math.Max(max, r.Seconds);
                group.Add(r);
            }
            result.Avg = Median(result.Current.Select(r => r.Avg));
            result.Low = Median(result.Current.Select(r => r.Low1));
            result.Pauses = Median(result.Current.Select(r => 60.0 * r.LongIntervals / r.Seconds));
            if (previous != null)
            {
                result.Added = active.Except(previous).ToArray();
                result.Removed = previous.Except(active).ToArray();
            }
            if (result.Current.Count < 3 || result.Previous.Count < 3)
            {
                result.Advice = result.Current.Count < 3
                    ? "Повторите ту же сцену без изменения настроек. До трёх записей осталось " + (3 - result.Current.Count) + "."
                    : "Серия готова. Для сравнения нужны три записи с другой конфигурацией. Меняйте по одной настройке.";
                return result;
            }
            result.Compared = true;
            result.AvgChange = 100 * (result.Avg / Median(result.Previous.Select(r => r.Avg)) - 1);
            result.LowChange = 100 * (result.Low / Median(result.Previous.Select(r => r.Low1)) - 1);
            result.Unstable = Scattered(result.Current) || Scattered(result.Previous);
            result.Regression = !result.Unstable && (result.LowChange <= -5 || result.AvgChange <= -3);
            if (result.Unstable) result.Advice = "Большой разброс внутри серии. Проверьте маршрут, прогрев игры и фоновые задачи. Вывод об эффекте пока ненадёжен.";
            else if (result.Regression) result.Advice = result.LowChange <= -5
                ? "Медиана 1% low снизилась. Проверьте плавность после возврата одной изменённой настройки."
                : "Средний FPS снизился. Повторите тест с прежними настройками.";
            else if (result.LowChange >= 5 || result.AvgChange >= 3) result.Advice = "В новой серии показатели выше. Повторите маршрут для подтверждения.";
            else result.Advice = "Изменения меньше ориентировочных порогов 3% для FPS и 5% для 1% low.";
            return result;
        }

        public string Metrics()
        {
            if (Current.Count == 0) return "";
            return "Медианы  ·  " + Avg.ToString("0.0") + " FPS   ·   1% low " + Low.ToString("0.0")
                + "   ·   Интервалы от 50 мс за минуту  " + Pauses.ToString("0.0");
        }

        public string Delta()
        {
            return Compared ? "К прежней серии   ·   FPS " + AvgChange.ToString("+0.0;-0.0;0.0") + "%   ·   1% low " + LowChange.ToString("+0.0;-0.0;0.0") + "%" : "";
        }
    }

    public partial class MainWindow
    {
        Border AnalysisCard(List<FpsRun> runs)
        {
            var body = new StackPanel();
            body.Children.Add(T("Сравнение серий", 16, "Txt", FontWeights.SemiBold));
            var tabs = new WrapPanel { Margin = new Thickness(0, 8, 0, 6) };
            var detail = new StackPanel();
            body.Children.Add(tabs); body.Children.Add(detail);
            var choices = new List<FpsRun>();
            foreach (var run in runs.OrderByDescending(r => r.At))
            {
                if (!RunHistory.Ready(run) || run.Settings == null || choices.Any(r => RunHistory.SameScene(run, r))) continue;
                choices.Add(run);
                var button = Btn(run.Game + " · " + (run.Scene.Length > 0 ? run.Scene + " · " : "") + run.Source);
                button.Margin = new Thickness(0, 0, 5, 5);
                button.Click += (s, e) =>
                {
                    foreach (Button b in tabs.Children) b.Style = St(b == button ? "Primary" : "Btn");
                    var a = SeriesAnalysis.Analyze(run, runs);
                    detail.Children.Clear();
                    detail.Children.Add(T("Записей сейчас · " + a.Current.Count + "     В предыдущей серии · " + a.Previous.Count, 13, "Mut"));
                    detail.Children.Add(T(a.Metrics(), 14, "Txt", FontWeights.SemiBold));
                    if (a.Compared) detail.Children.Add(T(a.Delta(), 14, a.Regression ? "Warn" : "Txt"));
                    if (a.Added.Length + a.Removed.Length > 0)
                        detail.Children.Add(T(string.Join("   ", a.Added.Select(id => "+ " + SettingName(id)).Concat(a.Removed.Select(id => "− " + SettingName(id)))), 13, "Mut"));
                    detail.Children.Add(T(a.Advice, 14, a.Regression || a.Unstable ? "Warn" : "Acc"));
                };
                tabs.Children.Add(button);
            }
            if (tabs.Children.Count > 0) ((Button)tabs.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            body.Children.Add(T("Сравниваются по 3–5 записей одной игры и сцены с одним источником. Учитываются включённые настройки Nolagi. Сохраняйте одинаковую графику и маршрут.", 12, "Mut"));
            var card = Card(body);
            card.Margin = new Thickness(0, 12, 0, 0);
            return card;
        }
    }
}
