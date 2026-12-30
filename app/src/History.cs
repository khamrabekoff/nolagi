// The engine owns the durable history. Recent UI receipts are only a secondary view.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Pckit
{
    public partial class MainWindow
    {
        Dictionary<string, object> pendingOperation;
        List<Dictionary<string, object>> operations = new List<Dictionary<string, object>>();
        int historyGeneration;
        bool historyRunning, historyWriteFailed;

        static string OperationDate(string raw)
        {
            DateTime at;
            if (!DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out at)) return "Прежняя версия";
            return DayName(at.Date) + at.ToString(", HH:mm");
        }

        static string ResultLabel(string status)
        {
            switch (status)
            {
                case "conflict": return "Потом изменили не через Nolagi. Оставили как есть";
                case "ok": return "Возвращено";
                case "fail": return "Не удалось";
                case "pending": return "Прервано";
                case "restored": return "Уже как было";
                case "replaced": return "Позже изменено другой настройкой Nolagi";
                case "unknown": return "Сравнить не с чем";
                case "unreadable": return "Не удалось прочитать";
                default: return "Пропущено";
            }
        }

        static string ReturnSummary(Dictionary<string, object> r)
        {
            var parts = new List<string>();
            if (J.N(r,"ok") > 0) parts.Add("вернули " + J.N(r,"ok"));
            if (J.N(r,"skipped") > 0) parts.Add("пропустили " + J.N(r,"skipped"));
            if (J.N(r,"failed") > 0) parts.Add("не удалось " + J.N(r,"failed"));
            if (J.N(r,"conflicts") > 0) parts.Add("изменены не через Nolagi " + J.N(r,"conflicts"));
            return parts.Count == 0 ? "Возвращать нечего" : "Готово: " + string.Join(", ", parts);
        }

        Button HistoryButton(string text, Func<Task> run, string style = "Btn")
        {
            var b = Btn(text, style); b.Margin = new Thickness(0, 8, 8, 0);
            b.Click += async (s,e) => {
                if (historyRunning || Busy) return;
                historyRunning = true; b.IsEnabled = false;
                try { await run(); }
                finally { b.IsEnabled = true; historyRunning = false; }
            };
            return b;
        }

        Border InterruptedCard(Dictionary<string, object> pending)
        {
            bool undo = J.S(pending,"kind") == "undo";
            var body = new StackPanel();
            body.Children.Add(T(undo ? "Возврат прервался" : "Прошлая операция не закончилась",18,"Txt",FontWeights.SemiBold));
            body.Children.Add(T(undo ? "Часть настроек уже вернули, остальное можно закончить." :
                "Часть изменений могла сохраниться. Закончите или верните всё как было.",14,"Mut"));
            var tools = new WrapPanel();
            tools.Children.Add(HistoryButton("Закончить", () => ChangeHistory("resume", pending, null), "Primary"));
            if (!undo) tools.Children.Add(HistoryButton("Вернуть как было", () => ChangeHistory("undo-operation", pending, null)));
            body.Children.Add(tools);
            var card = Card(body); card.Margin = new Thickness(0,0,0,12); return card;
        }

        async Task<Dictionary<string, object>> ReadHistory()
        {
            var state = await Bridge.Run("history", null, null);
            operations = J.A(state, "operations").Where(x => !J.B(x,"foreign")).ToList();
            pendingOperation = J.O(state, "pending");
            return state;
        }

        async void ShowUndo()
        {
            int pageId = ++historyGeneration;
            SetPage(PageFrame("История", null, Waiting("Читаем историю и сверяем с Windows")));
            try { await ReadHistory(); }
            catch (Exception ex)
            {
                if (navUndo.IsChecked == true && pageId == historyGeneration)
                    SetPage(PageFrame("История", null, Failed("Не удалось прочитать историю", ex.Message, ShowUndo)));
                return;
            }
            if (navUndo.IsChecked != true || pageId != historyGeneration) return;
            var body = new StackPanel { MaxWidth = PageWidth };
            if (pendingOperation != null) body.Children.Add(InterruptedCard(pendingOperation));
            var feed = new List<Tuple<DateTime, UIElement>>();
            foreach (var op in operations) feed.Add(Tuple.Create(When0(J.S(op,"at")), (UIElement)OperationRow(op)));
            feed.AddRange(NoteRows());
            if (operations.Count > 0)
            {
                var top = new Grid { Margin = new Thickness(0,0,0,14) };
                top.ColumnDefinitions.Add(new ColumnDefinition()); top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var t = T("Всё, что Nolagi меняла на этом компьютере. Настройки можно вернуть, удалённые файлы и приложения нельзя.",14,"Mut"); t.Margin = new Thickness(4,0,16,0); t.VerticalAlignment = VerticalAlignment.Center;
                var all = HistoryButton("Вернуть всё…", () => ChangeHistory("undoall",null,null)); all.Margin = new Thickness(0);
                Grid.SetColumn(all,1); top.Children.Add(t); top.Children.Add(all);
                body.Children.Add(top);
            }
            foreach (var day in feed.OrderByDescending(x => x.Item1).GroupBy(x => x.Item1.Date))
            {
                var h = T(DayName(day.Key),16,"Txt",FontWeights.SemiBold); h.Margin = new Thickness(4,4,0,8);
                body.Children.Add(h);
                body.Children.Add(ListCard(null, day.Select(x => x.Item2)));
            }
            if (feed.Count == 0)
            {
                var sp = new StackPanel();
                sp.Children.Add(T("Здесь пока пусто",16,"Txt",FontWeights.SemiBold));
                var t = T("Когда вы включите первую настройку, она появится здесь вместе с кнопкой «Вернуть».",14,"Mut"); t.Margin = new Thickness(0,4,0,12); sp.Children.Add(t);
                var go = Go("Посмотреть настройки", () => navSet.IsChecked = true, "Primary"); go.HorizontalAlignment = HorizontalAlignment.Left; sp.Children.Add(go);
                body.Children.Add(Card(sp));
            }
            if (historyWriteFailed) body.Children.Add(T("Последнюю запись не удалось сохранить: проверьте место на диске.",14,"Warn"));
            SetPage(PageFrame("История", null, Scroll(body)));
        }

        static DateTime When0(string raw)
        {
            DateTime at;
            return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out at)
                || DateTime.TryParseExact(raw, "dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out at) ? at : DateTime.MinValue;
        }

        static string DayName(DateTime day)
        {
            if (day == DateTime.MinValue) return "Раньше";
            if (day == DateTime.Today) return "Сегодня";
            if (day == DateTime.Today.AddDays(-1)) return "Вчера";
            return day.ToString(day.Year == DateTime.Today.Year ? "d MMMM" : "d MMMM yyyy", CultureInfo.GetCultureInfo("ru-RU"));
        }

        static string OperationTitle(Dictionary<string, object> op)
        {
            var names = J.A(op,"actions").Select(a => J.S(a,"title").Length > 0 ? J.S(a,"title") : J.S(a,"id")).Where(x => x.Length > 0).ToList();
            if (names.Count == 0) return "Прежние изменения";
            return names.Count == 1 ? names[0] : Plural(names.Count,"настройка","настройки","настроек") + ": " + names[0] + (names.Count == 2 ? " и " + names[1] : " и другие");
        }

        /// Строка истории: сверху что и когда, под «Подробнее» — значения по шагам.
        StackPanel FeedRow(string title, string detail, UIElement right, Func<UIElement> details)
        {
            var sp = new StackPanel();
            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            var host = new ContentControl { IsTabStop = false, Visibility = Visibility.Collapsed, Margin = new Thickness(0,10,0,0) };
            var more = Named(Go("Подробнее", () => { }, "Link"), "Подробнее: " + title); more.VerticalAlignment = VerticalAlignment.Center; more.Margin = new Thickness(0,0,12,0);
            more.Click += (s,e) => {
                if (host.Content == null) host.Content = details();
                bool show = host.Visibility != Visibility.Visible;
                host.Visibility = show ? Visibility.Visible : Visibility.Collapsed; more.Content = show ? "Свернуть" : "Подробнее";
            };
            tools.Children.Add(more); if (right != null) tools.Children.Add(right);
            sp.Children.Add(Row(title, detail, tools)); sp.Children.Add(host);
            return sp;
        }

        StackPanel OperationRow(Dictionary<string, object> op)
        {
            var actions = J.A(op,"actions");
            var steps = actions.SelectMany(a => J.A(a,"steps")).Select(st => J.S(st,"status")).ToList();
            bool conflict = steps.Contains("conflict");
            DateTime at = When0(J.S(op,"at"));
            string state = steps.Contains("pending") ? "прервано" : conflict ? "потом изменили не через Nolagi" : steps.Contains("unreadable") ? "не удалось сверить"
                : steps.Count > 0 && steps.All(x => x == "restored") ? "уже как было" : steps.Contains("ok") ? "работает" : "сравнить не с чем";
            if (J.B(op,"legacy")) state += " · сделано старой версией";
            var back = HistoryButton("Вернуть", () => ChangeHistory("undo-operation",op,null)); back.Margin = new Thickness(0);
            Named(back, "Вернуть: " + OperationTitle(op));
            return FeedRow(OperationTitle(op), (at == DateTime.MinValue ? "" : at.ToString("HH:mm") + " · ") + state, back, () =>
            {
                var details = new StackPanel();
                foreach (var entry in actions)
                {
                    var item = entry;
                    var name = T(J.S(item,"title"),14,"Txt",FontWeights.SemiBold); name.Margin = new Thickness(0,4,0,0); details.Children.Add(name);
                    foreach (var step in J.A(item,"steps"))
                    {
                        string status = J.S(step,"status");
                        details.Children.Add(T(J.S(step,"title") + " · " + (status == "ok" ? "работает" : ResultLabel(status)),13,status == "conflict" ? "Warn" : "Txt"));
                        details.Children.Add(T("Было: " + J.S(step,"before") + ". Поставили: " + J.S(step,"after") + ". Сейчас: " + J.S(step,"current"),13,"Mut"));
                    }
                    string id = J.S(item,"id");
                    if (id != "" && actions.Count > 1) details.Children.Add(HistoryButton("Вернуть только эту", () => ChangeHistory("undo",null,new List<string>{id}),"Link"));
                }
                if (conflict)
                {
                    details.Children.Add(T("Кнопка «Вернуть» не тронет то, что изменили после Nolagi.",13,"Mut"));
                    details.Children.Add(HistoryButton("Всё равно вернуть прежнее…", () => ChangeHistory("undo-operation -Force",op,null),"Link"));
                }
                // вернуть нечего (службу удалили, значение поменяли сами): запись не должна висеть в журнале вечно
                if (steps.Count > 0 && steps.All(st => st != "ok" && st != "pending" && st != "replaced" && st != "unreadable"))
                    details.Children.Add(HistoryButton("Оставить как есть и убрать запись…", () => ForgetOperation(op),"Link"));
                var tech = T("Номер записи: " + J.S(op,"id"),13,"Mut"); tech.Margin = new Thickness(0,8,0,0); details.Children.Add(tech);
                return details;
            });
        }

        /// То, что вернуть нельзя (очистка, удалённые приложения), и сами возвраты.
        IEnumerable<Tuple<DateTime, UIElement>> NoteRows()
        {
            foreach (var change in cfg.Changes)
            {
                string command = J.S(change,"command"), title = J.S(change,"title");
                DateTime at = When0(J.S(change,"at"));
                var rows = J.A(change,"rows");
                bool lost = command == "clean" || command == "apps";
                if (command == "apply")
                {
                    // включённое, что ещё можно вернуть, уже показано строкой выше: здесь только то, чего в журнале больше нет
                    if (operations.Any(op => J.A(op,"actions").Any(a => rows.Any(r => J.S(r,"id") == J.S(a,"id"))))) continue;
                    if (!rows.Any(r => J.B(r,"ok"))) continue;
                    title = "Включили " + Plural(rows.Count(r => J.B(r,"ok")),"настройку","настройки","настроек");
                }
                else if (!lost) title = "Вернули " + (rows.Any(r => J.S(r,"id") == "ALL") ? "всё" : Plural(rows.Count(r => J.B(r,"ok")),"настройку","настройки","настроек"));
                string detail = at.ToString("HH:mm") + " · " + (lost ? "вернуть нельзя" : command == "apply" ? "потом вернули" : "снова как было");
                yield return Tuple.Create(at, (UIElement)FeedRow(title, detail, null, () =>
                {
                    var d = new StackPanel();
                    foreach (var r in rows) d.Children.Add(T((J.B(r,"ok") ? "" : "Не подтвердилось: ") + (lost ? J.S(r,"id") : J.S(r,"id") == "ALL" ? "Все настройки" : SettingName(J.S(r,"id"))),13,J.B(r,"ok") ? "Mut" : "Warn"));
                    if (command == "apps") d.Children.Add(T("Приложение можно снова скачать в Microsoft Store.",13,"Mut"));
                    return d;
                }));
            }
        }

        async Task ForgetOperation(Dictionary<string, object> op)
        {
            if (!Ask("Убрать запись из истории?", "Настройки Windows останутся такими, какие они сейчас. Вернуть прежние значения через Nolagi после этого не получится.", "Убрать запись")) return;
            try
            {
                string flags = J.B(op,"legacy") ? " -ConfirmLegacy" : "";
                undoCount = (int)J.N(await Bridge.Run("forget-operation" + flags, new List<string>{ J.S(op,"id") }, null), "undoCount");
            }
            catch (Exception ex) { Tell("Не удалось убрать запись", "Ничего не изменилось.\n\n" + ex.Message); }
            ShowUndo();
        }

        async Task ReturnSelected(List<string> ids)
        {
            try { await ReadHistory(); }
            catch (Exception ex) { Tell("Не удалось прочитать историю", "Ничего не изменилось. Откройте «Историю» и повторите.\n\n" + ex.Message); return; }
            await ChangeHistory("undo", null, ids);
        }

        async Task ChangeHistory(string command, Dictionary<string, object> op, List<string> ids, bool reviewed = false)
        {
            if (tracker != null && tracker.Recording) { Tell("Идёт замер FPS", "Остановите запись и повторите."); return; }
            string operationId = J.S(op,"id");
            bool force = command.EndsWith(" -Force");
            var affected = operations.Where(x => op != null ? J.S(x,"id") == operationId :
                ids == null || J.A(x,"actions").Any(a => ids.Contains(J.S(a,"id")))).ToList();
            bool resume = command == "resume", applying = resume && J.S(op,"kind") != "undo";
            bool old = affected.Any(x => J.B(x,"legacy")) || J.B(op,"legacy");
            bool steam = affected.Any(x => J.B(x,"needsSteamClosed")) || J.B(op,"needsSteamClosed");
            string caption = resume ? "Закончить" : command == "undoall" ? "Вернуть всё" : command == "undo" ? "Вернуть настройку" : "Вернуть как было";
            string body = applying ? "Nolagi продолжит с незавершённого шага." :
                "Поставим значения, которые были до Nolagi. То, что вы потом меняли сами, не тронем.";
            if (force)
            {
                var changed = affected.SelectMany(x => J.A(x,"actions")).SelectMany(a => J.A(a,"steps")).Where(x => J.S(x,"status") == "conflict")
                    .Select(x => J.S(x,"title") + "\nсейчас " + J.S(x,"current") + ", будет " + J.S(x,"before")).Take(8).ToArray();
                caption = "Вернуть прежнее";
                body = "Эти значения изменили после Nolagi. Они будут заменены:\n\n" + string.Join("\n", changed);
            }
            if (!reviewed && !Ask(caption + "?", body, caption)) return;
            string flags = "";
            if (old)
            {
                var names = affected.Where(x => J.B(x,"legacy")).SelectMany(x => J.A(x,"actions"))
                    .Where(a => ids == null || ids.Contains(J.S(a,"id"))).Select(a => J.S(a,"title")).Distinct().ToArray();
                if (Ask("В старых записях нет владельца", string.Join("\n",names) + "\n\nПодтвердите, только если эти записи ваши.",
                    "Это мои записи", "Пропустить старые", true)) flags = " -ConfirmLegacy";
                else if (affected.All(x => J.B(x,"legacy"))) return;
            }
            if (applying && steam)
            {
                var choice = await ChooseSteamAccount();
                if (choice == null) return;
                flags += choice;
            }
            var selection = op == null ? ids : new List<string>{ operationId };
            await WithSteamClosed(steam, async () =>
            {
                var progress = ShowOverlay(applying ? "Заканчиваем настройку" : "Возвращаем настройки");
                var lines = new List<Tuple<bool,string,string>>();
                var outcomes = new List<KeyValuePair<string,bool>>();
                string title, note = null; bool broken = false;
                try
                {
                    var result = await Bridge.Run(command + flags, selection, msg => {
                        if (J.S(msg,"t") == "progress") Dispatcher.BeginInvoke(new Action(() =>
                            progress.Progress(J.N(msg,"i"), J.N(msg,"n"), J.S(msg,"text"))));
                        if (J.S(msg,"t") != "item") return;
                        string id = J.S(msg,"id"), name = J.S(msg,"title"), status = J.S(msg,"status");
                        bool ok = J.B(msg,"ok") && (status == "" || status == "ok");
                        outcomes.Add(new KeyValuePair<string,bool>(id,ok));
                        lines.Add(Tuple.Create(ok, name.Length > 0 ? name : SettingName(id),
                            (applying ? "" : ResultLabel(status) + ". ") + J.S(msg,"msg")));
                    });
                    undoCount = (int)J.N(result,"undoCount");
                    title = applying ? "Включили " + outcomes.Count(x => x.Value) + " из " + outcomes.Count : ReturnSummary(result);
                    note = RestartNote(outcomes.Where(x => x.Value).Select(x => x.Key).ToList());
                    if (!applying) cfg.Watched.RemoveAll(id => outcomes.Any(x => x.Key == id && x.Value));
                    if (outcomes.Count > 0)
                    {
                        cfg.RecordChanges(applying ? "apply" : "undo", outcomes);
                        historyWriteFailed = !cfg.Save();
                        // только настройки из каталога: имена программ и сетевых адаптеров с ПК не уходят
                        var known = outcomes.Where(x => items.Any(i => i.Id == x.Key)).ToList();
                        if (known.Count > 0) Telemetry.Send(applying ? "apply" : "rollback", known);
                    }
                    homeHealth = null; healthError = null; homeCheckStarted = false;
                    var state = await Bridge.Run("state", null, null);
                    BuildItems(J.A(state,"actions")); UpdateGuard();
                    await ReadHistory();
                    if (navSet.IsChecked == true) ShowSettings();
                    if (navUndo.IsChecked == true) ShowUndo();
                    StartHomeCheck();
                }
                catch (Exception ex)
                {
                    title = "Ошибка: " + ex.Message;
                    note = "Часть изменений могла сохраниться. Откройте «Историю»: там видно, что изменилось.";
                    broken = true;
                }
                if (broken) { try { await ReadHistory(); } catch { } }
                progress.Done(title, lines, note);
            }, null);
        }
    }
}
