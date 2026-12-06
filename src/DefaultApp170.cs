// Hallow Email 1.7 - becoming the default mail app (Settings > Apps). Windows lets an app only offer itself: Hallow Email registers
// as a mail client for your Windows user (HKCU\Software\Clients\Mail\Hallow Email with Capabilities > URLAssociations > mailto, a
// HallowEmail.mailto handler and an entry in RegisteredApplications), then opens Windows' Default apps page for it, where you choose.
// "Undo" takes every one of those keys away again (Uninstall.ps1 does the same). All registry access goes through IRegistry, so the
// tests write to a stand-in instead of the real registry.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace HallowEmail
{
    public interface IRegistry
    {
        void Set(string key, string name, string value);   // HKCU\<key>; name null = the key's default value
        string Get(string key, string name);
        void DeleteTree(string key);
        void DeleteValue(string key, string name);
    }
    public class UserRegistry : IRegistry
    {
        public void Set(string key, string name, string value) { using (var k = Registry.CurrentUser.CreateSubKey(key)) k.SetValue(name ?? "", value ?? ""); }
        public string Get(string key, string name) { using (var k = Registry.CurrentUser.OpenSubKey(key)) return k == null ? null : k.GetValue(name ?? "") as string; }
        public void DeleteTree(string key) { try { Registry.CurrentUser.DeleteSubKeyTree(key, false); } catch { } }
        public void DeleteValue(string key, string name) { using (var k = Registry.CurrentUser.OpenSubKey(key, true)) if (k != null) k.DeleteValue(name ?? "", false); }
    }
    // a registry that lives in memory: test mode (HALLOW_EMAIL_TESTDIR) and the tests never write the real one
    public class MemoryRegistry : IRegistry
    {
        public readonly Dictionary<string, Dictionary<string, string>> Keys = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        public void Set(string key, string name, string value) { lock (Keys) { Dictionary<string, string> k; if (!Keys.TryGetValue(key, out k)) Keys[key] = k = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); k[name ?? ""] = value ?? ""; } }
        public string Get(string key, string name) { lock (Keys) { Dictionary<string, string> k; string v; return Keys.TryGetValue(key, out k) && k.TryGetValue(name ?? "", out v) ? v : null; } }
        public void DeleteTree(string key) { lock (Keys) foreach (var x in Keys.Keys.Where(x => x.Equals(key, StringComparison.OrdinalIgnoreCase) || x.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase)).ToList()) Keys.Remove(x); }
        public void DeleteValue(string key, string name) { lock (Keys) { Dictionary<string, string> k; if (Keys.TryGetValue(key, out k)) k.Remove(name ?? ""); } }
    }

    public static class DefaultApp
    {
        public const string AppName = "Hallow Email";
        public const string ClientKey = @"Software\Clients\Mail\Hallow Email";
        public const string CapKey = ClientKey + @"\Capabilities";
        public const string ProgId = "HallowEmail.mailto";
        public const string ProgKey = @"Software\Classes\" + ProgId;
        public const string RegApps = @"Software\RegisteredApplications";
        public static IRegistry Reg = MailSettings.TestDir != null ? (IRegistry)new MemoryRegistry() : new UserRegistry();   // test mode never writes the real registry
        public static readonly List<string> Launched = new List<string>();
        public static Action<string> Launch = url => { if (MailSettings.TestDir != null) { lock (Launched) Launched.Add(url); return; } try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { } };   // test mode: recorded instead
        public static string SettingsUrl { get { return "ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(AppName); } }
        public static string Exe { get { return Process.GetCurrentProcess().MainModule.FileName; } }

        public static bool Registered() { return Reg.Get(RegApps, AppName) != null && Reg.Get(CapKey + @"\URLAssociations", "mailto") == ProgId; }
        public static void Register(string exe)
        {
            var cmd = "\"" + exe + "\" \"%1\"";
            Reg.Set(ClientKey, null, AppName);
            Reg.Set(ClientKey + @"\shell\open\command", null, "\"" + exe + "\"");
            Reg.Set(ClientKey + @"\DefaultIcon", null, exe + ",0");
            Reg.Set(CapKey, "ApplicationName", AppName);
            Reg.Set(CapKey, "ApplicationDescription", "A private desktop email client, Hallow style.");
            Reg.Set(CapKey, "ApplicationIcon", exe + ",0");
            Reg.Set(CapKey + @"\URLAssociations", "mailto", ProgId);
            Reg.Set(ProgKey, null, "Hallow Email mailto link");
            Reg.Set(ProgKey, "URL Protocol", "");
            Reg.Set(ProgKey + @"\DefaultIcon", null, exe + ",0");
            Reg.Set(ProgKey + @"\shell\open\command", null, cmd);
            Reg.Set(RegApps, AppName, CapKey);
        }
        public static void Unregister()
        {
            Reg.DeleteValue(RegApps, AppName);
            Reg.DeleteTree(ClientKey);
            Reg.DeleteTree(ProgKey);
        }
        // the button: register, then Windows' own page for picking it (Windows doesn't let apps make themselves the default)
        public static string MakeDefault(string exe)
        {
            try { Register(exe); } catch (Exception e) { return "Couldn't register Hallow Email with Windows: " + e.Message; }
            Launch(SettingsUrl); return null;
        }

        // ---- Settings > Apps
        public static FrameworkElement Items(MainWindow w)
        {
            var sp = new StackPanel(); bool on = Snap.On ? SnapRegistered : Registered();
            sp.Children.Add(Ui.Muted(on ? "Hallow Email is registered as a mail app for your Windows user. If mailto: links still open something else, pick Hallow Email for \"Email\" / MAILTO on Windows' Default apps page."
                                        : "Make Hallow Email open mailto: links (\"Email us\" buttons on websites, \"Send by email\" in other apps). Windows asks you to confirm on its Default apps page.", 11.5, 8));
            var row = new WrapPanel { Margin = new Thickness(-10, 0, 0, 0) };
            row.Children.Add(Ui.Ghost(on ? "Open Default apps" : "Make Hallow Email the default", () =>
            {
                var err = MakeDefault(Exe); w.Say(err ?? "Windows' Default apps page is open - choose Hallow Email there.");
                w.BuildPage();
            }, "Registers Hallow Email for mailto: links (your Windows user only) and opens Windows' Default apps page"));
            if (on) row.Children.Add(Ui.Ghost("Undo", () =>
            {
                if (!Dialogs.Confirm(w, "Stop offering Hallow Email as a mail app?", "Its mailto: registration is taken out of Windows for your user. Windows then goes back to another mail app for mailto: links.", "Undo", false)) return;
                try { Unregister(); w.Say("Hallow Email isn't registered as a mail app any more."); } catch (Exception e) { w.Say("Couldn't undo it: " + e.Message); }
                w.BuildPage();
            }, "Takes Hallow Email's mail-app registration out of Windows again"));
            sp.Children.Add(row);
            return sp;
        }
        public static bool SnapRegistered;   // --snap
    }
}
