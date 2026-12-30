using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Pckit
{
    // Older clients sometimes wrote their undo file into a disposable unpacked payload.
    // Never run code from an old package or merge two histories whose order is unknown.
    public static class LegacyState
    {
        static readonly string[] Kinds = { "registry", "regkeys", "commands", "files", "nvidia", "cs2" };
        static readonly SecurityIdentifier Admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        static readonly SecurityIdentifier SystemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

        public static void MigrateInstalled(string packages)
        {
            if (!Directory.Exists(packages)) return;
            string state = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "pckit");
            using (var mutex = new Mutex(false, @"Global\NolagiJournal"))
            {
                try { if (!mutex.WaitOne(30000)) throw new IOException("Журнал занят. Закройте другие копии Nolagi и повторите."); }
                catch (AbandonedMutexException) { }
                try
                {
                    if (!Directory.GetDirectories(packages, "app-*").Any(HasState)) return;
                    var acl = new DirectorySecurity();
                    acl.SetOwner(Admins);
                    acl.SetAccessRuleProtection(true, false);
                    foreach (var id in new[] { Admins, SystemSid })
                        acl.AddAccessRule(new FileSystemAccessRule(id, FileSystemRights.FullControl,
                            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                    Directory.CreateDirectory(state, acl);
                    CheckTree(state);
                    foreach (string old in Directory.GetDirectories(packages, "app-*").Where(HasState))
                    {
                        CheckAccess(old);
                        CheckTree(Path.Combine(old, "state"));
                    }
                    Migrate(packages, state);
                }
                catch (Exception ex)
                {
                    throw new IOException("Не удалось безопасно перенести журнал. Исходные файлы оставлены на месте. Проверьте доступ к " + state + ". " + ex.Message, ex);
                }
                finally { mutex.ReleaseMutex(); }
            }
        }

        static bool HasState(string package)
        {
            RejectLink(package);
            return Directory.GetFileSystemEntries(package, "state").Length != 0;
        }

        static void RejectLink(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("В папке журнала обнаружена ссылка. Перенос остановлен.");
        }

        // A legacy undo file may contain commands. The owner and all possible writers must be trusted.
        static void CheckAccess(string path)
        {
            RejectLink(path);
            FileSystemSecurity acl = Directory.Exists(path) ? (FileSystemSecurity)Directory.GetAccessControl(path) : File.GetAccessControl(path);
            var owner = acl.GetOwner(typeof(SecurityIdentifier));
            if (!owner.Equals(Admins) && !owner.Equals(SystemSid)) throw new IOException("Проверьте владельца журнала.");
            const FileSystemRights write = FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.ChangePermissions |
                FileSystemRights.TakeOwnership | FileSystemRights.DeleteSubdirectoriesAndFiles;
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                if (rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & write) != 0 &&
                    !rule.IdentityReference.Equals(Admins) && !rule.IdentityReference.Equals(SystemSid))
                    throw new IOException("У посторонних есть доступ на запись в журнал.");
        }

        static void CheckTree(string path)
        {
            CheckAccess(path);
            if (Directory.Exists(path)) foreach (string child in Directory.GetFileSystemEntries(path)) CheckTree(child);
        }

        static string Digest(string path)
        {
            using (var hash = SHA256.Create())
            using (var source = File.OpenRead(path))
                return BitConverter.ToString(hash.ComputeHash(source)).Replace("-", "");
        }

        static void Archive(string from, string to)
        {
            RejectLink(from);
            Directory.CreateDirectory(to);
            RejectLink(to);
            foreach (var path in Directory.GetFileSystemEntries(from))
            {
                RejectLink(path);
                string dest = Path.Combine(to, Path.GetFileName(path));
                if (Directory.Exists(path)) { Archive(path, dest); continue; }
                if (!File.Exists(dest))
                {
                    string temp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        using (var input = File.OpenRead(path))
                        using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                        { input.CopyTo(output); output.Flush(true); }
                        File.Move(temp, dest);
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
                RejectLink(dest);
                if (Digest(path) != Digest(dest)) throw new IOException("Копия истории не совпала с оригиналом.");
            }
        }

        static int ReadHistory(string path, JavaScriptSerializer json, out Dictionary<string, object> doc)
        {
            doc = json.DeserializeObject(File.ReadAllText(path, new UTF8Encoding(false, true))) as Dictionary<string, object>;
            if (doc == null || !Kinds.Any(doc.ContainsKey)) throw new IOException("Не удалось прочитать журнал " + path);
            int count = 0;
            foreach (string key in Kinds.Where(doc.ContainsKey))
            {
                var entries = doc[key] as object[];
                if (entries == null || entries.Any(x => !(x is Dictionary<string, object>))) throw new IOException("Неизвестный формат журнала " + path);
                count += entries.Length;
            }
            return count;
        }

        // Called under the machine lock after the ACL check. Also tested entirely on temporary folders.
        public static void Migrate(string packages, string state)
        {
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            string main = Path.Combine(state, "undo.json");
            foreach (string package in Directory.GetDirectories(packages, "app-*").Where(HasState))
            {
                string source = Path.Combine(package, "state");
                string journal = Path.Combine(source, "undo.json");
                string archive = Path.Combine(state, "legacy-" + Path.GetFileName(package));
                Archive(source, archive);
                if (!File.Exists(journal)) continue;
                Dictionary<string, object> doc, current;
                if (ReadHistory(journal, json, out doc) == 0) continue;
                foreach (string key in Kinds.Where(doc.ContainsKey))
                    foreach (Dictionary<string, object> entry in (object[])doc[key])
                    {
                        object raw;
                        if (!entry.TryGetValue("backup", out raw) || !(raw is string)) continue;
                        string path = (string)raw;
                        if (path.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                            entry["backup"] = archive + path.Substring(source.Length);
                    }
                // A locked package can survive removal and appear again after the user
                // has undone the imported changes. Remember completed imports separately.
                string marker = archive + "-" + Digest(journal) + ".imported";
                if (File.Exists(marker)) continue;
                string updated = json.Serialize(doc);
                if (File.Exists(main) && ReadHistory(main, json, out current) != 0)
                {
                    if (File.ReadAllText(main) != updated && Digest(main) != Digest(journal))
                        throw new IOException("Есть две разные истории. Обе сохранены. Не удаляйте их, обратитесь за помощью. " + archive);
                }
                string pending = main + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write))
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(updated);
                        output.Write(bytes, 0, bytes.Length);
                        output.Flush(true);
                    }
                    if (File.ReadAllText(pending) != updated) throw new IOException("Не удалось проверить копию журнала.");
                    if (File.Exists(main)) File.Replace(pending, main, null);
                    else File.Move(pending, main);
                    if (File.ReadAllText(main) != updated) throw new IOException("Не удалось проверить результат переноса.");
                    using (var mark = new FileStream(marker, FileMode.CreateNew, FileAccess.Write)) mark.Flush(true);
                }
                finally { if (File.Exists(pending)) File.Delete(pending); }
            }
        }
    }
}
