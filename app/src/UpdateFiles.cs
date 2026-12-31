// Shared by the installer and post-exit update helper. No rename-away of the installed executable.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Pckit
{
    public static class UpdateFiles
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string from, string to, int flags);

        static void Publish(string from, string to)
        {
            // Same-directory rename, MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH. No copy fallback.
            if (!MoveFileEx(from, to, 1 | 8)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }

        internal static void Discard(string file)
        {
            if (!string.IsNullOrEmpty(file)) try { File.Delete(file); } catch { }
        }

        internal static void Record(string path, string text)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var s = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(text);
                    s.Write(bytes, 0, bytes.Length);
                    s.Flush(true);
                }
                Publish(tmp, path);
            }
            finally { Discard(tmp); }
        }

        static void Copy(string file, string dest)
        {
            using (var src = File.OpenRead(file))
            using (var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                src.CopyTo(dst);
                dst.Flush(true);
            }
        }

        internal static string Trial(string exe, string hash) { return exe + ".trial-" + hash.ToLowerInvariant(); }

        internal static bool HavePrevious(string exe)
        {
            try { return Hash.Sha256File(exe + ".previous") == File.ReadAllText(exe + ".previous.sha256"); }
            catch { return false; }
        }

        internal static void Backup(string exe, string source)
        {
            string temp = exe + "." + Guid.NewGuid().ToString("N") + ".bak";
            try
            {
                string hash = Hash.Sha256File(source);
                Copy(source, temp);
                if (Hash.Sha256File(temp) != hash) throw new IOException("Не удалось сохранить предыдущую версию.");
                Publish(temp, exe + ".previous");
                Record(exe + ".previous.sha256", hash);
            }
            finally { Discard(temp); }
        }

        // Progress is used by throwaway CI processes that exit immediately at each boundary.
        public static void Switch(string exe, string source, string sha, Action<string> progress)
        {
            using (var gate = new Mutex(false, @"Global\Nolagi.UpdateFiles"))
            {
                try { if (!gate.WaitOne(15000)) throw new IOException("Уже идёт обновление."); }
                catch (AbandonedMutexException) { }
                try
                {
                    if (progress == null) progress = delegate { };
                    string fresh = exe + ".new";
                    bool restore = string.Equals(source, exe + ".previous", StringComparison.OrdinalIgnoreCase);
                    Discard(fresh);
                    try
                    {
                        Copy(source, fresh);
                        progress("staged");
                        Verify(fresh, sha);
                        progress("verified");
                        if (!restore && File.Exists(exe))
                        {
                            string current = Hash.Sha256File(exe);
                            if (!File.Exists(Trial(exe, current)) || !HavePrevious(exe)) Backup(exe, exe);
                            progress("backup");
                            Record(Trial(exe, sha), "ready");
                            progress("trial");
                        }
                        Publish(fresh, exe);
                        progress("replaced");
                        Verify(exe, sha);
                        progress("checked");
                    }
                    finally { Discard(fresh); }
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        internal static void Verify(string file, string hash)
        {
            if (!string.Equals(Hash.Sha256File(file), hash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Файл изменился. Повторите загрузку с nolagiapp.com.");
        }
    }

    public static partial class Updater
    {
        static string Exe { get { return Pckit.Install.Exe; } }
        static string Host { get { return Path.Combine(Pckit.Install.Dir, "NolagiUpdate.exe"); } }
        static string CurrentTrial { get { return UpdateFiles.Trial(Exe, Hash.Sha256File(Exe)); } }
        static string Failed(string version) { return Exe + ".failed-" + new Version(version).ToString(); }

        public static bool Blocked(string version)
        {
            Version v;
            return !Version.TryParse(version, out v) || File.Exists(Failed(version));
        }

        public static bool CanRestore
        {
            get
            {
                try { return !App.Dev && Pckit.Install.IsInstalledCopy && UpdateFiles.HavePrevious(Exe)
                    && Hash.Sha256File(Exe) != Hash.Sha256File(Exe + ".previous"); }
                catch { return false; }
            }
        }

        // 1.5.1–2.2.1 leave an .old file after their own update. Keep it until a verified copy exists.
        public static void BeginStartup()
        {
            if (App.Dev || !Pckit.Install.IsInstalledCopy) return;
            try
            {
                string marker = CurrentTrial;
                if (File.Exists(Exe + ".old") && !File.Exists(marker))
                {
                    UpdateFiles.Backup(Exe, Exe + ".old");
                    UpdateFiles.Record(marker, "ready");
                    UpdateFiles.Discard(Exe + ".old");
                }
                if (File.Exists(marker))
                {
                    if (File.ReadAllText(marker) == "started") UpdateFiles.Record(Failed(App.Version), "startup");
                    UpdateFiles.Record(marker, "started");
                }
            }
            catch (Exception ex) { Log.Write("update-start", ex.Message); }
        }

        public static void ConfirmStartup()
        {
            if (App.Dev || !Pckit.Install.IsInstalledCopy) return;
            try { UpdateFiles.Discard(CurrentTrial); }
            catch (Exception ex) { Log.Write("update-confirm", ex.Message); }
        }

        /// Проверка ПК не удалась: выход после неё не считается обычным.
        public static bool ScanFailed;

        /// Программу закрыли или выключили ПК до конца первой проверки. Новая версия не виновата: оставляем её, следующий запуск проверит снова.
        public static void ClosedEarly()
        {
            if (App.Dev || ScanFailed || !Pckit.Install.IsInstalledCopy) return;
            try { if (File.Exists(CurrentTrial)) UpdateFiles.Record(CurrentTrial, "closed"); }
            catch (Exception ex) { Log.Write("update-closed", ex.Message); }
        }

        static bool Unconfirmed(string marker)
        {
            try { return File.ReadAllText(marker) != "closed"; }
            catch (FileNotFoundException) { return false; }
        }

        public static bool SameOffer(Dictionary<string, object> a, Dictionary<string, object> b)
        {
            return a != null && b != null && J.S(a, "version") == J.S(b, "version") &&
                string.Equals(J.S(a, "sha256"), J.S(b, "sha256"), StringComparison.OrdinalIgnoreCase) &&
                UpdateSignature.Valid(J.S(a, "version"), J.S(a, "sha256"), J.S(a, "sig")) &&
                UpdateSignature.Valid(J.S(b, "version"), J.S(b, "sha256"), J.S(b, "sig"));
        }

        /// Попадает ли этот ПК в долю. Попавшие при 1% остаются и при 5%, а для каждой версии первыми будут разные люди.
        public static bool InRollout(string roll, string version, double percent)
        {
            if (string.IsNullOrEmpty(roll)) return percent >= 100;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                var h = sha.ComputeHash(Encoding.UTF8.GetBytes(roll + "|" + version));
                uint n = ((uint)h[0] << 24) | ((uint)h[1] << 16) | ((uint)h[2] << 8) | h[3];
                return n % 100 < percent;
            }
        }

        public static Dictionary<string, object> Offer(Dictionary<string, object> response)
        {
            var s = Telemetry.Cfg ?? Settings.Load();
            return Pick(response, App.Version, s.Roll, s.Tester);
        }

        /// latest — для всех, staged — для доли, test — только тем, кто сам включил пробные версии. Берём самую новую подписанную.
        public static Dictionary<string, object> Pick(Dictionary<string, object> response, string current, string roll, bool tester)
        {
            var all = new List<Dictionary<string, object>> { J.O(response, "latest") };
            var staged = J.O(response, "staged");
            if (staged != null && InRollout(roll, J.S(staged, "version"), J.N(staged, "rollout"))) all.Add(staged);
            if (tester) all.Add(J.O(response, "test"));
            Dictionary<string, object> best = null;
            foreach (var rel in all)
                if (rel != null && UpdateNotice.Newer(best == null ? current : J.S(best, "version"), J.S(rel, "version")) && SameOffer(rel, rel)) best = rel;
            return best;
        }

        public static void RestorePrevious()
        {
            if (!CanRestore) throw new IOException("Проверенной предыдущей версии нет.");
            Queue(null, null, true, false, false);
        }

        // The helper only accepts a random job number in Program Files. No custom executable paths or URLs.
        public static void Queue(string download, Dictionary<string, object> release, bool restart, bool tray, bool automatic)
        {
            if (App.Dev || !Pckit.Install.IsInstalledCopy || !SafeDir.Elevated)
                throw new IOException("Откройте установленную Nolagi из меню «Пуск».");
            string id = Guid.NewGuid().ToString("N"), job = Exe + "." + id;
            try
            {
                if (download != null)
                {
                    if (!SameOffer(release, release)) throw new IOException("Не удалось подтвердить подпись обновления.");
                    File.Copy(download, job + ".stage");
                    UpdateFiles.Verify(job + ".stage", J.S(release, "sha256"));
                }
                string hash = Hash.Sha256File(Exe);
                UpdateFiles.Record(job + ".job", J.Write(new Dictionary<string, object> {
                    { "pid", Process.GetCurrentProcess().Id }, { "hash", hash }, { "release", release },
                    { "restart", restart }, { "tray", tray }, { "automatic", automatic }, { "restore", download == null }
                }));
                File.Copy(Exe, Host, true);
                UpdateFiles.Verify(Host, hash);
                using (var helper = Process.Start(new ProcessStartInfo(Host, "/finish-update " + id)
                    { UseShellExecute = false, WorkingDirectory = Pckit.Install.Dir }))
                    if (helper == null) throw new IOException("Не удалось запустить помощник обновления.");
            }
            catch
            {
                UpdateFiles.Discard(job + ".stage"); UpdateFiles.Discard(job + ".job");
                throw;
            }
            finally { UpdateFiles.Discard(download); }
        }

        public static void Finish(string[] args)
        {
            Guid id;
            if (App.Dev || !SafeDir.Elevated || !string.Equals(Process.GetCurrentProcess().MainModule.FileName, Host, StringComparison.OrdinalIgnoreCase)
                || args.Length != 2 || !Guid.TryParseExact(args[1], "N", out id)) return;
            string job = Exe + "." + id.ToString("N");
            bool restart = false, tray = false;
            try
            {
                var task = J.Parse(File.ReadAllText(job + ".job"));
                UpdateFiles.Verify(Host, J.S(task, "hash"));
                Process parent = null;
                try { parent = Process.GetProcessById((int)J.N(task, "pid")); } catch (ArgumentException) { }
                if (parent != null) using (parent) if (!parent.WaitForExit(45000)) return;
                UpdateFiles.Verify(Exe, J.S(task, "hash"));
                restart = J.B(task, "restart"); tray = J.B(task, "tray");
                if (J.B(task, "restore"))
                {
                    Restore(App.Version);
                    return;
                }
                var rel = J.O(task, "release");
                string version = J.S(rel, "version"), sha = J.S(rel, "sha256");
                bool automatic = J.B(task, "automatic");
                if (automatic && (!Settings.AllowsUpdate() || Blocked(version))) return;
                var fresh = Offer(Telemetry.CheckUpdate().GetAwaiter().GetResult());
                if (!SameOffer(rel, fresh)) throw new IOException("Выпуск больше не предлагается или нет связи. Прежняя версия сохранена.");
                if (automatic && (!Settings.AllowsUpdate() || Blocked(version))) return;
                UpdateFiles.Verify(Exe, J.S(task, "hash"));
                if (FileVersionInfo.GetVersionInfo(job + ".stage").FileVersion != version)
                    throw new IOException("Версия файла не совпадает с предложением обновления.");
                UpdateFiles.Switch(Exe, job + ".stage", sha, null);
                if (!restart) return;
                string marker = UpdateFiles.Trial(Exe, sha);
                try
                {
                    using (var child = StartInstalled(tray))
                    {
                        for (int n = 0; n < 180 && File.Exists(marker); n++)
                        {
                            if (!child.WaitForExit(1000)) continue;
                            if (Unconfirmed(marker)) Restore(version);
                            else restart = false;
                            return;
                        }
                    }
                    restart = false;
                }
                catch
                {
                    if (Unconfirmed(marker)) Restore(version);
                    throw;
                }
            }
            catch (Exception ex) { Log.Write("update", ex.Message); }
            finally
            {
                UpdateFiles.Discard(job + ".stage"); UpdateFiles.Discard(job + ".job");
                if (restart) try { StartInstalled(tray).Dispose(); } catch (Exception ex) { Log.Write("update-start", ex.Message); }
            }
        }

        static Process StartInstalled(bool tray)
        {
            return Process.Start(new ProcessStartInfo(Exe, "/updated" + (tray ? " /tray" : ""))
                { UseShellExecute = false, WorkingDirectory = Pckit.Install.Dir });
        }

        static void Restore(string failedVersion)
        {
            UpdateFiles.Record(Failed(failedVersion), "startup");
            if (!UpdateFiles.HavePrevious(Exe)) throw new IOException("Невозможно подтвердить прежнюю версию.");
            string trial = CurrentTrial;
            string source = Exe + ".previous";
            Version old;
            if (Version.TryParse(FileVersionInfo.GetVersionInfo(source).FileVersion, out old) && old < new Version("2.2.2"))
            {
                // Earlier clients cannot read the failed-version marker.
                var cfg = Settings.Load(); cfg.AutoUpdate = false;
                if (!cfg.Save()) throw new IOException("Не удалось отключить автоматическую установку неудачного выпуска.");
            }
            UpdateFiles.Switch(Exe, source, File.ReadAllText(source + ".sha256"), null);
            UpdateFiles.Discard(trial);
        }
    }
}
