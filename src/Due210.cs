// Hallow Email 2.1 - Send later, snooze, follow-ups and repeating email while the app is closed.
// One per-user Windows scheduled task ("Hallow Email - due mail", no admin rights) starts "HallowEmail.exe --due" at the next due time.
// That mode has no window and shows nothing (the lock is honoured: no subjects, no notes): it sends what's due, brings back snoozed
// mail and follow-ups, queues repeating email, updates status.json, sets the task for the next due item (or removes it when nothing is
// waiting) and exits. If Hallow Email is already running it just hands over on the pipe ("due-now"). The task is made through
// schtasks.exe with a task XML (behind IScheduler; tests use a fake and never touch Task Scheduler). Settings > Sending has the switch
// (on by default, armed after a one-time explanation card); Uninstall removes the task.
// Mail that's more than a day overdue (the PC was off, say) is never sent by itself: the app asks at the next start (the same rule as
// repeating email).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace HallowEmail
{
    public interface IScheduler
    {
        string Arm(DateTime at, string exe);   // null = done
        string Disarm();
        DateTime? Armed();                     // when it will run, or null = no task
    }

    // the real one: schtasks.exe with a task XML (a time trigger, run only when you're signed in, least privilege, catch up if missed)
    public class SchTasksScheduler : IScheduler
    {
        public const string Name = "Hallow Email - due mail";
        public string Arm(DateTime at, string exe)
        {
            var xml = Xml(at, exe); var f = Path.Combine(Path.GetTempPath(), "hallow-email-due-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".xml");
            try
            {
                File.WriteAllText(f, xml, Encoding.Unicode);
                string output; var code = Run("/Create /TN \"" + Name + "\" /XML \"" + f + "\" /F", out output);
                return code == 0 ? null : "Windows didn't take the scheduled task (" + Family.OneLine(output) + ")";
            }
            finally { try { File.Delete(f); } catch { } }
        }
        public string Disarm() { string o; var code = Run("/Delete /TN \"" + Name + "\" /F", out o); return code == 0 || o.IndexOf("cannot find", StringComparison.OrdinalIgnoreCase) >= 0 ? null : Family.OneLine(o); }
        public DateTime? Armed()
        {
            string o; if (Run("/Query /TN \"" + Name + "\" /XML", out o) != 0) return null;
            var m = System.Text.RegularExpressions.Regex.Match(o, "<StartBoundary>([^<]+)</StartBoundary>"); DateTime d;
            return m.Success && DateTime.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : (DateTime?)null;
        }
        public static string Xml(DateTime at, string exe)
        {
            Func<string, string> x = s => System.Security.SecurityElement.Escape(s);
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo><Description>Hallow Email: sends Send later mail and brings back snoozed mail and follow-ups while the app is closed. Settings &gt; Sending turns it off; uninstalling Hallow Email removes it.</Description></RegistrationInfo>\r\n" +
                "  <Triggers><TimeTrigger><StartBoundary>" + at.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + "</StartBoundary><Enabled>true</Enabled></TimeTrigger></Triggers>\r\n" +
                "  <Principals><Principal id=\"Author\"><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>\r\n" +
                "  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
                "<StartWhenAvailable>true</StartWhenAvailable><RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable><ExecutionTimeLimit>PT10M</ExecutionTimeLimit><Enabled>true</Enabled><Hidden>false</Hidden><WakeToRun>false</WakeToRun></Settings>\r\n" +
                "  <Actions Context=\"Author\"><Exec><Command>" + x(exe) + "</Command><Arguments>--due</Arguments></Exec></Actions>\r\n</Task>\r\n";
        }
        static int Run(string args, out string output)
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var p = Process.Start(psi))
            {
                var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } output = "timed out"; return -1; }
                output = (o.Result ?? "") + (e.Result ?? ""); return p.ExitCode;
            }
        }
    }
    // tests (and test-mode copies of the app): a task that lives in memory / a file in the test folder
    public class MemoryScheduler : IScheduler
    {
        public DateTime? At; public string Exe; public int Arms, Disarms; public string Fail;
        readonly string file;
        public MemoryScheduler(string file = null) { this.file = file; if (file != null && File.Exists(file)) { DateTime d; if (DateTime.TryParse(File.ReadAllText(file), CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) At = d; } }
        public string Arm(DateTime at, string exe) { if (Fail != null) return Fail; At = at; Exe = exe; Arms++; if (file != null) File.WriteAllText(file, at.ToString("s", CultureInfo.InvariantCulture)); return null; }
        public string Disarm() { At = null; Disarms++; if (file != null && File.Exists(file)) File.Delete(file); return null; }
        public DateTime? Armed() { return At; }
    }

    public static class DueTask
    {
        static IScheduler sched;
        public static IScheduler Scheduler
        {
            get { if (sched == null) sched = MailSettings.TestDir != null || MailSettings.OverrideDir != null || Snap.On ? (IScheduler)new MemoryScheduler(MailSettings.TestDir == null ? null : Path.Combine(MailSettings.Dir, "test-due-task.txt")) : new SchTasksScheduler(); return sched; }
            set { sched = value; }
        }
        public static string Exe = Assembly.GetExecutingAssembly().Location;
        public static readonly TimeSpan Late = TimeSpan.FromDays(1);
        public static bool TooLate(Queued q, DateTime now) { DateTime at; return !q.OkLate && !q.Undoable && Parse(q.SendAt, out at) && now - at > Late; }
        static bool Parse(string s, out DateTime d) { return DateTime.TryParse(s, null, DateTimeStyles.RoundtripKind, out d); }

        // the next time something is due while the app might be closed: Send later, snoozes, follow-ups, repeating email
        public static DateTime? Next(Profile p, DateTime now)
        {
            var l = new List<DateTime>(); DateTime d;
            lock (p)
            {
                foreach (var q in p.Outbox) if (q.Tries < 5 && !TooLate(q, now) && Parse(q.SendAt, out d)) l.Add(d.Kind == DateTimeKind.Utc ? d.ToLocalTime() : d);
                foreach (var s in p.Snoozed) if (DateTime.TryParse(s.Until, out d)) l.Add(d);
                foreach (var f in p.FollowUps) if (f.Fired == null && f.Due != null) { var a = f.DueAt; if (a > DateTime.MinValue) l.Add(a); }
                foreach (var r in p.Repeats) { var n = Repeats.Next(r); if (n != null) l.Add(n.Value); }
            }
            if (l.Count == 0) return null;
            var first = l.Min(); return first < now.AddMinutes(1) ? now.AddMinutes(1) : first;
        }
        // keep the task in step: armed for the next due item, or gone when nothing waits. Called when the app's state changes and at quit.
        public static string Armed;   // for status.json: when it's set to run ("" = no task)
        public static string Sync(Profile p, MailSettings s, DateTime now)
        {
            try
            {
                var sc = Scheduler; var want = s.DueTaskOn && s.DueExplained ? Next(p, now) : null;
                var have = sc.Armed();
                if (want == null) { if (have != null) { var e = sc.Disarm(); if (e != null) return e; } Armed = ""; return null; }
                var at = new DateTime(want.Value.Year, want.Value.Month, want.Value.Day, want.Value.Hour, want.Value.Minute, 0).AddMinutes(want.Value.Second > 0 ? 1 : 0);
                if (have != null && Math.Abs((have.Value - at).TotalSeconds) < 30) { Armed = at.ToString("s"); return null; }
                var err = sc.Arm(at, Exe); Armed = err == null ? at.ToString("s") : ""; return err;
            }
            catch (Exception e) { Armed = ""; return e.Message; }
        }
        public static bool IsArmed { get { return !string.IsNullOrEmpty(Armed); } }

        // ---- "HallowEmail.exe --due": no window, nothing shown; hand over to a running copy, or do it here and exit
        public static int Run()
        {
            if (Family.Running("Email")) { var r = Family.Send("Email", "due-now", 60000); return r != null && r.StartsWith("ok") ? 0 : 1; }
            var leaf = MailSettings.TestDir != null ? "Test" + Path.GetFileName(MailSettings.TestDir.TrimEnd('\\')) : "";
            bool created; Mutex mine = null;
            try
            {
                Mutex existing; if (Mutex.TryOpenExisting(@"Local\HallowEmail" + leaf, out existing)) { existing.Dispose(); return 2; }   // the app is starting or stuck: leave it to the app
                mine = new Mutex(true, @"Local\HallowEmailDue" + leaf, out created); if (!created) return 3;   // another --due is running
                return Work(DateTime.Now);
            }
            catch (Exception e) { try { Crash.Write(e); } catch { } return 1; }
            finally { if (mine != null) { try { mine.ReleaseMutex(); } catch { } mine.Dispose(); } }
        }
        public static int WaitMs = 120000;
        // the app starting while a --due run sends: wait for it (a little), so the two never send the same mail
        public static void WaitForDueRun(string leaf, int ms)
        {
            var end = DateTime.Now.AddMilliseconds(ms);
            while (DateTime.Now < end) { Mutex m; if (!Mutex.TryOpenExisting(@"Local\HallowEmailDue" + leaf, out m)) return; m.Dispose(); Thread.Sleep(250); }
        }
        static int Work(DateTime now)
        {
            var S = MailSettings.Load(); var P = Profile.Load();
            if (!S.DueTaskOn) { Scheduler.Disarm(); return 0; }
            var store = new MailStore(Path.Combine(MailSettings.Dir, "cache"));
            foreach (var a in P.Accounts) store.Index(a.Id);
            ServerRules.StoreForNames = store; Smime.Book = P; Pgp.Book = P; Pgp.S = S; ProtonBridge.Book = P; ComposeState.Book = P; A11y.Settings = S;
            var E = new Engine(P, S, store);
            var before = Counts(P);
            Repeats.AskOverdue = (r, due) => "wait";   // more than one copy missed: the app asks at the next start
            bool needServer; lock (P) needServer = P.Snoozed.Any(x => DateTime.Parse(x.Until) <= now) || P.Outbox.Any(q => !TooLate(q, now));
            if (needServer) E.Start();
            try
            {
                try { Repeats.Tick(E, now); } catch { }
                var end = DateTime.Now.AddMilliseconds(WaitMs);
                E.Tick(); Thread.Sleep(500);
                while (DateTime.Now < end && (E.SendingCount > 0 || DueNow(P, DateTime.Now) > 0)) { E.Tick(); Thread.Sleep(500); }
                foreach (var a in P.Accounts.Where(x => !x.Off)) { string err; var w = E.W(a.Id); if (w != null) w.Run(c => null, 30000, out err); }   // let the moves and the Sent copies finish
            }
            finally { E.StopAll(); }
            P.Save(); foreach (var a in P.Accounts) store.Save(a.Id);
            var after = Counts(P);
            Sync(P, S, DateTime.Now);
            Status(P, before, after);
            return 0;
        }
        static int DueNow(Profile p, DateTime now) { DateTime d; lock (p) return p.Outbox.Count(q => q.Tries < 5 && q.Error == null && !TooLate(q, now) && Parse(q.SendAt, out d) && d <= now); }
        static int[] Counts(Profile p) { lock (p) return new[] { p.Outbox.Count, p.Snoozed.Count }; }
        // status.json: the fields the app keeps, with this run's news on top (added fields only)
        static void Status(Profile p, int[] before, int[] after)
        {
            Dictionary<string, object> d = null;
            try { var f = Path.Combine(MailSettings.Dir, "status.json"); if (File.Exists(f)) d = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(f)); } catch { }
            if (d == null) d = new Dictionary<string, object> { { "app", "Email" }, { "version", Program.Version } };
            d["running"] = false; d["updated"] = Family.Time(DateTime.Now);
            lock (p) { d["outbox"] = p.Outbox.Count; d["snoozed"] = p.Snoozed.Count; d["scheduled"] = p.Repeats.Count + p.Outbox.Count(q => !q.Undoable); d["blockedSenders"] = p.Blocked.Count; d["maskedAddresses"] = p.MaskedAddresses.Count(x => !x.Off); }
            d["dueTaskArmed"] = IsArmed; d["dueRan"] = Family.Time(DateTime.Now); d["dueSent"] = Math.Max(0, before[0] - after[0]);
            Family.WriteStatus(Family.Json(d));
        }

        // ---- the app's side
        public static List<Queued> LateMail(Profile p, DateTime now) { lock (p) return p.Outbox.Where(q => TooLate(q, now)).ToList(); }
        public static void SendLate(Profile p, IEnumerable<Queued> l) { lock (p) foreach (var q in l) { q.OkLate = true; q.SendAt = DateTime.Now.ToString("o"); } p.Save(); }
    }

    public partial class Engine
    {
        public int SendingCount { get { lock (P) return sending.Count; } }
    }

    // the cards at the top of the main window: the one-time explanation, and mail that waited more than a day
    public static class DueUi
    {
        public static FrameworkElement Card(MainWindow w)
        {
            var c = w.c; if (SafeStart.On || AppLock.Locked) return null;
            var late = DueTask.LateMail(c.P, DateTime.Now);
            if (late.Count > 0) return LateCard(w, late);
            if (c.S.DueExplained || !c.S.DueTaskOn) return null;
            var sp = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var t = Ui.T("Send later and snooze now work while Hallow Email is closed", 14, true); t.TextWrapping = TextWrapping.Wrap; head.Children.Add(t); sp.Children.Add(head);
            sp.Children.Add(Ui.Muted("When something is due - Send later mail, snoozed mail, a follow-up or a repeating email - Windows starts Hallow Email in the background for a moment, with no window: it sends or brings back what's due and closes again. It uses one scheduled task for your Windows user (no admin rights), only while something is waiting. Mail more than a day late is never sent without asking you. Uninstalling Hallow Email removes the task.", 12, 6));
            var acts = new WrapPanel { Margin = new Thickness(-2, 2, 0, 0) };
            var ok = Ui.Btn("Got it", () => { c.S.DueExplained = true; c.S.Save(); c.DueChanged(); w.Rebuild(); }, true); ok.Margin = new Thickness(0, 0, 8, 0); acts.Children.Add(ok);
            acts.Children.Add(Ui.Ghost("Only while it's open", () => { c.S.DueExplained = true; c.S.DueTaskOn = false; c.S.Save(); c.DueChanged(); w.Rebuild(); w.Say("Send later and snooze wait for Hallow Email to be open. Settings > Sending changes it."); }, "Don't use a scheduled task"));
            sp.Children.Add(acts);
            var card = new Border { Child = sp, Background = Ui.R("Panel"), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 10, 10), Margin = new Thickness(0, 0, 0, 8) };
            System.Windows.Automation.AutomationProperties.SetName(card, "Send later while Hallow Email is closed");
            return card;
        }
        static FrameworkElement LateCard(MainWindow w, List<Queued> late)
        {
            var c = w.c; var sp = new StackPanel();
            var n = late.Count;
            sp.Children.Add(Ui.T(n == 1 ? "An email waited more than a day to be sent" : n + " emails waited more than a day to be sent", 14, true, null, 4));
            sp.Children.Add(Ui.Muted((n == 1 ? "\"" + (late[0].Subject ?? "(no subject)") + "\" to " + late[0].To + " was due " : "They were due from ") + When(late) + ", while this PC was off or Hallow Email couldn't run. It hasn't gone - send it now, or open the Outbox to change or delete " + (n == 1 ? "it." : "them."), 12, 6));
            var acts = new WrapPanel { Margin = new Thickness(-2, 2, 0, 0) };
            var send = Ui.Btn(n == 1 ? "Send it now" : "Send them now", () => { DueTask.SendLate(c.P, late); w.Say(n == 1 ? "Sending..." : "Sending " + n + " emails..."); c.DueChanged(); w.Rebuild(); }, true); send.Margin = new Thickness(0, 0, 8, 0); acts.Children.Add(send);
            acts.Children.Add(Ui.Ghost("Open the Outbox", () => w.Show("outbox")));
            sp.Children.Add(acts);
            var card = new Border { Child = sp, Background = Ui.R("AmberBg"), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 10, 10), Margin = new Thickness(0, 0, 0, 8) };
            System.Windows.Automation.AutomationProperties.SetName(card, "Late mail waiting to be sent");
            return card;
        }
        static string When(List<Queued> l) { DateTime d; var first = l.Select(q => DateTime.TryParse(q.SendAt, null, DateTimeStyles.RoundtripKind, out d) ? d.ToLocalTime() : DateTime.MaxValue).Min(); return first == DateTime.MaxValue ? "a while ago" : first.ToString("ddd d MMM, HH:mm"); }

        // Settings > Sending
        public static FrameworkElement Items(MainWindow w)
        {
            var c = w.c;
            var sw = Ui.Switch("Send later, snooze and follow-ups also work while Hallow Email is closed", c.S.DueTaskOn, on => { c.S.DueTaskOn = on; c.S.DueExplained = true; c.S.Save(); c.DueChanged(); w.Say(on ? "Due mail goes out even when Hallow Email is closed." : "Due mail waits until Hallow Email is open."); });
            var note = Ui.Muted("It uses one scheduled task for your Windows user (no admin rights) that starts Hallow Email in the background, with no window, only when something is due. " + (DueTask.IsArmed ? "Next run: " + Next(DueTask.Armed) + "." : "Nothing is waiting right now.") + " Uninstalling Hallow Email removes the task.", 11.5, 4);
            note.Margin = new Thickness(40, 0, 0, 6);
            var sp = new StackPanel(); sp.Children.Add(sw); sp.Children.Add(note); return sp;
        }
        static string Next(string s) { DateTime d; return DateTime.TryParse(s, out d) ? d.ToString("ddd d MMM, HH:mm") : s; }
    }
}
