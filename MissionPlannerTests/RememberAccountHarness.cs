using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using System.Xml.Linq;
using MissionPlanner.Utilities;

internal static class RememberAccountHarness
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            string binary = Path.GetFullPath(args[0]);
            AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
            {
                string file = Path.Combine(binary, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            };
            Run(Assembly.LoadFrom(Path.Combine(binary, "FMTPlanner.exe")), args[1]);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetBaseException().Message);
            return 1;
        }
    }

    private static void Run(Assembly product, string phase)
    {
        // Both the executable directory (legacy config migration) and profile live in the fixture.
        string fixture = AppDomain.CurrentDomain.BaseDirectory;
        Settings.CustomUserDataDirectory = Path.Combine(fixture, "profile");
        Settings.AppConfigName = "RememberAccountTest";
        string id = new DirectoryInfo(fixture.TrimEnd(Path.DirectorySeparatorChar)).Name;
        string testUser = "test-" + id;
        string testPassword = "fixture-password-" + id;
        if (phase == "prepare")
        {
            Type authentication = product.GetType("MissionPlanner.FMT.FmtAuthentication", true);
            var hashPassword = authentication.GetMethod("HashPassword", PrivateStatic);
            Settings.Instance["fmt_login_user"] = testUser;
            Settings.Instance["fmt_login_password"] = (string)hashPassword.Invoke(null, new object[] { testPassword });
            Settings.Instance.Save();
            return;
        }
        string loginFile = Path.Combine(Settings.GetUserDataDirectory(), Settings.FileName + ".remember-login");
        if (phase == "seed-legacy")
        {
            File.Delete(loginFile);
            Settings.Instance["fmt_remember_login_account"] = "true";
            Settings.Instance["fmt_remembered_login_user"] = testUser;
            Settings.Instance.Save();
            return;
        }
        if (phase == "corrupt-secret" || phase == "unreadable-secret")
        {
            var login = new XElement("RememberedLogin", new XElement("Account", testUser),
                new XElement("ProtectedPassword", phase == "corrupt-secret"
                    ? "not a protected credential!" : Convert.ToBase64String(new byte[32])));
            login.Save(loginFile);
            return;
        }
        if (phase == "stale-remember" || phase == "stale-uncheck")
        {
            // Hold an older process snapshot throughout another process changing the login preference.
            var olderSettings = Settings.Instance;
            string childPhase = phase == "stale-remember" ? "remember" : "uncheck-close";
            string binary = Path.GetDirectoryName(product.Location);
            var start = new ProcessStartInfo(Assembly.GetEntryAssembly().Location, "\"" + binary + "\" " + childPhase)
                { UseShellExecute = false, CreateNoWindow = true };
            using (var child = Process.Start(start))
            {
                Check(child.WaitForExit(15000), "Child login form timed out.");
                Check(child.ExitCode == 0, "Nested login phase " + childPhase + " failed.");
            }
            olderSettings["test_other_window"] = phase;
            olderSettings.Save();
            return;
        }

        var formType = product.GetType("MissionPlanner.FMT.FmtLoginForm", true);
        Form loginForm;
        using (var held = phase == "locked-uncheck-signin"
            ? File.Open(loginFile, FileMode.Open, FileAccess.Read, FileShare.None) : null)
            loginForm = (Form)Activator.CreateInstance(formType, true);
        using (var form = loginForm)
        {
            // Exercise handle creation and the login form's Shown handlers without a visible window.
            Check(form.Handle != IntPtr.Zero, "Login form handle was not created.");
            typeof(Form).GetMethod("OnShown", PrivateInstance).Invoke(form, new object[] { EventArgs.Empty });
            Application.DoEvents();
            var account = (Control)formType.GetField("userName", PrivateInstance).GetValue(form);
            var password = (Control)formType.GetField("password", PrivateInstance).GetValue(form);
            var remember = (CheckBox)formType.GetField("rememberAccount", PrivateInstance).GetValue(form);
            Check(form.DialogResult != DialogResult.OK, "Opening the login form automatically signed in.");
            switch (phase)
            {
                case "fresh":
                case "forgotten":
                    Check(!remember.Checked, "Checkbox was still checked.");
                    Check(account.Text.Length == 0, "Account field was still prefilled.");
                    Check(password.Text.Length == 0, "Password field was still prefilled.");
                    if (File.Exists(loginFile))
                    {
                        var cleared = XElement.Load(loginFile);
                        Check(string.IsNullOrEmpty((string)cleared.Element("Account")) &&
                            string.IsNullOrEmpty((string)cleared.Element("ProtectedPassword")),
                            "Discarded credentials remained in the login file.");
                    }
                    break;
                case "restore":
                    Check(remember.Checked, "Remember selection did not persist.");
                    Check(account.Text == testUser, "Saved account did not appear after restart.");
                    Check(password.Text == testPassword, "Saved password did not appear after restart.");
                    ClickSignIn(form);
                    Check(form.DialogResult == DialogResult.OK, "Manual login with the restored credentials failed.");
                    break;
                case "account-only":
                    Check(remember.Checked && account.Text == testUser, "Saved username did not survive missing or invalid secret.");
                    Check(password.Text.Length == 0, "Missing or invalid secret should leave the password blank.");
                    break;
                case "remember":
                case "uncheck-signin":
                case "locked-uncheck-signin":
                    if (phase == "locked-uncheck-signin")
                        Check(!remember.Checked && account.Text.Length == 0 && password.Text.Length == 0,
                            "Locked preferences should open with blank login fields and an unchecked box.");
                    remember.Checked = phase == "remember";
                    account.Text = "  " + testUser + "  ";
                    password.Text = testPassword;
                    ClickSignIn(form);
                    Check(form.DialogResult == DialogResult.OK, "Sign-in with the fixture account failed.");
                    break;
                case "reject":
                    account.Text = "unrecognized-test-user";
                    password.Text = testPassword + "-wrong";
                    remember.Checked = true;
                    ClickSignIn(form);
                    Check(form.DialogResult != DialogResult.OK, "Invalid login succeeded.");
                    Check(password.Text.Length == 0, "Invalid login did not clear the password.");
                    Check(!string.IsNullOrEmpty(((Control)formType.GetField("error", PrivateInstance)
                        .GetValue(form)).Text), "Invalid login did not report an error.");
                    break;
                case "uncheck-close":
                    Check(remember.Checked && account.Text == testUser, "Account missing before unchecking.");
                    remember.Checked = false;
                    form.Close();
                    break;
                default:
                    throw new ArgumentException("Unknown test phase.");
            }
        }

        foreach (var file in Directory.GetFiles(Settings.GetUserDataDirectory()))
            Check(!File.ReadAllText(file).Contains(testPassword), "Plaintext fixture password was saved.");
    }

    private static void ClickSignIn(Form form)
    {
        // WinForms suppresses PerformClick() on a hidden form. Raise the wired button event directly.
        typeof(Control).GetMethod("OnClick", PrivateInstance).Invoke(form.AcceptButton, new object[] { EventArgs.Empty });
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
