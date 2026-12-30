using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Pckit
{
    // Uses only captures and recorded Nolagi setting IDs; never applies or reverts anything.
    public enum TrialState { NoCapture, NameScene, NeedBaseline, BaselineReady, NeedRepeat, MultipleChanges, Inconclusive, Unchanged, Mixed, Better, Worse }
    public sealed class OneSettingTrial
    {
        public TrialState State;
        public FpsRun Latest;
        public SeriesAnalysis Series;
        public string SettingId;
        public bool Added, CanReviewUndo;

        internal static bool IsCs2(FpsRun r)
        {
            return r != null && (String.Equals(r.Game, "cs2", StringComparison.OrdinalIgnoreCase) ||
                   String.Equals(r.Game, "cs2.exe", StringComparison.OrdinalIgnoreCase));
        }

        public static OneSettingTrial Evaluate(IEnumerable<FpsRun> history)
        {
            var trial = new OneSettingTrial { State = TrialState.NoCapture };
            var runs = history.Where(IsCs2).OrderByDescending(r => r.At).ToList();
            if (runs.Count == 0) return trial;
            trial.Latest = runs[0];
            if (String.IsNullOrWhiteSpace(trial.Latest.Scene)) { trial.State = TrialState.NameScene; return trial; }
            var a = SeriesAnalysis.Analyze(trial.Latest, runs);
            trial.Series = a;
            var changes = a.Added.Length + a.Removed.Length;
            if (changes > 1) { trial.State = TrialState.MultipleChanges; return trial; }
            if (changes == 0)
            {
                trial.State = a.Current.Count >= 3 && !a.Unstable ? TrialState.BaselineReady : TrialState.NeedBaseline;
                return trial;
            }
            trial.Added = a.Added.Length == 1;
            trial.SettingId = trial.Added ? a.Added[0] : a.Removed[0];
            if (!a.Compared) { trial.State = TrialState.NeedRepeat; return trial; }
            trial.CanReviewUndo = trial.Added;
            if (a.Unstable) { trial.State = TrialState.Inconclusive; return trial; }
            var betterLow = a.LowChange >= 5;
            var worseLow = a.LowChange <= -5;
            var betterAvg = a.AvgChange >= 3;
            var worseAvg = a.AvgChange <= -3;
            if ((betterLow && worseAvg) || (worseLow && betterAvg))
            {
                trial.State = TrialState.Mixed;
                return trial;
            }
            if (!betterLow && !worseLow && !betterAvg && !worseAvg)
            {
                trial.State = TrialState.Unchanged;
                return trial;
            }
            var improved = (betterLow && Separated(a, r => r.Low1, true)) ||
                           (betterAvg && Separated(a, r => r.Avg, true));
            var declined = (worseLow && Separated(a, r => r.Low1, false)) ||
                           (worseAvg && Separated(a, r => r.Avg, false));
            trial.State = improved ? TrialState.Better : declined ? TrialState.Worse : TrialState.Inconclusive;
            return trial;
        }

        static bool Separated(SeriesAnalysis a, Func<FpsRun,double> metric, bool higher)
        {
            return higher ? a.Current.Min(metric) > a.Previous.Max(metric) : a.Current.Max(metric) < a.Previous.Min(metric);
        }
    }

    public partial class MainWindow
    {
        Border OneSettingTrialCard(List<FpsRun> runs)
        {
            var body = new StackPanel();
            body.Children.Add(T("CS2 · Проверить одну настройку", 16, "Txt", FontWeights.SemiBold));
            var x = OneSettingTrial.Evaluate(runs);
            if (x.Latest != null && !String.IsNullOrWhiteSpace(x.Latest.Scene))
                body.Children.Add(T(x.Latest.Scene + " · последний замер " + x.Latest.At.ToString("dd.MM HH:mm"), 13, "Mut"));
            if (x.Series != null)
            {
                body.Children.Add(T("До изменения: " + x.Series.Previous.Count + "   ·   Сейчас: " + x.Series.Current.Count + " (нужно 3 в каждой серии)", 13, "Mut"));
                if (x.Series.Compared && x.SettingId != null)
                    body.Children.Add(T(x.Series.Delta(), 13, "Txt", FontWeights.SemiBold));
            }
            if (x.SettingId != null)
                body.Children.Add(T((x.Added ? "Включили: " : "Убрали: ") + SettingName(x.SettingId), 13, "Mut"));
            string explain;
            switch (x.State)
            {
                case TrialState.NoCapture: explain = "Начните с трёх записей одного маршрута в CS2, ничего не меняя."; break;
                case TrialState.NameScene: explain = "Назовите маршрут перед записью. Без названия нельзя уверенно сопоставить результаты."; break;
                case TrialState.NeedBaseline:
                    explain = "Соберите три записи одного маршрута с неизменными настройками. Каждая — не менее минуты и 1 000 кадров, без переключений."; break;
                case TrialState.BaselineReady: explain = "Исходная серия есть. Если хотите проверить эффект, вручную измените только одну настройку Nolagi и повторите маршрут три раза."; break;
                case TrialState.NeedRepeat: explain = "Пока не хватает сопоставимых записей до или после. Повторите маршрут с той же графикой, источником и близкой длительностью."; break;
                case TrialState.MultipleChanges: explain = "Изменилось несколько настроек Nolagi. Нельзя отделить их эффекты; начните новое сравнение с одной настройкой."; break;
                case TrialState.Mixed: explain = "Средний FPS и 1% low разошлись. Не считайте это улучшением; повторите тот же маршрут."; break;
                case TrialState.Unchanged: explain = "Разница меньше ориентировочных порогов (3% FPS и 5% 1% low). Заметный эффект не подтверждён."; break;
                case TrialState.Better: explain = "В этой серии показатели выше, чем в исходной. Это наблюдение, не гарантия: проверьте, возвращается ли результат когда вернёте настройку."; break;
                case TrialState.Worse: explain = "В этой серии показатели ниже, чем в исходной. Если хотите проверить связь, верните именно это изменение и повторите серию."; break;
                default: explain = "Обычный разброс прогонов не позволяет выделить эффект. Удерживайте графику, маршрут и ограничитель FPS неизменными; прогрейте игру."; break;
            }
            body.Children.Add(T(explain, 13, "Txt"));
            body.Children.Add(T("Nolagi видит собственные настройки, но не проверяет одинаковость графики, сцены и фоновой нагрузки. Что менять и что вернуть, решаете вы.", 13, "Mut"));
            if (x.CanReviewUndo && (x.State == TrialState.Worse || x.State == TrialState.Mixed) &&
                items.Any(i => i.Id == x.SettingId && i.Applied && i.Undoable))
            {
                var review = Btn("Открыть «Историю»");
                review.HorizontalAlignment = HorizontalAlignment.Left;
                review.Margin = new Thickness(0, 8, 0, 0);
                review.Click += (s, e) => navUndo.IsChecked = true;
                body.Children.Add(review);
            }
            var card = Card(body);
            card.Margin = new Thickness(0, 12, 0, 0);
            return card;
        }
    }
}
