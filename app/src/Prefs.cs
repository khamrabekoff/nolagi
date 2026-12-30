// Nolagi.exe - «Параметры», тема и фоновое обновление. C# 5.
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
        const string StatsWhat = "ник, процессор, видеокарту, объём памяти, версию Windows, запуски, закончилась ли проверка и сколько настроек предложено, результаты применения и возврата настроек и тексты ошибок";

        // ---------------------------------------------------------------- тема

        void ApplyTheme(Action afterRebuild)
        {
            Application.Current.Resources = App.Theme(cfg.Dark);
            Background = Res("Bg"); Foreground = Res("Txt");
            ThemeTitleBar(this);
            if (shell == null) return;
            if (navMon != null && navMon.IsChecked == true) StopMonitor();
            root.Children.Remove(shell);
            BuildShell();
            if (availableUpdate != null) ShowUpdateBanner(availableUpdate);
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
            var outer = new StackPanel { MaxWidth = PageWidth };
            Action<string, StackPanel> section = (title, body) =>
            {
                body.Children.Insert(0, T(title, 16, "Txt", FontWeights.SemiBold));
                var card = Card(body, new Thickness(20, 16, 20, 18));
                card.Margin = new Thickness(0, 0, 0, 14);
                outer.Children.Add(card);
            };

            // ---- вид и запуск
            var look = new StackPanel();
            var modes = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            var tl = T("Тема"); tl.VerticalAlignment = VerticalAlignment.Center; tl.Margin = new Thickness(0, 0, 14, 0); modes.Children.Add(tl);
            foreach (var m in new[] { Tuple.Create("system", "Как в Windows"), Tuple.Create("light", "Светлая"), Tuple.Create("dark", "Тёмная") })
            {
                string mode = m.Item1;
                var b = Named(new RadioButton { Content = m.Item2, Style = St("Tab"), GroupName = "theme", IsChecked = cfg.ThemeMode == mode }, "Тема: " + m.Item2);
                b.Checked += (s, e) =>
                {
                    string before = cfg.ThemeMode;
                    if (before == mode) return;
                    cfg.ThemeMode = mode;
                    if (!cfg.Save()) { cfg.ThemeMode = before; Tell("Не удалось сохранить тему", "Проверьте, есть ли место на системном диске, и повторите."); return; }
                    ApplyTheme(() => navPrefs.IsChecked = true);
                };
                modes.Children.Add(b);
            }
            look.Children.Add(modes);
            var auto = new CheckBox { Style = St("Chk"), Margin = new Thickness(0, 12, 0, 0), IsEnabled = false, IsChecked = autoCache };
            prefsAuto = auto;
            Named(auto, "Запускать вместе с Windows");
            var autoBody = new StackPanel { MaxWidth = 700 };
            autoBody.Children.Add(T("Запускать вместе с Windows"));
            var autoNote = T(Autostart.Available ? "Без окна, значком у часов. Нужно для игрового режима и разбора матчей." : "Доступно в установленной версии Nolagi.", 13, "Mut");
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
            look.Children.Add(auto);
            section("Вид и запуск", look);

            // ---- обновления
            var upd = new StackPanel();
            upd.Children.Add(PrefCheck("Обновлять автоматически", "Новая версия ставится, когда вы закрываете программу. Прошлая сохраняется на случай сбоя.",
                cfg.AutoUpdate, on =>
                {
                    cfg.AutoUpdate = on;
                    if (!on) DiscardStaged();
                    if (availableUpdate != null && bannerHost != null) ShowUpdateBanner(availableUpdate);
                    if (cfg.Save()) return true;
                    cfg.AutoUpdate = !on;
                    return false;
                }));
            upd.Children.Add(PrefCheck("Сообщать об обновлениях", "Уведомление Windows, когда Nolagi работает у часов.",
                cfg.NotifyUpdates, on => { cfg.NotifyUpdates = on; if (cfg.Save()) return true; cfg.NotifyUpdates = !on; return false; }));
            upd.Children.Add(PrefCheck("Получать пробные версии", "Новое раньше других, но возможны ошибки. Подпись автора проверяется так же.",
                cfg.Tester, on => { cfg.Tester = on; if (!cfg.Save()) { cfg.Tester = !on; return false; } var _ = CheckUpdates(); return true; }));
            var row = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
            var check = Btn("Проверить обновления");
            var status = T("Версия " + App.Version, 13, "Mut");
            status.VerticalAlignment = VerticalAlignment.Center; status.Margin = new Thickness(14, 0, 0, 0); status.MaxWidth = 480;
            check.Click += async (s, e) =>
            {
                check.IsEnabled = false; status.Text = "Проверяем…";
                bool reached = await CheckUpdates();
                check.IsEnabled = true;
                status.Text = !reached ? "Сервер обновлений не ответил. Проверьте интернет или зайдите на nolagiapp.com."
                    : availableUpdate != null ? "Есть версия " + J.S(availableUpdate, "version") + ". Кнопка обновления вверху окна."
                    : "У вас последняя версия, " + App.Version + ".";
            };
            row.Children.Add(check); row.Children.Add(status);
            upd.Children.Add(row);
            section("Обновления", upd);

            // ---- статистика
            var stat = new StackPanel();
            stat.Children.Add(PrefCheck("Помогать находить ошибки", "Передаёт " + StatsWhat + ". Файлы и пароли не читаются.",
                cfg.Consent, on => { cfg.ConsentAsked = true; SaveConsent(on); return cfg.Consent == on; }));
            var nickRow = new WrapPanel { Margin = new Thickness(28, 12, 0, 0) };
            var nick = Named(new TextBox { Style = St("Search"), Width = 220, MaxLength = 32, Text = cfg.Nick }, "Ник для автора");
            nick.LostFocus += (s, e) => { string v = (nick.Text ?? "").Trim(); if (v == cfg.Nick) return; string was = cfg.Nick; cfg.Nick = v; if (!cfg.Save()) cfg.Nick = was; };
            var nl = T("Ник для автора, если хотите", 13, "Mut"); nl.VerticalAlignment = VerticalAlignment.Center; nl.Margin = new Thickness(0, 0, 12, 0);
            nickRow.Children.Add(nl); nickRow.Children.Add(nick);
            stat.Children.Add(nickRow);
            var what = Go("Что именно отправляется", () => Links.Open(Links.Privacy), "Link"); what.HorizontalAlignment = HorizontalAlignment.Left; what.Margin = new Thickness(28, 12, 0, 0);
            stat.Children.Add(what);
            section("Статистика", stat);

            // ---- для опытных
            var pro = new StackPanel();
            pro.Children.Add(PrefCheck("Показывать сложные настройки", "Они помогают не всем и требуют проверки в игре. Побочные эффекты описаны у каждой.", cfg.Expert, SetExpert));
            section("Для опытных", pro);

            // ---- о программе
            var about = new StackPanel();
            var line = T("Nolagi " + App.Version + (App.Dev ? ", тестовая сборка" : "") + ". Бесплатная программа с открытым кодом, лицензия GPL-3.0.", 14, "Mut");
            line.Margin = new Thickness(0, 6, 0, 10);
            about.Children.Add(line);
            var links = new WrapPanel();
            Action<string, Action> link = (text, act) => { var b = Go(text, act, "Link"); b.Margin = new Thickness(0, 0, 22, 4); links.Children.Add(b); };
            link("Сайт", () => Links.Open(Links.Site));
            link("Что нового", ShowWhatsNew);
            link("Исходный код", () => Links.Open(Links.GitHub));
            link("Папка с журналом", () => Links.OpenFolder(Log.Folder));
            about.Children.Add(links);
            section("О программе", about);

            SetPage(PageFrame("Параметры", null, Scroll(outer)));
        }

        // ---------------------------------------------------------------- согласие

        void SaveConsent(bool enabled)
        {
            cfg.Consent = enabled;
            if (cfg.Save()) return;
            cfg.Consent = false;
            Tell("Не удалось сохранить выбор", "Статистика отключена до закрытия программы. При следующем запуске может вернуться прежнее значение.");
        }
    }
}
