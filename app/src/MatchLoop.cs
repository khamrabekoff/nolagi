// Nolagi.exe - «проблема → одно изменение → проверка»: сравнивает матчи до и после. Подсказка, а не доказательство. C# 5.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Pckit
{
    public enum LoopState { Waiting, NoBefore, Better, Worse, Unclear }

    public sealed class MatchLoop
    {
        public const int Need = 3;                 // матчей после изменения
        const double Long = 5 * 60;                // короткие запуски ничего не говорят
        public LoopState State;
        public int Played;
        public double Before, After, LowBefore, LowAfter;   // фризов за 10 минут и 1% low, медианы

        static double Median(IEnumerable<double> values)
        {
            var v = values.OrderBy(x => x).ToList();
            return v.Count == 0 ? 0 : v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
        }

        static double Rate(MatchReport r) { return r.Freezes / (r.Seconds / 600.0); }

        public static MatchLoop Evaluate(IEnumerable<MatchReport> matches, string game, DateTime changed)
        {
            var all = matches.Where(m => m.Seconds >= Long && string.Equals(m.Game, game, StringComparison.OrdinalIgnoreCase)).OrderByDescending(m => m.At).ToList();
            var after = all.Where(m => m.At >= changed).OrderBy(m => m.At).Take(5).ToList();
            var before = all.Where(m => m.At < changed).Take(5).ToList();
            var x = new MatchLoop { Played = Math.Min(after.Count, Need) };
            if (after.Count < Need) return x;
            if (before.Count < 2) { x.State = LoopState.NoBefore; return x; }
            x.Before = Median(before.Select(Rate)); x.After = Median(after.Select(Rate));
            x.LowBefore = Median(before.Select(m => m.Low1)); x.LowAfter = Median(after.Select(m => m.Low1));
            double low = x.LowBefore <= 0 ? 0 : (x.LowAfter - x.LowBefore) / x.LowBefore;
            int freezes = x.Before - x.After >= 0.5 && x.After <= x.Before * 0.6 ? 1 : x.After - x.Before >= 0.5 && x.After >= x.Before * 1.6 ? -1 : 0;
            int smooth = low >= 0.08 ? 1 : low <= -0.08 ? -1 : 0;
            // показатели спорят или разницы почти нет — честное «непонятно»
            x.State = freezes * smooth < 0 || freezes + smooth == 0 ? LoopState.Unclear : freezes + smooth > 0 ? LoopState.Better : LoopState.Worse;
            return x;
        }
    }

    public partial class MainWindow
    {
        /// title — что изменили; operation — номер операции, если это настройки Nolagi: по нему можно вернуть.
        void StartLoop(string title, string game, string operation)
        {
            cfg.Loop = new Dictionary<string, object> { { "title", title }, { "game", game }, { "operation", operation }, { "at", DateTime.Now.ToString("o", CultureInfo.InvariantCulture) } };
            cfg.Save();
            if (!cfg.MatchOn) SetMatch(true);
        }

        void EndLoop() { cfg.Loop = null; cfg.Save(); }

        MatchLoop LoopResult(List<MatchReport> matches, out string game)
        {
            game = "";
            if (cfg.Loop == null) return null;
            DateTime at;
            if (!DateTime.TryParse(J.S(cfg.Loop, "at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out at)) return null;
            game = J.S(cfg.Loop, "game");
            if (game.Length == 0)   // настройку включили не из разбора: сравниваем ту игру, в которую сыграли первой
            {
                var first = matches.Where(m => m.At >= at).OrderBy(m => m.At).FirstOrDefault();
                if (first != null) game = first.Game;
            }
            return MatchLoop.Evaluate(matches, game, at);
        }

        static string LoopTitle(MatchLoop x)
        {
            switch (x.State)
            {
                case LoopState.Better: return "Похоже, стало лучше";
                case LoopState.Worse: return "Похоже, стало хуже";
                case LoopState.Unclear: return "Разницы не видно";
                case LoopState.NoBefore: return "Сравнить не с чем";
                default: return "Проверяем изменение: " + x.Played + " из " + MatchLoop.Need + " матчей";
            }
        }

        static string LoopText(MatchLoop x)
        {
            if (x.State == LoopState.Waiting) return "Играйте как обычно, графику не меняйте. После " + MatchLoop.Need + " матчей сравним с прежними.";
            if (x.State == LoopState.NoBefore) return "До изменения было меньше двух матчей. Можно вернуть как было, сыграть пару игр и попробовать ещё раз.";
            string n = "Фризов за 10 минут: было " + x.Before.ToString("0.#") + ", стало " + x.After.ToString("0.#") + ". 1% low: было " + Math.Round(x.LowBefore) + ", стало " + Math.Round(x.LowAfter) + ".";
            return n + " Это подсказка, а не доказательство: карта, соперники и обновления игры тоже влияют.";
        }

        void ReturnLoop()
        {
            string op = J.S(cfg.Loop, "operation");
            EndLoop();
            if (op.Length > 0) { var _ = ReturnOperation(op); } else navUndo.IsChecked = true;
        }

        /// Карточка над последним разбором: идёт проверка, её итог или предложение попробовать одно изменение.
        Border LoopCard(List<MatchReport> matches)
        {
            string game;
            var x = LoopResult(matches, out game);
            var last = matches.FirstOrDefault();
            Hint h;
            if (x != null)
            {
                h = new Hint { Quiet = x.State == LoopState.Waiting, Glyph = x.State == LoopState.Better ? "\uE73E" : x.State == LoopState.Worse ? "\uE7BA" : "\uE9D2", Soft = x.State == LoopState.Better ? "OkSoft" : x.State == LoopState.Worse ? "WarnSoft" : "AccSoft",
                    Strong = x.State == LoopState.Better ? "Ok" : x.State == LoopState.Worse ? "Warn" : "Acc", Title = LoopTitle(x), Text = "Изменили: " + J.S(cfg.Loop, "title") + ". " + LoopText(x) };
                if (x.State == LoopState.Worse && J.S(cfg.Loop, "operation").Length > 0) h.Add("Вернуть как было", ReturnLoop);
                h.Add(x.State == LoopState.Waiting ? "Не проверять" : "Понятно", () => { EndLoop(); ShowMatch(); });
            }
            else
            {
                var cause = last == null || last.Freezes == 0 ? null : last.Causes.FirstOrDefault();
                if (cause == null || cause.Advice.Length == 0) return null;
                h = new Hint { Glyph = "\uE945", Title = "Попробуйте одно изменение", Text = "Вероятная причина: " + char.ToLower(cause.Text[0]) + cause.Text.Substring(1) + ". " + cause.Advice + " Потом сравним следующие матчи с прежними." };
                string title = cause.Text, g = last.Game;
                h.Add("Сделано, сравнить", () => { StartLoop(title, g, ""); ShowMatch(); });
                var act = MatchFix(cause.Fix);
                if (act != null) h.Add(act.Item1, act.Item2);
            }
            var c = HeroCard(h);
            return c;
        }
    }
}
