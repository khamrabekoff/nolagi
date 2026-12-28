// Nolagi.exe - вкладка «Разбор матча» и «Сторож настроек» на главной. Логика — в MatchEngine.cs и SettingsGuard. C# 5.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pckit
{
    /// Помнит настройки, которые человек включил через Nolagi, и замечает, когда их сбросили без него.
    public static class SettingsGuard
    {
        /// rows: id, статус из Windows, есть ли запись в журнале отката. Возвращает сбившиеся; watched обновляется на месте.
        public static List<string> Update(List<string> watched, IEnumerable<Tuple<string, string, bool>> rows)
        {
            var drift = new List<string>();
            foreach (var r in rows)
            {
                string id = r.Item1, status = r.Item2;
                if (!r.Item3) { watched.Remove(id); continue; }                 // уже откатили: следить не за чем
                if (status == "applied") { if (!watched.Contains(id)) watched.Add(id); }
                else if ((status == "notApplied" || status == "partial") && watched.Contains(id)) drift.Add(id);
            }
            return drift;
        }
    }

    public partial class MainWindow
    {
        RadioButton navMatch;
        MatchWatcher match;
        TextBlock matchStatus;
        Action balloonAction;      // куда вести по нажатию на уведомление
        List<string> drifted = new List<string>();
        bool driftAfterUpdate;

        bool KeepInTray { get { return cfg.GameModeOn || cfg.MatchOn; } }

        // ---------------------------------------------------------------- сторож настроек

        void UpdateGuard()
        {
            int before = cfg.Watched.Count;
            var had = string.Join(",", cfg.Watched);
            drifted = SettingsGuard.Update(cfg.Watched, items.Select(i => Tuple.Create(i.Id, i.Status, i.Undoable)));
            drifted = drifted.Where(id => items.Any(i => i.Id == id && CanApply(i))).ToList();   // рискованные без экспертного режима не навязываем
            if (cfg.Watched.Count != before || had != string.Join(",", cfg.Watched)) cfg.Save();
        }

        /// После проверки при запуске: что изменилось с прошлого раза и было ли между ними обновление Windows.
        void StartGuard(bool quiet)
        {
            string build = WindowsBuild();
            driftAfterUpdate = cfg.LastBuild.Length > 0 && build.Length > 0 && build != cfg.LastBuild;
            if (build.Length > 0 && build != cfg.LastBuild) { cfg.LastBuild = build; cfg.Save(); }
            UpdateGuard();
            if (drifted.Count > 0 && !quiet) Balloon((driftAfterUpdate ? "После обновления Windows сбились настройки: " : "Сбились ваши настройки: ") + drifted.Count,
                "Нажмите, чтобы посмотреть и вернуть.", () => navPc.IsChecked = true);
        }

        static string WindowsBuild()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    return k == null ? "" : Convert.ToString(k.GetValue("CurrentBuild")) + "." + Convert.ToString(k.GetValue("UBR"));
            }
            catch { return ""; }
        }

        Border HomeGuard()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(RoundIcon("\uE7BA", "WarnSoft", "Warn"));
            var sp = new StackPanel();
            Grid.SetColumn(sp, 1);
            g.Children.Add(sp);
            sp.Children.Add(T(drifted.Count == 1 ? "Одна ваша настройка сбилась" : "Сбились " + Plural(drifted.Count, "ваша настройка", "ваши настройки", "ваших настроек"), 16, "Txt", FontWeights.SemiBold));
            var names = items.Where(i => drifted.Contains(i.Id)).Select(i => i.Title).ToList();
            var tx = T((driftAfterUpdate ? "После обновления Windows изменились: " : "Их изменила Windows, другая программа или вы сами: ") + string.Join(", ", names.Take(4)) + (names.Count > 4 ? " и ещё " + (names.Count - 4) : "") + ".", 13.5, "Mut");
            tx.Margin = new Thickness(0, 4, 0, 12);
            sp.Children.Add(tx);
            var row = new WrapPanel();
            var back = Btn("Посмотреть и вернуть", "Primary"); back.Margin = new Thickness(0, 0, 8, 0);
            back.Click += async (s, e) =>
            {
                var chosen = ReviewChanges(items.Where(i => drifted.Contains(i.Id) && CanApply(i)).ToList(), false);
                if (chosen != null) await RunWithOverlay("Возвращаю настройки", "apply", chosen.Select(i => i.Id).ToList());
            };
            var leave = Btn("Оставить как есть");
            leave.Click += (s, e) =>
            {
                cfg.Watched.RemoveAll(drifted.Contains);
                drifted.Clear(); cfg.Save();
                ShowMyPc();
            };
            row.Children.Add(back); row.Children.Add(leave);
            sp.Children.Add(row);
            var card = Card(g, new Thickness(20));
            card.Margin = new Thickness(0, 0, 0, 14);
            return card;
        }

        // ---------------------------------------------------------------- разбор матча

        void InitMatch()
        {
            if (cfg.MatchOn) StartMatch();
        }

        void StartMatch()
        {
            if (match != null) return;
            match = new MatchWatcher(
                () => { var s = new HashSet<string>(GameRules.BuiltInGames.Keys, StringComparer.OrdinalIgnoreCase); foreach (var x in cfg.Games.ToArray()) s.Add(x); return s; },
                r => Dispatcher.BeginInvoke(new Action(() => MatchReady(r))),
                () => Dispatcher.BeginInvoke(new Action(RenderMatchStatus)));
            match.Start();
            RenderMatchStatus();
        }

        void StopMatch()
        {
            var m = match; match = null;
            if (m != null) m.Dispose();
        }

        void SetMatch(bool on)
        {
            cfg.MatchOn = on;
            if (!cfg.Save()) { cfg.MatchOn = !on; Tell("Не удалось сохранить настройку", "Проверьте, есть ли место на системном диске, и повторите."); }
            if (cfg.MatchOn) StartMatch(); else StopMatch();
            if (!KeepInTray && IsVisible) RemoveTray();
            RenderMatchStatus();
        }

        void RenderMatchStatus()
        {
            if (matchStatus != null)
            {
                matchStatus.Text = match == null ? "Выключен." : match.Status;
                matchStatus.Foreground = Res(match != null && match.InGame ? "Ok" : "Mut");
            }
            RenderGmStatus();
        }

        static string FreezeWord(int n) { return Plural(n, "фриз", "фриза", "фризов"); }

        void MatchReady(MatchReport r)
        {
            Balloon("Разбор готов: " + r.Game, (r.Freezes == 0 ? "Фризов не было. " : FreezeWord(r.Freezes) + ". ") + "Средний FPS " + Math.Round(r.Avg) + ".", () => navMatch.IsChecked = true);
            if (navMatch != null && navMatch.IsChecked == true) ShowMatch();
            else if (navPc != null && navPc.IsChecked == true && !Busy) ShowMyPc();
        }

        bool Balloon(string title, string text, Action click)
        {
            if (tray == null || (IsVisible && WindowState != WindowState.Minimized && IsActive)) return false;
            balloonAction = click;
            try { tray.ShowBalloonTip(10000, title, text, System.Windows.Forms.ToolTipIcon.Info); return true; } catch { return false; }
        }

        void ShowMatch()
        {
            var outer = new StackPanel { MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
            var reports = MatchStore.Read(MatchStore.FilePath);

            var sw = new StackPanel();
            var on = Named(new CheckBox { Style = St("Chk"), IsChecked = cfg.MatchOn }, "Разбирать каждую игру");
            on.Content = new TextBlock { Text = "Разбирать каждую игру", FontSize = 16, FontWeight = FontWeights.SemiBold };
            on.Click += (s, e) => { SetMatch(on.IsChecked == true); on.IsChecked = cfg.MatchOn; };
            sw.Children.Add(on);
            matchStatus = T("", 13.5, "Mut"); matchStatus.Margin = new Thickness(28, 4, 0, 0);
            sw.Children.Add(matchStatus);
            var about = T("Запустите игру как обычно. Когда закроете её, здесь появится отчёт: сколько было фризов, что происходило на ПК в эти моменты и как вёл себя интернет. Записывается всё время от запуска до выхода, вместе с меню. Nolagi должен быть открыт или свёрнут в трей.", 13, "Mut");
            about.Margin = new Thickness(28, 6, 0, 0);
            sw.Children.Add(about);
            var games = Btn("Какие игры узнаёт Nolagi", "Link"); games.HorizontalAlignment = HorizontalAlignment.Left; games.Margin = new Thickness(28, 8, 0, 0);
            games.Click += (s, e) => navGame.IsChecked = true;
            sw.Children.Add(games);
            var card = Card(sw); card.Margin = new Thickness(0, 0, 0, 14);
            outer.Children.Add(card);

            if (reports.Count > 0)
            {
                outer.Children.Add(MatchCard(reports[0]));
                if (reports.Count > 1)
                {
                    var old = new StackPanel();
                    old.Children.Add(T("Прошлые игры", 16, "Txt", FontWeights.SemiBold));
                    foreach (var r in reports.Skip(1))
                    {
                        var x = r;
                        var head = T(x.Game + "  ·  " + When(x.At.ToString("s")) + "  ·  " + FormatSec(x.Seconds) + "  ·  " + Math.Round(x.Avg) + " FPS  ·  " + (x.Freezes == 0 ? "без фризов" : FreezeWord(x.Freezes)), 13.5);
                        var ex = new Expander { Header = head, Margin = new Thickness(0, 8, 0, 0) };
                        ex.Expanded += (s, e) => { if (ex.Content == null) ex.Content = MatchBody(x); };
                        old.Children.Add(ex);
                    }
                    outer.Children.Add(Card(old));
                }
            }
            SetPage(PageFrame("Разбор матча", "Откуда берутся фризы: компьютер, программы или интернет.", Scroll(outer)));
            RenderMatchStatus();
        }

        Border MatchCard(MatchReport r)
        {
            var c = Card(MatchBody(r), new Thickness(20));
            c.Margin = new Thickness(0, 0, 0, 14);
            return c;
        }

        StackPanel MatchBody(MatchReport r)
        {
            var sp = new StackPanel();
            sp.Children.Add(T(r.Game + "  ·  " + When(r.At.ToString("s")) + "  ·  " + FormatSec(r.Seconds) + " в игре", 13, "Mut"));
            var head = T(r.Freezes == 0 ? "Фризов не было" : FreezeWord(r.Freezes) + ", самый долгий " + (r.LongestMs / 1000).ToString("0.0#") + " с", 20, "Txt", FontWeights.SemiBold);
            head.Margin = new Thickness(0, 2, 0, 8);
            sp.Children.Add(head);
            var nums = new WrapPanel();
            nums.Children.Add(Metric("Средний FPS", r.Avg, null));
            nums.Children.Add(Metric("1% low", r.Low1, null));
            sp.Children.Add(nums);
            if (r.Fps.Length >= 3) sp.Children.Add(MatchChart(r));

            foreach (var x in r.Causes)
            {
                var c = x;
                var g = new Grid { Margin = new Thickness(0, 14, 0, 0) };
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var tx = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
                var line = new WrapPanel();
                line.Children.Add(Pill(c.Constant ? "всю игру" : c.Count + " из " + r.Freezes, "WarnSoft", "Warn", c.Constant ? "Длилось больше половины игры" : "Со сколькими фризами совпало по времени"));
                line.Children.Add(T(c.Text, 14, "Txt", FontWeights.SemiBold));
                tx.Children.Add(line);
                var adv = T(c.Advice, 13, "Mut"); adv.Margin = new Thickness(0, 3, 0, 0);
                tx.Children.Add(adv);
                g.Children.Add(tx);
                var act = MatchFix(c.Fix);
                if (act != null)
                {
                    var b = Btn(act.Item1); b.VerticalAlignment = VerticalAlignment.Center;
                    b.Click += (s, e) => act.Item2();
                    Grid.SetColumn(b, 1); g.Children.Add(b);
                }
                sp.Children.Add(g);
            }
            if (r.Freezes > 0)
            {
                string rest = r.Unexplained == 0 ? "Совпадение по времени — подсказка, а не доказательство. Уберите одну причину и сыграйте ещё раз."
                    : r.Unexplained == r.Freezes ? "На ПК в эти моменты ничего необычного не происходило. Так бывает при подгрузке карты и шейдеров или из-за самой игры и сервера."
                    : "Ещё " + FreezeWord(r.Unexplained) + " без явной причины: так бывает при подгрузке карты и шейдеров. Совпадение по времени — подсказка, а не доказательство.";
                var t = T(rest, 13, "Mut"); t.Margin = new Thickness(0, 14, 0, 0);
                sp.Children.Add(t);
            }
            if (r.NetText.Length > 0)
            {
                bool bad = r.NetState == "home" || r.NetState == "provider";
                var n = Note(r.NetText, bad ? "Warn" : "Mut", bad ? "WarnSoft" : "Bg");
                n.Margin = new Thickness(0, 14, 0, 0);
                sp.Children.Add(n);
            }
            return sp;
        }

        Tuple<string, Action> MatchFix(string fix)
        {
            if (fix == "gamemode") return Tuple.Create<string, Action>("Игровой режим", () => navGame.IsChecked = true);
            if (fix == "monitor") return Tuple.Create<string, Action>("Мониторинг", () => navMon.IsChecked = true);
            if (fix == "startup") return Tuple.Create<string, Action>("Автозагрузка", () => navStart.IsChecked = true);
            return null;
        }

        /// FPS по ходу игры, красные отметки — фризы.
        static FrameworkElement MatchChart(MatchReport r)
        {
            double h = 90, max = Math.Max(30, r.Fps.Max()) * 1.1, span = Math.Max(1, r.Fps.Length * r.BinSeconds);
            var canvas = new Canvas { Height = h, Margin = new Thickness(0, 12, 0, 0), ClipToBounds = true };
            canvas.SizeChanged += (s, e) =>
            {
                canvas.Children.Clear();
                double w = canvas.ActualWidth;
                foreach (double m in r.Marks)
                    canvas.Children.Add(new Line { X1 = w * m / span, X2 = w * m / span, Y1 = 0, Y2 = h, Stroke = Res("Bad"), StrokeThickness = 1.5, Opacity = 0.55 });
                Polyline line = null;
                for (int i = 0; i < r.Fps.Length; i++)
                {
                    if (r.Fps[i] <= 0) { line = null; continue; }   // игра была свёрнута
                    if (line == null) { line = new Polyline { Stroke = Res("Acc"), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round }; canvas.Children.Add(line); }
                    line.Points.Add(new Point(w * (i + 0.5) / r.Fps.Length, h - h * r.Fps[i] / max));
                }
            };
            var g = new StackPanel();
            g.Children.Add(canvas);
            g.Children.Add(new TextBlock { Text = r.Marks.Length > 0 ? "FPS по ходу игры, красные линии — фризы" : "FPS по ходу игры", FontSize = 11.5, Foreground = Res("Mut") });
            return g;
        }

        /// На главной: последняя игра или предложение включить разбор.
        Border HomeMatch()
        {
            var last = cfg.MatchOn ? MatchStore.Read(MatchStore.FilePath).FirstOrDefault() : null;
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tx = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            tx.Children.Add(T(last != null ? "Последняя игра: " + last.Game + ", " + (last.Freezes == 0 ? "без фризов" : FreezeWord(last.Freezes)) : "Разбор матча", 16, "Txt", FontWeights.SemiBold));
            var main = last == null ? null : last.Causes.FirstOrDefault();
            string text = last != null ? (main != null ? main.Text + ". " : "") + "Средний FPS " + Math.Round(last.Avg) + ", 1% low " + Math.Round(last.Low1) + "."
                : cfg.MatchOn ? "Включён. Сыграйте, и после выхода из игры здесь появится отчёт." : "Бывают фризы? Nolagi последит за игрой и покажет, что в эти моменты происходило на ПК и с интернетом.";
            var t = T(text, 13.5, "Mut"); t.Margin = new Thickness(0, 4, 0, 0);
            tx.Children.Add(t);
            g.Children.Add(tx);
            var b = Btn(cfg.MatchOn ? "Открыть" : "Включить"); b.VerticalAlignment = VerticalAlignment.Center;
            b.Click += (s, e) => { if (!cfg.MatchOn) SetMatch(true); navMatch.IsChecked = true; };
            Grid.SetColumn(b, 1); g.Children.Add(b);
            var card = Card(g, new Thickness(20, 16, 20, 16));
            card.Margin = new Thickness(0, 0, 0, 14);
            return card;
        }
    }
}
