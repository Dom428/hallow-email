// Hallow Email 2.0 - the --snap pictures for the Today page, Hallow Email Sync (set up, the 12 words and the code, Sync...), Diagnostics
// (connection test, the log), Safe start (banner and report), the keyboard shortcut sheet, Moving in (contacts, mail, signatures),
// the What's new card, version history, text size 150% and Windows high contrast - normal and narrow. Made-up data only: the sync
// folder is inside the snapshot folder, the seed is fixed, nothing is saved, nothing touches OneDrive, the network or the clipboard.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace HallowEmail
{
    public static class Snap200
    {
        public static void Shots(Controller c, MainWindow w, Func<string, string> F, string dir)
        {
            var p = c.P;
            Action<string> shot = n => Snap.Save(w, F(n), 1360, 840); Action<string> narrow = n => Snap.Save(w, F(n), 1000, 640);
            Action<Window, string> win = (x, n) => { Snap.Save(x, F(n), 560, 0); Snap.Save(x, F(n + "-narrow"), 420, 0); };
            var keepSync = c.Sync; var keepEnv = SyncHost.Env; var keepSeen = c.S.WhatsNewSeen; var keepSize = c.S.TextSize; var keepFollow = p.FollowUps.ToList();
            var keepSteps = Diag.SnapSteps; var keepSafe = SafeStart.On; var keepWhy = SafeStart.Why; var keepHc = A11y.HighContrastOverride; var keepTasks = TaskStore.Current; var keepSize2 = Diag.SizeOverride;
            try
            {
                // ---- Today
                if (TaskStore.Current == null) TaskStore.Current = new TaskStore(Path.Combine(dir, "snap200-tasks.bin"));
                TaskStore.Current.Add(new TaskItem { Title = "Send the invoice", Due = SnapShots.Now.ToString("yyyy-MM-dd") });
                TaskStore.Current.Add(new TaskItem { Title = "Book the car service", Due = SnapShots.Now.AddDays(-2).ToString("yyyy-MM-dd") });
                lock (p) p.FollowUps.Add(new FollowUp { Id = "snap200-f1", Kind = "reply", Account = "acc1", Subject = "Quote for the kitchen", To = "builder@example.com", Sent = SnapShots.Now.AddDays(-4).ToString("s"),
                    Due = SnapShots.Now.AddHours(-2).ToString("s"), Fired = SnapShots.Now.AddHours(-2).ToString("s"), Refs = new List<string>() });
                w.Show("today"); shot("today"); narrow("today-narrow");

                // ---- What's new, version history, shortcuts
                c.S.WhatsNewSeen = "pending:2.0"; w.Rebuild(); w.Tab = "people"; w.Show("inbox"); shot("whats-new"); narrow("whats-new-narrow"); c.S.WhatsNewSeen = keepSeen; w.Rebuild();
                win(Welcome.HistoryWindow(w), "dialog-history");
                win(A11y.ShortcutWindow(w), "dialog-shortcuts");

                // ---- Hallow Email Sync: a folder inside the snapshot folder, a fixed key
                SyncHost.Env = n => n == "OneDrive" ? @"C:\Users\you\OneDrive" : null;
                var seed = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
                var folder = Path.Combine(dir, "sync-snap" + (Program.Light ? "-light" : ""));
                c.Sync = new SyncHost(c, null, new SyncState(), seed); c.Sync.St.Fix();
                win(SyncUi.SetupWindow(w), "dialog-sync-setup");
                win(SyncUi.JoinWindow(w, false), "dialog-sync-join");
                byte[] made; c.Sync.Setup(folder, "Desk PC", out made); c.Sync.RunNow();
                win(SyncUi.PhraseWindow(w, made ?? seed, true), "dialog-sync-words");
                win(SyncUi.ManageWindow(w), "dialog-sync-manage");
                win(SyncUi.JoinWindow(w, true), "dialog-sync-new-words");
                Diag.SizeOverride = 431L * 1024 * 1024; w.Show("settings"); Snap.Save(w, F("settings-200-full"), 1360, 0); Snap.Save(w, F("settings-200-narrow-full"), 1000, 0);

                // ---- Diagnostics
                Diag.SnapSteps = a => new List<DiagStep> {
                    new DiagStep { Name = "Finding the server", Ok = true, Words = "Found " + (a.ImapHost ?? "the server") + "." },
                    new DiagStep { Name = "Secure connection", Ok = true, Words = "Connected securely (TLS 1.3)." },
                    new DiagStep { Name = "Signing in", Words = "The server didn't accept the user name or password. If the account uses two-step sign-in, it needs an app password." } };
                win(Diag.TestWindow(w), "dialog-diag-test");
                Diag.Line("Snapshot: made-up log line - sync ok, 3 records");
                win(Diag.LogWindow(w), "dialog-diag-log");

                // ---- Safe start
                SafeStart.On = true; SafeStart.Why = "crashes"; w.Rebuild(); w.Show("inbox"); shot("safe-mode"); narrow("safe-mode-narrow");
                win(SafeStart.ReportWindow("Hallow Email 2.0 - Safe mode report\r\nSystem.InvalidOperationException: made up for the picture\r\n   at HallowEmail.Example.Start()", w), "dialog-safe-report");
                SafeStart.On = keepSafe; SafeStart.Why = keepWhy; w.Rebuild();

                // ---- Moving in
                var ppl = MovingIn.Plan(p, MovingIn.FromCsv("Name,E-mail Address,Mobile Phone\nRiley Chen,riley@example.org,\nSam Lee,sam@example.org,07700 900123\nJo Park,jo.park@example.net,\n"));
                win(MovingIn.ContactsPreview(w, "contacts.csv", ppl, () => { }), "dialog-import-contacts");
                win(MovingIn.MailPreview(w, "Thunderbird", new List<MailSource> { new MailSource { Name = "Local Folders - Inbox", Count = 120 }, new MailSource { Name = "Local Folders - Archives - 2025", Count = 3400 } }, (a, f) => { }), "dialog-import-mail");
                win(MovingIn.SignaturesPreview(w, new List<SigIn> { new SigIn { Name = "Work", Html = "<p>Alex Rivera</p>", Pictures = 1 }, new SigIn { Name = "Home", There = true } }, () => { }), "dialog-import-signatures");

                // ---- text size 150%, then Windows high contrast
                c.S.TextSize = 150; w.Rebuild(); w.Show("inbox"); shot("text-150"); narrow("text-150-narrow"); c.S.TextSize = keepSize; w.Rebuild();
                A11y.HighContrastOverride = true; Program.LoadTheme(Application.Current, c.S); w.Rebuild(); w.Show("inbox"); shot("high-contrast"); narrow("high-contrast-narrow");
            }
            finally
            {
                A11y.HighContrastOverride = keepHc; Program.LoadTheme(Application.Current); c.S.TextSize = keepSize; c.S.WhatsNewSeen = keepSeen;
                SafeStart.On = keepSafe; SafeStart.Why = keepWhy; Diag.SnapSteps = keepSteps; SyncHost.Env = keepEnv; c.Sync = keepSync; TaskStore.Current = keepTasks; Diag.SizeOverride = keepSize2;
                lock (p) { p.FollowUps.Clear(); p.FollowUps.AddRange(keepFollow); }
                w.Rebuild();
            }
        }
    }
}
