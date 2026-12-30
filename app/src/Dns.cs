// DNS: выбор адаптера, замер, смена и возврат. Список адаптеров и возврат работают без интернета.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Pckit
{
    public partial class MainWindow
    {
        async void ShowDnsAdapters(StackPanel box)
        {
            box.Children.Clear();
            box.Children.Add(T("Ищу сетевые адаптеры…", 14, "Mut"));
            List<Dictionary<string, object>> adapters;
            try { adapters = J.A(await Bridge.Run("dns-adapters", null, null), "items"); }
            catch (Exception ex)
            {
                box.Children.Clear();
                box.Children.Add(T("Не удалось прочитать сетевые адаптеры. Ничего не меняли.", 14, "Warn"));
                box.Children.Add(new Expander { Header = "Подробности", Content = T(ex.Message, 13, "Mut"), Foreground = Res("Txt") });
                box.Children.Add(DnsLink("Повторить", () => ShowDnsAdapters(box)));
                return;
            }
            box.Children.Clear();
            // отключённые адаптеры без нашей записи в журнале только мешают выбрать нужный
            var visible = adapters.Where(a => J.B(a, "ready") || J.B(a, "undoable")).ToList();
            if (visible.Count == 0)
            {
                box.Children.Add(T("Подключённых адаптеров с настройками DNS не нашли. Подключитесь к сети и повторите.", 14, "Mut"));
                box.Children.Add(DnsLink("Повторить", () => ShowDnsAdapters(box)));
                return;
            }
            box.Children.Add(T("Выберите подключение, через которое вы выходите в интернет.", 14, "Mut"));
            foreach (var item in visible)
            {
                var adapter = item;
                string id = J.S(adapter, "id"), name = J.S(adapter, "name");
                var row = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
                row.Children.Add(T(name, 15, "Txt", FontWeights.SemiBold));
                string servers = J.S(adapter, "servers");
                row.Children.Add(T("DNS сейчас: " + (servers.Length > 0 ? servers : "нет данных") + (J.B(adapter, "ready") ? (J.B(adapter, "dhcp") ? " · от роутера" : " · задан вручную") : ""), 13, "Mut"));
                if (!J.B(adapter, "ready")) row.Children.Add(T(J.S(adapter, "reason"), 13, "Warn"));
                var tools = new WrapPanel();
                var bench = Btn("Сравнить DNS"); bench.Margin = new Thickness(0, 8, 8, 0);
                bench.IsEnabled = J.B(adapter, "ready");
                Named(bench, "Сравнить DNS для " + name);
                bench.Click += async (s, e) => await RunDnsBench(box, id, name);
                tools.Children.Add(bench);
                if (J.B(adapter, "undoable"))
                {
                    var back = HistoryButton("Вернуть прежний DNS", async () => { await ReturnDns(id); ShowDnsAdapters(box); });
                    Named(back, "Вернуть прежний DNS для " + name);
                    tools.Children.Add(back);
                }
                row.Children.Add(tools);
                box.Children.Add(row);
            }
        }

        Button DnsLink(string text, Action run)
        {
            var b = new Button { Content = text, Style = St("Link"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
            b.Click += (s, e) => run();
            return b;
        }

        Task ReturnDns(string adapterId) { return ReturnSelected(new List<string> { "dns." + adapterId }); }

        async Task RunDnsBench(StackPanel box, string adapterId, string adapterName)
        {
            box.Children.Clear();
            var w = new StackPanel { Orientation = Orientation.Horizontal };
            w.Children.Add(Spinner(20));
            var wt = new TextBlock { Text = "  Замеряю…", Foreground = Res("Mut"), VerticalAlignment = VerticalAlignment.Center };
            w.Children.Add(wt);
            box.Children.Add(w);
            Dictionary<string, object> r;
            try
            {
                r = await Bridge.Run("dns-bench", new[] { adapterId }, m => Dispatcher.BeginInvoke(new Action(() => { if (J.S(m, "t") == "progress") wt.Text = "  Замеряю: " + J.S(m, "text"); })));
            }
            catch (Exception ex)
            {
                box.Children.Clear();
                box.Children.Add(T("Не удалось сравнить DNS. Настройки не менялись. " + ex.Message, 14, "Warn"));
                box.Children.Add(DnsLink("К списку адаптеров", () => ShowDnsAdapters(box)));
                return;
            }
            box.Children.Clear();
            box.Children.Add(T(adapterName, 15, "Txt", FontWeights.SemiBold));
            var rows = J.A(r, "items");
            string snapshot = J.S(r, "snapshot");
            var best = rows.Where(x => J.N(x, "ms") >= 0).OrderBy(x => J.N(x, "ms")).FirstOrDefault();
            bool win11 = J.B(r, "win11");
            if (best == null)
            {
                box.Children.Add(T("Ни один DNS не ответил. Проверьте интернет. Настройки не менялись.", 14, "Warn"));
                box.Children.Add(DnsLink("К списку адаптеров", () => ShowDnsAdapters(box)));
                return;
            }
            var cur = rows.FirstOrDefault(x => J.B(x, "current"));
            string summary;
            if (J.B(best, "current")) summary = "Ваш текущий DNS отвечает быстрее всех. Менять не нужно.";
            else if (cur != null && J.N(cur, "ms") >= 0 && J.N(cur, "ms") - J.N(best, "ms") < 10) summary = "Разница меньше 10 мс. Менять DNS не обязательно.";
            else summary = "Быстрее всего ответил " + J.S(best, "name") + ".";
            box.Children.Add(new TextBlock { Text = summary, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) });

            var doh = new CheckBox { Style = St("Chk"), IsChecked = false, Margin = new Thickness(0, 8, 0, 0), Visibility = win11 ? Visibility.Visible : Visibility.Collapsed };
            doh.Content = new TextBlock { Text = "Шифровать запросы DNS (DNS-over-HTTPS). Адреса сайтов провайдер всё равно может узнать другими способами. Настройка действует на весь ПК.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 0, 0) };
            foreach (var x in rows.OrderBy(x => J.N(x, "ms") < 0 ? 99999 : J.N(x, "ms")))
            {
                var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var t = new StackPanel();
                var tl = new WrapPanel();
                tl.Children.Add(new TextBlock { Text = J.S(x, "name"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 0) });
                if (x == best) tl.Children.Add(Pill("самый быстрый", "OkSoft", "Ok", null));
                t.Children.Add(tl);
                t.Children.Add(T(J.S(x, "servers") + (J.S(x, "note").Length > 0 ? " · " + J.S(x, "note") : ""), 13, "Mut"));
                double ms = J.N(x, "ms");
                var msT = new TextBlock { Text = ms < 0 ? "нет ответа" : ms + " мс", VerticalAlignment = VerticalAlignment.Center, Foreground = ms < 0 ? Res("Bad") : Res("Txt"), FontWeight = FontWeights.SemiBold };
                Grid.SetColumn(msT, 1);
                g.Children.Add(t); g.Children.Add(msT);
                if (!J.B(x, "current") && ms >= 0)
                {
                    string key = J.S(x, "key"), name = J.S(x, "name"), servers = J.S(x, "servers");
                    var pick = Named(Btn("Выбрать"), "Выбрать " + name); pick.VerticalAlignment = VerticalAlignment.Center;
                    bool canDoh = J.B(x, "doh");
                    pick.Click += async (s, e) =>
                    {
                        if (!Ask("Изменить DNS?", adapterName + "\nБыло: " + J.S(cur, "servers") + "\nБудет: " + servers + "\n\nПрежние адреса запишем в журнал. Вернуть их можно здесь же, интернет для этого не нужен.", "Изменить DNS")) return;
                        var ids = new List<string> { adapterId, key, snapshot };
                        if (canDoh && win11 && doh.IsChecked == true) ids.Add("doh");
                        var ov = ShowOverlay("Меняю DNS на " + name);
                        ov.Step.Text = adapterName; ov.Counter.Text = "";
                        var lines = new List<Tuple<bool, string, string>>();
                        string head;
                        try
                        {
                            var res = await RunTool("", "dns-set", ids, lines, ov);
                            undoCount = (int)J.N(res, "undoCount");
                            head = J.N(res, "failed") > 0 ? "Сделано не всё" : "DNS изменён на " + name;
                        }
                        catch (Exception ex) { head = "Не удалось изменить DNS. " + ex.Message; }
                        ov.Done(head, lines, "Если сайты перестали открываться, нажмите «Вернуть прежний DNS» рядом с адаптером.");
                        ShowDnsAdapters(box);
                    };
                    Grid.SetColumn(pick, 2);
                    g.Children.Add(pick);
                }
                box.Children.Add(g);
            }
            box.Children.Add(doh);
            box.Children.Add(DnsLink("К списку адаптеров", () => ShowDnsAdapters(box)));
        }
    }
}
