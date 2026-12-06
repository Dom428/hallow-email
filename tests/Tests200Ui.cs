// Hallow Email 2.0 tests that need the WPF side: Today, accessibility (names, text size, high contrast, announcements),
// the 2.0 windows, Settings > Diagnostics against the fake servers, Moving in, and speed with 50,000 made-up messages.
// Windows are only laid out and rendered off-screen (as --snap does) - never shown.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace HallowEmail.Tests
{
    public static partial class Run
    {
        static void EnsureApp200()
        {
            if (Application.Current == null) new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Program.ForceLight = false; Program.LoadTheme(Application.Current, new MailSettings());
        }
        static readonly DateTime Now200 = new DateTime(2026, 12, 7, 10, 30, 0);
        static MailItem Item200(string acc, uint uid, string fromName, string from, string subject, DateTime when, bool seen = true)
        {
            return new MailItem { Account = acc, Folder = "INBOX", UidValidity = 1, Uid = uid, FromAddr = from, FromName = fromName, Subject = subject, Date = when.ToString("s"), MessageId = "m" + uid + "." + acc + "@example.test", Category = "people", Classified = true, Seen = seen, Preview = "About " + subject.ToLowerInvariant() };
        }
        static List<string> TextsIn(DependencyObject root)
        {
            var l = new List<string>(); var st = new Stack<object>(); st.Push(root);
            while (st.Count > 0) { var x = st.Pop(); var tb = x as TextBlock; if (tb != null) l.Add(A11y.TextOf(tb)); var d = x as DependencyObject; if (d != null) foreach (var ch in LogicalTreeHelper.GetChildren(d)) st.Push(ch); }
            return l;
        }
        static T Find200<T>(DependencyObject root, Func<T, bool> want) where T : class
        {
            var st = new Stack<object>(); st.Push(root);
            while (st.Count > 0) { var x = st.Pop(); var t = x as T; if (t != null && want(t)) return t; var d = x as DependencyObject; if (d != null) foreach (var ch in LogicalTreeHelper.GetChildren(d)) st.Push(ch); }
            return null;
        }
        static Controller UiController200(out Profile p, out MailStore store)
        {
            p = new Profile(); p.Fix(); store = new MailStore(Path.Combine(Out, "unused200ui")) { Memory = true };
            p.Accounts.Add(new Account { Id = "u1", Email = "alex@example.test", Name = "Alex Rivera", Label = "Home", ImapHost = "imap.example.test", SmtpHost = "smtp.example.test", SendAs = new List<string>(), Off = true });
            var c = Snap160(p, store);
            store.Index("u1").Folders.Add(new FolderInfo { Name = "INBOX", Role = "inbox" }); store.Index("u1").Folders.Add(new FolderInfo { Name = "Archive", Role = "archive" });
            uint uid = 1;
            store.Put(Item200("u1", uid++, "Sam Lee", "sam@example.org", "Saturday hike", Now200.AddHours(-1), false));
            store.Put(Item200("u1", uid++, "Priya Shah", "priya@northwind.example", "Design review notes", Now200.AddHours(-3), false));
            store.Put(Item200("u1", uid++, "Mum", "mum@example.net", "Sunday lunch", Now200.AddDays(-1)));
            for (int i = 0; i < 12; i++) store.Put(Item200("u1", uid++, "Letters", "news@letters.example", "Weekly digest " + i, Now200.AddDays(-2 - i)));
            p.Vips.Add("priya@northwind.example");
            return c;
        }

        // ---------------- Today, accessibility, the 2.0 windows
        static void UiTests200()
        {
            EnsureApp200(); Snap.On = true; Cal.Clock = () => Now200; var keepTasks = TaskStore.Current; var keepAuto = Dialogs.AutoAnswer;
            var dir = Path.Combine(Out, "ui200"); Directory.CreateDirectory(dir);
            try
            {
                Profile p; MailStore store; var c = UiController200(out p, out store);
                var ts = new TaskStore(Path.Combine(Out, "tasks200.bin")); TaskStore.Current = ts;
                ts.Add(new TaskItem { Title = "Send the invoice", Due = Now200.ToString("yyyy-MM-dd") }); ts.Add(new TaskItem { Title = "Book the car service", Due = Now200.AddDays(-2).ToString("yyyy-MM-dd") }); ts.Add(new TaskItem { Title = "Next week's thing", Due = Now200.AddDays(6).ToString("yyyy-MM-dd") });
                p.FollowUps.Add(new FollowUp { Id = "f1", Kind = "reply", Account = "u1", Subject = "Quote for the kitchen", To = "builder@example.com", Sent = Now200.AddDays(-4).ToString("s"), Due = Now200.AddHours(-2).ToString("s"), Fired = Now200.AddHours(-2).ToString("s"), Refs = new List<string>() });
                p.Snoozed.Add(new Snooze { Key = "u1|INBOX|1|3", Until = Now200.AddHours(4).ToString("s"), Subject = "Sunday lunch", Account = "u1" });
                p.Snoozed.Add(new Snooze { Key = "x", Until = Now200.AddDays(2).ToString("s"), Subject = "Later", Account = "u1" });
                var w = new MainWindow(c); c.Main = w;
                var plan = TodayPage.Make(c, Now200, w.View("inbox", "all"));
                Ok(plan.Tasks.Count == 2 && plan.Tasks.Any(t => t.Title == "Book the car service") && plan.FollowUps.Count == 1 && plan.Snoozes.Count == 1 && plan.Snoozes[0].Subject == "Sunday lunch" && plan.Vip.Count == 1 && plan.Vip[0].FromAddr == "priya@northwind.example",
                    "2.0 today: tasks due and overdue (not next week's), a follow-up that came back, snoozed mail back today (not in two days), unread VIP mail");
                Eq("Good morning, Alex", TodayPage.Greeting(Now200, "Alex Rivera"), "2.0 today: the greeting"); Eq("Good evening", TodayPage.Greeting(Now200.Date.AddHours(21), "me@example.test"), "2.0 today: ...in the evening, and never an address as a name");
                Ok(TodayPage.Summary(plan).Contains("2 tasks due") && TodayPage.Summary(new TodayPage.Plan()) == "a clear day", "2.0 today: the one-line summary (" + TodayPage.Summary(plan) + ")");
                w.Show("today"); Snap.Save(w, Path.Combine(dir, "today.png"), 1360, 840);
                var texts = TextsIn((DependencyObject)w.Content);
                Ok(texts.Contains("Good morning, Alex") && texts.Contains("Meetings") && texts.Contains("Tasks") && texts.Contains("From your VIPs") && texts.Contains("Back today") && texts.Any(t => t != null && t.Contains("Quote for the kitchen")), "2.0 today: the page shows the greeting and each card");
                var un = A11y.Unnamed(w.Content); Ok(un.Count == 0, "2.0 accessibility: the Today page - every control has a name" + (un.Count == 0 ? "" : ": " + string.Join(", ", un.Take(5))));
                AppLock.Locked = true; try { var locked = TodayPage.Build(w); Ok(TextsIn(locked).All(t => t == null || !t.Contains("kitchen") && !t.Contains("Priya")) && TextsIn(locked).Any(t => t != null && t.Contains("Unlock")), "2.0 today: nothing shows while the lock screen is up"); } finally { AppLock.Locked = false; }
                SafeStart.On = true; try { w.Rebuild(); w.Show("today"); Ok(!TextsIn((DependencyObject)w.Content).Contains("Deliveries") && TextsIn((DependencyObject)w.Content).Any(t => t != null && t.Contains("Safe mode")), "2.0 today: in Safe mode no smart cards (Deliveries), and the Safe mode banner"); } finally { SafeStart.On = false; w.Rebuild(); }
                // every main page and Settings: names, and the new Settings sections
                foreach (var pg in new[] { "inbox", "settings", "contacts", "templates", "tasks" })
                {
                    w.Show(pg); Snap.Save(w, Path.Combine(dir, pg + ".png"), 1360, 840); un = A11y.Unnamed(w.Content);
                    Ok(un.Count == 0, "2.0 accessibility: " + pg + " - every control has a name" + (un.Count == 0 ? "" : ": " + string.Join(", ", un.Take(5))));
                }
                w.Show("settings"); texts = TextsIn((DependencyObject)w.Content);
                Ok(new[] { "HOME AND READABILITY", "SYNC", "DIAGNOSTICS", "MOVING IN" }.All(x => texts.Any(t => t != null && t.Replace(" ", "").ToUpperInvariant() == x.Replace(" ", ""))), "2.0 settings: Home and readability, Sync, Diagnostics and Moving in sections");
                var focusables = new List<Control>(); var st2 = new Stack<object>(); st2.Push(w.Content);
                while (st2.Count > 0) { var x = st2.Pop(); var bb = x as ButtonBase; if (bb != null) focusables.Add(bb); var d = x as DependencyObject; if (d != null) foreach (var ch in LogicalTreeHelper.GetChildren(d)) st2.Push(ch); }
                var noRing = focusables.Where(b => !(b.Focusable && b.IsTabStop && b.FocusVisualStyle == A11y.FocusRing())).Select(b => b.GetType().Name + ":" + (System.Windows.Automation.AutomationProperties.GetName(b) ?? "?") + "[" + (b is ContentControl && ((ContentControl)b).Content != null ? ((ContentControl)b).Content.GetType().Name : "-") + "/" + (b.Parent == null ? "-" : b.Parent.GetType().Name + "/" + (((FrameworkElement)b.Parent).Parent == null ? "-" : ((FrameworkElement)b.Parent).Parent.GetType().Name)) + "/" + b.Visibility + "]" + (b.Focusable ? "" : " not focusable") + (b.IsTabStop ? "" : " no tab stop")).ToList();
                Ok(focusables.Count > 20 && noRing.Count == 0, "2.0 accessibility: every button in Settings (" + focusables.Count + ") can be reached with Tab and shows the focus ring" + (noRing.Count == 0 ? "" : ": " + string.Join(", ", noRing.Take(6))));
                // the side list and the message list are virtualizing
                w.Show("inbox"); Snap.Save(w, Path.Combine(dir, "inbox2.png"), 1360, 840);
                var li0 = w.listBox.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem; var fg0 = li0 == null ? null : li0.Foreground as SolidColorBrush;
                Ok(fg0 != null && fg0.Color == ((SolidColorBrush)Ui.R("Text")).Color, "2.0 look: rows in the (virtualizing) message list use the theme text colour - sender names are readable in dark");
                Ok(w.listBox != null && VirtualizingPanel.GetIsVirtualizing(w.listBox) && w.sidePane is ItemsControl && VirtualizingPanel.GetIsVirtualizing((ItemsControl)w.sidePane), "2.0 speed: the message list and the folder list virtualize");
                // text size, high contrast
                c.S.TextSize = 150; w.Rebuild(); var sc = ((FrameworkElement)w.Content).LayoutTransform as ScaleTransform;
                Ok(sc != null && Math.Abs(sc.ScaleX - 1.5) < 0.001, "2.0 accessibility: text size 150% scales the whole window");
                A11y.SetSize(w, 300); Ok(c.S.TextSize == 150, "2.0 accessibility: text size stops at 150%"); A11y.SetSize(w, 100); sc = ((FrameworkElement)w.Content).LayoutTransform as ScaleTransform;
                Ok(c.S.TextSize == 100 && (sc == null || Math.Abs(sc.ScaleX - 1) < 0.001), "2.0 accessibility: back to 100%");
                A11y.WindowsTextScaleOverride = () => 1.25; try { Ok(Math.Abs(A11y.Scale(c.S) - 1.25) < 0.001 && Math.Abs(A11y.Scale(new MailSettings { TextSize = 150 }) - 1.875) < 0.001, "2.0 accessibility: Windows' own text size multiplies in"); } finally { A11y.WindowsTextScaleOverride = null; }
                A11y.HighContrastOverride = true;
                try
                {
                    Program.LoadTheme(Application.Current, c.S); var bg = ((SolidColorBrush)Ui.R("Bg")).Color; var tx = ((SolidColorBrush)Ui.R("Text")).Color;
                    Ok(bg == SystemColors.WindowColor && tx == SystemColors.WindowTextColor && Program.HighContrast, "2.0 accessibility: Windows high contrast - the theme uses the system's colours");
                    w.Rebuild(); Snap.Save(w, Path.Combine(dir, "high-contrast.png"), 1360, 840);
                }
                finally { A11y.HighContrastOverride = null; Program.LoadTheme(Application.Current, new MailSettings()); w.Rebuild(); }
                // announcements
                A11y.Announced.Clear(); w.Say("Sent: Saturday hike");
                var q = new Queued { Id = "u", Subject = "Re: lunch", To = "mum@example.net", SendAt = Now200.AddSeconds(8).ToString("o") }; w.ShowUndo(q, 8);
                typeof(Controller).GetMethod("NewMail", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(c, new object[] { new List<MailItem> { Item200("u1", 900, "Sam Lee", "sam@example.org", "One more thing", Now200, false), Item200("u1", 901, "Riley", "riley@example.org", "Hi", Now200, false) } });
                Ok(A11y.Announced.Contains("Sent: Saturday hike") && A11y.Announced.Any(a => a.StartsWith("Sending Re: lunch in 8 seconds")) && A11y.Announced.Contains("2 new messages") && !A11y.Announced.Any(a => a.Contains("Riley")), "2.0 accessibility: screen readers hear sent, the undo-send countdown and the new mail count (never who it's from): " + string.Join(" | ", A11y.Announced));
                // What's new card
                c.S.WhatsNewSeen = "pending:" + Program.Version; w.Show("inbox"); w.Rebuild(); texts = TextsIn((DependencyObject)w.Content);
                Ok(texts.Contains("What's new in Hallow Email " + Program.Version), "2.0 what's new: the card is at the top after an update"); Snap.Save(w, Path.Combine(dir, "whats-new.png"), 1360, 840);
                var close = Find200<Button>((DependencyObject)w.Content, b => b.ToolTip as string == "Close What's new"); close.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Ok(c.S.WhatsNewSeen == Program.Version && !TextsIn((DependencyObject)w.Content).Contains("What's new in Hallow Email " + Program.Version), "2.0 what's new: closing it - gone, and remembered");
                // the 2.0 windows: rendered, every control named
                SyncHost.Env = n => n == "OneDrive" ? @"Z:\Users\someone\OneDrive" : null;
                var folder = Fresh("sync200ui"); c.Sync = new SyncHost(c, null, new SyncState(), new byte[0]); c.Sync.St.Fix(); byte[] seed; c.Sync.Setup(folder, "Desk PC", out seed); c.Sync.RunNow();
                Diag.SnapSteps = a => new List<DiagStep> { new DiagStep { Name = "Finding the server", Ok = true, Words = "Found " + a.ImapHost + "." }, new DiagStep { Name = "Signing in", Words = "The server didn't accept the user name or password." } };
                var ppl = MovingIn.Plan(p, MovingIn.FromCsv("Name,E-mail Address\nRiley Chen,riley@example.org\nSam Lee,sam@example.org\n"));
                var wins = new Dictionary<string, Window> {
                    { "sync-setup", SyncUi.SetupWindow(w) }, { "sync-join", SyncUi.JoinWindow(w, false) }, { "sync-new-words", SyncUi.JoinWindow(w, true) }, { "sync-words", SyncUi.PhraseWindow(w, seed, true) }, { "sync-manage", SyncUi.ManageWindow(w) },
                    { "diag-test", Diag.TestWindow(w) }, { "diag-log", Diag.LogWindow(w) }, { "history", Welcome.HistoryWindow(w) }, { "shortcuts", A11y.ShortcutWindow(w) }, { "safe-report", SafeStart.ReportWindow("System.Exception: made up\r\n   at <address>", w) },
                    { "import-contacts", MovingIn.ContactsPreview(w, "contacts.csv", ppl, () => { }) }, { "import-mail", MovingIn.MailPreview(w, "Thunderbird", new List<MailSource> { new MailSource { Name = "Local Folders - Inbox", Count = 120 }, new MailSource { Name = "Local Folders - Archives - 2025", Count = 3400 } }, (a, f) => { }) },
                    { "import-signatures", MovingIn.SignaturesPreview(w, new List<SigIn> { new SigIn { Name = "Work", Html = "<p>x</p>", Pictures = 1 }, new SigIn { Name = "Home", There = true } }, () => { }) } };
                var bad = new List<string>();
                foreach (var kv in wins) { Snap.Save(kv.Value, Path.Combine(dir, kv.Key + ".png"), 600, 0); var u = A11y.Unnamed(kv.Value.Content); if (u.Count > 0) bad.Add(kv.Key + ": " + string.Join(", ", u.Take(3))); }
                Ok(bad.Count == 0, "2.0 accessibility: the " + wins.Count + " new windows - every control has a name" + (bad.Count == 0 ? "" : ": " + string.Join("; ", bad)));
                var mt = TextsIn((DependencyObject)wins["sync-manage"].Content);
                Ok(mt.Any(t => t != null && t.Contains("Desk PC (this PC)")) && mt.Any(t => t != null && t.StartsWith("On - last synced")), "2.0 sync: Sync... lists this PC and the status");
                var wt = TextsIn((DependencyObject)wins["sync-words"].Content); var words = SyncWords.FromSeed(seed);
                Ok(words.All(x => wt.Contains(x)), "2.0 sync: Add another device shows all 12 words");
                Ok(Find200<TextBox>((DependencyObject)wins["sync-setup"].Content, x => System.Windows.Automation.AutomationProperties.GetName(x) == "Sync folder").Text == @"Z:\Users\someone\OneDrive\Hallow Email Sync", "2.0 sync: Set up suggests the OneDrive folder");
                Ok(TextsIn((DependencyObject)wins["diag-test"].Content).Any(t => t != null && t.Contains("didn't accept")), "2.0 diagnostics: the connection test window shows each step in plain words");
                // Settings > Sync with sync on, Safe mode report window copy goes to the in-app clipboard stand-in
                w.Show("settings"); Snap.Save(w, Path.Combine(dir, "settings-sync-on.png"), 1360, 0); un = A11y.Unnamed(w.Content); Ok(un.Count == 0, "2.0 accessibility: Settings with sync on - every control named" + (un.Count == 0 ? "" : ": " + string.Join(", ", un.Take(5))));
                Clip.Override = s => { }; try { Clip.Set("words"); Ok(Clip.Last == "words", "2.0: Copy uses Hallow Email's own clipboard stand-in in tests (the real clipboard is never touched)"); } finally { Clip.Override = null; }
            }
            finally { TaskStore.Current = keepTasks; Diag.SnapSteps = null; Dialogs.AutoAnswer = keepAuto; AppLock.Locked = false; A11y.HighContrastOverride = null; }
        }

        // ---------------- Settings > Diagnostics
        static void DiagTests200()
        {
            EnsureApp200();
            var imap = new FakeImap(); var smtp = new FakeSmtp();
            try
            {
                var p = new Profile(); p.Fix(); var S = new MailSettings(); var store = new MailStore(Path.Combine(Out, "unused")) { Memory = true };
                var acc = new Account { Id = "d200", Email = "alex@example.test", Name = "Alex", ImapHost = "127.0.0.1", ImapPort = imap.Port, ImapSecurity = "none", SmtpHost = "127.0.0.1", SmtpPort = smtp.Port, SmtpSecurity = "none", SendAs = new List<string>(), Off = true };
                p.Accounts.Add(acc); Secrets.Set("pw:d200", imap.Pass);
                var e = new Engine(p, S, store) { Offline = true };
                var r = Diag.Test(e, acc, CancellationToken.None);
                Ok(r.Select(x => x.Name).SequenceEqual(new[] { "Finding the server", "Secure connection", "Signing in", "Instant new mail", "Sending" }) && r.All(x => x.Ok), "2.0 diagnostics: the connection test against the fake servers - every step passes: " + string.Join("; ", r.Select(x => x.Name + ": " + x.Words)));
                Ok(r[1].Warn && r[1].Words.Contains("without encryption"), "2.0 diagnostics: an unencrypted (test) connection is flagged");
                Secrets.Set("pw:d200", "wrong-password"); imap.LoginReply = "NO [AUTHENTICATIONFAILED] Invalid credentials";
                r = Diag.Test(e, acc, CancellationToken.None); var signin = r.FirstOrDefault(x => x.Name == "Signing in");
                Ok(signin != null && !signin.Ok && signin.Words.Contains("didn't accept the user name or password") && !signin.Words.Contains("wrong-password"), "2.0 diagnostics: a wrong password - said in plain words: " + (signin == null ? "-" : signin.Words));
                imap.LoginReply = null; Secrets.Set("pw:d200", imap.Pass);
                var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); int closed = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
                var acc2 = new Account { Id = "d201", Email = "alex@example.test", ImapHost = "127.0.0.1", ImapPort = closed, ImapSecurity = "none", SmtpHost = null };
                r = Diag.Test(e, acc2, CancellationToken.None);
                Ok(r.Count == 2 && r[0].Ok && !r[1].Ok && r[1].Words.Contains("refused the connection on port " + closed), "2.0 diagnostics: nothing listening - \"refused the connection\": " + r[1].Words);
                var acc3 = new Account { Id = "d202", Email = "alex@example.test", ImapHost = "no-such-host.invalid", ImapPort = 993, ImapSecurity = "ssl" };
                r = Diag.Test(e, acc3, CancellationToken.None);
                Ok(r.Count == 1 && !r[0].Ok && r[0].Words.Contains("Couldn't find no-such-host.invalid"), "2.0 diagnostics: an unknown server name - \"Couldn't find\"");
                Ok(Diag.Plain(new MailKit.Security.SslHandshakeException("x"), "imap.example.test", 143).Contains("security setting") && Diag.Plain(new TimeoutException(), "h", 1).Contains("didn't answer in time"), "2.0 diagnostics: TLS and time-out problems in plain words");
            }
            finally { imap.Stop(); smtp.Stop(); }
            // the scrubbed log
            Profile lp; MailStore ls; var lc = UiController200(out lp, out ls);
            try { if (File.Exists(Diag.LogPath)) File.Delete(Diag.LogPath); } catch { }
            Diag.Attach(lc); lc.S.DiagLog = false; Diag.Line("not written"); Ok(!File.Exists(Diag.LogPath), "2.0 diagnostics: no log file while it's off");
            lc.S.DiagLog = true;
            try
            {
                lc.E.Note("sync o1: fetched 3 from sam@example.org in C:\\Users\\" + Environment.UserName + "\\AppData");
                var log = Diag.ReadLog();
                Ok(log.Contains("fetched 3 from <address>") && !log.Contains("sam@example.org") && !log.Contains(Environment.UserName + "\\"), "2.0 diagnostics: engine notes go to the log scrubbed: " + log.Trim().Split('\n').Last());
            }
            finally { lc.S.DiagLog = false; }
            // rebuild cache (undoable; On this PC untouched) and reset look
            var cdir = Fresh("cache200"); var rp = new Profile(); rp.Fix(); rp.Accounts.Add(new Account { Id = "r1", Email = "alex@example.test", Off = true, SendAs = new List<string>() });
            var rs = new MailStore(cdir); var rc = Snap160(rp, rs);
            for (uint i = 1; i <= 20; i++) rs.Put(Item200("r1", i, "Sam", "sam@example.org", "Hello " + i, Now200.AddHours(-i)));
            rs.Save("r1"); LocalFolders.Create(rs, "Kept"); rs.Put(new MailItem { Account = LocalFolders.Id, Folder = "Kept", Uid = 1, UidValidity = 1, Subject = "Kept on this PC", Date = Now200.ToString("s") }); rs.Save(LocalFolders.Id);
            long pcb; var all = Diag.CacheBytes(rs, out pcb); Ok(all > 0 && pcb > 0 && pcb < all, "2.0 diagnostics: the cache size, with On this PC counted apart (" + Diag.Size(all) + ", " + Diag.Size(pcb) + ")");
            var rb = Diag.RebuildCache(rc);
            Ok(rs.Items("r1").Count == 0 && rs.Items(LocalFolders.Id).Count == 1 && Directory.Exists(rb.Aside) && File.Exists(Path.Combine(rb.Aside, "r1", "index.bin")), "2.0 diagnostics: Rebuild cache - the account's cache moved aside (to download again), On this PC untouched");
            Diag.UndoRebuild(rc, rb);
            Ok(rs.Items("r1").Count == 20 && rs.Items(LocalFolders.Id).Count == 1 && !Directory.Exists(rb.Aside), "2.0 diagnostics: Undo puts the cache back as it was");
            rb = Diag.RebuildCache(rc); var rc2 = Snap160(rp, new MailStore(cdir)); Diag.Attach(rc2);
            Ok(!Directory.Exists(rb.Aside), "2.0 diagnostics: what Rebuild moved aside is cleared at the next start (after the Undo window)");
            rc.S.Look = "dark"; rc.S.TextSize = 150; rc.S.Density = "compact"; var was = Diag.ResetLook(rc);
            Ok(rc.S.Look == "hallow" && rc.S.TextSize == 100 && rc.S.Density == "comfortable", "2.0 diagnostics: Reset look");
            Diag.UndoLook(rc, was); Ok(rc.S.Look == "dark" && rc.S.TextSize == 150 && rc.S.Density == "compact", "2.0 diagnostics: ...and its Undo");
            rc.S.Look = "hallow"; rc.S.TextSize = 100; rc.S.Density = "comfortable"; rc.S.Save();
        }

        // ---------------- Moving in
        static void MovingInTests200()
        {
            EnsureApp200(); Snap.On = true; var keepAuto = Dialogs.AutoAnswer;
            try
            {
                var outlook = "First Name,Middle Name,Last Name,E-mail Address,E-mail 2 Address,Mobile Phone,Company,Birthday,Notes\r\n" +
                    "Sam,,Lee,sam@example.org,sam.lee@trailclub.example,+44 7700 900123,Trail Club,4/12/1990,\"Hiking, Saturdays\"\r\n" +
                    "Priya,,Shah,PRIYA@northwind.example,,,Northwind,0/0/00,\"Design lead\nsecond line\"\r\n" +
                    "No,,Email,,,,,,\r\n";
                var o = MovingIn.FromCsv(outlook);
                Ok(o.Count == 3 && o[0].Name == "Sam Lee" && o[0].Emails.SequenceEqual(new[] { "sam@example.org", "sam.lee@trailclub.example" }) && o[0].Phone == "+44 7700 900123" && o[0].Company == "Trail Club" && o[0].Birthday == "1990-04-12" && o[0].Note == "Hiking, Saturdays", "2.0 moving in: an Outlook CSV (names, two addresses, phone, company, birthday, a comma in quotes)");
                Ok(o[1].Emails[0] == "priya@northwind.example" && o[1].Birthday == null && o[1].Note == "Design lead\nsecond line" && o[2].Emails.Count == 0, "2.0 moving in: ...lower-case addresses, Outlook's 0/0/00 = no birthday, a note over two lines");
                var google = "Name,Given Name,Family Name,Birthday,Notes,E-mail 1 - Type,E-mail 1 - Value,Phone 1 - Type,Phone 1 - Value,Organization 1 - Name\n" +
                    "Riley Chen,Riley,Chen,--03-21,,* Home,riley@example.org ::: riley.chen@work.example,Mobile,+1 555 0100,Acme\n";
                var g = MovingIn.FromCsv(google);
                Ok(g.Count == 1 && g[0].Name == "Riley Chen" && g[0].Emails.Count == 2 && g[0].Birthday == "--03-21" && g[0].Company == "Acme" && g[0].Phone == "+1 555 0100", "2.0 moving in: a Google CSV (\" ::: \" between addresses, a birthday without a year)");
                var vcf = "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Casey Morgan\r\nN:Morgan;Casey;;;\r\nitem1.EMAIL;TYPE=INTERNET:casey@example.com\r\nTEL;TYPE=CELL:+44 20 7946 0001\r\nORG:Morgan\\, Ltd;Sales\r\nBDAY:1985-07-02\r\nNOTE:Met at the\r\n  conference\r\nEND:VCARD\r\n" +
                    "BEGIN:VCARD\r\nVERSION:2.1\r\nN;CHARSET=UTF-8;ENCODING=QUOTED-PRINTABLE:M=C3=BCller;J=C3=B6rg\r\nEMAIL;INTERNET:jorg@example.de\r\nEND:VCARD\r\n";
                var v = MovingIn.FromVcf(vcf);
                Ok(v.Count == 2 && v[0].Name == "Casey Morgan" && v[0].Emails[0] == "casey@example.com" && v[0].Company == "Morgan, Ltd" && v[0].Birthday == "1985-07-02" && v[0].Note == "Met at the conference" && v[1].Name == "Jörg Müller" && v[1].Emails[0] == "jorg@example.de", "2.0 moving in: vCard 3.0 (folded lines, escapes, grouped EMAIL) and 2.1 (quoted-printable UTF-8 name)");
                var p = new Profile(); p.Fix(); p.Contacts.Add(new Contact { Id = "c1", Name = "Sam Lee", Emails = new List<string> { "sam@example.org" }, Links = new List<ContactLink>() });
                var plan = MovingIn.Plan(p, o.Concat(g).Concat(v).Concat(MovingIn.FromCsv("Name,E-mail Address\nSam again,sam@example.org\n")).ToList());
                Ok(plan.New.Count == 4 && plan.Update.Count == 1 && plan.NoEmail == 1, "2.0 moving in: the preview - 4 new, 1 to add details to (Sam), 1 without an address, the repeat of Sam folded in");
                var u = MovingIn.Apply(p, plan);
                var sam = p.Contacts.First(x => x.Id == "c1");
                Ok(p.Contacts.Count == 5 && sam.Name == "Sam Lee" && sam.Emails.Contains("sam.lee@trailclub.example") && sam.Phone == "+44 7700 900123" && p.Contacts.Any(x => x.Name == "Jörg Müller"), "2.0 moving in: imported - new people added; Sam keeps his name and gains the second address and phone");
                MovingIn.Undo(p, u); sam = p.Contacts.First(x => x.Id == "c1");
                Ok(p.Contacts.Count == 1 && sam.Emails.Count == 1 && sam.Phone == null, "2.0 moving in: Undo - back exactly as before");
                // mail: a Thunderbird profile
                var tb = Fresh("tb200"); var lf = Path.Combine(tb, "Mail", "Local Folders"); var im = Path.Combine(tb, "ImapMail", "imap.example.com"); Directory.CreateDirectory(Path.Combine(lf, "Archives.sbd")); Directory.CreateDirectory(im);
                Action<string, int, string> mbox = (path, n, tag) => { using (var fs = File.Create(path)) for (int i = 0; i < n; i++) Mbox.Write(fs, Mail("Sam Lee", "sam@example.org", "alex@example.test", tag + " " + i, "Body " + i, null, null, tag.Replace(" ", "") + i + "@example.org"), Now200.AddDays(-i)); };
                mbox(Path.Combine(lf, "Inbox"), 3, "Local inbox"); File.WriteAllText(Path.Combine(lf, "Inbox.msf"), "// mork"); mbox(Path.Combine(lf, "Archives.sbd", "2025"), 2, "Archived"); File.WriteAllText(Path.Combine(lf, "Junk"), "");
                mbox(Path.Combine(im, "INBOX"), 4, "Imap inbox"); File.WriteAllText(Path.Combine(tb, "prefs.js"), "user_pref(\"x\", 1);"); File.WriteAllText(Path.Combine(im, "msgFilterRules.dat"), "version=\"9\"");
                var found = MovingIn.Thunderbird(tb);
                Ok(found.Count == 3 && found.Any(f => f.Name == "Local Folders - Inbox" && f.Count == 3) && found.Any(f => f.Name == "Local Folders - Archives - 2025" && f.Count == 2) && found.Any(f => f.Name == "imap.example.com - INBOX" && f.Count == 4), "2.0 moving in: a Thunderbird profile - its mbox folders found with counts (not .msf, prefs or empty files): " + string.Join(", ", found.Select(f => f.Name + " " + f.Count)));
                Profile mp; MailStore ms; var mc = UiController200(out mp, out ms); var w = new MainWindow(mc); mc.Main = w;
                var job = MovingIn.RunMail(w, "Thunderbird", found, null, null, true);
                var pcFolders = LocalFolders.Folders(ms).Select(f => f.Name).ToList(); var pcItems = ms.Items(LocalFolders.Id);
                Ok(job.Error == null && pcFolders.Contains("Thunderbird - Local Folders - Inbox") && pcFolders.Contains("Thunderbird - imap-example-com - INBOX") && pcItems.Count == 9, "2.0 moving in: imported into folders On this PC, one for each (" + string.Join(", ", pcFolders) + "; " + pcItems.Count + " messages) - " + job.Result);
                job = MovingIn.RunMail(w, "Thunderbird", found, null, null, true);
                Ok(ms.Items(LocalFolders.Id).Count == 9 && job.Skipped == 9, "2.0 moving in: importing the same profile again adds nothing (" + job.Skipped + " already there)");
                var wl = Fresh("wlm200"); var inbox = Path.Combine(wl, "Storage Folder", "alex", "Inbox"); var sent = Path.Combine(wl, "Storage Folder", "alex", "Sent Items"); Directory.CreateDirectory(inbox); Directory.CreateDirectory(sent);
                for (int i = 0; i < 2; i++) File.WriteAllBytes(Path.Combine(inbox, "msg" + i + ".eml"), Mail("Mum", "mum@example.net", "alex@example.test", "Lunch " + i, "x", null, null, "wl" + i + "@example.net"));
                File.WriteAllBytes(Path.Combine(sent, "s.eml"), Mail("Alex", "alex@example.test", "mum@example.net", "Re: Lunch", "x", null, null, "wls@example.test"));
                var emls = MovingIn.EmlFolders(Path.Combine(wl, "Storage Folder"));
                Ok(emls.Count == 2 && emls.Any(f => f.Name == "alex - Inbox" && f.Count == 2) && emls.Any(f => f.Name == "alex - Sent Items" && f.Count == 1), "2.0 moving in: Windows Live Mail's folders of .eml files");
                job = MovingIn.RunMail(w, "Windows Live Mail", emls, null, null, true);
                Ok(ms.Items(LocalFolders.Id).Count == 12 && LocalFolders.Folders(ms).Any(f => f.Name == "Windows Live Mail - alex - Inbox"), "2.0 moving in: .eml folders imported On this PC");
                Ok(MovingIn.FolderName("Thunderbird", "a/b.c|d:e") == "Thunderbird - a-b-c-d-e" && MovingIn.FolderName(null, new string('x', 80)).Length == 60, "2.0 moving in: folder names are made safe for On this PC");
                // Outlook signatures
                var sd = Fresh("sig200"); Directory.CreateDirectory(Path.Combine(sd, "Work_files"));
                var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
                File.WriteAllBytes(Path.Combine(sd, "Work_files", "image001.png"), png); File.WriteAllBytes(Path.Combine(Out, "secret200.png"), png);
                File.WriteAllBytes(Path.Combine(sd, "Work.htm"), Encoding.GetEncoding(1252).GetBytes("<html><head><meta http-equiv=Content-Type content=\"text/html; charset=windows-1252\"></head><body><p>Alex Rivera \u2013 Caf\u00e9 owner</p><p><img width=120 src=\"Work_files/image001.png\"><img src=\"../../secret200.png\"><img src=\"https://tracker.example/p.gif\"></p><script>alert(1)</script></body></html>"));
                File.WriteAllText(Path.Combine(sd, "Work.txt"), "Alex Rivera - Cafe owner");
                File.WriteAllText(Path.Combine(sd, "Short.txt"), "Alex\r\nSent from my PC");
                File.WriteAllText(Path.Combine(sd, "Home.htm"), "<p>Home</p>");
                var sp = new Profile(); sp.Fix(); sp.Signatures.Add(new SigDef { Id = "h", Name = "Home", Text = "Home" });
                var sigs = MovingIn.OutlookSignatures(sd, sp);
                var work = sigs.First(s => s.Name == "Work");
                Ok(sigs.Count == 3 && work.Pictures == 1 && work.Html.Contains("data:image/png;base64,") && !work.Html.Contains("secret200") && work.Html.Contains("\u2013 Caf\u00e9") && sigs.First(s => s.Name == "Home").There, "2.0 moving in: Outlook signatures - the picture next to it inlined, one outside the folder dropped, Windows-1252 read right, Home already here");
                int dropped; string err; var ids = MovingIn.AddSignatures(sp, sigs, out dropped, out err);
                var ws = sp.Signatures.First(s => s.Name == "Work");
                Ok(ids.Count == 2 && ws.Images.Count == 1 && ws.Html.Contains("cid:") && !ws.Html.Contains("script") && !ws.Html.Contains("tracker.example") && sp.Signatures.Any(s => s.Name == "Short" && s.Text.Contains("Sent from my PC")) && sp.Signatures.Count(s => s.Name == "Home") == 1, "2.0 moving in: added - cleaned like incoming mail (picture kept as part of it, script and web picture gone), the plain one as text, Home not doubled (" + dropped + " left out)");
            }
            finally { Dialogs.AutoAnswer = keepAuto; }
        }

        // ---------------- speed: 50,000 made-up messages
        static void SpeedTests200()
        {
            EnsureApp200(); Snap.On = true; Cal.Clock = () => Now200;
            const int N = 50000;
            var senders = new[] { new[] { "Sam Lee", "sam@example.org" }, new[] { "Priya Shah", "priya@northwind.example" }, new[] { "Letters", "news@letters.example" }, new[] { "Shop", "orders@shop.example" }, new[] { "Mum", "mum@example.net" } };
            var words = new[] { "invoice", "hike", "lunch", "report", "digest", "parcel", "meeting", "photos", "budget", "holiday" };
            var items = new List<MailItem>(N);
            for (int i = 0; i < N; i++) { var s = senders[i % senders.Length]; var it = Item200(i % 2 == 0 ? "s1" : "s2", (uint)(i + 1), s[0], s[1], words[i % words.Length] + " " + (i % 97) + " " + words[(i / 10) % words.Length], Now200.AddMinutes(-i * 7), i % 9 != 0); items.Add(it); }
            // the cache on disk, loaded as a start would
            var cdir = Fresh("speed200"); var keepDir = MailSettings.OverrideDir;
            var w0 = new MailStore(cdir); foreach (var a in new[] { "s1", "s2" }) w0.Index(a).Folders.Add(new FolderInfo { Name = "INBOX", Role = "inbox" }); foreach (var it in items) w0.Put(it); w0.Save("s1"); w0.Save("s2");
            var sw = Stopwatch.StartNew();
            var p = new Profile(); p.Fix(); p.Accounts.Add(new Account { Id = "s1", Email = "a@example.test", Off = true, SendAs = new List<string>() }); p.Accounts.Add(new Account { Id = "s2", Email = "b@example.test", Off = true, SendAs = new List<string>() });
            var store = new MailStore(cdir); var c = Snap160(p, store);
            var loadMs = sw.ElapsedMilliseconds;
            var w = new MainWindow(c); w.Tab = "all"; w.Show("inbox"); Snap.Save(w, Path.Combine(Out, "speed200.png"), 1360, 840);
            var usableMs = sw.ElapsedMilliseconds;
            Console.WriteLine("speed: 50k cache load " + loadMs + " ms, inbox drawn " + usableMs + " ms");
            Ok(store.All().Count == N && usableMs < SpeedBudgetMs, "2.0 speed: 50,000 messages - cache loaded in " + loadMs + " ms, inbox drawn and usable in " + usableMs + " ms (budget " + SpeedBudgetMs + " ms)");
            Ok(w.listBox.Items.Count > 1000 && w.listBox.Realized < 120, "2.0 speed: the list holds " + w.listBox.Items.Count + " conversations but only draws " + w.listBox.Realized + " rows");
            sw.Restart(); for (int i = 0; i < 2000; i++) store.Find(items[(i * 7919) % N].Key); var findMs = sw.ElapsedMilliseconds;
            sw.Restart(); for (int i = 0; i < 500; i++) store.Put(Item200("s1", (uint)(N + 10 + i), "New", "new@example.org", "Fresh " + i, Now200)); var putMs = sw.ElapsedMilliseconds;
            Ok(findMs < 500 && putMs < 1500, "2.0 speed: 2,000 look-ups by key in " + findMs + " ms, 500 new messages added in " + putMs + " ms");
            // the search index answers the same as reading everything
            var idx = new SearchIndex(); sw.Restart(); idx.Build(store.All()); var buildMs = sw.ElapsedMilliseconds;
            var all = store.All(); bool same = true; long withMs = 0, withoutMs = 0; var qs = new[] { "invoice", "INVOICE 42", "hike lunch", "priya", "northwind.example", "photos from:sam@example.org", "zzzz-none", "Fresh 7", "di", "report 9" };
            foreach (var q in qs)
            {
                SearchIndex.Current = null; var s1 = Stopwatch.StartNew(); var plain = MailStore.Search(all, q, p).Select(x => x.Key).OrderBy(x => x).ToList(); withoutMs += s1.ElapsedMilliseconds;
                SearchIndex.Current = idx; s1.Restart(); var fast = MailStore.Search(all, q, p).Select(x => x.Key).OrderBy(x => x).ToList(); withMs += s1.ElapsedMilliseconds;
                if (!plain.SequenceEqual(fast)) { same = false; Console.WriteLine("search differs: " + q + " " + plain.Count + " vs " + fast.Count); }
            }
            SearchIndex.Current = null;
            Ok(same, "2.0 speed: the search index finds exactly what reading every message finds (" + qs.Length + " searches, incl. parts of words, from:, and a 2-letter word)");
            Ok(withMs <= withoutMs + 200, "2.0 speed: index built in " + buildMs + " ms; " + qs.Length + " searches took " + withMs + " ms with it, " + withoutMs + " ms without");
            idx.Drop(items[0].Key); var gone = idx.Candidates(new[] { items[0].Subject.Split(' ')[0] });
            Ok(gone != null && !gone.Contains(items[0].Key), "2.0 speed: a removed message leaves the index");
            var changed = items[1]; changed.Subject = "quasar unique"; idx.Update(changed); var hit = idx.Candidates(new[] { "quasar" });
            Ok(hit != null && hit.Count == 1 && hit.Contains(changed.Key), "2.0 speed: a changed message is found by its new words (the index updates as mail changes)");
            var half = new SearchIndex(); half.AddAll(all.Take(10)); Ok(half.Candidates(new[] { "invoice" }) == null || half.Ready, "2.0 speed: while the index is still filling, search reads everything (never misses)");
            Until(() => half.Ready, 5000);
            // real exe, headless: start with 50,000 messages in the cache
            var exe = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(Run).Assembly.Location), "..", "HallowEmail.exe"));
            var env = Fresh("speed200exe"); Directory.CreateDirectory(env);
            MailSettings.OverrideDir = env; Vault.ResetKeyForTests();
            try
            {
                Vault.WriteFile(Path.Combine(env, "profile.bin"), Encoding.UTF8.GetBytes("{\"Accounts\":[{\"Id\":\"s1\",\"Email\":\"a@example.test\",\"Off\":true},{\"Id\":\"s2\",\"Email\":\"b@example.test\",\"Off\":true}],\"ContactsBuilt\":true,\"SignaturesMoved\":true}"));
                var ws = new MailStore(Path.Combine(env, "cache")); foreach (var a in new[] { "s1", "s2" }) ws.Index(a).Folders.Add(new FolderInfo { Name = "INBOX", Role = "inbox" }); foreach (var it in items) ws.Put(it); ws.Save("s1"); ws.Save("s2");
            }
            finally { MailSettings.OverrideDir = keepDir; Vault.ResetKeyForTests(); }
            var psi = new ProcessStartInfo(exe, "--tray") { UseShellExecute = false, CreateNoWindow = true };
            psi.EnvironmentVariables["HALLOW_EMAIL_TESTDIR"] = env; psi.EnvironmentVariables["HALLOW_EMAIL_HEADLESS"] = "1";
            var t0 = Stopwatch.StartNew(); var app = Process.Start(psi); Children.Add(app);
            try
            {
                string st = null; bool up = Until(() => Cmd(exe, env, "ping").StartsWith("0 ok"), 30000); var upMs = t0.ElapsedMilliseconds;
                up = up && Until(() => (st = Cmd(exe, env, "status")).Contains("\"unread\":"), 10000);
                Console.WriteLine("speed: headless start with 50k " + upMs + " ms");
                Ok(up && upMs < ExeStartBudgetMs, "2.0 speed: the real app starts with 50,000 messages in the cache and answers in " + upMs + " ms (budget " + ExeStartBudgetMs + " ms)");
                Ok(Cmd(exe, env, "quit").StartsWith("0 ok") && app.WaitForExit(15000), "2.0 speed: ...and quits cleanly (saving 50,000 messages)");
            }
            finally { try { if (!app.HasExited) app.Kill(); } catch { } }
        }
        public const int SpeedBudgetMs = 3000, ExeStartBudgetMs = 15000;   // README "Build and test" documents these
    }
}
