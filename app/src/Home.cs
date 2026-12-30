// Nolagi.exe - «Главная»: что сделать сейчас, что мешает на этом ПК и железо одной карточкой. C# 5.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pckit
{
    public partial class MainWindow
    {
        // результат «Проверки» общий для главной, помощника и вкладки: второй раз ПК не опрашиваем, пока он свежий
        List<Dictionary<string, object>> homeHealth;
        DateTime healthAt;
        Task<Dictionary<string, object>> healthRun;
        string healthError;
        bool homeCheckStarted;

        async Task<List<Dictionary<string, object>>> Health(bool fresh)
        {
            if (!fresh && homeHealth != null && (DateTime.Now - healthAt).TotalMinutes < 15) return homeHealth;
            if (healthRun == null) healthRun = Bridge.Run("health", null, null);
            var run = healthRun;
            try
            {
                var rows = J.A(await run, "items");
                homeHealth = rows; healthAt = DateTime.Now; healthError = null;
                return rows;
            }
            finally { if (healthRun == run) healthRun = null; }
        }

        /// После открытия окна: проверка идёт в фоне, главной можно пользоваться сразу.
        async void StartHomeCheck()
        {
            if (homeCheckStarted) return;
            homeCheckStarted = true;
            try { await Health(false); }
            catch (Exception ex) { healthError = ex.Message; }
            if (navPc != null && navPc.IsChecked == true && !Busy) ShowMyPc();
        }

        /// Что можно сделать с находкой: подпись кнопки и действие. null — только совет.
        Tuple<string, Action> FindingAction(Dictionary<string, object> f, bool onCheckPage)
        {
            string link = J.S(f, "link"), fix = J.S(f, "fix");
            var item = fix.Length > 0 ? items.FirstOrDefault(i => i.Id == fix && VisibleInMode(i) && !i.Applied) : null;
            if (item != null) return Tuple.Create<string, Action>("Показать настройку", () => AdvisorSettings("", item.Title));
            if (link == "pckit:clean") return Tuple.Create<string, Action>("Открыть «Чистку»", () => navClean.IsChecked = true);
            if (link == "pckit:startup") return Tuple.Create<string, Action>("Открыть «Автозагрузку»", () => navStart.IsChecked = true);
            if (link == "pckit:undo") return Tuple.Create<string, Action>("Открыть «Откат»", () => navUndo.IsChecked = true);
            if (link == "pckit:bios") return onCheckPage ? null : Tuple.Create<string, Action>("Где это включить", () => navCheck.IsChecked = true);
            if (link == "pckit:driver")
            {
                string gpu = J.S(hw, "gpu").ToLowerInvariant();
                string url = gpu.Contains("nvidia") || gpu.Contains("geforce") ? "https://www.nvidia.com/Download/index.aspx"
                    : gpu.Contains("amd") || gpu.Contains("radeon") ? "https://www.amd.com/support/download/drivers.html"
                    : gpu.Contains("intel") ? "https://www.intel.com/content/www/us/en/download-center/home.html" : null;
                return url == null ? null : Tuple.Create<string, Action>("Скачать драйвер", () => Links.Open(url));
            }
            if (link.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)) return Tuple.Create<string, Action>("Открыть Параметры Windows", () => Links.Open(link));
            return null;
        }

        static Grid RoundIcon(string glyph, string bg, string fg)
        {
            var g = new Grid { Width = 44, Height = 44, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 16, 0) };
            g.Children.Add(new Ellipse { Fill = Res(bg) });
            var ic = Glyph(glyph, 20, fg); ic.HorizontalAlignment = HorizontalAlignment.Center;
            g.Children.Add(ic);
            return g;
        }

        Dictionary<string, object> legacyChanges;
        void AddLegacyCards(StackPanel body)
        {
            if (legacyChanges == null) return;
            foreach (string id in new[] { "tips", "dota" })
            {
                if (!J.B(legacyChanges, id)) continue;
                bool tips = id == "tips";
                string action = tips ? "Вернуть уведомления Windows" : "Убрать счётчик FPS в Dota 2";
                string detail = tips ? "Прежняя версия могла выключить уведомления программ из трея. Изменится только ваш профиль."
                    : "Из autoexec.cfg будет убран блок старой версии Nolagi. Ваши строки за его пределами останутся.";
                var sp = new StackPanel();
                sp.Children.Add(T("Изменение прежней версии", 16, "Txt", FontWeights.SemiBold));
                sp.Children.Add(T(detail, 14, "Mut"));
                var btn = Btn(action); btn.HorizontalAlignment = HorizontalAlignment.Left; btn.Margin = new Thickness(0,10,0,0);
                btn.Click += async (sender, args) => {
                    if (!Ask(action + "?", detail + "\n\nВ старом журнале нет владельца. Подтвердите, что эту настройку меняли вы.", action)) return;
                    ShowOverlay(action);
                    string result;
                    try
                    {
                        var r = await Bridge.Run("repair-legacy -ConfirmLegacy", new[] { id }, null);
                        legacyChanges = J.O(r, "legacy");
                        undoCount = (int)J.N(r, "undoCount");
                        result = J.B(r, "fixed") ? "Изменение прежней версии убрано" : "Не удалось подтвердить изменение. Проверьте журнал.";
                        if (tips && J.B(r, "fixed")) {
                            tipsRepaired = true;
                            await Task.WhenAny(Task.Run(() => TrayNotices.Refresh()), Task.Delay(3000));
                        }
                    }
                    catch (Exception ex) { result = "Проверьте настройки перед повтором. " + ex.Message; }
                    finally { CloseOverlay(); }
                    ShowMyPc();
                    Tell(action, result);
                };
                sp.Children.Add(btn);
                var card = Card(sp); card.Margin = new Thickness(0,0,0,14); body.Children.Add(card);
            }
        }

        void ShowMyPc()
        {
            var body = new StackPanel { MaxWidth = 940, HorizontalAlignment = HorizontalAlignment.Left };
            if (pendingOperation != null) body.Children.Add(InterruptedCard(pendingOperation));
            if (news.Count > 0) body.Children.Add(NewsCards());
            if (cfg.NewsFrom != null) body.Children.Add(HomeUpdated());
            if (drifted.Count > 0) body.Children.Add(HomeGuard());
            AddLegacyCards(body);
            body.Children.Add(HomeAdvice());
            body.Children.Add(HomeMatch());
            body.Children.Add(HomeFindings());
            body.Children.Add(HomeHardware());
            SetPage(PageFrame("Главная", null, Scroll(body)));
        }

        Border HomeAdvice()
        {
            var rec = items.Where(CanSelectRecommendation).ToList();
            int partial = items.Count(i => VisibleInMode(i) && i.Status == "partial");
            int reversible = items.Count(i => i.Undoable);

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(rec.Count > 0 ? RoundIcon("\uE945", "AccSoft", "Acc") : RoundIcon("\uE73E", "OkSoft", "Ok"));
            var sp = new StackPanel();
            Grid.SetColumn(sp, 1);
            g.Children.Add(sp);

            sp.Children.Add(T(rec.Count > 0 ? "Для этого ПК есть " + Plural(rec.Count, "рекомендация", "рекомендации", "рекомендаций") : "Рекомендации выполнены", 20, "Txt", FontWeights.SemiBold));
            var about = T(rec.Count > 0
                ? "Это безопасные настройки: они убирают лишнюю работу в фоне и то, что мешает во время игры. Сначала покажем список, лишнее можно снять."
                : "Базовые настройки уже включены. Остальное — по желанию: начните с замера FPS, меняйте по одной настройке и сравнивайте.", 14, "Mut");
            about.Margin = new Thickness(0, 4, 0, 14);
            sp.Children.Add(about);

            var row = new WrapPanel();
            Action<Button, Action> put = (b, act) => { b.Margin = new Thickness(0, 0, 8, 6); b.Click += (s, e) => act(); row.Children.Add(b); };
            if (rec.Count > 0) put(Btn("Посмотреть и применить", "Primary"), ApplyRecommendations);
            put(Btn("Замерить FPS", rec.Count > 0 ? "Btn" : "Primary"), () => navFps.IsChecked = true);
            put(Btn("Спросить помощника"), () => navAdvisor.IsChecked = true);
            sp.Children.Add(row);

            var facts = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            Action<string, string, int> fact = (label, key, n) =>
            {
                if (n == 0) return;
                var b = Btn(label + ": " + n, "Link"); b.Margin = new Thickness(0, 0, 20, 0);
                b.Click += (s, e) => { navSet.IsChecked = true; curSection = key; search.Text = ""; ApplyFilter(); };
                facts.Children.Add(b);
            };
            fact("Включено", "", items.Count(i => i.Applied));
            fact("Включено частично", PartialFilter, partial);
            fact("Можно откатить", UndoFilter, reversible);
            if (facts.Children.Count > 0) sp.Children.Add(facts);
            var card = Card(g, new Thickness(20));
            card.Margin = new Thickness(0, 0, 0, 14);
            return card;
        }

        async void ApplyRecommendations()
        {
            navSet.IsChecked = true;       // результат виден сразу в списке настроек
            curSection = SuggestedFilter; search.Text = ""; ApplyFilter();
            var chosen = ReviewChanges(items.Where(CanSelectRecommendation).ToList(), false);
            if (chosen != null) await RunWithOverlay("Применяю рекомендации", "apply", chosen.Select(i => i.Id).ToList());
        }

        Border HomeFindings()
        {
            var sp = new StackPanel();
            sp.Children.Add(T("Что мешает играм", 16, "Txt", FontWeights.SemiBold));
            if (homeHealth == null)
            {
                var w = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
                if (healthError == null) w.Children.Add(Spinner(18));
                w.Children.Add(T(healthError == null ? "  Проверяю монитор, память, диск и драйвер…" : "Проверка не завершилась. Откройте вкладку «Проверка» и повторите.", 14, "Mut"));
                sp.Children.Add(w);
            }
            else
            {
                var found = homeHealth.Where(f => J.S(f, "severity") == "bad" || J.S(f, "severity") == "warn").OrderBy(f => J.S(f, "severity") == "bad" ? 0 : 1).ToList();
                if (found.Count == 0)
                {
                    var ok = T(homeHealth.Any(f => J.S(f, "severity") == "error") ? "Часть проверок не удалась. Откройте подробности и повторите."
                        : homeHealth.Count == 0 || homeHealth.Any(f => J.S(f, "severity") == "unknown") ? "По части проверок нет данных. Подробнее ниже."
                        : "В выполненных проверках проблем не нашли.", 14, "Mut");
                    ok.Margin = new Thickness(0, 6, 0, 0);
                    sp.Children.Add(ok);
                }
                foreach (var f in found.Take(4))
                {
                    var g = new Grid { Margin = new Thickness(0, 12, 0, 0) };
                    g.ColumnDefinitions.Add(new ColumnDefinition());
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var tx = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
                    var head = new WrapPanel();
                    bool bad = J.S(f, "severity") == "bad";
                    head.Children.Add(Pill(bad ? "исправить" : "внимание", bad ? "BadSoft" : "WarnSoft", bad ? "Bad" : "Warn", null));
                    head.Children.Add(T(J.S(f, "title"), 14, "Txt", FontWeights.SemiBold));
                    tx.Children.Add(head);
                    string hint = J.S(f, "hint").Length > 0 ? J.S(f, "hint") : J.S(f, "detail");
                    var h = T(hint, 13, "Mut"); h.Margin = new Thickness(0, 3, 0, 0);
                    tx.Children.Add(h);
                    g.Children.Add(tx);
                    var act = FindingAction(f, false);
                    if (act != null)
                    {
                        var b = Btn(act.Item1); b.VerticalAlignment = VerticalAlignment.Center;
                        b.Click += (s, e) => act.Item2();
                        Grid.SetColumn(b, 1); g.Children.Add(b);
                    }
                    sp.Children.Add(g);
                }
                var all = Btn(found.Count > 4 ? "Показать всё (" + found.Count + ")" : "Подробная проверка", "Link");
                all.HorizontalAlignment = HorizontalAlignment.Left; all.Margin = new Thickness(0, 12, 0, 0);
                all.Click += (s, e) => navCheck.IsChecked = true;
                sp.Children.Add(all);
            }
            var card = Card(sp, new Thickness(20, 16, 20, 16));
            card.Margin = new Thickness(0, 0, 0, 14);
            return card;
        }

        Border HomeHardware()
        {
            var grid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 6, 0, 0) };
            Action<string, string, string> cell = (cap, main, sub) =>
            {
                var c = new StackPanel { Margin = new Thickness(0, 10, 16, 6) };
                c.Children.Add(T(cap, 12.5, "Mut"));
                c.Children.Add(T(string.IsNullOrEmpty(main) ? "Не определено" : main, 14.5, "Txt", FontWeights.SemiBold));
                if (!string.IsNullOrEmpty(sub)) c.Children.Add(T(sub, 12.5, "Mut"));
                grid.Children.Add(c);
            };
            object ssd = J.Get(hw, "ssd");
            var games = new List<string>();
            if (J.B(hw, "cs2")) games.Add("CS2");
            if (J.B(hw, "dota")) games.Add("Dota 2");
            cell("Процессор", Clean(J.S(hw, "cpu")), null);
            cell("Видеокарта", Clean(J.S(hw, "gpu")), J.S(hw, "driver").Length > 0 ? "Драйвер " + J.S(hw, "driver") : null);
            cell("Оперативная память", J.N(hw, "ramGb") > 0 ? J.N(hw, "ramGb") + " ГБ" : "", (J.S(hw, "ramType") + (J.N(hw, "ramMhz") > 0 ? " · " + J.N(hw, "ramMhz") + " МГц" : "")).Trim(' ', '·'));
            cell("Системный диск", ssd is bool ? ((bool)ssd ? "SSD" : "HDD, медленный") : "", null);
            cell("Монитор", J.N(hw, "hz") > 0 ? J.N(hw, "hz") + " Гц" : "", null);
            cell("Интернет", J.B(hw, "wired") ? "Кабель" : J.B(hw, "wifi") ? "Wi‑Fi" : "", J.B(hw, "wifi") ? "По кабелю пинг стабильнее" : null);
            cell("Windows", J.S(hw, "os"), J.S(hw, "build").Length > 0 ? "Сборка " + J.S(hw, "build") : null);
            cell("Игры в Steam", games.Count > 0 ? string.Join(", ", games) : "CS2 и Dota 2 не найдены", null);
            if (J.B(hw, "laptop")) cell("Тип", "Ноутбук", "Играйте от сети");
            var sp = new StackPanel();
            sp.Children.Add(T("Этот компьютер", 16, "Txt", FontWeights.SemiBold));
            sp.Children.Add(grid);
            return Card(sp, new Thickness(20, 16, 20, 12));
        }
    }
}
