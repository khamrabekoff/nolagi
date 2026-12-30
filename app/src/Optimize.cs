// Nolagi.exe - «Оптимизация»: подобранное для этого ПК и весь каталог. Ничего не меняется, пока человек не подтвердит список. C# 5.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Pckit
{
    /// Одна настройка из каталога.
    class ActionItem
    {
        public Dictionary<string, object> Data;
        public bool Selected;
        public string Id { get { return J.S(Data, "id"); } }
        public string Title { get { return J.S(Data, "title"); } }
        public string Group { get { return J.S(Data, "group"); } }
        public string Status { get { return J.S(Data, "status"); } }
        public string Impact { get { return J.S(Data, "impact"); } }
        public string Restart { get { return J.S(Data, "restart"); } }
        public bool Applied { get { return Status == "applied"; } }
        public bool Manual { get { return Status == "manual"; } }        // меняет только сам пользователь в Параметрах Windows
        public bool Fits { get { return Status != "notfit" && !Manual; } }
        public bool Retired { get { return J.B(Data, "retired"); } }     // больше не предлагаем, но вернуть можно
        public bool ForGames { get { return Impact == "FPS" || Impact == "задержка"; } }
        // only changes Nolagi itself recorded can be rolled back one by one
        public bool Undoable { get { return J.B(Data, "undoable"); } }
    }

    public partial class MainWindow
    {
        const string SuggestedFilter = "Рекомендации", OnFilter = "Включено", PartialFilter = "Частично", RetiredSection = "Больше не предлагаем";
        static readonly string[] Sections = { RetiredSection, "Игры", "Видеокарта", "Производительность", "Система", "Приватность и ИИ" };

        bool optAll, optPicked;
        string optFilter = "", optQuery = "";
        StackPanel optList;
        ScrollViewer optScroll;
        WrapPanel optChips;
        TextBlock selInfo;
        Button applyBtn, clearBtn;
        StackPanel prioBody;
        List<Dictionary<string, object>> myths = new List<Dictionary<string, object>>();
        readonly HashSet<string> optOpen = new HashSet<string>();   // раскрытые карточки не схлопываются при поиске и смене вкладки

        static string SectionOf(string group)
        {
            switch (group)
            {
                case "CS2": case "Dota 2": case "Игровой режим": case "Ввод": return "Игры";
                case "Видеокарта": case "Графика": case "Работа": return "Видеокарта";
                case "Питание": case "Планировщик": case "Сеть": case "Исправления": return "Производительность";
                case "Конфиденциальность": case "ИИ": return "Приватность и ИИ";
                case "На свой риск": return RetiredSection;
                default: return "Система";            // Фон, Службы и задачи, Обновления, Удобство and anything new
            }
        }

        void BuildItems(List<Dictionary<string, object>> rows)
        {
            var chosen = new HashSet<string>(items.Where(i => i.Selected).Select(i => i.Id));
            items = rows.Select(r => new ActionItem { Data = r }).ToList();
            foreach (var i in items) i.Selected = chosen.Contains(i.Id) && CanApply(i);
        }

        static bool IsRisky(ActionItem it) { return J.B(it.Data, "danger") || J.B(it.Data, "expert") || J.S(it.Data, "risk") != "low"; }
        static bool CanSelectRecommendation(ActionItem it) { return it.Fits && !it.Applied && !it.Retired && J.B(it.Data, "recommended") && !IsRisky(it); }
        bool VisibleInMode(ActionItem it) { return it.Undoable || (!it.Retired && (cfg.Expert || !IsRisky(it))); }
        bool CanApply(ActionItem it) { return it.Fits && !it.Applied && !it.Retired && (cfg.Expert || !IsRisky(it)); }

        bool ConfirmRiskySelection(ActionItem it)
        {
            if (!CanApply(it) || !IsRisky(it)) return true;
            string details = string.Join("\n\n", new[] { J.S(it.Data, "effect"), J.S(it.Data, "note") }.Where(s => s.Length > 0));
            return Ask(it.Title, details + "\n\nВключайте такие настройки по одной и проверяйте игру после каждой.", "Выбрать", "Отмена", true);
        }

        // ---------------------------------------------------------------- экран

        void ShowSettings()
        {
            if (!optPicked)
            {
                optPicked = true;
                foreach (var i in items) if (CanSelectRecommendation(i) && i.ForGames) i.Selected = true;
            }
            optList = new StackPanel { MaxWidth = PageWidth };
            var top = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            var line = new DockPanel();
            var tabs = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (bool all in new[] { false, true })
            {
                bool mode = all;
                var t = Named(new RadioButton { Content = all ? "Все настройки" : "Для вас", Style = St("Tab"), GroupName = "optview", IsChecked = optAll == all }, all ? "Все настройки" : "Для вас");
                t.Checked += (s, e) => { if (optAll != mode) { optAll = mode; optQuery = ""; optFilter = ""; ShowSettings(); } };
                tabs.Children.Add(t);
            }
            line.Children.Add(tabs);
            if (optAll)
            {
                var search = Named(new TextBox { Style = St("Search"), Text = optQuery }, "Найти настройку");
                var hint = new TextBlock { Text = "Найти настройку", Foreground = Res("Mut"), IsHitTestVisible = false, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = optQuery.Length > 0 ? Visibility.Collapsed : Visibility.Visible };
                search.TextChanged += (s, e) => { hint.Visibility = search.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible; optQuery = search.Text; FillOptimize(true); };
                var box = new Grid { Margin = new Thickness(16, 0, 0, 0), MaxWidth = 340, HorizontalAlignment = HorizontalAlignment.Right };
                box.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
                box.Children.Add(search); box.Children.Add(hint);
                line.Children.Add(box);
                top.Children.Add(line);
                optChips = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
                top.Children.Add(optChips);
            }
            else top.Children.Add(line);

            optScroll = Scroll(optList);
            var body = new Grid();
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition());
            body.Children.Add(top);
            Grid.SetRow(optScroll, 1); body.Children.Add(optScroll);
            FitWidth(body, top);

            selInfo = T("", 14, "Mut"); selInfo.VerticalAlignment = VerticalAlignment.Center; selInfo.Margin = new Thickness(0, 0, 12, 0);
            clearBtn = Go("Снять выбор", () => { foreach (var i in items) i.Selected = false; FillOptimize(false); }, "Link");
            clearBtn.VerticalAlignment = VerticalAlignment.Center; clearBtn.Margin = new Thickness(0, 0, 16, 0);
            applyBtn = Btn("Продолжить", "Primary");
            applyBtn.Click += async (s, e) => await ApplySelected();
            var foot = BottomBar(selInfo, clearBtn, applyBtn);
            FillOptimize(true);
            SetPage(PageFrame("Оптимизация", null, body, foot));
        }

        /// Нижняя плашка с выбором и действиями: одна на всех экранах.
        static Grid BottomBar(UIElement info, params UIElement[] buttons)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var b in buttons) row.Children.Add(b);
            Grid.SetColumn(row, 1);
            g.Children.Add(info); g.Children.Add(row);
            var c = Card(g, new Thickness(18, 10, 10, 10));
            c.Margin = new Thickness(0, 12, 0, 0);
            var host = new Grid(); host.Children.Add(c);
            FitWidth(host, c);
            return host;
        }

        void FillOptimize(bool scrollUp)
        {
            optList.Children.Clear();
            if (optAll) FillAll(); else FillForYou();
            if (scrollUp) optScroll.ScrollToTop();
            RefreshSelection();
        }

        void FillForYou()
        {
            var old = items.Where(i => i.Retired && i.Undoable).ToList();
            if (old.Count > 0)
                optList.Children.Add(ActionCard("Лучше вернуть", "Раньше эти настройки можно было включить на свой риск. Пользы в играх они не показали, а помешать могут. Мы их больше не предлагаем.", old));
            var rec = items.Where(CanSelectRecommendation).ToList();
            var games = rec.Where(i => i.ForGames).ToList();
            var other = rec.Where(i => !i.ForGames).ToList();
            if (games.Count > 0)
                optList.Children.Add(ActionCard("Для игр", "Подобрано под ваш компьютер. Прирост зависит от игры, проверьте его замером.", games));
            else
            {
                var sp = new StackPanel();
                sp.Children.Add(T("Для игр всё уже настроено", 16, "Txt", FontWeights.SemiBold));
                var t = T("Подходящих настроек, которые ещё не включены, нет. Если игра дёргается, посмотрите разбор матча.", 14, "Mut"); t.Margin = new Thickness(0, 4, 0, 12);
                sp.Children.Add(t);
                var b = Go("Открыть разбор матча", () => navMatch.IsChecked = true); b.HorizontalAlignment = HorizontalAlignment.Left;
                sp.Children.Add(b);
                var c = Card(sp, new Thickness(20, 16, 20, 16)); c.Margin = new Thickness(0, 0, 0, 14);
                optList.Children.Add(c);
            }
            if (other.Count > 0)
                optList.Children.Add(ActionCard("Удобство и Windows", "На FPS почти не влияет. Отметьте, если нужно.", other));
        }

        void FillAll()
        {
            FillChips();
            string q = optQuery.Trim().ToLowerInvariant();
            var found = items.Where(VisibleInMode).Where(i => q.Length > 0
                ? i.Title.ToLowerInvariant().Contains(q) || J.S(i.Data, "what").ToLowerInvariant().Contains(q) || J.S(i.Data, "benefit").ToLowerInvariant().Contains(q) || i.Group.ToLowerInvariant().Contains(q)
                : optFilter == "" || Matches(i, optFilter)).ToList();
            foreach (string sec in Sections)
            {
                var list = found.Where(i => SectionOf(i.Group) == sec).ToList();
                if (list.Count > 0)
                    optList.Children.Add(ActionCard(sec, sec == RetiredSection ? "Пользы в играх эти настройки не показали, а помешать могут. Включить их снова нельзя, вернуть можно." : null, list));
                if (sec == "Игры" && cfg.Expert && (q.Length == 0 ? optFilter == "" || optFilter == "Игры" : "приоритет игр process lasso".Contains(q))) optList.Children.Add(PriorityCard());
            }
            if (optList.Children.Count == 0)
            {
                var sp = new StackPanel();
                sp.Children.Add(T("Ничего не нашли", 16, "Txt", FontWeights.SemiBold));
                var t = T(cfg.Expert ? "Попробуйте другое слово." : "Попробуйте другое слово. Часть настроек скрыта: их показывает режим для опытных.", 14, "Mut"); t.Margin = new Thickness(0, 4, 0, 0);
                sp.Children.Add(t);
                optList.Children.Add(Card(sp));
            }
            var expert = PrefCheck("Показывать сложные настройки", "Они помогают не всем и требуют проверки в игре. Побочные эффекты описаны у каждой.", cfg.Expert, SetExpert);
            expert.Margin = new Thickness(4, 4, 0, 14);
            optList.Children.Add(expert);
        }

        bool SetExpert(bool on)
        {
            cfg.Expert = on;
            if (!cfg.Save()) { cfg.Expert = !on; return false; }
            foreach (var i in items) if (i.Selected && !CanApply(i)) i.Selected = false;
            if (navSet.IsChecked == true) Dispatcher.BeginInvoke(new Action(() => FillOptimize(false)));
            return true;
        }

        static bool Matches(ActionItem i, string key)
        {
            return key == SuggestedFilter ? CanSelectRecommendation(i) : key == OnFilter ? i.Applied : key == PartialFilter ? i.Status == "partial" : SectionOf(i.Group) == key;
        }

        void FillChips()
        {
            optChips.Children.Clear();
            foreach (string f in new[] { "" }.Concat(Sections.Skip(1)).Concat(new[] { OnFilter, PartialFilter }))
            {
                string key = f;
                int n = items.Where(VisibleInMode).Count(i => key == "" || Matches(i, key));
                if (n == 0 && key != optFilter) continue;
                bool on = key == optFilter && optQuery.Length == 0;
                var b = Go((key == "" ? "Все" : key) + (key == OnFilter || key == PartialFilter ? " · " + n : ""), () => { optFilter = key; if (optQuery.Length > 0) { optQuery = ""; ShowSettings(); } else FillOptimize(true); }, on ? "ChipOn" : "Chip");
                optChips.Children.Add(b);
            }
        }

        // ---------------------------------------------------------------- карточки

        Border ActionCard(string title, string hint, List<ActionItem> list)
        {
            var sp = new StackPanel();
            var h = T(title, 16, "Txt", FontWeights.SemiBold); h.Margin = new Thickness(20, 0, 20, 0); sp.Children.Add(h);
            if (hint != null) { var t = T(hint, 14, "Mut"); t.Margin = new Thickness(20, 2, 20, 0); sp.Children.Add(t); }
            var rows = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var i in list) rows.Children.Add(ActionRow(i));
            sp.Children.Add(rows);
            var c = Card(sp, new Thickness(0, 16, 0, 6)); c.Margin = new Thickness(0, 0, 0, 14);
            return c;
        }

        Border ActionRow(ActionItem it)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            if (CanApply(it))
            {
                var chk = Named(new CheckBox { Style = St("Chk"), IsChecked = it.Selected, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) }, it.Title);
                chk.Click += (s, e) =>
                {
                    if (chk.IsChecked == true && !ConfirmRiskySelection(it)) chk.IsChecked = false;
                    it.Selected = chk.IsChecked == true;
                    RefreshSelection();
                };
                g.Children.Add(chk);
            }
            else if (it.Applied)
            {
                var ok = Glyph("\uE73E", 16, "Ok"); ok.VerticalAlignment = VerticalAlignment.Top; ok.Margin = new Thickness(2, 3, 0, 0);
                g.Children.Add(ok);
            }

            var text = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
            text.Children.Add(T(it.Title, 14, "Txt", FontWeights.SemiBold));
            string benefit = J.S(it.Data, "benefit");
            if (it.Retired) benefit = "Больше не предлагаем. Лучше вернуть как было.";
            else if (it.Status == "notfit") benefit = "Не подходит этому компьютеру: " + J.S(it.Data, "notFit");
            else if (it.Manual) benefit = "Меняется только в Параметрах Windows.";
            if (benefit.Length > 0) { var t = T(benefit, 14, "Mut"); t.Margin = new Thickness(0, 2, 0, 0); text.Children.Add(t); }
            Grid.SetColumn(text, 1); g.Children.Add(text);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            if (it.Impact.Length > 0 && !it.Retired) right.Children.Add(ImpactPill(it.Impact));
            var state = StatePill(it); if (state != null) right.Children.Add(state);
            if (it.Undoable)
            {
                var back = Named(Go("Вернуть", () => { var _ = ReturnSelected(new List<string> { it.Id }); }, "Small"), "Вернуть: " + it.Title);
                right.Children.Add(back);
            }
            var arrow = Glyph("\uE70D", 12, "Mut");
            var more = Named(new Button { Content = arrow, Style = St("Icon"), ToolTip = "Подробнее" }, "Подробнее: " + it.Title);
            right.Children.Add(more);
            Grid.SetColumn(right, 2); g.Children.Add(right);

            var details = new ContentControl { IsTabStop = false, Visibility = Visibility.Collapsed };
            Grid.SetColumn(details, 1); Grid.SetColumnSpan(details, 2); Grid.SetRow(details, 1);
            g.Children.Add(details);
            Action<bool> open = on =>
            {
                if (on && details.Content == null) details.Content = ActionDetails(it);
                details.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                arrow.Text = on ? "\uE70E" : "\uE70D";
                more.ToolTip = on ? "Свернуть" : "Подробнее";
                if (on) optOpen.Add(it.Id); else optOpen.Remove(it.Id);
            };
            if (optOpen.Contains(it.Id)) open(true);
            more.Click += (s, e) => open(details.Visibility != Visibility.Visible);
            text.Background = Brushes.Transparent; text.Cursor = Cursors.Hand;
            text.MouseLeftButtonUp += (s, e) => open(details.Visibility != Visibility.Visible);

            return new Border { Padding = new Thickness(20, 12, 14, 12), BorderBrush = Res("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Child = g };
        }

        static Border ImpactPill(string impact)
        {
            string tip = impact == "FPS" ? "Может изменить число кадров в секунду" : impact == "задержка" ? "Влияет на отклик мыши, сети или картинки, а не на число кадров"
                : impact == "приватность" ? "Меньше данных уходит в Microsoft. На FPS не влияет" : "Делает Windows удобнее. На FPS не влияет";
            return Pill(impact, impact == "FPS" || impact == "задержка" ? "AccSoft" : "Bg", impact == "FPS" || impact == "задержка" ? "Acc" : "Mut", tip);
        }

        static Border StatePill(ActionItem it)
        {
            if (it.Applied) return Pill("Включено", "OkSoft", "Ok", it.Undoable ? null : "Включили не через Nolagi, поэтому вернуть отсюда нельзя");
            if (it.Status == "partial") return Pill("Частично", "WarnSoft", "Warn", J.S(it.Data, "checkDetail"));
            if (it.Manual) return Pill("Вручную", "WarnSoft", "Warn", null);
            if (it.Status == "notfit") return Pill("Не подходит", "Bg", "Mut", null);
            return Pill("Выключено", "Bg", "Mut", null);
        }

        static Border Pill(string text, string bg, string fg, string tip)
        {
            var b = new Border { Background = Res(bg), CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(0, 1, 6, 1), VerticalAlignment = VerticalAlignment.Center };
            if (SystemParameters.HighContrast) { b.BorderBrush = Res("Line"); b.BorderThickness = new Thickness(1); }
            b.Child = new TextBlock { Text = text, FontSize = 13, Foreground = Res(fg) };
            if (!string.IsNullOrEmpty(tip)) b.ToolTip = tip;
            return b;
        }

        static string RestartText(string restart)
        {
            return restart == "restart" ? "Нужна, иначе настройка не заработает" : restart == "signout" ? "Не нужна. Выйдите из Windows и войдите снова"
                : restart == "game" ? "Не нужна. Перезапустите игру" : restart == "app" ? "Не нужна. Перезапустите программу, которой это касается" : "Не нужна";
        }

        StackPanel ActionDetails(ActionItem it)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 10, 6, 0) };
            Action<string, string> line = (name, value) =>
            {
                if (string.IsNullOrEmpty(value)) return;
                var t = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6), Foreground = Res("Mut") };
                t.Inlines.Add(new System.Windows.Documents.Run(name + ": ") { FontWeight = FontWeights.SemiBold, Foreground = Res("Txt") });
                t.Inlines.Add(new System.Windows.Documents.Run(value));
                sp.Children.Add(t);
            };
            string reason = J.S(it.Data, "reason");
            if (J.B(it.Data, "recommended") && !it.Applied && reason.Length > 0) line("Почему вам", char.ToUpper(reason[0]) + reason.Substring(1));
            line("Что изменится", J.S(it.Data, "what"));
            line("Что даст", J.S(it.Data, "effect"));
            line("Побочный эффект", J.S(it.Data, "note"));
            if (it.Manual) line("Как включить", J.S(it.Data, "notFit"));
            line("Перезагрузка", RestartText(it.Restart));
            string from = J.S(it.Data, "source");
            line("Источник", from.Length > 0 ? "открытый проект " + from : "подборка Nolagi");
            if (it.Status == "partial") line("Сейчас", J.S(it.Data, "checkDetail"));
            if (it.Manual)
            {
                var b = Go("Открыть Параметры Windows", () => Links.Open(J.S(it.Data, "manualUri"))); b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 4, 0, 4);
                sp.Children.Add(b);
            }
            return sp;
        }

        Border PriorityCard()
        {
            var sp = new StackPanel();
            sp.Children.Add(T("Высокий приоритет для других игр", 16, "Txt", FontWeights.SemiBold));
            var t = T("Windows отдаст игре больше процессорного времени. На слабом процессоре это может помешать звуку и записи, поэтому включайте для одной игры и сравнивайте замеры. У CS2 и Dota 2 свои настройки выше.", 14, "Mut");
            t.Margin = new Thickness(0, 2, 0, 10);
            sp.Children.Add(t);
            prioBody = new StackPanel(); sp.Children.Add(prioBody);
            LoadPriorityPanel();
            var c = Card(sp, new Thickness(20, 16, 20, 16)); c.Margin = new Thickness(0, 0, 0, 14);
            return c;
        }

        void RefreshSelection()
        {
            if (applyBtn == null) return;
            int n = items.Count(i => i.Selected && CanApply(i));
            selInfo.Text = n == 0 ? "Ничего не выбрано" : "Выбрано: " + n;
            applyBtn.IsEnabled = n > 0;
            clearBtn.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------------------------------------------------------------- подтверждение и запуск

        /// Показывает, что изменится. pick — лишнее можно снять здесь же. null — человек передумал.
        List<ActionItem> ReviewChanges(List<ActionItem> selected, bool pick)
        {
            if (tracker != null && tracker.Recording)
            {
                Tell("Идёт замер FPS", "Остановите запись (Ctrl+F11): настройки не должны меняться посреди замера.");
                return null;
            }
            if (selected.Count == 0) return null;
            int risky = selected.Count(IsRisky);
            var dialog = NewDialog(560);
            var panel = new DockPanel { Margin = new Thickness(24, 20, 24, 20) };
            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            var title = T("", 20, "Txt", FontWeights.SemiBold);
            header.Children.Add(title);
            var intro = T(risky > 0 ? "Среди выбранного есть сложные настройки: " + risky + ". Лучше включать их по одной и сравнивать одну и ту же сцену."
                : "Прежние значения сохранятся. Можно вернуть в «Истории».", 14, risky > 0 ? "Warn" : "Mut");
            intro.Margin = new Thickness(0, 4, 0, 0);
            header.Children.Add(intro);
            DockPanel.SetDock(header, Dock.Top); panel.Children.Add(header);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var cancel = Btn("Отмена"); cancel.IsCancel = true; cancel.MinWidth = 100; cancel.Margin = new Thickness(0, 0, 8, 0); cancel.IsDefault = risky > 0;
            var confirm = Btn("Применить", "Primary"); confirm.MinWidth = 130; confirm.IsDefault = risky == 0;
            confirm.Click += (s, e) => dialog.DialogResult = true;
            buttons.Children.Add(cancel); buttons.Children.Add(confirm);
            DockPanel.SetDock(buttons, Dock.Bottom); panel.Children.Add(buttons);

            var list = new StackPanel();
            var picks = new Dictionary<ActionItem, CheckBox>();
            Action count = () =>
            {
                int n = pick ? picks.Count(p => p.Value.IsChecked == true) : selected.Count;
                title.Text = n == 0 ? "Ничего не выбрано" : "Изменим " + Plural(n, "настройку", "настройки", "настроек");
                confirm.IsEnabled = n > 0;
            };
            foreach (var it in selected.OrderByDescending(IsRisky))
            {
                var entry = new StackPanel { Width = 450, HorizontalAlignment = HorizontalAlignment.Left };
                entry.Children.Add(T(it.Title, 14, "Txt", FontWeights.SemiBold));
                string note = J.S(it.Data, "note"), benefit = J.S(it.Data, "benefit");
                if (benefit.Length > 0) entry.Children.Add(T(benefit, 13, "Mut"));
                if (note.Length > 0) entry.Children.Add(T(note, 13, IsRisky(it) ? "Warn" : "Mut"));
                if (it.Restart == "restart") entry.Children.Add(T("Понадобится перезагрузка", 13, "Mut"));
                if (pick)
                {
                    var c = Named(new CheckBox { Style = St("Chk"), IsChecked = true, Content = entry, Margin = new Thickness(0, 0, 8, 14) }, it.Title);
                    c.Click += (s, e) => count();
                    picks[it] = c; list.Children.Add(c);
                }
                else { entry.Margin = new Thickness(0, 0, 8, 14); list.Children.Add(entry); }
            }
            count();
            panel.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(160, Math.Min(420, SystemParameters.WorkArea.Height - 260)) });
            dialog.Content = panel;
            if (dialog.ShowDialog() != true) return null;
            return pick ? picks.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToList() : selected;
        }

        async Task ApplySelected()
        {
            var sel = ReviewChanges(items.Where(i => i.Selected && CanApply(i)).ToList(), false);
            if (sel == null) return;
            await RunWithOverlay("Применяем настройки", "apply", sel.Select(i => i.Id).ToList());
        }

        /// Что нужно сделать, чтобы изменения заработали. Перезагрузку помним и показываем на «Главной», пока её не сделают.
        string RestartNote(IEnumerable<string> ids)
        {
            var kinds = new HashSet<string>(items.Where(i => ids.Contains(i.Id)).Select(i => i.Restart));
            if (kinds.Contains("restart")) { MarkReboot(); return "Перезагрузите компьютер, чтобы всё заработало."; }
            if (kinds.Contains("signout")) return "Выйдите из Windows и войдите снова, чтобы всё заработало.";
            if (kinds.Contains("game")) return "Перезапустите игру, если она открыта.";
            return null;
        }

        void CheckInGame()
        {
            if (!cfg.MatchOn) SetMatch(true);
            navMatch.IsChecked = true;
        }

        async Task ReturnOperation(string operationId)
        {
            try { await ReadHistory(); }
            catch (Exception ex) { Tell("Не удалось прочитать историю", "Ничего не изменилось. Повторите в «Истории».\n\n" + ex.Message); return; }
            var op = operations.FirstOrDefault(x => J.S(x, "id") == operationId);
            if (op != null) await ChangeHistory("undo-operation", op, null);
            else navUndo.IsChecked = true;
        }
    }
}
