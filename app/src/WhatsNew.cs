// Nolagi.exe - после обновления: уведомление Windows, карточка на главной и окно «Что нового». Текст — из CHANGELOG.md. C# 5.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Pckit
{
    public static class WhatsNew
    {
        public sealed class Section { public string Version = "", Title = ""; public List<string> Lines = new List<string>(); }

        /// Обновились ли мы с прошлого запуска. Новичку (окно приветствия ещё не показано) ничего не говорим.
        public static bool Updated(string last, string current, bool usedBefore)
        {
            return usedBefore && (string.IsNullOrEmpty(last) || UpdateNotice.Newer(last, current));
        }

        /// Разделы новее версии from и не новее to. Если from неизвестна — только to.
        public static List<Section> Between(string changelog, string from, string to)
        {
            var all = new List<Section>();
            foreach (string raw in (changelog ?? "").Replace("\r", "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("## ", StringComparison.Ordinal))
                {
                    string title = line.Substring(3).Trim();
                    all.Add(new Section { Title = title, Version = title.Split(' ')[0] });
                }
                else if (line.Length > 0 && all.Count > 0) all[all.Count - 1].Lines.Add(line);
            }
            Version f, t, v;
            if (!Version.TryParse(to, out t)) return new List<Section>();
            bool known = Version.TryParse(from, out f);
            return all.Where(s => Version.TryParse(s.Version, out v) && (known ? v > f && v <= t : v == t) && s.Lines.Count > 0).ToList();
        }

        public static string Plain(string line)
        {
            line = line.Replace("**", "").Replace("`", "");
            return line.StartsWith("- ", StringComparison.Ordinal) ? "•  " + line.Substring(2) : line;
        }

        public static string Changelog()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("changelog.md"))
                return s == null ? "" : new StreamReader(s, Encoding.UTF8).ReadToEnd();
        }
    }

    /// Проводнику: настройки уведомлений в реестре изменились, перечитай.
    static class TrayNotices
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessageTimeout(IntPtr wnd, int msg, IntPtr w, string l, int flags, int ms, out IntPtr result);

        public static void Refresh()
        {
            IntPtr r;
            try { SendMessageTimeout(new IntPtr(0xffff), 0x001A, IntPtr.Zero, "TraySettings", 2, 500, out r); } catch { }   // WM_SETTINGCHANGE, SMTO_ABORTIFHUNG
        }
    }

    public partial class MainWindow
    {
        bool tipsRepaired;      // в этот запуск вернули уведомления, которые выключала прежняя «Быстрее меню и проводник»
        CheckBox prefsAuto;     // галочка автозапуска на открытой странице «Параметры Nolagi»

        /// Один раз после обновления. Возвращает true, если показали уведомление Windows.
        bool AnnounceUpdate()
        {
            string last = cfg.LastVersion;
            bool again = cfg.NoticeAgain && cfg.NewsFrom != null;
            if (last == App.Version && !again) return false;
            bool updated = WhatsNew.Updated(last, App.Version, cfg.Asked);
            if (updated && cfg.NewsFrom == null) cfg.NewsFrom = last;     // карточка ждёт, пока её не закроют, даже через несколько обновлений
            bool notify = (updated || again) && startHidden && neverShown && cfg.NotifyUpdates && tray != null;
            cfg.LastVersion = App.Version;
            // Проводник мог ещё не узнать, что уведомления снова включены: если «Что нового» не откроют, повторим при следующем запуске
            cfg.NoticeAgain = notify && tipsRepaired;
            cfg.Save();
            if (!notify) return false;
            return Balloon("Nolagi обновилась до " + App.Version, "Нажмите, чтобы посмотреть, что нового.", ShowWhatsNew);
        }

        void CloseNews()
        {
            if (cfg.NewsFrom == null) return;
            cfg.NewsFrom = null; cfg.Save();
            if (navPc != null && navPc.IsChecked == true && !Busy) ShowMyPc();
        }

        Border HomeUpdated()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var t = T("Nolagi обновилась до " + App.Version, 16, "Txt", FontWeights.SemiBold); t.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(t);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var see = Btn("Что нового"); see.Margin = new Thickness(0, 0, 8, 0); see.Click += (s, e) => ShowWhatsNew();
            var close = Btn("Закрыть"); close.Click += (s, e) => CloseNews();
            row.Children.Add(see); row.Children.Add(close);
            Grid.SetColumn(row, 1); g.Children.Add(row);
            return new Border { Background = Res("AccSoft"), CornerRadius = new CornerRadius(8), Padding = new Thickness(20, 12, 20, 12), Margin = new Thickness(0, 0, 0, 14), Child = g };
        }

        bool newsOpen;

        async void ShowWhatsNew()
        {
            if (newsOpen || Busy) return;
            newsOpen = true;
            try
            {
                bool offerStart = Autostart.Available && !await Task.Run(() => { try { return Autostart.On; } catch { return true; } });
                var dlg = NewDialog(620);
                var panel = new DockPanel { Margin = new Thickness(28, 22, 28, 22) };
                var head = T("Что нового в Nolagi", 20, "Txt", FontWeights.SemiBold); head.Margin = new Thickness(0, 0, 0, 6);
                DockPanel.SetDock(head, Dock.Top); panel.Children.Add(head);

                var foot = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
                CheckBox start = offerStart ? AutostartCheck(false) : null;
                if (start != null) foot.Children.Add(start);
                var row = new Grid { Margin = new Thickness(0, 16, 0, 0) };
                var full = Btn("Все изменения", "Link"); full.HorizontalAlignment = HorizontalAlignment.Left; full.VerticalAlignment = VerticalAlignment.Center;
                full.Click += (s, e) => Links.Open(Links.GitHub + "/blob/main/CHANGELOG.md");
                var ok = Btn("Понятно", "Primary"); ok.MinWidth = 120; ok.HorizontalAlignment = HorizontalAlignment.Right; ok.IsDefault = true; ok.IsCancel = true;
                ok.Click += (s, e) => dlg.Close();
                row.Children.Add(full); row.Children.Add(ok);
                foot.Children.Add(row);
                DockPanel.SetDock(foot, Dock.Bottom); panel.Children.Add(foot);

                var list = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
                foreach (var sec in WhatsNew.Between(WhatsNew.Changelog(), cfg.NewsFrom, App.Version))
                {
                    var title = T(sec.Title, 15, "Acc", FontWeights.SemiBold); title.Margin = new Thickness(0, 12, 0, 0);
                    list.Children.Add(title);
                    foreach (string line in sec.Lines)
                    {
                        bool caption = line.StartsWith("**", StringComparison.Ordinal) && line.EndsWith("**", StringComparison.Ordinal);
                        var t = T(WhatsNew.Plain(line), 13.5, "Txt", caption ? FontWeights.SemiBold : (FontWeight?)null); t.Margin = new Thickness(0, 7, 0, 0);
                        list.Children.Add(t);
                    }
                }
                if (list.Children.Count == 0) list.Children.Add(T("Мелкие исправления.", 13.5, "Mut"));
                panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 400, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
                dlg.Content = panel;
                dlg.ShowDialog();
                if (start != null && start.IsChecked == true) EnableAutostart();
                CloseNews();
            }
            finally { newsOpen = false; }
        }

        // ---------------------------------------------------------------- «Запускать вместе с Windows»

        CheckBox AutostartCheck(bool on)
        {
            var c = Named(new CheckBox { Style = St("Chk"), IsChecked = on }, "Запускать Nolagi вместе с Windows");
            var body = new StackPanel { Width = 480 };
            body.Children.Add(T("Запускать Nolagi вместе с Windows"));
            body.Children.Add(T("Сядет в трей у часов и сообщит об обновлении или о сбившихся настройках. Выключить можно в «Параметрах Nolagi».", 12.5, "Mut"));
            c.Content = body;
            return c;
        }

        async void EnableAutostart()
        {
            bool ok = await Task.Run(() => { try { return Autostart.Set(true) && Autostart.On; } catch { return false; } });
            autoCache = ok;
            if (prefsAuto != null) prefsAuto.IsChecked = ok;
            if (!ok) Tell("Автозапуск не включился", "Попробуйте ещё раз в «Параметрах Nolagi».");
        }
    }
}
