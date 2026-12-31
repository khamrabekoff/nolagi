// Nolagi.exe - installation: the downloaded exe copies itself to Program Files, adds Start menu and desktop
// shortcuts and an entry in «Установленные приложения». C# 5 / .NET Framework 4.8.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace Pckit
{
    public static class Install
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string from, string to, int flags);

        const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Nolagi";

        // Program Files: only administrators can write there, so nobody can swap the exe we run elevated
        public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Nolagi"); } }
        public static string Exe { get { return Path.Combine(Dir, "Nolagi.exe"); } }
        static string Self { get { return Process.GetCurrentProcess().MainModule.FileName; } }
        static string StartLnk { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Nolagi.lnk"); } }
        static string RecoverLnk { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Nolagi, восстановление.lnk"); } }
        static string DesktopLnk { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "Nolagi.lnk"); } }

        public static bool IsInstalledCopy
        {
            get { return string.Equals(Path.GetFullPath(Self), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase); }
        }

        /// Returns true when the installed copy was started and this process should exit.
        /// Any failure falls back to running from where the user started it (as before).
        public static bool EnsureInstalled(string[] args)
        {
            try
            {
                if (!SafeDir.Elevated) return false;                                                     // dev build (asInvoker)
                if (App.Dev) return false;
                if (args.Contains("/portable")) return false;
                if (IsInstalledCopy) { Register(false); return false; }

                bool fresh = !File.Exists(Exe);
                bool copy = fresh;
                if (!fresh)
                {
                    Version have, mine = new Version(App.Version);
                    try { have = new Version(FileVersionInfo.GetVersionInfo(Exe).FileVersion); } catch { have = new Version(0, 0); }
                    copy = mine > have;                                       // an older download never replaces a newer install
                }
                if (copy)
                {
                    if (InstalledRunning()) return false;                     // can't overwrite a running exe: run this copy once
                    Directory.CreateDirectory(Dir);
                    UpdateFiles.Switch(Exe, Self, Hash.Sha256File(Self), null);
                }
                Register(fresh || !File.Exists(StartLnk));
                Process.Start(new ProcessStartInfo(Exe, args.Contains("/recovery") ? "/recovery" : args.Contains("/tray") ? "/tray" : "") { UseShellExecute = true, WorkingDirectory = Dir });
                return true;
            }
            catch (Exception ex)
            {
                Telemetry.Error("install", ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        /// Этот exe — скачанная версия новее установленной (а установленная, видимо, сейчас открыта).
        public static bool IsNewerDownload
        {
            get
            {
                try
                {
                    if (!SafeDir.Elevated || IsInstalledCopy || !File.Exists(Exe)) return false;
                    if (App.Dev) return false;
                    return new Version(App.Version) > new Version(FileVersionInfo.GetVersionInfo(Exe).FileVersion);
                }
                catch { return false; }
            }
        }

        static bool InstalledRunning()
        {
            int me = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcessesByName("Nolagi"))
            {
                try { if (p.Id != me && string.Equals(p.MainModule.FileName, Exe, StringComparison.OrdinalIgnoreCase)) return true; }
                catch { }
            }
            return false;
        }

        /// Uninstall entry (kept in sync with the version after self-updates) and, on install, the shortcuts.
        static void Register(bool shortcuts)
        {
            if (shortcuts)
            {
                try { Shortcut(StartLnk); } catch { }
                try { Shortcut(DesktopLnk); } catch { }
            }
            using (var k = Registry.LocalMachine.CreateSubKey(UninstallKey))
            {
                // один раз, в том числе у обновившихся: если человек удалил ярлык, снова его не создаём
                if (k.GetValue("RecoveryShortcut") == null)
                {
                    try { Shortcut(RecoverLnk, "/recovery"); k.SetValue("RecoveryShortcut", 1, RegistryValueKind.DWord); } catch (Exception ex) { Log.Write("shortcut", ex.Message); }
                }
                k.SetValue("DisplayName", "Nolagi");
                k.SetValue("DisplayVersion", App.Version);
                k.SetValue("Publisher", "odilbek");
                k.SetValue("DisplayIcon", Exe + ",0");
                k.SetValue("InstallLocation", Dir);
                k.SetValue("UninstallString", "\"" + Exe + "\" /uninstall");
                k.SetValue("QuietUninstallString", "\"" + Exe + "\" /uninstall /quiet");
                k.SetValue("URLInfoAbout", Links.Site);
                k.SetValue("HelpLink", Links.GitHub + "/issues");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                try { k.SetValue("EstimatedSize", (int)(new FileInfo(Exe).Length / 1024), RegistryValueKind.DWord); } catch { }
                if (k.GetValue("InstallDate") == null) k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            }
        }

        static void Shortcut(string lnk, string arguments = "")
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            object sh = Activator.CreateInstance(t);
            // WScript.Shell не сохраняет файл с русским именем, если язык Windows для старых программ не русский. Сохраняем под латинским и переименовываем
            string plain = Path.Combine(Dir, "shortcut-" + Guid.NewGuid().ToString("N") + ".lnk");
            try
            {
                object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { plain });
                var st = sc.GetType();
                st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { Exe });
                st.InvokeMember("Arguments", BindingFlags.SetProperty, null, sc, new object[] { arguments });
                st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Dir });
                st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { Exe + ",0" });
                st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { "Nolagi — настройка ПК для игр" });
                st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
                System.Runtime.InteropServices.Marshal.ReleaseComObject(sc);
                File.Copy(plain, lnk, true);
            }
            finally { try { File.Delete(plain); } catch { } System.Runtime.InteropServices.Marshal.ReleaseComObject(sh); }
        }

        /// «Удалить» from Windows settings runs Nolagi.exe /uninstall.
        /// quiet — без вопросов (QuietUninstallString): так удаляют программы winget и администраторы.
        public static void Uninstall(bool quiet)
        {
            var answer = quiet ? MessageBoxResult.Yes : MessageBox.Show(
                "Удалить Nolagi с компьютера?\n\n" +
                "Настройки Windows, которые вы применили, останутся. Чтобы вернуть всё как было, нажмите «Нет», " +
                "откройте Nolagi, «История», «Вернуть всё», а потом удалите программу.\n\n" +
                "История сохраняется: если поставите Nolagi снова, вернуть настройки можно будет и тогда.",
                "Удаление Nolagi", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            foreach (var l in new[] { StartLnk, DesktopLnk, RecoverLnk }) { try { if (File.Exists(l)) File.Delete(l); } catch { } }
            Autostart.Remove();
            try { Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false); } catch { }
            // scripts unpacked from the exe; the undo journal lives in %ProgramData%\pckit and is kept
            try
            {
                string scripts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), App.DataName);
                if (!App.Dev) LegacyState.MigrateInstalled(scripts);
                if (Directory.Exists(scripts)) Directory.Delete(scripts, true);
            }
            catch { }

            // the running exe can't delete itself, but it can be moved: the folder goes away now, the file — at the next restart
            string dir = Path.GetDirectoryName(Self);
            if (string.Equals(Path.GetFullPath(dir), Path.GetFullPath(Dir), StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string gone = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", "nolagi-removed-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
                    File.Move(Self, gone);
                    MoveFileEx(gone, null, 4);          // MOVEFILE_DELAY_UNTIL_REBOOT
                    Directory.Delete(Dir, true);
                }
                catch { MoveFileEx(Exe, null, 4); MoveFileEx(Dir, null, 4); }
            }
            if (!quiet) MessageBox.Show("Nolagi удалена.", "Удаление Nolagi", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
