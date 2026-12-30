// Nolagi.exe - «Параметры Nolagi», первый запуск, тема и фоновое обновление. C# 5.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Pckit
{
    public partial class MainWindow
    {
        const string StatsWhat = "ник, процессор, видеокарту, объём памяти, версию Windows, запуски, результаты применения и отката настроек и тексты ошибок";

        // ---------------------------------------------------------------- тема

        void ApplyTheme(Action afterRebuild)
        {
            var selected = items.Where(i => i.Check != null && i.Check.IsChecked == true).Select(i => i.Id).ToList();
            Application.Current.Resources = App.Theme(cfg.Dark);
            Background = Res("Bg"); Foreground = Res("Txt");
            ThemeTitleBar(this);
            if (shell == null) return;
            if (navMon != null && navMon.IsChecked == true) StopMonitor();
            root.Children.Remove(shell);
            settingsPage = null;
            BuildShell();
            if (availableUpdate != null) ShowUpdateBanner(availableUpdate);
            if (selected.Count > 0)
            {
                settingsPage = BuildSettingsPage();
                foreach (var i in items.Where(i => selected.Contains(i.Id))) i.Check.IsChecked = true;
            }
            if (afterRebuild != null) afterRebuild();
        }

        /// В режиме «Как в Windows» следуем за сменой темы системы.
        void WatchSystemTheme()
        {
            bool last = cfg.Dark;
            UserPreferenceChangedEventHandler changed = (s, e) =>
            {
                if (e.Category != UserPreferenceCategory.General || cfg.ThemeMode != "system") return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (cfg.Dark == last || Busy || overlay != null || (tracker != null && tracker.Recording)) return;
                    last = cfg.Dark;
                    ApplyTheme(null);
                }));
            };
            SystemEvents.UserPreferenceChanged += changed;
            Closed += (s, e) => SystemEvents.UserPreferenceChanged -= changed;
        }

        // ---------------------------------------------------------------- фоновое обновление

        string stagedUpdate;
        Dictionary<string, object> stagedOffer;
        int updateGeneration;

        void DiscardStaged()
        {
            ++updateGeneration;
            UpdateFiles.Discard(stagedUpdate);
            stagedUpdate = null;
            stagedOffer = null;
        }

        async Task<bool> PrepareUpdate(Dictionary<string, object> rel)
        {
            if (!cfg.AutoUpdate || App.Dev || !Install.IsInstalledCopy || !SafeDir.Elevated || Updater.Blocked(J.S(rel, "version"))) return false;
            int generation = updateGeneration;
            if (stagedUpdate == null)
            {
                string file;
                try { file = await Updater.Download(rel, null); }
                catch (Exception ex) { Log.Write("update", ex.Message); return false; }
                if (!cfg.AutoUpdate || generation != updateGeneration || reallyExit || !Updater.SameOffer(rel, availableUpdate))
                {
                    UpdateFiles.Discard(file);
                    return false;
                }
                stagedUpdate = file;
                stagedOffer = rel;
            }
            return InstallIfIdle();
        }

        bool InstallIfIdle()
        {
            if (shell == null || IsVisible || Busy || gm.Game != null || (match != null && match.InGame) ||
                quickRunning || (tracker != null && tracker.Recording) || reallyExit || !QueueAutomatic(true)) return false;
            reallyExit = true;
            Application.Current.Shutdown();
            return true;
        }

        bool QueueAutomatic(bool restart)
        {
            if (stagedUpdate == null || sessionEnding || !cfg.AutoUpdate || !Settings.AllowsUpdate() ||
                !Updater.SameOffer(stagedOffer, availableUpdate) || Updater.Blocked(J.S(stagedOffer, "version"))) return false;
            try { Updater.Queue(stagedUpdate, stagedOffer, restart, restart, true); return true; }
            catch (Exception ex) { Telemetry.Error("update", ex.Message); return false; }
            finally { DiscardStaged(); }
        }

        void InstallStagedOnExit()
        {
            if (updateTimer != null) updateTimer.Stop();
            if (!QueueAutomatic(false)) DiscardStaged();
        }

        // ---------------------------------------------------------------- страница

        CheckBox PrefCheck(string text, string note, bool on, Func<bool, bool> save)
        {
            var body = new StackPanel { MaxWidth = 700 };
            body.Children.Add(T(text));
            if (note != null) body.Children.Add(T(note, 12.5, "Mut"));
            var c = Named(new CheckBox { Style = St("Chk"), IsChecked = on, Content = body, Margin = new Thickness(0, 12, 0, 0) }, text);
            c.Click += (s, e) => { if (!save(c.IsChecked == true)) { c.IsChecked = c.IsChecked != true; Tell("Не удалось сохранить настройку", "Проверьте, есть ли место на системном диске, и повторите."); } };
            return c;
        }

        void ShowPrefs()
        {
            var outer = new StackPanel { MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left };
            Action<string, StackPanel> section = (title, body) =>
            {
                body.Children.Insert(0, T(title, 16, "Txt", FontWeights.SemiBold));
                var card = Card(body, new Thickness(20, 16, 20, 18));
                card.Width = 820; card.Margin = new Thickness(0, 0, 0, 14);
                outer.Children.Add(card);
            };

            // ---- вид
            var look = new StackPanel();
            var modes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            foreach (var m in new[] { Tuple.Create("system", "Как в Windows"), Tuple.Create("light", "Светлая"), Tuple.Create("dark", "Тёмная") })
            {
                string mode = m.Item1;
                var b = Btn(m.Item2, cfg.ThemeMode == mode ? "Primary" : "Btn");
                b.Margin = new Thickness(0, 0, 8, 0);
                b.Click += (s, e) =>
                {
                    string before = cfg.ThemeMode;
                    if (before == mode) return;
                    cfg.ThemeMode = mode;
                    if (!cfg.Save()) { cfg.ThemeMode = before; Tell("Не удалось сохранить тему"); return; }
                    ApplyTheme(() => navPrefs.IsChecked = true);
                };
                modes.Children.Add(b);
            }
            look.Children.Add(modes);
            section("Тема", look);

            // ---- запуск
            var run = new StackPanel();
            var auto = new CheckBox { Style = St("Chk"), Margin = new Thickness(0, 12, 0, 0), IsEnabled = false, IsChecked = autoCache };
            prefsAuto = auto;
            Named(auto, "Запускать Nolagi вместе с Windows");
            var autoBody = new StackPanel { MaxWidth = 700 };
            autoBody.Children.Add(T("Запускать Nolagi вместе с Windows"));
            var autoNote = T(Autostart.Available ? "Сразу в трей, без окна. Нужно для игрового режима и уведомлений." : "Доступно в установленной версии Nolagi.", 12.5, "Mut");
            autoBody.Children.Add(autoNote);
            auto.Content = autoBody;
            if (Autostart.Available)
                Task.Run(() => { try { return Autostart.On; } catch { return false; } })   // schtasks.exe — отдельный процесс, спрашиваем в фоне
                    .ContinueWith(t => Dispatcher.BeginInvoke(new Action(() => { autoCache = t.Result; auto.IsChecked = t.Result; auto.IsEnabled = true; })));
            auto.Click += async (s, e) =>
            {
                bool want = auto.IsChecked == true;
                auto.IsEnabled = false;
                bool ok = await Task.Run(() => { try { return Autostart.Set(want); } catch { return false; } });
                bool now = await Task.Run(() => { try { return Autostart.On; } catch { return false; } });
                auto.IsChecked = now; auto.IsEnabled = true; autoCache = now;
                if (!ok) { autoNote.Text = "Не получилось изменить автозапуск. Попробуйте ещё раз."; autoNote.Foreground = Res("Bad"); }
            };
            run.Children.Add(auto);
            section("Запуск", run);

            // ---- обновления
            var upd = new StackPanel();
            upd.Children.Add(PrefCheck("Обновлять Nolagi автоматически", "Новая версия скачивается заранее и ставится, когда вы закрываете программу. Подпись автора проверяется перед установкой.",
                cfg.AutoUpdate, on =>
                {
                    cfg.AutoUpdate = on;
                    if (!on) DiscardStaged();
                    if (availableUpdate != null && bannerHost != null) ShowUpdateBanner(availableUpdate);
                    if (cfg.Save()) return true;
                    cfg.AutoUpdate = !on;
                    return false;
                }));
            upd.Children.Add(PrefCheck("Уведомлять об обновлениях", "Уведомление Windows, если Nolagi свёрнут в трей: вышла новая версия или программа обновилась сама.",
                cfg.NotifyUpdates, on => { cfg.NotifyUpdates = on; if (cfg.Save()) return true; cfg.NotifyUpdates = !on; return false; }));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
            var check = Btn("Проверить обновления");
            var status = T("Установлена версия " + App.Version, 13, "Mut");
            status.VerticalAlignment = VerticalAlignment.Center; status.Margin = new Thickness(14, 0, 0, 0); status.MaxWidth = 480;
            check.Click += async (s, e) =>
            {
                check.IsEnabled = false; status.Text = "Проверяю…";
                bool reached = await CheckUpdates();
                check.IsEnabled = true;
                status.Text = !reached ? "Сервер обновлений не ответил. Проверьте интернет или зайдите на nolagiapp.com."
                    : availableUpdate != null ? "Есть версия " + J.S(availableUpdate, "version") + ". Кнопка обновления — вверху окна."
                    : "У вас последняя версия, " + App.Version + ".";
            };
            row.Children.Add(check); row.Children.Add(status);
            upd.Children.Add(row);
            section("Обновления", upd);

            // ---- статистика
            var stat = new StackPanel();
            stat.Children.Add(PrefCheck("Отправлять автору статистику", "Помогает находить ошибки. Передаёт " + StatsWhat + ". Файлы и пароли не читаются.",
                cfg.Consent, on => { SaveConsent(on); return cfg.Consent == on; }));
            var nickRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(28, 12, 0, 0) };
            var nick = Named(new TextBox { Style = St("Search"), Width = 220, MaxLength = 32, Text = cfg.Nick }, "Ваш ник");
            nick.LostFocus += (s, e) => { string v = (nick.Text ?? "").Trim(); if (v == cfg.Nick) return; string was = cfg.Nick; cfg.Nick = v; if (!cfg.Save()) cfg.Nick = was; };
            var nl = T("Ник для автора", 13, "Mut"); nl.VerticalAlignment = VerticalAlignment.Center; nl.Margin = new Thickness(0, 0, 12, 0);
            nickRow.Children.Add(nl); nickRow.Children.Add(nick);
            stat.Children.Add(nickRow);
            section("Статистика", stat);

            // ---- о программе
            var about = new StackPanel();
            var line = T("Nolagi " + App.Version + (App.Dev ? " · тестовая сборка" : "") + ". Бесплатная программа с открытым кодом, лицензия GPL-3.0.", 13.5, "Mut");
            line.Margin = new Thickness(0, 6, 0, 10);
            about.Children.Add(line);
            var links = new WrapPanel();
            Action<string, Action> link = (text, act) => { var b = Btn(text, "Link"); b.Margin = new Thickness(0, 0, 22, 4); b.Click += (s, e) => act(); links.Children.Add(b); };
            link("Сайт", () => Links.Open(Links.Site));
            link("Что нового", ShowWhatsNew);
            link("Исходный код", () => Links.Open(Links.GitHub));
            link("Что отправляет программа", () => Links.Open(Links.Privacy));
            link("Журнал программы", () => Links.OpenFolder(Log.Folder));
            about.Children.Add(links);
            section("О программе", about);

            SetPage(PageFrame("Параметры Nolagi", null, Scroll(outer)));
        }

        // ---------------------------------------------------------------- первый запуск

        void SaveConsent(bool enabled)
        {
            cfg.Consent = enabled;
            if (cfg.Save()) return;
            cfg.Consent = false;
            Tell("Не удалось сохранить выбор", "Статистика отключена до закрытия программы. При следующем запуске может вернуться прежнее значение.");
        }

        void AskConsentOnce()
        {
            if (cfg.Asked) return;
            var dlg = NewDialog(540);
            var sp = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(LogoMark(34));
            var hello = T("  Добро пожаловать в Nolagi", 20, "Txt", FontWeights.SemiBold); hello.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(hello);
            sp.Children.Add(head);
            Action<string, string, string> point = (glyph, title, text) =>
            {
                var g = new Grid { Margin = new Thickness(0, 16, 0, 0) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                var ic = Glyph(glyph, 18, "Acc"); ic.VerticalAlignment = VerticalAlignment.Top; ic.Margin = new Thickness(0, 2, 0, 0);
                var tx = new StackPanel();
                tx.Children.Add(T(title, 14, "Txt", FontWeights.SemiBold));
                tx.Children.Add(T(text, 13, "Mut"));
                Grid.SetColumn(tx, 1);
                g.Children.Add(ic); g.Children.Add(tx);
                sp.Children.Add(g);
            };
            point("\uE945", "Начните с рекомендаций", "На главной — настройки, подобранные под ваш ПК. Перед применением вы увидите весь список.");
            point("\uE7A7", "Всё можно вернуть", "Nolagi записывает прежние значения. Одна настройка или все сразу — во вкладке «Откат».");
            point("\uE72E", "Безопасно для FACEIT и VAC", "Nolagi не отключает Защитник Windows и UAC и не вмешивается в саму игру.");

            // согласие пустое по умолчанию; закрытие окна крестиком = «нет»
            var agree = Named(new CheckBox { Style = St("Chk"), IsChecked = false, Margin = new Thickness(0, 22, 0, 0) }, "Отправлять автору статистику");
            var agreeText = new StackPanel { Width = 440 };
            agreeText.Children.Add(T("Отправлять автору статистику (по желанию)"));
            agreeText.Children.Add(T("Передаёт " + StatsWhat + ". Сервер видит IP-адрес. Файлы и пароли не читаются.", 12.5, "Mut"));
            agree.Content = agreeText;
            sp.Children.Add(agree);
            var nickBox = new StackPanel { Margin = new Thickness(28, 10, 0, 0), Visibility = Visibility.Collapsed };
            nickBox.Children.Add(T("Ваш ник, если хотите", 12.5, "Mut"));
            var nick = Named(new TextBox { Style = St("Search"), MaxLength = 32, Margin = new Thickness(0, 4, 0, 0), Width = 260, HorizontalAlignment = HorizontalAlignment.Left }, "Ваш ник");
            nickBox.Children.Add(nick);
            sp.Children.Add(nickBox);
            agree.Click += (s, e) =>
            {
                nickBox.Visibility = agree.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                if (agree.IsChecked == true) Dispatcher.BeginInvoke(new Action(() => nickBox.BringIntoView()), DispatcherPriority.Loaded);
            };

            CheckBox start = Autostart.Available ? AutostartCheck(false) : null;
            if (start != null) { start.Margin = new Thickness(0, 16, 0, 0); ((FrameworkElement)start.Content).Width = 440; sp.Children.Add(start); }

            var legal = T("Обновления скачиваются с сервера Nolagi и ставятся сами, это можно выключить. Сервер анонимно считает число запусков за день. Программа бесплатная и предоставляется «как есть»: вы пользуетесь ею на свой риск.", 12.5, "Mut");
            legal.Margin = new Thickness(0, 18, 0, 0);
            sp.Children.Add(legal);
            bool confirmed = false;
            var ok = Btn("Начать", "Primary"); ok.MinWidth = 140; ok.HorizontalAlignment = HorizontalAlignment.Right; ok.Margin = new Thickness(0, 20, 0, 0); ok.IsDefault = true;
            ok.Click += (s, e) => { confirmed = true; dlg.Close(); };
            // на маленьком экране прокручивается текст, а кнопка всегда на виду
            var frame = new DockPanel { Margin = sp.Margin };
            sp.Margin = new Thickness(0);
            DockPanel.SetDock(ok, Dock.Bottom);
            frame.Children.Add(ok);
            frame.Children.Add(new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            dlg.Content = frame;
            dlg.ShowDialog();
            cfg.Nick = confirmed && agree.IsChecked == true ? (nick.Text ?? "").Trim() : "";
            cfg.Asked = true;
            SaveConsent(confirmed && agree.IsChecked == true);
            if (confirmed && start != null && start.IsChecked == true) EnableAutostart();
        }
    }
}
