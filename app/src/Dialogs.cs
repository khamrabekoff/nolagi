// Nolagi.exe - окна вопросов и сообщений в стиле программы, тема окна, открытие ссылок. C# 5.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;

namespace Pckit
{
    /// Журнал для разбора сбоев: %LOCALAPPDATA%\Nolagi\nolagi.log. Остаётся на ПК, имя пользователя и компьютера вырезаны.
    public static class Log
    {
        const long MaxBytes = 512 * 1024;
        static readonly object Gate = new object();

        public static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), App.DataName); } }
        public static string FilePath { get { return Path.Combine(Folder, "nolagi.log"); } }

        public static void Write(string where, string message)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Folder);
                    var f = new FileInfo(FilePath);
                    if (f.Exists && f.Length > MaxBytes)
                    {
                        string prev = FilePath + ".1";
                        File.Delete(prev);
                        File.Move(FilePath, prev);
                    }
                    File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + App.Version + "  " + where + "  "
                        + Telemetry.CleanError(message ?? "").Replace("\r", "").Replace("\n", "\n    ") + Environment.NewLine);
                }
            }
            catch { }   // журнал никогда не мешает работе
        }
    }

    /// Открывает ссылки и страницы Параметров через Проводник: Nolagi работает от администратора, а браузер не должен.
    public static class Links
    {
        public const string Site = "https://nolagiapp.com/";
        public const string GitHub = "https://github.com/khamrabekoff/nolagi";
        public const string Privacy = "https://github.com/khamrabekoff/nolagi/blob/main/PRIVACY.md";
        public const string Releases = "https://github.com/khamrabekoff/nolagi/releases/latest";

        public static bool Allowed(string uri)
        {
            return uri != null && uri.IndexOf('"') < 0
                && (uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase));
        }

        /// Ссылка из объявления: только сайт Nolagi и репозиторий проекта, только https.
        public static bool Trusted(string uri)
        {
            Uri u;
            if (!Allowed(uri) || !Uri.TryCreate(uri, UriKind.Absolute, out u) || u.Scheme != "https" || !u.IsDefaultPort || u.UserInfo.Length > 0) return false;
            if (u.Host == "nolagiapp.com" || u.Host == "www.nolagiapp.com") return true;
            return u.Host == "github.com" && (u.AbsolutePath == "/khamrabekoff/nolagi" || u.AbsolutePath.StartsWith("/khamrabekoff/nolagi/", StringComparison.Ordinal));
        }

        /// Делит текст на куски: true — разрешённая ссылка.
        public static System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, bool>> Split(string text)
        {
            var parts = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, bool>>();
            text = text ?? ""; int from = 0;
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"https://[^\s<>""«»]+"))
            {
                string url = m.Value.TrimEnd('.', ',', ')', '!', '?', ':', ';');
                if (!Trusted(url)) continue;
                if (m.Index > from) parts.Add(new System.Collections.Generic.KeyValuePair<string, bool>(text.Substring(from, m.Index - from), false));
                parts.Add(new System.Collections.Generic.KeyValuePair<string, bool>(url, true)); from = m.Index + url.Length;
            }
            if (from < text.Length) parts.Add(new System.Collections.Generic.KeyValuePair<string, bool>(text.Substring(from), false));
            return parts;
        }

        public static void Open(string uri)
        {
            if (!Allowed(uri)) return;
            Explorer("\"" + uri + "\"");
        }

        public static void OpenFolder(string dir)
        {
            try { Directory.CreateDirectory(dir); } catch { }
            Explorer("\"" + dir + "\"");
        }

        static void Explorer(string args)
        {
            try
            {
                string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false });
            }
            catch (Exception ex) { Log.Write("open", ex.Message); }
        }
    }

    /// Steam держит параметры запуска игр в памяти: менять их можно, только пока он закрыт.
    public static class SteamControl
    {
        public static bool Running { get { return Any("steam"); } }
        public static bool GameRunning
        {
            get
            {
                if (Any("cs2") || Any("dota2")) return true;
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                        return k != null && Convert.ToInt32(k.GetValue("RunningAppID", 0)) != 0;
                }
                catch { return false; }
            }
        }

        static bool Any(string name)
        {
            var all = Process.GetProcessesByName(name);
            foreach (var p in all) p.Dispose();
            return all.Length > 0;
        }

        /// Просит Steam закрыться его собственной командой и ждёт. Возвращает путь к steam.exe, чтобы запустить его снова; null — не закрылся.
        public static string Close()
        {
            string exe = null;
            foreach (var p in Process.GetProcessesByName("steam"))
                using (p) if (exe == null) exe = ProcInfo.ImagePath(p.Id);
            if (exe == null) return null;
            Unelevated.Start("\"" + exe + "\" -shutdown");
            for (int i = 0; i < 80; i++)
            {
                Thread.Sleep(500);
                if (!Running) { Thread.Sleep(700); return exe; }   // Steam дописывает localconfig.vdf в самом конце
            }
            return null;
        }

        public static void Restart(string exe)
        {
            if (exe != null) Unelevated.Start("\"" + exe + "\" -silent");
        }
    }

    public partial class MainWindow
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

        /// Заголовок окна в цвет темы (Windows 10 2004+ / 11; на старых сборках вызов просто ничего не делает).
        void ThemeTitleBar(Window w)
        {
            Action set = () =>
            {
                try
                {
                    int on = cfg.Dark ? 1 : 0;
                    DwmSetWindowAttribute(new WindowInteropHelper(w).Handle, 20, ref on, 4);
                }
                catch { }
            };
            if (new WindowInteropHelper(w).Handle != IntPtr.Zero) set();
            else w.SourceInitialized += (s, e) => set();
        }

        Window NewDialog(double width)
        {
            var d = new Window
            {
                Title = "Nolagi", Width = Math.Min(width, SystemParameters.WorkArea.Width), SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                MaxHeight = SystemParameters.WorkArea.Height, Background = Res("Bg"), Foreground = Res("Txt"), FontFamily = FontFamily, FontSize = 14,
                ShowInTaskbar = false, UseLayoutRounding = true
            };
            if (IsLoaded && IsVisible) { d.Owner = this; d.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
            else { d.WindowStartupLocation = WindowStartupLocation.CenterScreen; d.ShowInTaskbar = true; }
            ThemeTitleBar(d);
            return d;
        }

        bool ShowQuestion(string title, string text, string yes, string no, bool danger)
        {
            var d = NewDialog(480);
            var sp = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            sp.Children.Add(T(title, 18, "Txt", FontWeights.SemiBold));
            if (!string.IsNullOrEmpty(text))
            {
                var body = T(text, 14, "Mut");
                body.Margin = new Thickness(0, 10, 0, 0);
                sp.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 420 });
            }
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
            var ok = Btn(yes, danger ? "Danger" : "Primary");
            ok.MinWidth = 110;
            ok.Click += (s, e) => d.DialogResult = true;
            if (no != null)
            {
                var cancel = Btn(no);
                cancel.MinWidth = 100; cancel.IsCancel = true; cancel.IsDefault = danger;   // Enter не должен запускать опасное действие
                cancel.Margin = new Thickness(0, 0, 8, 0);
                row.Children.Add(cancel);
                ok.IsDefault = !danger;
            }
            else { ok.IsDefault = true; ok.IsCancel = true; }
            row.Children.Add(ok);
            sp.Children.Add(row);
            d.Content = sp;
            return d.ShowDialog() == true;
        }

        /// Вопрос с понятными кнопками («Удалить» / «Отмена») вместо безликих «Да» / «Нет».
        bool Ask(string title, string text, string yes, string no = "Отмена", bool danger = false) { return ShowQuestion(title, text, yes, no, danger); }
        void Tell(string title, string text = "") { ShowQuestion(title, text, "Понятно", null, false); }

        /// «1 рекомендация», «3 рекомендации», «8 рекомендаций».
        public static string Plural(int n, string one, string few, string many)
        {
            int d = n % 10, h = n % 100;
            return n + " " + (h >= 11 && h <= 14 ? many : d == 1 ? one : d >= 2 && d <= 4 ? few : many);
        }

        static T1 Named<T1>(T1 el, string name) where T1 : DependencyObject { AutomationProperties.SetName(el, name); return el; }

        // Resolve the account before Steam exits, when ActiveUser is still available.
        // Only the numeric id goes to the one operation that received consent.
        async Task<string> ChooseSteamAccount()
        {
            try
            {
                var r = await Bridge.Run("steam-accounts", null, null);
                var id = J.S(r, "selected");
                var accounts = J.A(r, "accounts");
                if (id.Length == 0 && accounts.Count > 1)
                {
                    var dialog = NewDialog(460);
                    var panel = new StackPanel { Margin = new Thickness(22) };
                    panel.Children.Add(T("Какой аккаунт Steam изменить?", 18, "Txt", FontWeights.SemiBold));
                    panel.Children.Add(T("Выберите профиль для параметров запуска CS2. Выбор действует один раз.", 14, "Mut"));
                    var choices = new StackPanel();
                    foreach (var account in accounts)
                    {
                        var option = Btn(J.S(account, "label"));
                        option.Margin = new Thickness(0, 8, 0, 0);
                        option.Click += (s, e) => { id = J.S(account, "id"); dialog.DialogResult = true; };
                        choices.Children.Add(option);
                    }
                    panel.Children.Add(new ScrollViewer { Content = choices, MaxHeight = Math.Min(280, SystemParameters.WorkArea.Height / 2), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
                    var cancel = Btn("Отмена");
                    cancel.IsCancel = true;
                    cancel.Margin = new Thickness(0, 16, 0, 0);
                    cancel.HorizontalAlignment = HorizontalAlignment.Right;
                    panel.Children.Add(cancel);
                    dialog.Content = panel;
                    if (dialog.ShowDialog() != true) return null;
                }
                if (System.Text.RegularExpressions.Regex.IsMatch(id, @"\A[1-9][0-9]{0,9}\z"))
                    return " -SteamAccount " + id;
                Tell("Не найден профиль Steam", "Войдите в Steam и запустите CS2 хотя бы один раз. Пока ничего не меняли.");
            }
            catch (Exception ex) { Tell("Не удалось проверить профиль Steam", "Пока ничего не меняли. Откройте Steam и повторите.\n\n" + ex.Message); }
            return null;
        }

        /// Настройки с параметрами запуска CS2 требуют закрытого Steam. Спрашивает, закрывает, выполняет работу и запускает Steam снова.
        /// skip = пользователь решил обойтись без этих настроек; вернёт false, если продолжать не нужно.
        async Task<bool> WithSteamClosed(bool needed, Func<Task> work, Func<Task> skip, Overlay progress = null)
        {
            if (!needed || !SteamControl.Running) { await work(); return true; }
            if (SteamControl.GameRunning)
            {
                Tell("Сначала закройте игру", "Параметры запуска CS2 хранит Steam, а Steam нельзя закрыть, пока идёт игра. Выйдите из игры и повторите.");
                return false;
            }
            if (!Ask("Закрыть Steam на минуту?", "Параметры запуска CS2 можно изменить, только пока Steam закрыт: иначе он сотрёт изменения. Nolagi закроет Steam, сделает всё нужное и запустит его снова.\n\nЕсли что-то скачивается, загрузка продолжится после запуска.",
                "Закрыть и продолжить", skip == null ? "Отмена" : "Пропустить эти настройки"))
            {
                if (skip == null) return false;
                await skip();
                return true;
            }
            var ov = ShowOverlay("Закрываю Steam");
            ov.Step.Text = "Жду, пока Steam сохранит данные"; ov.Counter.Text = "";
            string exe = await Task.Run(() => SteamControl.Close());
            ov.Finished = true;
            CloseOverlay();
            if (exe == null)
            {
                Tell("Steam не закрылся", "Закройте его сами: правый клик по значку Steam у часов → «Выход». Затем повторите.");
                return false;
            }
            try { await work(); }
            finally { SteamControl.Restart(exe); }
            return true;
        }
    }
}
