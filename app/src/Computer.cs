// Nolagi.exe - раздел «Компьютер»: проверка, очистка, автозагрузка, приложения и ремонт. C# 5.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Pckit
{
    public partial class MainWindow
    {
        // =================================================================== Очистка

        List<Dictionary<string, object>> cleanItems;
        readonly Dictionary<string, CheckBox> cleanChecks = new Dictionary<string, CheckBox>();
        Task<Dictionary<string, object>> cleanScan, cleanShown;   // one scan at a time, reused when the tab is reopened
        TextBlock cleanScanText;

        async void ShowClean()
        {
            if (cleanItems == null)
            {
                var wait = (StackPanel)Waiting("Считаем временные файлы и кэши");
                cleanScanText = T("", 13, "Mut"); cleanScanText.HorizontalAlignment = HorizontalAlignment.Center;
                wait.Children.Add(cleanScanText);
                SetPage(PageFrame("Очистка", null, wait));
                if (cleanScan == null)
                    cleanScan = Bridge.Run("clean-list", null, m => Dispatcher.BeginInvoke(new Action(() => { if (J.S(m, "t") == "progress" && cleanScanText != null) cleanScanText.Text = J.S(m, "text"); })));
                var task = cleanScan;
                try
                {
                    var res = await task;
                    if (cleanItems == null) cleanItems = J.A(res, "items").Where(x => J.B(x, "readOnly") || J.S(x, "token").Length > 0).ToList();
                }
                catch (Exception ex)
                {
                    if (cleanScan == task) cleanScan = null;
                    if (navClean.IsChecked == true) SetPage(PageFrame("Очистка", null, Failed("Не удалось посмотреть, что занимает место", ex.Message, ShowClean)));
                    return;
                }
                if (cleanScan == task) cleanScan = null;
                if (navClean.IsChecked != true) return;
                if (cleanShown == task) return;   // another call already rendered this result
                cleanShown = task;
            }
            cleanChecks.Clear();
            var list = new StackPanel { MaxWidth = PageWidth };
            foreach (var grp in cleanItems.GroupBy(x => J.S(x, "group")))
            {
                list.Children.Add(new TextBlock { Text = grp.Key, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 6, 0, 8) });
                var cl = new StackPanel();
                bool first = true;
                foreach (var x in grp.OrderByDescending(x => J.N(x, "sizeMb")))
                {
                    var g = new Grid();
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
                    g.ColumnDefinitions.Add(new ColumnDefinition());
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    bool canDelete = !J.B(x, "readOnly") && J.S(x, "token").Length > 0;
                    if (canDelete)
                    {
                        var c = new CheckBox { Style = St("Chk"), IsChecked = J.B(x, "suggested") && J.N(x, "sizeMb") >= 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
                        cleanChecks[J.S(x, "id")] = Named(c, J.S(x, "title"));
                        g.Children.Add(c);
                    }
                    var sp = new StackPanel();
                    sp.Children.Add(T(J.S(x, "title"), 14, "Txt", FontWeights.SemiBold));
                    if (J.S(x, "what").Length > 0) sp.Children.Add(new TextBlock { Text = J.S(x, "what"), FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
                    if (J.S(x, "note").Length > 0) sp.Children.Add(new TextBlock { Text = J.S(x, "note"), FontSize = 13, Foreground = Res("Warn"), TextWrapping = TextWrapping.Wrap });
                    var detail = T(J.S(x, "where"), 13, "Mut");
                    if (canDelete)
                    {
                        bool drivers = J.S(x, "id") == "drivers.old";
                        string header = drivers ? "Список драйверов" : "Расположение";
                        var expand = Btn(header, "Link");
                        expand.HorizontalAlignment = HorizontalAlignment.Left;
                        detail.Visibility = Visibility.Collapsed;
                        expand.Click += (sender, args) =>
                        {
                            bool show = detail.Visibility != Visibility.Visible;
                            detail.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                            expand.Content = show ? "Скрыть подробности" : header;
                        };
                        sp.Children.Add(expand);
                    }
                    else if (J.N(x, "sizeMb") < 0) sp.Children.Add(T("Размер недоступен. Удаление выключено.", 13, "Warn"));
                    sp.Children.Add(detail);
                    Grid.SetColumn(sp, 1);
                    var size = new TextBlock { Text = CleanSize(x), FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 0, 0, 0) };
                    Grid.SetColumn(size, 2);
                    g.Children.Add(sp); g.Children.Add(size);
                    var row = new Border { Padding = new Thickness(16, 12, 16, 12), BorderBrush = Res("Line"), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0), Child = g };
                    first = false;
                    cl.Children.Add(row);
                }
                list.Children.Add(new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = cl, Margin = new Thickness(0, 0, 0, 16) });
            }
            if (cleanChecks.Count == 0) list.Children.Add(T("Удалять нечего: временных файлов почти нет.", 15, "Mut"));
            var refresh = Btn("Проверить снова", "Link");
            refresh.HorizontalAlignment = HorizontalAlignment.Left;
            refresh.Click += (sender, args) => { cleanItems = null; ShowClean(); };
            list.Children.Add(refresh);
            var sv = Scroll(list);

            var info = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = Res("Mut") };
            var go = Btn("Посмотреть и удалить", "Primary");
            Action upd = () =>
            {
                var sel = cleanItems.Where(x => cleanChecks.ContainsKey(J.S(x, "id")) && cleanChecks[J.S(x, "id")].IsChecked == true).ToList();
                double mb = sel.Sum(x => Math.Max(0, J.N(x, "sizeMb")));
                info.Text = sel.Count == 0 ? "Ничего не выбрано" : "Освободится примерно " + (mb < 1 ? "меньше 1 МБ" : Mb(mb)) + ". Вернуть удалённое нельзя.";
                go.IsEnabled = sel.Count > 0;
            };
            foreach (var c in cleanChecks.Values) c.Click += (s, e) => upd();
            upd();
            go.Click += async (s, e) =>
            {
                var ids = cleanChecks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
                var titles = cleanItems.ToDictionary(x => J.S(x, "id"), x => J.S(x, "title"));
                var selected = cleanItems.Where(x => ids.Contains(J.S(x, "id"))).ToList();
                if (selected.Count == 0) return;
                var summary = selected.Select(x => "• " + J.S(x, "title") + " · " + CleanSize(x) +
                    (J.S(x, "id") == "drivers.old" ? " · пакетов " : " · объектов ") + (int)J.N(x, "count") + "\n" + J.S(x, "where"));
                if (!Ask("Удалить выбранное?", "Вернуть нельзя. Проверьте все пункты перед удалением.\n\n" +
                    string.Join("\n\n", summary), "Удалить", "Отмена", true)) return;
                var confirmed = selected.Select(x => J.S(x, "id") + ":" + J.S(x, "token")).ToList();
                var ov = ShowOverlay("Удаляем файлы");
                var lines = new List<Tuple<bool, string, string>>();
                string head;
                try
                {
                    var res = await Bridge.Run("clean", confirmed, m => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        string t = J.S(m, "t");
                        if (t == "progress") ov.Progress(J.N(m, "i") - 1, J.N(m, "n"), J.S(m, "text"));
                        else if (t == "item") lines.Add(Tuple.Create(J.B(m, "ok"), titles.ContainsKey(J.S(m, "id")) ? titles[J.S(m, "id")] : J.S(m, "id"), J.S(m, "msg")));
                    })));
                    head = "Освободили " + Mb(J.N(res, "freedMb"));
                    cfg.RecordNote("clean", "Удалили временные файлы, " + Mb(J.N(res, "freedMb")), selected.Select(x => J.S(x, "title"))); cfg.Save();
                    MarkUseful();
                }
                catch (Exception ex) { head = "Ошибка: Очистка прервалась, часть файлов могла удалиться. " + ex.Message; }
                ov.Done(head, lines, "Занятые файлы пропускаются. Если список изменился, проверьте эту категорию снова.");
                cleanItems = null;
                ShowClean();
            };
            SetPage(PageFrame("Очистка", "Отмечены только обычные кэши браузеров и лаунчеров. Перед удалением покажем список.", sv, cleanChecks.Count > 0 ? BottomBar(info, go) : null));
        }

        static string CleanSize(Dictionary<string, object> x)
        {
            double mb = J.N(x, "sizeMb");
            if (mb < 0) return "Нет данных";
            return mb < 1 && J.N(x, "count") > 0 ? "< 1 МБ" : Mb(mb);
        }

        static string Mb(double mb)
        {
            if (mb < 0) return "?";
            return mb >= 1024 ? (mb / 1024).ToString("0.0") + " ГБ" : mb.ToString("0") + " МБ";
        }

        // =================================================================== Автозагрузка

        Task<Dictionary<string, object>> startupScan, startupShown;

        async void ShowStartup()
        {
            SetPage(PageFrame("Автозагрузка", null, Waiting("Смотрим, что запускается вместе с Windows")));
            if (startupScan == null) startupScan = Bridge.Run("startup-list", null, null);
            var task = startupScan;
            List<Dictionary<string, object>> list;
            try { list = J.A(await task, "items"); }
            catch (Exception ex)
            {
                if (startupScan == task) startupScan = null;
                if (navStart.IsChecked == true) SetPage(PageFrame("Автозагрузка", null, Failed("Не удалось прочитать автозагрузку", ex.Message, ShowStartup)));
                return;
            }
            if (startupScan == task) startupScan = null;
            if (navStart.IsChecked != true) return;
            if (startupShown == task) return;   // another call already rendered this result
            startupShown = task;

            var checks = new Dictionary<string, CheckBox>();
            var outer = new StackPanel { MaxWidth = PageWidth };
            Func<string, string, List<Dictionary<string, object>>, StackPanel> section = (title, hint, rows) =>
            {
                var cl0 = new StackPanel();
                if (rows.Count == 0) return cl0;
                var head = new StackPanel { Margin = new Thickness(2, outer.Children.Count == 0 ? 0 : 18, 0, 8) };
                head.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold });
                head.Children.Add(new TextBlock { Text = hint, FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
                outer.Children.Add(head);
                outer.Children.Add(new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = cl0 });
                return cl0;
            };
            var apps = list.Where(x => J.S(x, "kind") != "task").ToList();
            var tasks = list.Where(x => J.S(x, "kind") == "task").ToList();
            var clApps = section("Программы", "Запускаются при входе в Windows.", apps);
            var clTasks = section("Задачи при входе и по расписанию", "Сторонние задачи планировщика: обновлялки и помощники программ. Системные задачи Windows здесь не показываются. Можно только включить или отключить, ничего не удаляется.", tasks);
            StackPanel cl = null;
            bool first = true;
            foreach (var x in apps.OrderBy(x => J.B(x, "enabled") ? 0 : 1).ThenBy(x => J.S(x, "name"))
                .Concat(tasks.OrderBy(x => J.B(x, "enabled") ? 0 : 1).ThenBy(x => J.S(x, "name"))))
            {
                var target = J.S(x, "kind") == "task" ? clTasks : clApps;
                if (target != cl) { cl = target; first = true; }
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var c = new CheckBox { Style = St("Chk"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
                checks[J.S(x, "id")] = Named(c, J.S(x, "name"));
                var sp = new StackPanel();
                var tl = new WrapPanel();
                string shown = System.Text.RegularExpressions.Regex.IsMatch(J.S(x, "name"), "AutoLaunch_[0-9A-F]{16,}$") && J.S(x, "description").Length > 0 ? J.S(x, "description") : J.S(x, "name");
                tl.Children.Add(new TextBlock { Text = shown, ToolTip = J.S(x, "name"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 0) });
                string adv = J.S(x, "advice");
                if (adv == "off") tl.Children.Add(Pill("можно отключить", "AccSoft", "Acc", J.S(x, "adviceNote")));
                else if (adv == "keep") tl.Children.Add(Pill("лучше оставить", "WarnSoft", "Warn", J.S(x, "adviceNote")));
                sp.Children.Add(tl);
                string d = (J.S(x, "description") + (J.S(x, "publisher").Length > 0 ? " · " + J.S(x, "publisher") : "")).Trim(' ', '·');
                if (d.Length > 0) sp.Children.Add(new TextBlock { Text = d, FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
                if (J.S(x, "kind") == "task" && J.S(x, "where").Length > 0)
                    sp.Children.Add(new TextBlock { Text = "Когда: " + J.S(x, "where").Replace("планировщик: ", ""), FontSize = 13, Foreground = Res("Txt"), TextWrapping = TextWrapping.Wrap });
                if (J.S(x, "adviceNote").Length > 0) sp.Children.Add(new TextBlock { Text = J.S(x, "adviceNote"), FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
                Grid.SetColumn(sp, 1);
                bool en = J.B(x, "enabled");
                var b = Pill(en ? "Запускается" : "Отключено", en ? "OkSoft" : "Bg", en ? "Ok" : "Mut", null); b.VerticalAlignment = VerticalAlignment.Top;
                Grid.SetColumn(b, 2);
                g.Children.Add(c); g.Children.Add(sp); g.Children.Add(b);
                cl.Children.Add(new Border { Padding = new Thickness(16, 12, 16, 12), BorderBrush = Res("Line"), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0), Child = g });
                first = false;
            }
            var sv = Scroll(outer);

            var info = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = Res("Mut") };
            var onB = Btn("Включить");
            var offB = Btn("Отключить", "Primary"); offB.Margin = new Thickness(8, 0, 0, 0);
            Action upd = () =>
            {
                int n = checks.Values.Count(c => c.IsChecked == true);
                info.Text = n == 0 ? "Отметьте программы или задачи" : "Выбрано: " + n;
                onB.IsEnabled = offB.IsEnabled = n > 0;
            };
            foreach (var c in checks.Values) c.Click += (s, e) => upd();
            upd();
            Func<string, Task> run = async (cmd) =>
            {
                var ids = checks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
                var ov = ShowOverlay(cmd == "startup-off" ? "Отключаем автозагрузку" : "Включаем автозагрузку");
                var lines = new List<Tuple<bool, string, string>>();
                string head;
                try
                {
                    var r = await Bridge.Run(cmd, ids, m => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        string t = J.S(m, "t");
                        if (t == "progress") ov.Progress(J.N(m, "i"), J.N(m, "n"), J.S(m, "text"));
                        else if (t == "item") lines.Add(Tuple.Create(J.B(m, "ok"), J.S(m, "name"), J.S(m, "msg")));
                    })));
                    head = "Готово: " + J.N(r, "ok") + (J.N(r, "failed") > 0 ? ", не получилось: " + J.N(r, "failed") : "");
                }
                catch (Exception ex) { head = "Ошибка: " + ex.Message; }
                ov.Done(head, lines, "Заработает при следующем входе в Windows. Вернуть можно в «Истории».");
                homeCheckStarted = false; StartHomeCheck();
                ShowStartup();
            };
            onB.Click += async (s, e) => await run("startup-on");
            offB.Click += async (s, e) => await run("startup-off");
            if (checks.Count == 0) outer.Children.Add(Card(T("Лишних программ в автозагрузке нет.", 14, "Mut")));
            SetPage(PageFrame("Автозагрузка", "Чем меньше лишнего запускается с Windows, тем меньше фона в игре.", sv, checks.Count > 0 ? BottomBar(info, onB, offB) : null));
        }

        // =================================================================== Проверка и ремонт

        static Border Section(UIElement child, double top = 0)
        {
            return new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, top, 0, 0), Child = child };
        }

        static StackPanel SectionHead(string title, string hint, bool first)
        {
            var h = new StackPanel { Margin = new Thickness(2, first ? 0 : 20, 0, 8) };
            h.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold });
            if (!string.IsNullOrEmpty(hint)) h.Children.Add(new TextBlock { Text = hint, FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
            return h;
        }

        /// One overlay run of a bridge command whose progress has no counter (n = 0 means «just show the text»).
        async Task<Dictionary<string, object>> RunTool(string title, string cmd, List<string> ids, List<Tuple<bool, string, string>> lines, Overlay ov)
        {
            return await Bridge.Run(cmd, ids, m => Dispatcher.BeginInvoke(new Action(() =>
            {
                string t = J.S(m, "t");
                if (t == "progress")
                {
                    if (J.N(m, "n") > 0) ov.Progress(J.N(m, "i"), J.N(m, "n"), J.S(m, "text"));
                    else { ov.Step.Text = J.S(m, "text"); ov.Counter.Text = ""; }
                }
                else if (t == "item" && lines != null) lines.Add(Tuple.Create(J.B(m, "ok"), J.S(m, "name"), J.S(m, "msg")));
            })));
        }

        async void ShowCheck()
        {
            SetPage(PageFrame("Проверка", null, Waiting("Проверяем память, диск, видеокарту и настройки")));
            List<Dictionary<string, object>> found;
            try { found = await Health(false); }
            catch (Exception ex)
            {
                if (navCheck.IsChecked == true) SetPage(PageFrame("Проверка", null, Failed("Не удалось закончить проверку", ex.Message, ShowCheck)));
                return;
            }
            if (navCheck.IsChecked != true) return;

            var outer = new StackPanel { MaxWidth = PageWidth };
            var order = new Dictionary<string, int> { { "bad", 0 }, { "warn", 1 }, { "error", 2 }, { "unknown", 3 }, { "info", 4 }, { "ok", 5 } };
            var list = new StackPanel();
            bool first = true;
            foreach (var f in found.OrderBy(x => order.ContainsKey(J.S(x, "severity")) ? order[J.S(x, "severity")] : 9))
            {
                string sev = J.S(f, "severity");
                string label = sev == "error" ? "не удалось проверить" : sev == "unknown" ? "нет данных" : sev == "ok" ? "в порядке" : sev == "info" ? "к сведению" : sev == "warn" ? "обратите внимание" : "есть проблема";
                string bg = sev == "bad" ? "BadSoft" : sev == "warn" ? "WarnSoft" : sev == "ok" ? "OkSoft" : "Bg";
                string fg = sev == "bad" ? "Bad" : sev == "warn" ? "Warn" : sev == "ok" ? "Ok" : "Mut";
                var sp = new StackPanel();
                var tl = new WrapPanel();
                tl.Children.Add(Pill(label, bg, fg, null));
                tl.Children.Add(new TextBlock { Text = J.S(f, "title"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
                sp.Children.Add(tl);
                if (J.S(f, "detail").Length > 0) sp.Children.Add(new TextBlock { Text = J.S(f, "detail"), FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
                if (J.S(f, "hint").Length > 0) sp.Children.Add(new TextBlock { Text = J.S(f, "hint"), FontSize = 13, Foreground = Res("Txt"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
                var fixIt = FindingAction(f, true);
                if (fixIt != null)
                {
                    var go = Btn(fixIt.Item1); go.HorizontalAlignment = HorizontalAlignment.Left; go.Margin = new Thickness(0, 6, 0, 0);
                    go.Click += (s, e) => fixIt.Item2();
                    sp.Children.Add(go);
                }
                list.Children.Add(new Border { Padding = new Thickness(0, first ? 0 : 10, 0, 10), BorderBrush = Res("Line"), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0), Child = sp });
                first = false;
            }
            var again = Btn("Проверить заново", "Link"); again.HorizontalAlignment = HorizontalAlignment.Left; again.Margin = new Thickness(0, 4, 0, 2);
            again.Click += (s, e) => { homeHealth = null; ShowCheck(); };
            list.Children.Add(again);
            outer.Children.Add(Section(list));

            SetPage(PageFrame("Проверка", null, Scroll(outer)));
        }

        /// «Ремонт»: каждая строка — жалоба человека, а не название утилиты.
        void ShowRepair()
        {
            var outer = new StackPanel { MaxWidth = PageWidth };
            var rep = new StackPanel();
            Func<string, string, Button, Grid> toolRow = (title, text, btn) =>
            {
                var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var t = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
                t.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
                t.Children.Add(new TextBlock { Text = text, FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
                btn.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(btn, 1);
                g.Children.Add(t); g.Children.Add(btn);
                return g;
            };
            var sfcBtn = Btn("Проверить файлы");
            sfcBtn.Click += async (s, e) =>
            {
                if (!Ask("Проверить системные файлы Windows?", "Windows проверит и восстановит свои файлы (DISM и SFC). Это 10–30 минут, нужен интернет. Пользоваться ПК можно, но лучше не играть.", "Проверить")) return;
                var ov = ShowOverlay("Проверяем файлы Windows");
                ov.Step.Text = "Запускаю…"; ov.Counter.Text = "";
                string head, note;
                try
                {
                    var r = await RunTool("", "repair-system", null, null, ov);
                    string sfc = J.S(r, "sfc");
                    bool dismOk = J.N(r, "dism") == 0;
                    head = sfc == "clean" ? "Повреждений не найдено" : sfc == "repaired" ? "Найдены и исправлены повреждения" : sfc == "broken" ? "Часть файлов исправить не удалось" : "Проверка завершена";
                    note = (dismOk ? "Хранилище компонентов в порядке. " : "DISM не смог проверить хранилище (код " + J.N(r, "dism") + ") — нужен интернет. ")
                        + (sfc == "repaired" ? "Перезагрузите ПК." : sfc == "broken" ? "Перезагрузите ПК и запустите проверку ещё раз. Если не поможет — нужна переустановка Windows поверх (с сохранением файлов)." : "");
                }
                catch (Exception ex) { head = "Ошибка: " + ex.Message; note = ""; }
                ov.Done(head, new List<Tuple<bool, string, string>>(), note);
            };
            var netBtn = Btn("Сбросить сеть");
            netBtn.Click += async (s, e) =>
            {
                if (!Ask("Сбросить настройки сети?", "Winsock, TCP/IP и кэш DNS вернутся к заводским. Помогает, когда пропал интернет или не грузятся сайты.\n\nРучные настройки IP, DNS и некоторых VPN придётся задать заново. После сброса нужна перезагрузка.", "Сбросить сеть", "Отмена", true)) return;
                var ov = ShowOverlay("Сбрасываем сеть");
                var lines = new List<Tuple<bool, string, string>>();
                string head;
                try { var r = await RunTool("", "repair-network", null, lines, ov); head = J.N(r, "failed") > 0 ? "Сделано не всё" : "Сеть сброшена"; }
                catch (Exception ex) { head = "Ошибка: " + ex.Message; }
                ov.Done(head, lines, "Перезагрузите компьютер, чтобы сеть заработала с новыми настройками."); if (!head.StartsWith("Ошибка")) MarkReboot();
            };
            rep.Children.Add(toolRow("Игры или Windows вылетают", "Windows проверит свои файлы и починит повреждённые. 10–30 минут.", sfcBtn));
            rep.Children.Add(new Border { Height = 1, Background = Res("Line"), Margin = new Thickness(0, 8, 0, 8) });
            rep.Children.Add(toolRow("Пропал интернет", "Вернёт настройки сети к заводским. Понадобится перезагрузка.", netBtn));
            outer.Children.Add(Section(rep));

            // ---- DNS
            outer.Children.Add(SectionHead("Сайты открываются медленно", "Сравним серверы DNS: они находят адрес сайта по имени. На пинг в игре не влияет.", false));
            var dnsBox = new StackPanel();
            outer.Children.Add(Section(dnsBox));
            ShowDnsAdapters(dnsBox);

            // ---- BIOS: только перезагрузка в настройки и подсказки, сам Nolagi в BIOS ничего не пишет
            bool needXmp = (homeHealth ?? new List<Dictionary<string, object>>()).Any(f => J.S(f, "severity") != "ok" && J.S(f, "title").IndexOf("XMP", StringComparison.OrdinalIgnoreCase) >= 0);
            bool needRebar = (homeHealth ?? new List<Dictionary<string, object>>()).Any(f => J.S(f, "severity") != "ok" && J.S(f, "title").IndexOf("Resizable BAR", StringComparison.OrdinalIgnoreCase) >= 0);
            outer.Children.Add(SectionHead("Настройки BIOS", "Память на полной частоте и Resizable BAR включаются только там. Nolagi в BIOS ничего не меняет, а подскажет, где искать.", false));
            var biosBox = new StackPanel();
            biosBox.Children.Add(new TextBlock { Text = "Узнаём модель материнской платы…", Foreground = Res("Mut") });
            outer.Children.Add(Section(biosBox));
            LoadBiosBox(biosBox, needXmp, needRebar);

            SetPage(PageFrame("Ремонт", null, Scroll(outer)));
        }

        async void LoadBiosBox(StackPanel box, bool needXmp, bool needRebar)
        {
            Dictionary<string, object> b;
            try { b = J.O(await Bridge.Run("bios-info", null, null), "bios"); }
            catch (Exception ex) { box.Children.Clear(); box.Children.Add(new TextBlock { Text = "Не удалось определить плату: " + ex.Message, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap }); return; }
            box.Children.Clear();
            if (b == null) return;
            string board = (J.S(b, "maker") + " " + J.S(b, "model")).Trim();
            box.Children.Add(new TextBlock { Text = "Плата: " + (board.Length > 0 ? board : "не определена") + (J.S(b, "bios").Length > 0 ? " · BIOS " + J.S(b, "bios") : ""), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            Func<string, string, bool, UIElement> tip = (name, path, need) =>
            {
                var t = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(0, 6, 0, 0) };
                t.Inlines.Add(new System.Windows.Documents.Run(name + (need ? " (стоит включить)" : "") + ": ") { FontWeight = FontWeights.SemiBold, Foreground = need ? Res("Warn") : Res("Txt") });
                t.Inlines.Add(new System.Windows.Documents.Run(path) { Foreground = Res("Mut") });
                return t;
            };
            box.Children.Add(tip("XMP / EXPO", J.S(b, "xmp"), needXmp));
            box.Children.Add(tip("Resizable BAR", J.S(b, "rebar"), needRebar));
            box.Children.Add(new TextBlock { Text = "Сохранить и выйти — F10. Если после XMP ПК не запускается, подождите минуту (плата сама сбросит память) или выключите XMP обратно. " + (J.B(b, "known") ? "" : "Названия пунктов зависят от платы — ориентируйтесь на похожие."), FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
            var go = Btn("Перезагрузить в BIOS…"); go.HorizontalAlignment = HorizontalAlignment.Left; go.Margin = new Thickness(0, 10, 0, 0);
            if (!J.B(b, "uefi"))
            {
                go.IsEnabled = false;
                go.ToolTip = "Этот ПК загружается в режиме Legacy BIOS: перезагрузите его сами и нажимайте " + J.S(b, "key") + " при старте.";
            }
            go.Click += async (s, e) =>
            {
                if (!Ask("Перезагрузить ПК в BIOS?", "Компьютер перезагрузится через 5 секунд и откроет настройки BIOS. Сохраните открытые файлы и закройте игры.", "Перезагрузить", "Отмена", true)) return;
                try { await Bridge.Run("bios-restart", null, null); }
                catch (Exception ex) { Tell("Не получилось перезагрузить", ex.Message); }
            };
            box.Children.Add(go);
        }

        // =================================================================== Встроенные приложения

        async void ShowApps()
        {
            SetPage(PageFrame("Приложения", null, Waiting("Ищем встроенные приложения")));
            List<Dictionary<string, object>> list;
            try { list = J.A(await Bridge.Run("apps-list", null, null), "items"); }
            catch (Exception ex)
            {
                if (navApps.IsChecked == true) SetPage(PageFrame("Приложения", null, Failed("Не удалось получить список приложений", ex.Message, ShowApps)));
                return;
            }
            if (navApps.IsChecked != true) return;
            const string sub = "Приложения из комплекта Windows. Удалённое Nolagi вернуть не сможет, но его можно снова скачать в Microsoft Store.";
            if (list.Count == 0)
            {
                var empty = Card(T("Лишних приложений нет.", 14, "Mut")); empty.VerticalAlignment = VerticalAlignment.Top; empty.MaxWidth = PageWidth; empty.HorizontalAlignment = HorizontalAlignment.Left;
                SetPage(PageFrame("Приложения", sub, empty));
                return;
            }
            var checks = new Dictionary<string, CheckBox>();
            var cl = new StackPanel();
            bool first = true;
            foreach (var x in list.OrderBy(x => J.S(x, "level") == "safe" ? 0 : 1).ThenBy(x => J.S(x, "name")))
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                var c = new CheckBox { Style = St("Chk"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
                checks[J.S(x, "id")] = Named(c, J.S(x, "name"));
                var sp = new StackPanel();
                var tl = new WrapPanel();
                tl.Children.Add(new TextBlock { Text = J.S(x, "name"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 0) });
                if (J.S(x, "level") == "safe") tl.Children.Add(Pill("можно удалить", "AccSoft", "Acc", null));
                else tl.Children.Add(Pill("оставьте, если пользуетесь", "WarnSoft", "Warn", null));
                sp.Children.Add(tl);
                if (J.S(x, "level") != "safe" && J.S(x, "note").Length > 0 && J.S(x, "id") == "ONEDRIVE")
                    sp.Children.Add(new TextBlock { Text = J.S(x, "note"), FontSize = 13, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap });
                Grid.SetColumn(sp, 1);
                g.Children.Add(c); g.Children.Add(sp);
                cl.Children.Add(new Border { Padding = new Thickness(16, 11, 16, 11), BorderBrush = Res("Line"), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0), Child = g });
                first = false;
            }
            var body = new Border { Background = Res("Card"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = cl, VerticalAlignment = VerticalAlignment.Top, MaxWidth = PageWidth };
            var sv = Scroll(body);

            var info = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = Res("Mut") };
            var safeB = new Button { Content = "Выбрать ненужное", Style = St("Link"), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            var delB = Btn("Удалить", "Primary");
            Action upd = () =>
            {
                int n = checks.Values.Count(c => c.IsChecked == true);
                info.Text = n == 0 ? "Отметьте приложения" : "Выбрано: " + n;
                delB.IsEnabled = n > 0;
            };
            foreach (var c in checks.Values) c.Click += (s, e) => upd();
            safeB.Click += (s, e) => { foreach (var x in list) if (J.S(x, "level") == "safe") checks[J.S(x, "id")].IsChecked = true; upd(); };
            upd();
            delB.Click += async (s, e) =>
            {
                var ids = checks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
                if (!Ask("Удалить " + Plural(ids.Count, "приложение", "приложения", "приложений") + "?", "Nolagi не сможет их вернуть, только заново установить из Microsoft Store. Ваши файлы не затрагиваются.", "Удалить", "Отмена", true)) return;
                var ov = ShowOverlay("Удаляем приложения");
                var lines = new List<Tuple<bool, string, string>>();
                string head;
                try { var r = await RunTool("", "apps-remove", ids, lines, ov); head = "Удалено: " + J.N(r, "ok") + (J.N(r, "failed") > 0 ? ", не получилось: " + J.N(r, "failed") : ""); if (J.N(r, "ok") > 0) { cfg.RecordNote("apps", "Удалили " + Plural((int)J.N(r, "ok"), "приложение", "приложения", "приложений"), lines.Where(l => l.Item1).Select(l => l.Item2).ToList()); cfg.Save(); } }
                catch (Exception ex) { head = "Ошибка: " + ex.Message; }
                ov.Done(head, lines, "Вернуть приложение можно из Microsoft Store.");
                ShowApps();
            };
            SetPage(PageFrame("Приложения", sub, sv, BottomBar(info, safeB, delB)));
        }
    }
}
