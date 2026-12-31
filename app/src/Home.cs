// Nolagi.exe - «Главная»: одна большая карточка с выводом и действием, ниже остальное. C# 5.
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
            try { if (undoCount > 0) await ReadHistory(); } catch (Exception ex) { Log.Write("history", ex.Message); }   // «последнее изменение» на главной
            if (navPc != null && navPc.IsChecked == true && !Busy) ShowMyPc();
        }

        /// Что можно сделать с находкой: подпись кнопки и действие. null — только совет.
        Tuple<string, Action> FindingAction(Dictionary<string, object> f, bool onCheckPage)
        {
            string link = J.S(f, "link"), fix = J.S(f, "fix");
            var item = fix.Length > 0 ? items.FirstOrDefault(i => i.Id == fix && VisibleInMode(i) && !i.Applied) : null;
            if (item != null) return Tuple.Create<string, Action>("Показать настройку", () => AdvisorSettings("", item.Title));
            if (link == "pckit:clean") return Tuple.Create<string, Action>("Посмотреть, что занимает", () => navClean.IsChecked = true);
            if (link == "pckit:startup") return Tuple.Create<string, Action>("Открыть «Автозагрузку»", () => navStart.IsChecked = true);
            if (link == "pckit:undo") return Tuple.Create<string, Action>("Открыть «Историю»", () => navUndo.IsChecked = true);
            if (link == "pckit:bios") return Tuple.Create<string, Action>("Где это включить", () => navRepair.IsChecked = true);
            if (link == "pckit:driver")
            {
                string gpu = J.S(hw, "gpu").ToLowerInvariant();
                string url = gpu.Contains("nvidia") || gpu.Contains("geforce") ? "https://www.nvidia.com/Download/index.aspx"
                    : gpu.Contains("amd") || gpu.Contains("radeon") ? "https://www.amd.com/support/download/drivers.html"
                    : gpu.Contains("intel") ? "https://www.intel.com/content/www/us/en/download-center/home.html" : null;
                return url == null ? null : Tuple.Create<string, Action>("Скачать драйвер", () => Links.Open(url));
            }
            if (link.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)) return Tuple.Create<string, Action>(link.Contains("display") ? "Открыть настройки экрана" : "Открыть Параметры Windows", () => Links.Open(link));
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
                sp.Children.Add(T("Осталось от прежней версии Nolagi", 16, "Txt", FontWeights.SemiBold));
                sp.Children.Add(T(detail, 14, "Mut"));
                var btn = Btn(action); btn.HorizontalAlignment = HorizontalAlignment.Left; btn.Margin = new Thickness(0,10,0,0);
                btn.Click += async (sender, args) => {
                    if (!Ask(action + "?", detail + "\n\nВ старой записи не указано, кто её сделал. Подтвердите, что эту настройку меняли вы.", action)) return;
                    ShowOverlay(action);
                    string result;
                    try
                    {
                        var r = await Bridge.Run("repair-legacy -ConfirmLegacy", new[] { id }, null);
                        legacyChanges = J.O(r, "legacy");
                        undoCount = (int)J.N(r, "undoCount");
                        result = J.B(r, "fixed") ? "Изменение прежней версии убрано" : "Не удалось подтвердить изменение. Проверьте «Историю».";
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

        // ---------------------------------------------------------------- «Главная»: один вывод и одно главное действие

        /// Находка, которую можно показать большой карточкой или строкой списка.
        class Hint
        {
            public bool Quiet;   // действие необязательное: главной кнопки нет
            public string Glyph = "", Soft = "AccSoft", Strong = "Acc", Title = "", Text = "", Short = "";
            public List<KeyValuePair<string, Action>> Do = new List<KeyValuePair<string, Action>>();
            public Hint Add(string text, Action act) { Do.Add(new KeyValuePair<string, Action>(text, act)); return this; }
        }

        List<Dictionary<string, object>> Problems()
        {
            return (homeHealth ?? new List<Dictionary<string, object>>()).Where(f => J.S(f, "severity") == "bad" || J.S(f, "severity") == "warn").OrderBy(f => J.S(f, "severity") == "bad" ? 0 : 1).ToList();
        }

        /// То, что ждёт решения прямо сейчас: показывается раньше любых советов.
        IEnumerable<Hint> UrgentHints()
        {
            if (pendingOperation != null)
            {
                bool undo = J.S(pendingOperation, "kind") == "undo";
                var h = new Hint { Glyph = "\uE7A7", Soft = "WarnSoft", Strong = "Warn", Title = "Прошлая операция не закончилась",
                    Text = undo ? "Возврат настроек прервался. Часть уже возвращена, остальное можно закончить." : "Компьютер выключился или программа закрылась, пока Nolagi меняла настройки. Можно закончить или вернуть всё как было." };
                var op = pendingOperation;
                h.Add("Закончить", () => { var _ = ChangeHistory("resume", op, null); });
                if (!undo) h.Add("Вернуть как было", () => { var _ = ChangeHistory("undo-operation", op, null); });
                yield return h;
            }
            if (NeedsReboot)
                yield return new Hint { Glyph = "\uE777", Title = "Перезагрузите компьютер", Text = "Часть настроек уже записана, но заработает после перезагрузки." }
                    .Add("Перезагрузить…", RebootNow).Add("Позже", () => { rebootLater = true; ShowMyPc(); });
            if (healthError != null)
                yield return CheckAgain(new Hint { Title = "Не удалось закончить проверку", Text = "Windows не ответила вовремя. На компьютере ничего не изменилось." });
            if (drifted.Count > 0) yield return GuardHint();
        }

        Hint CheckAgain(Hint h)
        {
            h.Glyph = "\uE783"; h.Soft = "WarnSoft"; h.Strong = "Warn";
            return h.Add("Повторить проверку", () => { homeHealth = null; healthError = null; homeCheckStarted = false; ShowMyPc(); StartHomeCheck(); }).Add("Подробности", () => navCheck.IsChecked = true);
        }

        /// Не ответила только часть проверок. На некоторых ПК так будет всегда, поэтому советы идут раньше, а это последним.
        IEnumerable<Hint> PartialHints()
        {
            var broken = (homeHealth ?? new List<Dictionary<string, object>>()).Where(f => J.S(f, "severity") == "error").Select(f => J.S(f, "title")).ToList();
            if (broken.Count > 0)
                yield return CheckAgain(new Hint { Title = "Не удалось проверить: " + string.Join(", ", broken.Take(2)) + (broken.Count > 2 ? " и ещё " + (broken.Count - 2) : ""),
                    Text = "Windows не дала этих данных. В остальном проблем не нашли, менять ничего не нужно.", Short = "Windows не дала этих данных. Остальное проверили" });
        }

        Hint ProblemHint(Dictionary<string, object> f)
        {
            string text = J.S(f, "detail").Length > 0 ? J.S(f, "detail") : J.S(f, "hint");
            var h = new Hint { Glyph = J.S(f, "title").StartsWith("Монитор") ? "\uE7F4" : "\uE7BA", Soft = "WarnSoft", Strong = "Warn", Title = J.S(f, "title"), Text = text, Short = J.S(f, "hint").Length > 0 ? J.S(f, "hint") : text };
            var act = FindingAction(f, false);
            if (act != null) h.Add(act.Item1, act.Item2);
            return h.Add(act != null ? "Как это сделать" : "Что сделать", () => navCheck.IsChecked = true);
        }

        /// Советы. Ответ на «Что вас беспокоит?» решает, что из этого идёт первым.
        List<Hint> AdviceHints(MatchReport last)
        {
            var problems = Problems().Select(ProblemHint).ToList();
            var match = new List<Hint>();
            if (cfg.Loop != null)
            {
                string game;
                var x = LoopResult(MatchStore.Read(MatchStore.FilePath), out game);
                if (x != null && x.State != LoopState.Waiting)
                    match.Add(new Hint { Glyph = "\uE9D2", Soft = x.State == LoopState.Worse ? "WarnSoft" : "AccSoft", Strong = x.State == LoopState.Worse ? "Warn" : "Acc", Title = LoopTitle(x), Text = "Изменили: " + J.S(cfg.Loop, "title") + ". " + LoopText(x), Short = "Изменили: " + J.S(cfg.Loop, "title") }
                        .Add("Посмотреть сравнение", () => navMatch.IsChecked = true));
            }
            if (last != null && last.Freezes > 0)
            {
                var cause = last.Causes.FirstOrDefault();
                var h = new Hint { Glyph = "\uE9D2", Soft = "WarnSoft", Strong = "Warn", Title = "В прошлой игре " + (last.Freezes == 1 ? "был " : "было ") + FreezeWord(last.Freezes),
                    Text = last.Game + ". " + (cause != null ? cause.Text + ". Это совпадение по времени, а не доказательство." : "Явной причины на компьютере не видно."),
                    Short = cause != null ? cause.Text : "Явной причины не видно" };
                match.Add(h.Add("Посмотреть разбор", () => navMatch.IsChecked = true));
            }
            var settings = new List<Hint>();
            int n = items.Count(i => CanSelectRecommendation(i) && i.ForGames);
            if (n > 0) settings.Add(new Hint { Glyph = "\uE945", Title = "Есть " + Plural(n, "настройка", "настройки", "настроек") + " для игр", Text = "Они подходят этому компьютеру. Сначала покажем, что изменится.", Short = "Подходят этому компьютеру" }
                .Add("Посмотреть " + Plural(n, "настройку", "настройки", "настроек"), ShowForYou));
            var watch = new List<Hint>();
            if (!cfg.MatchOn && (cfg.Concern == "stutter" || cfg.Concern == "ping"))
                watch.Add(new Hint { Glyph = "\uE9D2", Title = cfg.Concern == "ping" ? "Проверим, где пропадает связь" : "Найдём, что тормозит игру",
                    Text = "Nolagi последит за следующей игрой и покажет, что в эти моменты происходило на компьютере и с интернетом. В саму игру не вмешивается.", Short = "Nolagi последит за следующей игрой" }
                    .Add("Включить разбор", () => { SetMatch(true); navMatch.IsChecked = true; }));
            // «игра дёргается» и «скачет пинг» — сначала разбор матча, «низкий FPS» и остальное — находки и настройки
            return (cfg.Concern == "stutter" || cfg.Concern == "ping" ? match.Concat(watch).Concat(problems).Concat(settings) : problems.Concat(match).Concat(settings)).ToList();
        }

        void ShowMyPc()
        {
            var body = new StackPanel { MaxWidth = PageWidth, HorizontalAlignment = HorizontalAlignment.Left };
            var last = cfg.MatchOn ? MatchStore.Read(MatchStore.FilePath).FirstOrDefault() : null;
            var urgent = UrgentHints().ToList();
            bool checking = homeHealth == null && healthError == null;
            var advice = AdviceHints(last);
            var all = urgent.Concat(advice).Concat(PartialHints()).ToList();
            if (news.Count > 0) body.Children.Add(NewsCards());
            // пока проверка не закончилась, вывод делать рано; срочное показываем сразу
            var hero = urgent.Count > 0 ? urgent[0] : checking ? null : all.FirstOrDefault() ?? AllGood();
            body.Children.Add(hero == null ? CheckingCard() : HeroCard(hero));
            var rest = all.Where(h => h != hero && h.Do.Count > 0).Take(3).ToList();
            if (rest.Count > 0) body.Children.Add(ListCard(checking ? "Уже нашли" : "Ещё нашли", rest.Select(h => (UIElement)Row(h.Title, h.Short.Length > 0 ? h.Short : h.Text, Go(h.Do[0].Key, h.Do[0].Value)))));
            if (cfg.Useful && !cfg.ConsentAsked) body.Children.Add(HomeConsent());
            var recent = new List<UIElement>();
            if (cfg.NewsFrom != null)
            {
                var row = new WrapPanel();
                var see = Go("Что нового", ShowWhatsNew); see.Margin = new Thickness(0, 0, 8, 0);
                row.Children.Add(see); row.Children.Add(Go("Скрыть", CloseNews));
                recent.Add(Row("Nolagi обновилась до " + App.Version, null, row));
            }
            if (last != null) recent.Add(Row("Последняя игра: " + last.Game + ", " + When(last.At.ToString("s")), "В среднем " + Math.Round(last.Avg) + " FPS, " + (last.Freezes == 0 ? "фризов нет" : FreezeWord(last.Freezes)), Go("Разбор", () => navMatch.IsChecked = true)));
            else if (cfg.Concern != "stutter" && cfg.Concern != "ping" || cfg.MatchOn)
                recent.Add(Row("Разбор матча", cfg.MatchOn ? "Включён. Сыграйте, и после выхода из игры здесь появится отчёт." : "Nolagi последит за игрой и покажет, откуда берутся рывки.",
                    Go(cfg.MatchOn ? "Открыть" : "Включить", () => { if (!cfg.MatchOn) SetMatch(true); navMatch.IsChecked = true; })));
            var change = operations.FirstOrDefault();
            if (change != null) recent.Add(Row("Последнее изменение: " + OperationDate(J.S(change, "at")).ToLowerInvariant(), OperationTitle(change), Go("Вернуть", () => { var _ = ChangeHistory("undo-operation", change, null); })));
            body.Children.Add(ListCard(null, recent));
            AddLegacyCards(body);
            body.Children.Add(HomeHardware());
            SetPage(PageFrame("Главная", null, Scroll(body)));
        }

        Hint AllGood()
        {
            int unknown = homeHealth == null ? 0 : homeHealth.Count(f => J.S(f, "severity") == "unknown");
            var h = new Hint { Glyph = "\uE73E", Soft = "OkSoft", Strong = "Ok", Title = "Проблем не нашли",
                Text = "Менять ничего не нужно." + (unknown > 0 ? " По части пунктов Windows не дала данных: " + unknown + "." : "") };
            h.Add("Замерить FPS", () => navFps.IsChecked = true);
            if (unknown > 0) h.Add("Подробности", () => navCheck.IsChecked = true);
            return h;
        }

        static Border HeroCard(Hint h)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(RoundIcon(h.Glyph, h.Soft, h.Strong));
            var sp = new StackPanel(); Grid.SetColumn(sp, 1); g.Children.Add(sp);
            sp.Children.Add(T(h.Title, 22, "Txt", FontWeights.SemiBold));
            var t = T(h.Text, 14, "Mut"); t.Margin = new Thickness(0, 5, 0, 0); t.MaxWidth = 640; t.HorizontalAlignment = HorizontalAlignment.Left;
            sp.Children.Add(t);
            var row = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
            for (int i = 0; i < h.Do.Count; i++)
            {
                var act = h.Do[i].Value;
                var b = Btn(h.Do[i].Key, i == 0 && !h.Quiet ? "Primary" : "Btn"); b.Margin = new Thickness(0, 0, 8, 0); b.Click += (s, e) => act();
                row.Children.Add(b);
            }
            sp.Children.Add(row);
            var c = Card(g, new Thickness(22)); c.Margin = new Thickness(0, 0, 0, 14);
            return c;
        }

        Border CheckingCard()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var spin = Spinner(36); spin.Margin = new Thickness(4, 4, 20, 0); spin.VerticalAlignment = VerticalAlignment.Top;
            g.Children.Add(spin);
            var sp = new StackPanel(); Grid.SetColumn(sp, 1); g.Children.Add(sp);
            sp.Children.Add(T("Проверяем монитор, память, диск и драйвер", 22, "Txt", FontWeights.SemiBold));
            sp.Children.Add(T("Обычно меньше минуты. Только смотрим, ничего не меняем. Программой уже можно пользоваться.", 14, "Mut"));
            var c = Card(g, new Thickness(22)); c.Margin = new Thickness(0, 0, 0, 14);
            return c;
        }

        /// Подобранные настройки: игровые уже отмечены, остальное человек отмечает сам.
        void ShowForYou()
        {
            optAll = false; optQuery = "";
            foreach (var i in items) i.Selected = CanSelectRecommendation(i) && i.ForGames;
            if (navSet.IsChecked == true) ShowSettings(); else navSet.IsChecked = true;
        }

        FrameworkElement HomeHardware()
        {
            var grid = new UniformGrid { Columns = 3 };
            Action<string, string, string> cell = (cap, main, sub) =>
            {
                var c = new StackPanel { Margin = new Thickness(0, 4, 16, 10) };
                c.Children.Add(T(cap, 13, "Mut"));
                c.Children.Add(T(string.IsNullOrEmpty(main) ? "Нет данных" : main, 14, "Txt", FontWeights.SemiBold));
                if (!string.IsNullOrEmpty(sub)) c.Children.Add(T(sub, 13, "Mut"));
                grid.Children.Add(c);
            };
            object ssd = J.Get(hw, "ssd");
            var games = new List<string>();
            if (J.B(hw, "cs2")) games.Add("CS2");
            if (J.B(hw, "dota")) games.Add("Dota 2");
            cell("Процессор", Clean(J.S(hw, "cpu")), null);
            cell("Видеокарта", Clean(J.S(hw, "gpu")), J.S(hw, "driver").Length > 0 ? "Драйвер " + J.S(hw, "driver") : null);
            cell("Оперативная память", J.N(hw, "ramGb") > 0 ? J.N(hw, "ramGb") + " ГБ" : "", (J.S(hw, "ramType") + (J.N(hw, "ramMhz") > 0 ? " · " + J.N(hw, "ramMhz") + " МГц" : "")).Trim(' ', '·'));
            cell("Системный диск", ssd is bool ? ((bool)ssd ? "SSD" : "Жёсткий диск, медленный") : "", null);
            cell("Монитор", J.N(hw, "hz") > 0 ? J.N(hw, "hz") + " Гц" : "", null);
            cell("Интернет", J.B(hw, "wired") ? "Кабель" : J.B(hw, "wifi") ? "Wi‑Fi" : "", J.B(hw, "wifi") ? "По кабелю пинг стабильнее" : null);
            cell("Windows", J.S(hw, "os"), J.S(hw, "build").Length > 0 ? "Сборка " + J.S(hw, "build") : null);
            cell("Игры в Steam", games.Count > 0 ? string.Join(", ", games) : "CS2 и Dota 2 не найдены", null);
            if (J.B(hw, "laptop")) cell("Тип", "Ноутбук", "Играйте от сети");
            var head = new TextBlock { TextWrapping = TextWrapping.Wrap };
            head.Inlines.Add(new System.Windows.Documents.Run("Этот компьютер") { FontWeight = FontWeights.SemiBold });
            string brief = string.Join(", ", new[] { Clean(J.S(hw, "cpu")), Clean(J.S(hw, "gpu")), J.N(hw, "ramGb") > 0 ? J.N(hw, "ramGb") + " ГБ" : "" }.Where(x => x.Length > 0));
            head.Inlines.Add(new System.Windows.Documents.Run("   " + brief) { Foreground = Res("Mut") });
            return Card(Named(new Expander { Header = head, Content = grid }, "Этот компьютер: " + brief), new Thickness(16, 12, 16, 12));
        }
    }
}
