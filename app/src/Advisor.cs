using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pckit
{
    // Local, deterministic guidance. Never treats user input as a command or sends it over the network.
    public static class Advisor
    {
        public static string Topic(string question)
        {
            string q = (question ?? "").Trim().ToLowerInvariant().Replace('ё', 'е');
            Func<string, bool> has = terms => terms.Split('|').Any(t => q.Contains(t));
            if (has("откат|отмен|вернуть|хуже|восстанов")) return "undo";
            if (has("уведом|обновлен|обновить|автозапуск nolagi")) return "updates";
            if (has("место|места|чистк|очистить диск|диск заполнен")) return "disk";
            if (has("пинг|интернет|сеть|потери пакет|dns|вай-фай")) return "network";
            if (has("профил|игровой режим|фоновые|дискорд|discord")) return "game";
            if (has("фриз|заика|лагает|лаги|подвис|дерга|плавн|тормоз|просад|fps|фпс|кадр|рывк|рывок|низкий 1%|cs2|кс2|кс 2|дота|dota|valorant|валорант|fortnite|фортнайт")) return "fps";
            if (has("температур|нагрев|перегрев|греется|частот|нагрузк|загрузка проц|загрузка видео")) return "monitor";

            if (has("автозагруз|долго включ|медленно запуск")) return "startup";
            if (has("провер|диагност|памят|озу|драйвер|ошибк")) return "health";
            if (q.Length == 0 || has("улучш|оптимиз|настро|рекоменд|совет|ускор")) return "plan";
            return "unknown";
        }

        public static FpsRun FindRun(List<FpsRun> runs, string question)
        {
            var valid = runs.Where(r => !string.IsNullOrWhiteSpace(r.Game)).OrderByDescending(r => r.At).ToList();
            string q = (question ?? "").ToLowerInvariant();
            var executable = System.Text.RegularExpressions.Regex.Match(q, @"[\w.-]+\.exe\b");
            if (executable.Success)
                return valid.FirstOrDefault(r => Stem(r.Game) == Stem(executable.Value));
            var aliases = new Dictionary<string,string> {
                {"cs2","cs2"}, {"кс2","cs2"}, {"кс 2","cs2"}, {"дота","dota2"}, {"dota","dota2"},
                {"valorant","valorant-win64-shipping"}, {"валорант","valorant-win64-shipping"},
                {"fortnite","fortniteclient-win64-shipping"}, {"фортнайт","fortniteclient-win64-shipping"}
            };
            foreach (var alias in aliases)
                if (q.Contains(alias.Key)) return valid.FirstOrDefault(r => Stem(r.Game) == alias.Value);
            return valid.Where(r => Stem(r.Game).Length >= 3 && q.Contains(Stem(r.Game))).OrderByDescending(r => r.Game.Length).FirstOrDefault()
                ?? valid.FirstOrDefault();
        }

        static string Stem(string name)
        {
            name = name.ToLowerInvariant();
            return name.EndsWith(".exe") ? name.Substring(0, name.Length - 4) : name;
        }
    }

    public partial class MainWindow
    {
        RadioButton navAdvisor;
        string advisorText = "";

        void AdvisorSettings(string filter, string query)
        {
            optPicked = true;   // пришли за конкретной настройкой: остальное не отмечаем
            optAll = true; optFilter = filter; optQuery = query;
            if (navSet.IsChecked == true) ShowSettings(); else navSet.IsChecked = true;
        }

        void ShowAdvisor()
        {
            var outer = new StackPanel { MaxWidth = PageWidth, HorizontalAlignment = HorizontalAlignment.Left };
            var controls = new StackPanel();
            controls.Children.Add(T("Что хотите исправить?", 18, "Txt", FontWeights.SemiBold));
            controls.Children.Add(T("Например, «CS2 идёт рывками» или «Как вернуть настройки?»", 13, "Mut"));
            var row = new DockPanel { Margin = new Thickness(0, 10, 0, 8) };
            var go = Btn("Разобрать", "Primary");
            go.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(go, Dock.Right);
            var question = new TextBox { Style = St("Search"), MaxLength = 180, MinWidth = 160, Text = advisorText };
            row.Children.Add(go); row.Children.Add(question); controls.Children.Add(row);
            var choices = new WrapPanel();
            controls.Children.Add(choices);
            outer.Children.Add(Card(controls));
            var answer = new StackPanel();
            outer.Children.Add(answer);
            Action refresh = () => { advisorText = question.Text.Trim(); AnswerQuestion(answer, advisorText); };
            go.Click += (s, e) => refresh();
            question.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; refresh(); } };
            foreach (string label in new[] { "Что улучшить", "Фризы и FPS", "Стало хуже", "Проверка ПК", "Уведомления" })
            {
                var button = Btn(label, "Link");
                button.Margin = new Thickness(0, 5, 16, 4);
                button.Click += (s, e) => { question.Text = label; refresh(); };
                choices.Children.Add(button);
            }
            refresh();
            SetPage(PageFrame("Помощник", "Локальный анализ по правилам. Вопросы остаются на этом ПК. Изменения всегда выбираете вы.", Scroll(outer)));
        }

        void AnswerQuestion(StackPanel answer, string question)
        {
            answer.Children.Clear();
            Action<string,string,string,Action> add = (title, detail, label, open) =>
            {
                var body = new StackPanel();
                body.Children.Add(T(title, 16, "Txt", FontWeights.SemiBold));
                var copy = T(detail, 13.5, "Mut");
                copy.Margin = new Thickness(0, 5, 0, 0);
                body.Children.Add(copy);
                if (open != null)
                {
                    var button = Btn(label, "Link");
                    button.Margin = new Thickness(0, 10, 0, 0);
                    button.HorizontalAlignment = HorizontalAlignment.Left;
                    button.Click += (s, e) => open();
                    body.Children.Add(button);
                }
                var card = Card(body);
                card.Margin = new Thickness(0, 12, 0, 0);
                answer.Children.Add(card);
            };
            string topic = Advisor.Topic(question);
            var matching = items.FirstOrDefault(i => question.Length >= 3 && VisibleInMode(i)
                && (String.Equals(i.Id, question, StringComparison.OrdinalIgnoreCase) || i.Title.IndexOf(question, StringComparison.OrdinalIgnoreCase) >= 0));
            if (matching != null && (topic == "unknown" || String.Equals(matching.Id, question, StringComparison.OrdinalIgnoreCase)
                || String.Equals(matching.Title, question, StringComparison.OrdinalIgnoreCase)))
            {
                add(matching.Title, J.S(matching.Data, "what") + "\n" + J.S(matching.Data, "effect") + "\n" + J.S(matching.Data, "note"),
                    "Посмотреть настройку", () => AdvisorSettings("", matching.Title));
                return;
            }
            if (topic == "fps" || topic == "network")
            {
                var last = cfg.MatchOn ? MatchStore.Read(MatchStore.FilePath).FirstOrDefault() : null;
                if (last == null)
                    add("Разбор матча", cfg.MatchOn ? "Включён. Сыграйте и закройте игру: отчёт покажет, что происходило на ПК и с интернетом во время фризов."
                        : "Nolagi может последить за игрой и показать, что происходило на ПК и с интернетом во время фризов.", "Открыть", () => navMatch.IsChecked = true);
                else
                    add("Последняя игра: " + last.Game + ", " + (last.Freezes == 0 ? "без фризов" : FreezeWord(last.Freezes)),
                        string.Join("\n", last.Causes.Select(c => "• " + c.Text + (c.Constant ? " (всю игру)" : " (" + c.Count + " из " + last.Freezes + ")")).Concat(new[] { last.NetText }).Where(x => x.Length > 0)),
                        "Открыть разбор", () => navMatch.IsChecked = true);
            }
            if (topic == "updates")
                add("Уведомления при входе в Windows", "В установленной версии включите автозапуск в трее и уведомления. На каждую новую версию приходит одно уведомление. Игровой режим можно оставить выключенным.",
                    "Открыть параметры Nolagi", () => navPrefs.IsChecked = true);
            else if (topic == "network")
                add("Проверить задержку сети", (J.B(hw, "wifi") && !J.B(hw, "wired") ? "Сейчас используется Wi-Fi. Если возможно, повторите игру по кабелю. " : "")
                    + "Сравните пинг и потери пакетов на одном сервере. Замер DNS показывает время поиска адреса и не предсказывает пинг в матче.", "Проверка сети", () => navCheck.IsChecked = true);
            else if (topic == "disk")
                add("Освободить место", "Посмотрите объём по категориям. Удалённые файлы вернуть нельзя. После удаления кэша шейдеров игра может временно подтормаживать.", "Посмотреть категории", () => navClean.IsChecked = true);
            else if (topic == "monitor")
                add("Проверить нагрузку", "Сравните загрузку и частоты во время игры и в момент просадки. Одна высокая температура сама по себе не доказывает перегрев.", "Мониторинг", () => navMon.IsChecked = true);
            else if (topic == "game")
                add(cfg.GameModeOn ? "Игровой режим включён" : "Игровой режим выключен", "Выберите игру и задайте отдельные правила для фоновых программ. Для голосового чата оставьте «Не трогать».", "Профили игр", () => navGame.IsChecked = true);
            else if (topic == "startup")
                add("Проверить запуск Windows", "Начните с одной ненужной программы, которая запускается при входе. После перезагрузки сравните время до готовности рабочего стола.", "Автозагрузка", () => navStart.IsChecked = true);
            else if (topic == "unknown")
                add("Уточните задачу", "Я разбираю вопросы о плавности, сети, диске, нагреве, автозагрузке, обновлениях и о том, как вернуть настройки. Можно также ввести название настройки.", null, null);
            else
            {
                if (topic != "health")
                {
                    var runs = LoadRuns();
                    var run = Advisor.FindRun(runs, question);
                    if (historyUnavailable)
                        add("История не читается", "Существующая история сохранена. Не удаляйте её до проверки файла fps-runs.json.", "Замер FPS", () => navFps.IsChecked = true);
                    else if (run == null && topic != "undo")
                        add("Начните с исходного замера", "Запишите 1–3 минуты в проблемной сцене. Дайте маршруту имя и повторите его трижды с той же графикой. Для сравнения потребуется ещё одна серия после одного изменения.", "Открыть замер FPS", () => navFps.IsChecked = true);
                    else if (run != null)
                    {
                        var a = SeriesAnalysis.Analyze(run, runs);
                        var info = new[] { a.Metrics(), a.Delta(), a.Advice, run.LoadSummary }.Where(v => !string.IsNullOrEmpty(v));
                        add(run.Game + (run.Scene.Length > 0 ? " · " + run.Scene : "") + " · " + run.At.ToString("dd.MM.yyyy HH:mm") + " · замеров в серии " + a.Current.Count,
                            string.Join("\n", info), "Посмотреть замеры", () => navFps.IsChecked = true);
                        if (a.Regression)
                        {
                            var reversible = items.Where(i => i.Applied && i.Undoable && a.Added.Contains(i.Id)).ToList();
                            if (reversible.Count > 0)
                                add("Что проверить первым", string.Join("\n", reversible.Select(i => "• " + i.Title))
                                    + "\nЭти настройки появились между сериями. Связь с просадкой пока не доказана. Проверьте по одной.",
                                    "Посмотреть первую настройку", () => AdvisorSettings("", reversible[0].Title));
                        }
                    }
                }
                if (topic == "undo")
                {
                    int count = items.Count(i => i.Undoable);
                    add("Верните последние изменения", "Настроек, которые можно вернуть: " + count + ". Начните с последних. То, что вы потом меняли сами, останется как есть.", "Посмотреть историю", () => navUndo.IsChecked = true);
                }
                if (topic == "plan")
                {
                    var rec = items.Where(CanSelectRecommendation).ToList();
                    add(rec.Count == 0 ? "Новых рекомендаций нет" : "Подходит вашему ПК · " + rec.Count,
                        rec.Count == 0 ? "Не нужно включать все пункты каталога. Если система работает хорошо, оставьте её как есть."
                        : string.Join("\n", rec.Take(3).Select(i => i.Title + " — " + J.S(i.Data, "reason"))),
                        "Посмотреть рекомендации", rec.Count == 0 ? null : new Action(ShowForYou));
                    var partial = items.Where(i => VisibleInMode(i) && i.Status == "partial").ToList();
                    if (partial.Count > 0) add("Частично применено · " + partial.Count,
                        "Первый пункт · " + partial[0].Title + "\n" + J.S(partial[0].Data, "checkDetail") + "\nСначала проверьте состояние после перезагрузки.",
                        "Проверить список", () => AdvisorSettings(PartialFilter, ""));
                }
                if (topic != "undo") AddHealthCheck(answer, topic == "health");
            }
        }

        void AddHealthCheck(StackPanel answer, bool start)
        {
            var body = new StackPanel();
            var status = T("Память, накопитель, драйверы и параметры Windows", 14, "Txt", FontWeights.SemiBold);
            var scan = Btn("Проверить ПК", "Link");
            scan.HorizontalAlignment = HorizontalAlignment.Left;
            scan.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(status); body.Children.Add(scan);
            var card = Card(body); card.Margin = new Thickness(0, 12, 0, 0);
            answer.Children.Add(card);
            scan.Click += async (sender, args) =>
            {
                if (!scan.IsEnabled) return;
                scan.IsEnabled = false;
                status.Text = "Проверяю ПК…";
                try
                {
                    var rows = await Health(false);
                    var findings = rows.Where(r => J.S(r, "severity") == "bad" || J.S(r, "severity") == "warn")
                        .OrderByDescending(r => J.S(r, "severity") == "bad").ToList();
                    status.Text = rows.Count == 0 ? "Нет результатов проверки." : findings.Count == 0 ? "Проверка не нашла предупреждений."
                        : "Стоит проверить · " + findings.Count + "\n" + string.Join("\n", findings.Take(3).Select(r => "• " + J.S(r, "title")));
                    scan.Visibility = Visibility.Collapsed;
                    var open = Btn("Подробная проверка", "Link");
                    open.HorizontalAlignment = HorizontalAlignment.Left;
                    open.Click += (s, e) => navCheck.IsChecked = true;
                    body.Children.Add(open);
                }
                catch { status.Text = "Не удалось завершить проверку."; scan.IsEnabled = true; }
            };
            if (start) scan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
    }
}
