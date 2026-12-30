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
        bool historyRunning;

        static string OperationDate(string raw)
        {
            DateTime at;
            if (!DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out at)) return "Прежняя версия";
            return at.Date == DateTime.Today ? "Сегодня, " + at.ToString("HH:mm") : at.ToString("dd.MM.yyyy, HH:mm");
        }

        static string ResultLabel(string status)
        {
            switch (status)
            {
                case "conflict": return "Изменено не Nolagi. Оставлено как есть";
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
            return "Возвращено " + J.N(r,"ok") + " · пропущено " + J.N(r,"skipped")
                + " · не удалось " + J.N(r,"failed") + " · изменено не Nolagi " + J.N(r,"conflicts");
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
            body.Children.Add(T(undo ? "Возврат прервался" : "Настройка прервалась",18,"Txt",FontWeights.SemiBold));
            body.Children.Add(T(undo ? "Проверьте оставшиеся записи и закончите возврат." :
                "Часть изменений могла сохраниться. Закончите операцию или верните прежние значения.",14,"Mut"));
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
            var body = new StackPanel { MaxWidth = 880, HorizontalAlignment = HorizontalAlignment.Left };
            body.Children.Add(T("Читаю журнал и сверяю настройки…",14,"Mut"));
            SetPage(PageFrame("Откат", "Очищенные файлы и удалённые приложения вернуть нельзя.", Scroll(body)));
            try
            {
                await ReadHistory();
                if (navUndo.IsChecked != true || pageId != historyGeneration) return;
                body.Children.Clear();
                if (pendingOperation != null) body.Children.Add(InterruptedCard(pendingOperation));
                var controls = new WrapPanel { Margin = new Thickness(0,0,0,12) };
                var all = HistoryButton("Вернуть всё", () => ChangeHistory("undoall",null,null));
                all.IsEnabled = operations.Count != 0;
                controls.Children.Add(all);
                controls.Children.Add(HistoryButton("Обновить", () => { ShowUndo(); return Task.FromResult(true); }, "Link"));
                body.Children.Add(controls);
                if (operations.Count == 0) body.Children.Add(T("В журнале пока нет настроек для возврата.",14,"Mut"));
                foreach (var op in operations) body.Children.Add(OperationCard(op));
                AddOldHistory(body);
            }
            catch (Exception ex)
            {
                if (pageId != historyGeneration) return;
                body.Children.Clear();
                body.Children.Add(T("Не удалось прочитать журнал. Настройки не менялись. Закройте другие копии Nolagi и повторите."));
                body.Children.Add(new Expander { Header = "Подробности", Content = T(ex.Message,13,"Mut"), Foreground = Res("Txt") });
                body.Children.Add(HistoryButton("Повторить", () => { ShowUndo(); return Task.FromResult(true); }));
            }
        }

        Border OperationCard(Dictionary<string, object> op)
        {
            var actions = J.A(op,"actions");
            var content = new StackPanel();
            content.Children.Add(T(OperationDate(J.S(op,"at")),13,"Mut"));
            string first = actions.Count == 0 ? "Прежняя операция" : J.S(actions[0],"title");
            if (string.IsNullOrWhiteSpace(first)) first = J.S(actions[0],"id");
            content.Children.Add(T(first + (actions.Count > 1 ? " и ещё " + (actions.Count-1) : ""),16,"Txt",FontWeights.SemiBold));
            if (J.B(op,"legacy")) content.Children.Add(T("Старый журнал. Неизвестно, кто менял эти настройки.",14,"Warn"));
            if (actions.Any(a => J.A(a,"steps").Any(st => J.S(st,"status") == "conflict")))
                content.Children.Add(T("Есть изменения, сделанные после Nolagi. Они останутся как есть.",14,"Warn"));
            var details = new StackPanel();
            details.Children.Add(T("Операция " + J.S(op,"id"),13,"Mut"));
            foreach (var entry in actions)
            {
                var item = entry;
                details.Children.Add(T(J.S(item,"title"),14,"Txt",FontWeights.SemiBold));
                foreach (var step in J.A(item,"steps"))
                {
                    string status = J.S(step,"status");
                    string result = status == "ok" ? "Проверено" : ResultLabel(status);
                    details.Children.Add(T(J.S(step,"title") + " · " + result,13,status == "conflict" ? "Warn" : "Txt"));
                    details.Children.Add(T("Было " + J.S(step,"before") + "   →   Nolagi " + J.S(step,"after") +
                        "   ·   Сейчас " + J.S(step,"current"),13,"Mut"));
                }
                string id = J.S(item,"id");
                if (id != "") details.Children.Add(HistoryButton("Вернуть эту настройку", () => ChangeHistory("undo",null,new List<string>{id}),"Link"));
            }
            content.Children.Add(new Expander { Header="Подробнее",Content=details,Foreground=Res("Txt"),Margin=new Thickness(0,6,0,0) });
            var back = HistoryButton("Вернуть операцию", () => ChangeHistory("undo-operation",op,null));
            var tools = new WrapPanel(); tools.Children.Add(back);
            var steps = actions.SelectMany(a => J.A(a,"steps")).ToList();
            if (steps.Any(st => J.S(st,"status") == "conflict"))
                tools.Children.Add(HistoryButton("Всё равно вернуть прежнее", () => ChangeHistory("undo-operation -Force",op,null),"Link"));
            // вернуть нечего (службу удалили, значение поменяли сами): запись не должна висеть в журнале вечно
            if (steps.Count > 0 && steps.All(st => J.S(st,"status") != "ok" && J.S(st,"status") != "pending" && J.S(st,"status") != "replaced" && J.S(st,"status") != "unreadable"))
                tools.Children.Add(HistoryButton("Оставить как есть и убрать запись", () => ForgetOperation(op),"Link"));
            content.Children.Add(tools);
            var card = Card(content); card.Margin = new Thickness(0,0,0,10); return card;
        }

        async Task ForgetOperation(Dictionary<string, object> op)
        {
            if (!Ask("Убрать запись из журнала?", "Настройки Windows останутся такими, какие они сейчас. Вернуть прежние значения через Nolagi после этого не получится.", "Убрать запись")) return;
            try
            {
                string flags = J.B(op,"legacy") ? " -ConfirmLegacy" : "";
                undoCount = (int)J.N(await Bridge.Run("forget-operation" + flags, new List<string>{ J.S(op,"id") }, null), "undoCount");
            }
            catch (Exception ex) { Tell("Не удалось убрать запись", "Журнал и настройки не изменились.\n\n" + ex.Message); }
            ShowUndo();
        }

        async Task ReturnSelected(List<string> ids)
        {
            try { await ReadHistory(); }
            catch (Exception ex) { Tell("Не удалось проверить журнал", "Ничего не меняли. Откройте журнал и повторите.\n\n" + ex.Message); return; }
            await ChangeHistory("undo", null, ids, true);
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
            string caption = resume ? "Закончить" : command == "undoall" ? "Вернуть всё" : command == "undo" ? "Вернуть настройку" : "Вернуть операцию";
            string body = applying ? "Nolagi продолжит с незавершённого шага." :
                "Уже изменённые вручную значения останутся как есть. Для части настроек потребуется перезагрузка.";
            if (force)
            {
                var changed = affected.SelectMany(x => J.A(x,"actions")).SelectMany(a => J.A(a,"steps")).Where(x => J.S(x,"status") == "conflict")
                    .Select(x => J.S(x,"title") + "\nсейчас " + J.S(x,"current") + ", будет " + J.S(x,"before")).Take(8).ToArray();
                caption = "Вернуть прежнее";
                body = "Эти значения изменили после Nolagi. Они будут заменены:\n\n" + string.Join("\n", changed);
            }
            if (command == "undo" && !reviewed) body = "Будут проверены все записи этой настройки.\n" + body;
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
                var progress = ShowOverlay(applying ? "Продолжаю настройку" : "Возвращаю настройки");
                var lines = new List<Tuple<bool,string,string>>();
                var outcomes = new List<KeyValuePair<string,bool>>();
                string title, note = null;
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
                    title = applying ? "Подтверждено " + outcomes.Count(x => x.Value) + " из " + outcomes.Count : ReturnSummary(result);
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
                    note = "Часть изменений могла сохраниться. Обновите журнал перед повтором.";
                }
                if (note != null) { try { await ReadHistory(); } catch { } }
                progress.Done(title, lines, note);
            }, null);
        }
    }
}
