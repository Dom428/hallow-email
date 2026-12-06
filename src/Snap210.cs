// Hallow Email 2.1 - the --snap pictures for Send later while closed (the one-time card, the late-mail card), the reader's sender check
// (DKIM / DMARC - made-up results put in the cache, never DNS), the "via" chip on mail to a masked address, the masked-address question
// from Hallow Keys, Settings (Working hours, Blocked senders, Sending), Share a calendar, Book focus time, the week with working hours
// shaded and "My Day" - normal and narrow, and at text size 150%. Made-up data only; nothing is saved, nothing touches the network.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace HallowEmail
{
    public static class Snap210
    {
        static void Open(MainWindow w, string sender)
        {
            var cv = w.Conversations().FirstOrDefault(x => x.Items.Any(i => (i.FromName ?? "").StartsWith(sender)));
            if (cv != null) w.Open(cv.Items.First(i => (i.FromName ?? "").StartsWith(sender)), cv);
        }
        public static void Shots(Controller c, MainWindow w, Func<string, string> F, string dir)
        {
            var p = c.P; var s = c.S;
            Action<string> shot = n => Snap.Save(w, F(n), 1360, 840); Action<string> narrow = n => Snap.Save(w, F(n), 1000, 640);
            Action<Window, string> win = (x, n) => { Snap.Save(x, F(n), 560, 0); Snap.Save(x, F(n + "-narrow"), 420, 0); };
            var keepExpl = s.DueExplained; var keepOn = s.DueTaskOn; var keepSize = s.TextSize; var keepMode = CalendarPage.Mode; var keepTasks = TaskStore.Current;
            var keepBlocked = p.Blocked.ToList(); var keepMasked = p.MaskedAddresses.ToList(); var keepWork = s.WorkDays.ToList(); var keepFrom = s.WorkFrom;
            MailItem receipt = null; string keepTo = null; CalEvent focus = null, booked = null;
            try
            {
                // ---- Send later while closed: the one-time explanation, then mail that waited more than a day
                s.DueExplained = false; s.DueTaskOn = true; w.Rebuild(); w.Tab = "people"; w.Show("inbox"); shot("due-card"); narrow("due-card-narrow");
                s.DueExplained = true;
                lock (p) p.Outbox.Add(new Queued { Id = "snap210-late", Account = "acc1", Subject = "Monthly report", To = "team@northwind.example", SendAt = DateTime.Now.AddDays(-2).AddHours(-3).ToString("o") });
                w.Rebuild(); w.Show("inbox"); shot("due-late"); narrow("due-late-narrow");
                lock (p) p.Outbox.RemoveAll(q => q.Id == "snap210-late"); w.Rebuild();

                // ---- the sender check on this PC (made-up results)
                var all = c.Store.All().ToList();
                var sam = all.Where(m => m.FromAddr == "sam@example.org").ToList();
                foreach (var m in sam) Auth210.Remember(m, new AuthVerdict { FromDomain = "example.org", OrgDomain = "example.org", Dmarc = "pass", Policy = "reject", DmarcWhy = "Signed by example.org, which matches the sender.", Provider = "pass",
                    Sigs = new List<DkimSig> { new DkimSig { Domain = "example.org", Selector = "s1", Algo = "rsa-sha256", Status = "pass" } } });
                var pp = all.Where(m => (m.FromName ?? "") == "PayPal").ToList();
                foreach (var m in pp) Auth210.Remember(m, new AuthVerdict { FromDomain = Domains.Of(m.FromAddr), OrgDomain = Domains.Of(m.FromAddr), Dmarc = "fail", Policy = "reject", DmarcWhy = "No valid signature from that domain, and SPF didn't pass for it.", Spf = "softfail", SpfDomain = Domains.Of(m.FromAddr), Provider = "fail",
                    Sigs = new List<DkimSig> { new DkimSig { Domain = "bulk-mailer.example", Selector = "k1", Algo = "rsa-sha256", Status = "fail", Why = "The message was changed after it was signed." } } });
                var mum = all.Where(m => m.FromAddr == "mum@example.net").ToList();
                foreach (var m in mum) Auth210.Remember(m, new AuthVerdict { FromDomain = "example.net", OrgDomain = "example.net", Dmarc = "unknown", DmarcWhy = "Only an Ed25519 signature, which this PC can't check.",
                    Sigs = new List<DkimSig> { new DkimSig { Domain = "example.net", Selector = "ed1", Algo = "ed25519-sha256", Status = "unsupported", Why = "Ed25519 signatures (RFC 8463) can't be checked here." } } });
                w.Tab = "people"; w.Show("inbox"); Open(w, "Sam Lee"); shot("reader-dkim-pass"); narrow("reader-dkim-pass-narrow");
                w.Show("spam"); Open(w, "PayPal"); shot("reader-dmarc-fail"); narrow("reader-dmarc-fail-narrow");
                w.Show("inbox"); Open(w, "Mum"); shot("reader-dkim-unsupported");

                // ---- masked addresses: one made for Hallow Keys, mail sent to it ("via"), the question Keys asks
                lock (p) p.MaskedAddresses.Add(new Masked { Address = "trailhead.5e0c7b2d@rivera-family.example", Site = "trailhead-store.example", Source = "keys", Created = SnapShots.Now.AddDays(-2).ToString("s"), RuleId = "z" });
                receipt = all.FirstOrDefault(m => (m.FromName ?? "").StartsWith("Northwind Supplies"));
                if (receipt != null) { keepTo = receipt.To; receipt.To = "trailhead.5e0c7b2d@rivera-family.example"; }
                w.Tab = "receipts"; w.Show("inbox"); Open(w, "Northwind Supplies"); shot("masked-via"); narrow("masked-via-narrow");
                w.Show("masked"); Snap.Save(w, F("masked-210-full"), 1360, 0); Snap.Save(w, F("masked-210-narrow-full"), 1000, 0);
                win(Dialogs.ConfirmWindow("Make a masked address for trailhead-store.example?", Masks.AskText(p, "trailhead-store.example"), "Make address", false, null), "dialog-masked-keys");

                // ---- Settings: Sending (while closed), Working hours, Blocked senders
                lock (p)
                {
                    p.Blocked.Add(new BlockedSender { Value = "deals@flash-sales.example", Added = SnapShots.Now.AddDays(-3).ToString("s"), Note = "Gmail and this PC", Hits = 7 });
                    p.Blocked.Add(new BlockedSender { Value = "@spammy-offers.example", Added = SnapShots.Now.AddDays(-9).ToString("s"), Note = "this PC", Hits = 23 });
                }
                s.WorkDays = new List<string> { "", "08:30-16:30", "08:30-16:30", "08:30-16:30", "08:30-16:30", "08:30-15:00", "" };
                w.Show("settings"); Snap.Save(w, F("settings-210-full"), 1360, 0); Snap.Save(w, F("settings-210-narrow-full"), 1000, 0);

                // ---- calendar: working hours shaded, "My Day", a booked task and focus time; Share and Focus windows
                if (TaskStore.Current == null) TaskStore.Current = new TaskStore(Path.Combine(dir, "snap210-tasks.bin"));
                var t1 = new TaskItem { Title = "Draft the club newsletter", Due = SnapShots.Now.ToString("yyyy-MM-dd") }; TaskStore.Current.Add(t1);
                TaskStore.Current.Add(new TaskItem { Title = "Renew car insurance", Due = SnapShots.Now.ToString("yyyy-MM-dd") });
                var cs = Cal.Current;
                if (cs != null)
                {
                    booked = Timebox.Book(cs, t1, SnapShots.Now.Date.AddHours(11), 60);
                    focus = Timebox.Focus(cs, SnapShots.Now.Date.AddDays(-1).AddHours(13), 90);
                }
                CalendarPage.Mode = "week"; w.Show("calendar"); shot("calendar-week-210"); narrow("calendar-week-210-narrow");
                CalShare.SnapEntries = new List<CalShareEntry> { new CalShareEntry { Who = "sam@example.org", Name = "Sam Lee", Level = "view", Removable = true }, new CalShareEntry { Who = "mum@example.net", Name = "Mum", Level = "edit", Removable = true } };
                var google = cs == null ? null : cs.Calendars().FirstOrDefault(x => x.Kind == "google");
                var caldav = cs == null ? null : cs.Calendars().FirstOrDefault(x => x.Kind == "caldav");
                if (google != null) win(CalShare.Make(w, google), "dialog-share-calendar");
                if (caldav != null) win(CalShare.Make(w, caldav), "dialog-share-caldav");
                CalShare.SnapEntries = null;
                var fw = Timebox.FocusWindow(w); if (fw != null) win(fw, "dialog-focus-time");

                // ---- text size 150%
                s.TextSize = 150; w.Rebuild();
                s.DueExplained = false; w.Rebuild(); w.Tab = "people"; w.Show("inbox"); shot("due-card-150"); narrow("due-card-150-narrow"); s.DueExplained = true; w.Rebuild();
                w.Show("settings"); Snap.Save(w, F("settings-210-150-full"), 1000, 0);
                w.Show("calendar"); shot("calendar-week-210-150"); narrow("calendar-week-210-150-narrow");
                w.Tab = "receipts"; w.Show("inbox"); Open(w, "Northwind Supplies"); narrow("masked-via-150-narrow");
                w.Show("masked"); Snap.Save(w, F("masked-210-150-narrow-full"), 1000, 0);
            }
            finally
            {
                s.DueExplained = keepExpl; s.DueTaskOn = keepOn; s.TextSize = keepSize; CalendarPage.Mode = keepMode; s.WorkDays = keepWork; s.WorkFrom = keepFrom; CalShare.SnapEntries = null;
                if (receipt != null) receipt.To = keepTo;
                if (Cal.Current != null) { if (booked != null) Cal.Current.Delete(booked); if (focus != null) Cal.Current.Delete(focus); }
                TaskStore.Current = keepTasks; Auth210.Forget();
                lock (p) { p.Blocked.Clear(); p.Blocked.AddRange(keepBlocked); p.MaskedAddresses.Clear(); p.MaskedAddresses.AddRange(keepMasked); }
                w.Rebuild();
            }
        }
    }
}
