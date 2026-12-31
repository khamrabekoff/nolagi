// Nolagi.exe - режим восстановления: простое окно без проверки ПК, если программа два раза подряд не смогла запуститься. C# 5.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Pckit
{
    /// Считает запуски, которые не дошли до готового окна. Обычный выход и готовое окно счёт обнуляют.
    public static class Recovery
    {
        public const int Limit = 2;
        static string FilePath { get { return Path.Combine(Log.Folder, "starts.txt"); } }

        /// stored — «версия|сколько раз не запустилась». Другая версия начинает счёт заново: её ошибки прежние запуски не доказывают.
        public static string Next(string stored, string version, out bool open)
        {
            int n = 0;
            var p = (stored ?? "").Trim().Split('|');
            if (p.Length == 2 && p[0] == version) int.TryParse(p[1], out n);
            n = Math.Max(0, Math.Min(n, 99));
            open = n >= Limit;
            return version + "|" + (n + 1);
        }

        public static bool Begin()
        {
            bool open = false;
            try
            {
                string next = Next(File.Exists(FilePath) ? File.ReadAllText(FilePath) : "", App.Version, out open);
                Directory.CreateDirectory(Log.Folder);
                File.WriteAllText(FilePath, next);
            }
            catch (Exception ex) { Log.Write("starts", ex.Message); }
            return open;
        }

        /// Проверка ПК не удалась, и человек закрыл программу: это не удачный запуск, даже если выход был обычным.
        public static bool Broken;
        public static void Done() { try { File.Delete(FilePath); } catch { } }
        public static void Exited() { if (!Broken) Done(); }
    }

    /// Окно не использует ничего из главного: ни проверку, ни мост до нажатия кнопки, ни настройки.
    public sealed class RecoveryWindow : Window
    {
        readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(0, 14, 0, 0) };
        readonly StackPanel list = new StackPanel();
        bool busy;

        static Brush B(string key, Brush fallback) { return (Application.Current == null ? null : Application.Current.TryFindResource(key) as Brush) ?? fallback; }

        static TextBlock Txt(string text, double size, bool strong, bool muted)
        {
            var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = muted ? B("Mut", SystemColors.WindowTextBrush) : B("Txt", SystemColors.WindowTextBrush) };
            if (strong) t.FontWeight = FontWeights.SemiBold;
            return t;
        }

        static Button Act(string text, string name, bool primary, Action run)
        {
            var b = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(16, 7, 16, 7) };
            var style = Application.Current == null ? null : Application.Current.TryFindResource(primary ? "Primary" : "Btn") as Style;
            if (style != null) b.Style = style;
            AutomationProperties.SetName(b, name);
            b.Click += (s, e) => run();
            return b;
        }

        void Row(string title, string detail, Button action)
        {
            var g = new Grid { Margin = new Thickness(0, list.Children.Count == 0 ? 0 : 16, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var t = new StackPanel { Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            t.Children.Add(Txt(title, 15, true, false)); t.Children.Add(Txt(detail, 14, false, true));
            g.Children.Add(t);
            if (action != null) { Grid.SetColumn(action, 1); g.Children.Add(action); }
            list.Children.Add(g);
        }

        public RecoveryWindow(bool failed)
        {
            Title = "Nolagi, восстановление"; Width = 620; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.CanMinimize;
            MaxHeight = SystemParameters.WorkArea.Height; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = B("Bg", SystemColors.WindowBrush); Foreground = B("Txt", SystemColors.WindowTextBrush); FontFamily = new FontFamily("Segoe UI"); UseLayoutRounding = true;
            var sp = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };
            sp.Children.Add(Txt(failed ? "Nolagi не смогла запуститься" : "Восстановление Nolagi", 24, true, false));
            var why = Txt(failed ? "Так было два раза подряд. Открытие этого окна ничего не меняет, история ваших настроек сохранена." : "Здесь можно вернуть настройки и прошлую версию, не запуская проверку компьютера.", 14, false, true);
            why.Margin = new Thickness(0, 4, 0, 18); sp.Children.Add(why);

            string old = "";
            bool can = Updater.CanRestore;
            if (can) try { old = FileVersionInfo.GetVersionInfo(Install.Exe + ".previous").FileVersion; } catch { }
            Row("Вернуть прошлую версию", can ? "Поставим Nolagi " + old + ". Ваши настройки останутся." : "Сохранённой прошлой версии нет. Свежую можно скачать на nolagiapp.com.",
                can ? Act("Вернуть", "Вернуть прошлую версию", failed, RestoreVersion) : null);
            Row("Вернуть настройки Windows", "Если проблемы начались после изменений в Nolagi.", Act("Вернуть все…", "Вернуть все настройки", failed && !can, ReturnAll));
            Row("Сохранить отчёт", "Файл останется у вас. Его можно отправить автору.", Act("Сохранить…", "Сохранить отчёт", false, SaveReport));
            var card = new Border { Child = list, Background = B("Card", SystemColors.WindowBrush), BorderBrush = B("Line", SystemColors.ActiveBorderBrush), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(20, 16, 20, 18) };
            sp.Children.Add(card);
            sp.Children.Add(status);
            var again = Act("Запустить Nolagi как обычно", "Запустить Nolagi как обычно", false, StartNormal); again.HorizontalAlignment = HorizontalAlignment.Left; again.Margin = new Thickness(0, 14, 0, 0);
            sp.Children.Add(again);
            Content = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            Closing += (s, e) =>
            {
                if (!busy) return;
                e.Cancel = true; Say("Дождитесь окончания: Nolagi возвращает настройки.");
            };
        }

        void Say(string text) { status.Text = text; }
        static bool Sure(string text) { return MessageBox.Show(text, "Nolagi", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK; }

        void RestoreVersion()
        {
            if (busy || !Sure("Вернуть прошлую версию Nolagi? Программа закроется и откроется снова. Настройки Windows не изменятся.")) return;
            try { Updater.RestorePrevious(); Recovery.Done(); Application.Current.Shutdown(); }
            catch (Exception ex) { Say("Не удалось вернуть прошлую версию. Ничего не изменилось. " + ex.Message); }
        }

        async void ReturnAll()
        {
            if (busy || !Sure("Вернуть значения, которые были до Nolagi? То, что вы потом меняли сами, останется как есть.")) return;
            busy = true; list.IsEnabled = false; Say("Возвращаем настройки. Обычно до минуты…");
            try
            {
                await Task.Run(() => Payload.Extract());
                var r = await Bridge.Run("undoall", null, null);
                int old = (int)J.N(r, "unconfirmed");
                if (old > 0 && Sure("Есть записи старых версий, в них не указано, кто менял настройки: " + old + ". Вернуть и их? Соглашайтесь, только если менял ваш пользователь Windows."))
                {
                    var more = await Bridge.Run("undoall -ConfirmLegacy", null, null);
                    foreach (string k in new[] { "ok", "failed" }) r[k] = J.N(r, k) + J.N(more, k);
                    r["conflicts"] = J.N(more, "conflicts");
                }
                Say("Вернули: " + J.N(r, "ok") + "." + (J.N(r, "failed") > 0 ? " Не удалось: " + J.N(r, "failed") + ". Закройте игры и Steam и повторите." : "")
                    + (J.N(r, "conflicts") > 0 ? " Изменены не через Nolagi и оставлены как есть: " + J.N(r, "conflicts") + "." : "") + " Перезагрузите компьютер.");
            }
            catch (Exception ex) { Say("Не всё удалось. Часть настроек могла вернуться, остальные записи сохранены. Повторите ещё раз. " + ex.Message); }
            finally { busy = false; list.IsEnabled = true; }
        }

        public static string Report()
        {
            var sb = new StringBuilder("Nolagi " + App.Version + "\r\nWindows " + Environment.OSVersion.Version + "\r\n" + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "\r\nПрошлая версия: " + (Updater.CanRestore ? "есть" : "нет") + "\r\n\r\nКонец журнала программы:\r\n");
            try { foreach (string line in File.ReadAllLines(Log.FilePath, Encoding.UTF8).Reverse().Take(200).Reverse()) sb.AppendLine(Telemetry.CleanError(line)); }
            catch (Exception ex) { sb.AppendLine("Журнал не прочитан: " + ex.GetType().Name); }
            return sb.ToString();
        }

        void SaveReport()
        {
            var d = new Microsoft.Win32.SaveFileDialog { FileName = "nolagi-отчёт.txt", Filter = "Текст (*.txt)|*.txt", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop) };
            if (d.ShowDialog(this) != true) return;
            try { File.WriteAllText(d.FileName, Report(), new UTF8Encoding(true)); Say("Отчёт сохранён. Имя пользователя и компьютера из него убраны. Отправить можно на github.com/khamrabekoff/nolagi/issues."); }
            catch (Exception ex) { Say("Не удалось сохранить отчёт. " + ex.Message); }
        }

        void StartNormal()
        {
            if (busy) return;
            Recovery.Done();
            // «/updated»: новая копия подождёт, пока эта закроется, а не решит, что программа уже открыта
            try { Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, "/updated") { UseShellExecute = false }); Application.Current.Shutdown(); }
            catch (Exception ex) { Say("Не удалось запустить. " + ex.Message); }
        }
    }
}
