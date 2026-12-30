// One implementation for both the WPF entry point and the PowerShell host.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Pckit
{
    public static class SessionOwner
    {
        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool WTSQuerySessionInformation(IntPtr server, int session, int info, out IntPtr value, out int bytes);
        [DllImport("wtsapi32.dll")]
        static extern void WTSFreeMemory(IntPtr data);
        [DllImport("user32.dll")]
        static extern IntPtr GetProcessWindowStation();
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetUserObjectInformation(IntPtr handle, int info, byte[] data, int bytes, out int required);

        public static string Sid { get { using (var me = WindowsIdentity.GetCurrent()) return me.User.Value; } }

        public const string Reason = "Не удалось подтвердить, что Nolagi запущена от имени пользователя, который вошёл в Windows.\n\n" +
            "Если вы ввели пароль другой учётной записи, настройки могли бы попасть в чужой профиль. " +
            "Программа ничего не изменила. Войдите в Windows под своей учётной записью с правами администратора и откройте Nolagi снова.";

        static string Wts(int sessionId, int field)
        {
            IntPtr ptr;
            int length;
            if (!WTSQuerySessionInformation(IntPtr.Zero, sessionId, field, out ptr, out length)) return "";
            try { return length > 2 ? Marshal.PtrToStringUni(ptr) : ""; }
            finally { WTSFreeMemory(ptr); }
        }

        public static string ResolveSid(string account)
        {
            if (string.IsNullOrWhiteSpace(account)) return "";
            try
            {
                if (account.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)) return new SecurityIdentifier(account).Value;
                return ((SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier))).Value;
            }
            catch { return ""; }
        }

        // The terminal session is scoped to this process (including RDP). A console user or explorer
        // from another session is never evidence of this user's identity. Never trust USERNAME or TEMP.
        public static bool Allowed
        {
            get
            {
                try
                {
                    int session;
                    using (var process = Process.GetCurrentProcess()) session = process.SessionId;
                    string name = Wts(session, 5); // WTSUserName
                    if (!string.IsNullOrEmpty(name))
                    {
                        string domain = Wts(session, 7); // WTSDomainName
                        if (!string.IsNullOrEmpty(domain))
                        {
                            string owner = ResolveSid(domain + "\\" + name);
                            if (owner.Length > 0) return owner == Sid;
                        }
                    }
                    // Fallback for sessions where the domain is temporarily unavailable. UOI_USER_SID is
                    // associated with the window station, independently of the token used for elevation.
                    byte[] data = new byte[SecurityIdentifier.MaxBinaryLength];
                    int size;
                    if (!GetUserObjectInformation(GetProcessWindowStation(), 4, data, data.Length, out size) || size == 0) return false;
                    var station = new SecurityIdentifier(data, 0);
                    using (var me = WindowsIdentity.GetCurrent())
                    {
                        if (station.Equals(me.User)) return true;
                        // Some stations expose the unique logon SID rather than the account SID.
                        if (!station.IsWellKnown(WellKnownSidType.LogonIdsSid) || me.Groups == null) return false;
                        foreach (IdentityReference group in me.Groups) if (station.Equals(group)) return true;
                    }
                }
                catch { }
                return false;
            }
        }
    }
}
