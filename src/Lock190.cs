// Hallow Email 1.9 - the lock screen. Hallow Email opens to a calm lock screen and unlocks with Windows Hello (UserConsentVerifier),
// or with your Windows password (the Windows credential prompt, checked with LogonUser - it must be the signed-in Windows user).
// It locks again after 1 / 5 / 15 / 30 minutes without input, when Windows locks, when minimised (optional) and with Ctrl+L.
// While locked nothing about your mail shows anywhere: the window (and so its taskbar thumbnail) shows only the lock screen, other
// windows are hidden, notes say only "New mail" / "Reminder". Sync, Send later, follow-ups and reminders keep running in the background.
// Tests and --snap use a fake verifier: the real Windows Hello or password prompt is never shown by them.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace HallowEmail
{
    public interface ILockVerifier
    {
        bool HelloAvailable();
        bool Hello(string why, out string error);              // blocks the calling thread until answered
        bool Password(Window owner, out string error);         // the Windows credential prompt (UI thread)
    }

    // tests and --snap: "ok", "cancel" or "unavailable" (Hello); "ok" or "cancel" (password). Nothing real is ever asked.
    public class FakeVerifier : ILockVerifier
    {
        public string HelloAnswer = "cancel", PasswordAnswer = "cancel"; public int HelloCalls, PasswordCalls;
        public bool HelloAvailable() { return HelloAnswer != "unavailable"; }
        public bool Hello(string why, out string error) { HelloCalls++; error = HelloAnswer == "ok" ? null : "Windows Hello didn't confirm it's you."; return HelloAnswer == "ok"; }
        public bool Password(Window owner, out string error) { PasswordCalls++; error = PasswordAnswer == "ok" ? null : PasswordAnswer == "cancel" ? null : "That isn't the password for this Windows account."; return PasswordAnswer == "ok"; }
    }

    public class WindowsVerifier : ILockVerifier
    {
        public bool HelloAvailable()
        {
            try { var op = Windows.Security.Credentials.UI.UserConsentVerifier.CheckAvailabilityAsync(); return Wait(op, 5000) == Windows.Security.Credentials.UI.UserConsentVerifierAvailability.Available; }
            catch { return false; }
        }
        public bool Hello(string why, out string error)
        {
            error = null;
            try { var op = Windows.Security.Credentials.UI.UserConsentVerifier.RequestVerificationAsync(why); var ok = Wait(op, 120000) == Windows.Security.Credentials.UI.UserConsentVerificationResult.Verified; if (!ok) error = "Windows Hello didn't confirm it's you."; return ok; }
            catch (Exception e) { error = "Windows Hello didn't work: " + e.Message; return false; }
        }
        static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op, int ms)
        {
            var t0 = Environment.TickCount;
            while (op.Status == Windows.Foundation.AsyncStatus.Started && Environment.TickCount - t0 < ms) Thread.Sleep(20);
            return op.Status == Windows.Foundation.AsyncStatus.Completed ? op.GetResults() : default(T);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct CREDUI_INFO { public int cbSize; public IntPtr hwndParent; public string pszMessageText; public string pszCaptionText; public IntPtr hbmBanner; }
        [DllImport("credui.dll", CharSet = CharSet.Unicode)] static extern int CredUIPromptForWindowsCredentials(ref CREDUI_INFO info, int authError, ref uint authPackage, IntPtr inBuf, uint inBufSize, out IntPtr outBuf, out uint outBufSize, ref bool save, int flags);
        [DllImport("credui.dll", CharSet = CharSet.Unicode)] static extern bool CredUnPackAuthenticationBuffer(int flags, IntPtr buf, uint size, StringBuilder user, ref int maxUser, StringBuilder domain, ref int maxDomain, StringBuilder pass, ref int maxPass);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool LogonUser(string user, string domain, string pass, int type, int provider, out IntPtr token);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("ole32.dll")] static extern void CoTaskMemFree(IntPtr p);
        [DllImport("kernel32.dll")] static extern void RtlZeroMemory(IntPtr dst, UIntPtr len);
        const int CREDUIWIN_ENUMERATE_CURRENT_USER = 0x200, ERROR_CANCELLED = 1223;

        public bool Password(Window owner, out string error)
        {
            error = null;
            var info = new CREDUI_INFO { pszCaptionText = "Unlock Hallow Email", pszMessageText = "Type the password you use to sign in to Windows." };
            info.cbSize = Marshal.SizeOf(info); try { info.hwndParent = owner == null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle; } catch { }
            uint pkg = 0; IntPtr buf; uint size; bool save = false;
            int r = CredUIPromptForWindowsCredentials(ref info, 0, ref pkg, IntPtr.Zero, 0, out buf, out size, ref save, CREDUIWIN_ENUMERATE_CURRENT_USER);
            if (r == ERROR_CANCELLED) return false;
            if (r != 0) { error = "Windows couldn't show the password prompt (" + r + ")."; return false; }
            var user = new StringBuilder(514); var dom = new StringBuilder(338); var pass = new StringBuilder(514); int mu = user.Capacity, md = dom.Capacity, mp = pass.Capacity;
            try
            {
                if (!CredUnPackAuthenticationBuffer(0, buf, size, user, ref mu, dom, ref md, pass, ref mp)) { error = "Windows didn't hand over the password."; return false; }
                string u = user.ToString(), d = dom.ToString();
                if (d.Length == 0 && u.Contains("\\")) { var i = u.IndexOf('\\'); d = u.Substring(0, i); u = u.Substring(i + 1); }
                IntPtr tok;
                if (!LogonUser(u, d.Length == 0 ? null : d, pass.ToString(), 2, 0, out tok)) { error = "That isn't the password for this Windows account."; return false; }
                try
                {
                    using (var id = new WindowsIdentity(tok)) using (var me = WindowsIdentity.GetCurrent())
                        if (id.User != me.User) { error = "That's a different Windows account - use the one that's signed in."; return false; }
                }
                finally { CloseHandle(tok); }
                return true;
            }
            finally { pass.Clear(); pass.Append(' ', pass.Capacity); pass.Clear(); if (buf != IntPtr.Zero) { RtlZeroMemory(buf, (UIntPtr)size); CoTaskMemFree(buf); } }
        }
    }

    public static class AppLock
    {
        public static ILockVerifier Verifier;
        public static bool Locked; public static string Message; public static bool Busy;
        public static Func<TimeSpan> IdleOverride;   // tests
        static Controller C; static object hidden; static readonly List<Window> hiddenWins = new List<Window>(); static bool hooked; static bool? helloCache;
        public static event Action Changed;

        [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
        public static TimeSpan Idle()
        {
            if (IdleOverride != null) return IdleOverride();
            var li = new LASTINPUTINFO(); li.cbSize = (uint)Marshal.SizeOf(li);
            if (!GetLastInputInfo(ref li)) return TimeSpan.Zero;
            return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - li.dwTime));
        }
        // the verifier: the real one only in a normal run (never tests or --snap). HALLOW_EMAIL_LOCK_STUB = ok | cancel | unavailable for the pipe tests.
        public static ILockVerifier PickVerifier()
        {
            if (Snap.On) return new FakeVerifier { HelloAnswer = "ok" };
            if (MailSettings.TestDir != null) { var st = Environment.GetEnvironmentVariable("HALLOW_EMAIL_LOCK_STUB"); return new FakeVerifier { HelloAnswer = st ?? "cancel", PasswordAnswer = st == "ok" ? "ok" : "cancel" }; }
            return new WindowsVerifier();
        }
        // a normal start opens locked (tests only when they ask for it with HALLOW_EMAIL_LOCK_STUB)
        public static bool LocksAtStart(MailSettings s)
        {
            if (!s.LockOn || Snap.On) return false;
            if (MailSettings.TestDir != null) return Environment.GetEnvironmentVariable("HALLOW_EMAIL_LOCK_STUB") != null;
            return true;
        }
        public static void Init(Controller c)
        {
            C = c; if (Verifier == null) Verifier = PickVerifier();
            Locked = LocksAtStart(c.S);
            if (!hooked && !Snap.On)
            {
                hooked = true;
                try { Microsoft.Win32.SystemEvents.SessionSwitch += (s, e) => { if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock && C != null && C.S.LockOn && C.S.LockWithWindows) Application.Current.Dispatcher.BeginInvoke(new Action(() => Lock("Windows locked"))); }; } catch { }
            }
        }
        public static bool HelloAvailable() { if (helloCache == null) { try { helloCache = Verifier != null && Verifier.HelloAvailable(); } catch { helloCache = false; } } return helloCache.Value; }
        public static void ResetHelloCache() { helloCache = null; }

        // lock now: the main window shows the lock screen, every other window hides
        public static void Lock(string why)
        {
            if (C == null || !C.S.LockOn) return;
            Pgp.Forget();   // 2.2: unlocked PGP keys are forgotten too
            if (!Locked) { Locked = true; Message = null; C.Log("locked" + (why == null ? "" : ": " + why)); }
            var app = Application.Current;
            if (app != null)
                foreach (Window w in app.Windows.Cast<Window>().ToList())
                {
                    if (w == C.Main || !w.IsVisible) continue;
                    if (w.Owner != null && !w.ShowInTaskbar && ComponentDispatcher.IsThreadModal) { try { w.Close(); } catch { } if (!w.IsVisible) continue; }   // an open question = No
                    try { w.Hide(); if (!hiddenWins.Contains(w)) hiddenWins.Add(w); } catch { }
                }
            if (C.Main != null) Cover(C.Main);
            C.WriteStatus(); if (Changed != null) Changed();
        }
        public static void Cover(MainWindow w)
        {
            if (!Locked) return;
            if (!(w.Content is LockHost)) hidden = w.Content;
            w.Content = new LockHost(w);
        }
        public static void Unlocked()
        {
            if (!Locked) return;
            Locked = false; Message = null; C.Log("unlocked");
            if (!C.S.LockExplained) { C.S.LockExplained = true; C.S.Save(); }
            if (C.Main != null) { if (hidden != null) C.Main.Content = hidden; hidden = null; C.Main.Rebuild(); }
            foreach (var w in hiddenWins.ToList()) { try { w.Show(); } catch { } }
            hiddenWins.Clear();
            C.WriteStatus(); if (Changed != null) Changed();
        }
        // the buttons
        public static void TryHello(MainWindow w)
        {
            if (Busy) return; Busy = true; Message = "Waiting for Windows Hello..."; Refresh(w);
            var v = Verifier; var d = w.Dispatcher;
            new Thread(() =>
            {
                string err = null; bool ok = false; try { ok = v.Hello("Unlock Hallow Email", out err); } catch (Exception e) { err = e.Message; }
                d.BeginInvoke(new Action(() => { Busy = false; if (ok) Unlocked(); else { Message = err ?? "Not unlocked."; Refresh(w); } }));
            }) { IsBackground = true }.Start();
        }
        public static void TryPassword(MainWindow w)
        {
            if (Busy) return; Busy = true; string err = null; bool ok = false;
            try { ok = Verifier.Password(w, out err); } catch (Exception e) { err = e.Message; }
            Busy = false; if (ok) Unlocked(); else { Message = err; Refresh(w); }
        }
        static void Refresh(MainWindow w) { if (Locked && w != null) Cover(w); }

        // every few seconds from the app's tick: idle time
        public static void Tick()
        {
            if (C == null || Locked || !C.S.LockOn || C.S.LockMinutes <= 0) return;
            if (Idle().TotalMinutes >= C.S.LockMinutes) Lock("idle " + C.S.LockMinutes + " min");
        }
        public static void Minimised() { if (C != null && C.S.LockOn && C.S.LockOnMinimise) Lock("minimised"); }

        // the turning-off asks for an unlock first
        public static void TurnOff(MainWindow w, Action done)
        {
            if (!w.c.S.LockOn) return;
            Action off = () => { w.c.S.LockOn = false; w.c.S.Save(); w.c.Log("lock screen turned off"); if (done != null) done(); };
            string err = null; bool ok = false;
            if (HelloAvailable())
            {
                w.Say("Confirm with Windows Hello to turn the lock off...");
                var v = Verifier; var d = w.Dispatcher;
                new Thread(() => { string e2 = null; bool k = false; try { k = v.Hello("Turn off the Hallow Email lock", out e2); } catch (Exception e) { e2 = e.Message; } d.BeginInvoke(new Action(() => { if (k) off(); else { w.Say(e2 ?? "The lock stays on."); if (done != null) done(); } })); }) { IsBackground = true }.Start();
                return;
            }
            try { ok = Verifier.Password(w, out err); } catch (Exception e) { err = e.Message; }
            if (ok) off(); else { w.Say(err ?? "The lock stays on."); if (done != null) done(); }
        }

        // ---------------- the screen
        public static FrameworkElement Screen(bool hello, string message, bool explain, Action useHello, Action usePassword)
        {
            var card = new Border { Background = Ui.R("Panel"), CornerRadius = new CornerRadius(12), Padding = new Thickness(30, 26, 30, 26), Width = 440, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var sp = new StackPanel(); card.Child = sp;
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            var ic = Icons.Make("lock", 22, Ui.R("AccentBrush")); ic.VerticalAlignment = VerticalAlignment.Center; ic.Margin = new Thickness(0, 0, 12, 0); title.Children.Add(ic);
            title.Children.Add(Ui.Header("EMAIL", 22));
            sp.Children.Add(title);
            var t = Ui.T("Hallow Email is locked", 16, true); t.Margin = new Thickness(0, 18, 0, 4); sp.Children.Add(t);
            sp.Children.Add(Ui.Muted(hello ? "Unlock with Windows Hello - your face, fingerprint or PIN." : "Unlock with the password you use to sign in to Windows.", 12.5, 0));
            sp.Children.Add(Ui.Muted("Your mail keeps syncing, and scheduled mail and reminders keep going while it's locked.", 11.5, 0));
            ((TextBlock)sp.Children[sp.Children.Count - 1]).Margin = new Thickness(0, 6, 0, 0);
            if (explain)
            {
                var ex = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.R("Text"), Text = "New in 1.9: Hallow Email now opens locked, and locks itself after 15 minutes away, or when Windows locks. You can change this, or turn it off, in Settings > Privacy." };
                sp.Children.Add(new Border { Background = Ui.R("PanelHi"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 14, 0, 0), Child = ex });
            }
            var btns = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
            if (hello)
            {
                var hb = Ui.Btn("Unlock with Windows Hello", useHello, true); hb.IsDefault = true; hb.Margin = new Thickness(0, 0, 8, 6); btns.Children.Add(hb);
                var pb = Ui.Ghost("Use my Windows password", usePassword); pb.Margin = new Thickness(0, 0, 0, 6); btns.Children.Add(pb);
            }
            else { var pb = Ui.Btn("Unlock with my Windows password", usePassword, true); pb.IsDefault = true; pb.Margin = new Thickness(0, 0, 0, 6); btns.Children.Add(pb); }
            sp.Children.Add(btns);
            if (!string.IsNullOrEmpty(message)) { var m = Ui.T(message, 12, false, Ui.R("Amber")); m.TextWrapping = TextWrapping.Wrap; m.Margin = new Thickness(0, 8, 0, 0); sp.Children.Add(m); }
            System.Windows.Automation.AutomationProperties.SetName(card, "Hallow Email is locked");
            return new Grid { Background = Ui.R("Bg"), Children = { new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Grid { MinHeight = 420, Children = { card } } } } };
        }
    }

    // the main window's content while locked
    public class LockHost : Border
    {
        public LockHost(MainWindow w)
        {
            Child = AppLock.Screen(AppLock.HelloAvailable(), AppLock.Message, !w.c.S.LockExplained, () => AppLock.TryHello(w), () => AppLock.TryPassword(w));
        }
    }

    // Settings > Privacy
    public static class LockSettings
    {
        public static UIElement[] Items(MainWindow w)
        {
            var S = w.c.S; var l = new List<UIElement>();
            l.Add(Ui.Switch("Lock Hallow Email (Windows Hello or your Windows password)", S.LockOn, on =>
            {
                if (on) { S.LockOn = true; S.Save(); w.Say("The lock is on - Ctrl+L locks now."); w.Show("settings"); return; }
                AppLock.TurnOff(w, () => w.Show("settings"));
            }));
            var row = new DockPanel { Margin = new Thickness(0, 8, 0, 6) }; var tt = Ui.Muted("Lock after", 12.5); tt.Width = 130; tt.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(tt);
            var wp = new WrapPanel();
            foreach (var n in new[] { 1, 5, 15, 30, 0 })
            {
                var nn = n; var b = new System.Windows.Controls.Primitives.ToggleButton { Style = Ui.S("Chip"), Content = n == 0 ? "Never" : n + " min", IsChecked = S.LockMinutes == n, Margin = new Thickness(0, 0, 6, 4), IsEnabled = S.LockOn };
                System.Windows.Automation.AutomationProperties.SetName(b, n == 0 ? "Never lock when idle" : "Lock after " + n + " minutes idle");
                b.Click += (s, e) => { S.LockMinutes = nn; S.Save(); w.Show("settings"); }; wp.Children.Add(b);
            }
            row.Children.Add(wp); l.Add(row);
            var a = Ui.Switch("Lock when Windows locks", S.LockWithWindows, on => { S.LockWithWindows = on; S.Save(); }); a.IsEnabled = S.LockOn; l.Add(a);
            var m = Ui.Switch("Lock when I minimise the window", S.LockOnMinimise, on => { S.LockOnMinimise = on; S.Save(); }); m.IsEnabled = S.LockOn; l.Add(m);
            var now = new WrapPanel { Margin = new Thickness(-10, 4, 0, 0) }; var lb = Ui.Ghost("Lock now", () => AppLock.Lock("Lock now"), "Ctrl+L"); lb.IsEnabled = S.LockOn; now.Children.Add(lb); l.Add(now);
            l.Add(Ui.Muted("While it's locked nothing about your mail shows - not in the window, its taskbar preview or notes (they just say \"New mail\" or \"Reminder\"). Turning the lock off asks you to unlock first.", 11.5, 0));
            return l.ToArray();
        }
    }
}
