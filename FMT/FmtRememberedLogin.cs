using MissionPlanner.Utilities;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MissionPlanner.FMT
{
    internal static class FmtRememberedLogin
    {
        // A separate file keeps an older, already-open planner's settings save from restoring a forgotten login.
        private static string FilePath => Path.Combine(Settings.GetUserDataDirectory(), Settings.FileName + ".remember-login");

        private static byte[] GetEntropy(string account) =>
            Encoding.UTF8.GetBytes("FMTPlanner:remember-login:" + account);

        internal static bool Load(out string account, out string password)
        {
            account = password = string.Empty;
            XElement login;
            try
            {
                using (var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = XmlReader.Create(stream, new XmlReaderSettings { MaxCharactersInDocument = 65536 }))
                    login = XElement.Load(reader);
            }
            catch (IOException ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
                if (Settings.Instance.GetBoolean("fmt_remember_login_account"))
                    account = Settings.Instance["fmt_remembered_login_user"] ?? string.Empty;
                return !string.IsNullOrWhiteSpace(account);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException)
            {
                return false;
            }

            if (login.Name != "RememberedLogin")
                return false;
            account = (string)login.Element("Account") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(account))
                return false;

            var encoded = (string)login.Element("ProtectedPassword");
            if (!string.IsNullOrEmpty(encoded))
            {
                try
                {
                    var bytes = ProtectedData.Unprotect(Convert.FromBase64String(encoded), GetEntropy(account),
                        DataProtectionScope.CurrentUser);
                    try { password = Encoding.UTF8.GetString(bytes); }
                    finally { Array.Clear(bytes, 0, bytes.Length); }
                }
                catch (Exception ex) when (ex is FormatException || ex is CryptographicException || ex is NotSupportedException)
                {
                    // Another Windows user, or a damaged saved password. Allow manual password entry.
                }
            }
            return true;
        }

        internal static void Save(string account, string password)
        {
            var login = new XElement("RememberedLogin");
            if (!string.IsNullOrEmpty(account))
            {
                var bytes = Encoding.UTF8.GetBytes(password);
                try
                {
                    var encrypted = ProtectedData.Protect(bytes, GetEntropy(account), DataProtectionScope.CurrentUser);
                    login.Add(new XElement("Account", account), new XElement("ProtectedPassword", Convert.ToBase64String(encrypted)));
                }
                finally { Array.Clear(bytes, 0, bytes.Length); }
            }
            // An empty document also suppresses the username saved by older versions.
            var path = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            Settings.WriteSettingsAtomically(path, Encoding.UTF8.GetBytes(login.ToString(SaveOptions.DisableFormatting)));
        }
    }
}
