// Nolagi.exe - первый запуск: приветствие до проверки и вопрос «Что вас беспокоит?». Ничего не меняет и не отправляет. C# 5.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Pckit
{
    public partial class MainWindow
    {
        Grid firstScreen;

        /// Два шага до проверки: приветствие и вопрос. Ответ остаётся на ПК и меняет только то, что показать первым.
        async Task FirstRun()
        {
            await FirstStep(done =>
            {
                var sp = new StackPanel { Width = 460 };
                var logo = LogoMark(52); logo.HorizontalAlignment = HorizontalAlignment.Left;
                sp.Children.Add(logo);
                var h = T("Узнайте, почему тормозит игра", 28, "Txt", FontWeights.SemiBold); h.Margin = new Thickness(0, 18, 0, 4);
                sp.Children.Add(h);
                sp.Children.Add(T("Проверим компьютер и покажем, что можно улучшить.", 15, "Mut"));
                Action<string, string, string> fact = (glyph, title, text) =>
                {
                    var g = new Grid { Margin = new Thickness(0, 18, 0, 0) };
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
                    g.ColumnDefinitions.Add(new ColumnDefinition());
                    var ic = Glyph(glyph, 18, "Acc"); ic.VerticalAlignment = VerticalAlignment.Top; ic.Margin = new Thickness(0, 2, 0, 0);
                    var tx = new StackPanel(); Grid.SetColumn(tx, 1);
                    tx.Children.Add(T(title, 14, "Txt", FontWeights.SemiBold));
                    tx.Children.Add(T(text, 14, "Mut"));
                    g.Children.Add(ic); g.Children.Add(tx); sp.Children.Add(g);
                };
                fact("\uE7B3", "Сначала покажем, потом спросим", "Без вашего согласия ничего не изменится.");
                fact("\uE7A7", "Настройки можно вернуть", "Прежние значения сохраняются в «Истории».");
                fact("\uE72E", "Игру и античит не трогаем", "Защита Windows остаётся включённой.");
                var go = Go("Проверить компьютер", () => done("start"), "Primary");
                go.HorizontalAlignment = HorizontalAlignment.Left; go.Margin = new Thickness(0, 28, 0, 0); go.IsDefault = true;
                sp.Children.Add(go);
                var legal = T("Программа бесплатная, предоставляется «как есть». Обновления ставятся сами, это можно выключить в «Параметрах».", 13, "Mut");
                legal.Margin = new Thickness(0, 18, 0, 0);
                sp.Children.Add(legal);
                return sp;
            });
            string concern = await FirstStep(done =>
            {
                var sp = new StackPanel { Width = 460 };
                sp.Children.Add(T("Что вас беспокоит?", 28, "Txt", FontWeights.SemiBold));
                var sub = T("С этого начнём. Ответ останется на компьютере.", 15, "Mut"); sub.Margin = new Thickness(0, 4, 0, 18);
                sp.Children.Add(sub);
                foreach (var o in Concerns)
                {
                    var option = o;
                    var b = Go(option.Value, () => done(option.Key));
                    b.HorizontalContentAlignment = HorizontalAlignment.Left; b.Padding = new Thickness(18, 13, 18, 13); b.Margin = new Thickness(0, 0, 0, 8); b.FontSize = 15;
                    sp.Children.Add(b);
                }
                return sp;
            });
            cfg.Concern = concern; cfg.Asked = true; cfg.Save();
        }

        static readonly KeyValuePair<string, string>[] Concerns =
        {
            new KeyValuePair<string, string>("stutter", "Игра дёргается"), new KeyValuePair<string, string>("fps", "Низкий FPS"),
            new KeyValuePair<string, string>("ping", "Скачет пинг"), new KeyValuePair<string, string>("", "Просто проверить")
        };

        Task<string> FirstStep(Func<Action<string>, FrameworkElement> build)
        {
            var answer = new TaskCompletionSource<string>();
            if (firstScreen != null) root.Children.Remove(firstScreen);
            firstScreen = new Grid { Background = Res("Bg") };
            var body = build(x =>
            {
                root.Children.Remove(firstScreen); firstScreen = null;
                answer.TrySetResult(x);
            });
            body.Margin = new Thickness(24); body.VerticalAlignment = VerticalAlignment.Center; body.HorizontalAlignment = HorizontalAlignment.Center;
            firstScreen.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            root.Children.Add(firstScreen);
            FadeIn(body, 250);
            Closed += (s, e) => answer.TrySetCanceled();
            return answer.Task;
        }

        // ---------------------------------------------------------------- статистика: отдельно и после первого полезного результата

        void MarkUseful() { if (!cfg.Useful) { cfg.Useful = true; cfg.Save(); } }

        Border HomeConsent()
        {
            var row = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            Action<bool> choose = on => { cfg.ConsentAsked = true; SaveConsent(on); ShowMyPc(); };
            var yes = Go("Отправлять", () => choose(true)); yes.Margin = new Thickness(0, 0, 8, 0);
            var no = Go("Не отправлять", () => choose(false)); no.Margin = new Thickness(0, 0, 16, 0);
            var what = Go("Что именно отправляется", () => Links.Open(Links.Privacy), "Link"); what.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(yes); row.Children.Add(no); row.Children.Add(what);
            var sp = new StackPanel();
            sp.Children.Add(T("Помочь находить ошибки?", 16, "Txt", FontWeights.SemiBold));
            var t = T("Nolagi может передавать автору " + StatsWhat + ". Файлы и пароли не читаются. Программа работает одинаково при любом ответе.", 14, "Mut"); t.Margin = new Thickness(0, 4, 0, 0);
            sp.Children.Add(t); sp.Children.Add(row);
            var c = Card(sp, new Thickness(20, 16, 20, 16)); c.Margin = new Thickness(0, 0, 0, 14);
            return c;
        }

        // ---------------------------------------------------------------- автозапуск: когда включают то, чему он нужен

        async void OfferAutostart(string why)
        {
            if (cfg.AutostartAsked || !Autostart.Available) return;
            bool on = await Task.Run(() => { try { return Autostart.On; } catch { return true; } });
            if (on) return;
            cfg.AutostartAsked = true; cfg.Save();
            if (Ask("Запускать Nolagi вместе с Windows?", why + " Иначе открывайте Nolagi перед игрой. Изменить можно в «Параметрах».", "Запускать", "Не запускать")) EnableAutostart();
        }

        // ---------------------------------------------------------------- перезагрузка

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern ulong GetTickCount64();
        /// Когда включился ПК, в минутах. По нему узнаём, перезагружались ли после изменения.
        static double BootMinute { get { return (DateTime.UtcNow - new DateTime(2020, 1, 1)).TotalMinutes - GetTickCount64() / 60000.0; } }
        bool rebootLater;
        bool NeedsReboot { get { return !rebootLater && cfg.RebootFor > 0 && Math.Abs(cfg.RebootFor - BootMinute) < 3; } }
        void MarkReboot() { rebootLater = false; cfg.RebootFor = BootMinute; cfg.Save(); }

        void RebootNow()
        {
            if (!Ask("Перезагрузить сейчас?", "Сохраните документы и закройте игры. Компьютер перезагрузится через 5 секунд.", "Перезагрузить")) return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 5") { UseShellExecute = false, CreateNoWindow = true });
            }
            catch (Exception ex) { Tell("Не удалось перезагрузить", "Перезагрузите компьютер через меню «Пуск».\n\n" + ex.Message); }
        }
    }
}
