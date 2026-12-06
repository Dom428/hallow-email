// Hallow Email 1.8 - the --snap pictures for meetings you organise, shared mailboxes, server rules, colour categories, folders On
// this PC, search options, calendar extras and mail merge. Made-up data only, never the network; everything added is taken away again.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MimeKit;

namespace HallowEmail
{
    public static class Snap180
    {
        static MailItem Put(Controller c, string acc, string folder, string fromName, string from, string subject, string text, double hours)
        {
            var m = new MimeMessage(); m.From.Add(new MailboxAddress(fromName, from)); m.To.Add(new MailboxAddress("Alex Rivera", acc == "acc1" ? "alex.rivera@example.com" : "alex@northwind.example"));
            m.Subject = subject; m.Date = new DateTimeOffset(SnapShots.Now.AddHours(-hours)); m.MessageId = "snap180-" + subject.GetHashCode().ToString("x") + "@example.com"; m.Body = new TextPart("plain") { Text = text };
            byte[] raw; using (var ms = new MemoryStream()) { m.WriteTo(ms); raw = ms.ToArray(); }
            var idx = c.Store.Index(acc); FolderInfo fi; lock (c.Store.Lock) { fi = idx.Folders.FirstOrDefault(f => f.Name == folder); if (fi == null) { fi = new FolderInfo { Name = folder, UidValidity = 1, UidNext = 1 }; idx.Folders.Add(fi); } }
            var it = Parse.Item(acc, fi, new MailKit.UniqueId(1, (uint)(8000 + Math.Abs(subject.GetHashCode() % 900))), MailKit.MessageFlags.None, m.Headers, raw.Length, null);
            it.Category = "people"; it.Classified = true; it.Screened = false; it.Seen = false;
            c.Store.Put(it); c.Store.PutBody(it, raw); try { var v = Parse.Body(raw); it.Text = v.Text; it.Preview = Parse.Preview(v.Text ?? ""); c.Store.Put(it); } catch { }
            return it;
        }
        static void Open(MainWindow w, string subject)
        {
            var cv = w.Conversations().FirstOrDefault(x => x.Items.Any(i => i.Subject == subject));
            if (cv != null) w.Open(cv.Items.First(i => i.Subject == subject), cv);
        }

        public static void Shots(Controller c, MainWindow w, Func<string, string> F)
        {
            var p = c.P; var acc1 = p.Accounts.First(a => a.Id == "acc1"); var acc2 = p.Accounts.First(a => a.Id == "acc2");
            Action<string> shot = n => Snap.Save(w, F(n), 1360, 840); Action<string> narrow = n => Snap.Save(w, F(n), 1000, 640);
            var made = new List<MailItem>(); var keepAuto = Dialogs.AutoAnswer;
            var keepCats = p.Categories.ToList(); var keepLabels = p.Labels.ToDictionary(kv => kv.Key, kv => kv.Value.ToList()); var keepRules = p.Rules.ToList(); var keepRecent = p.RecentSearches.ToList();
            var keepZone = c.S.CalSecondZone;
            try
            {
                // ---- colour categories: pills in the list and the reader, the Categories window
                p.Categories.Clear();
                CategoryList.Add(p, "Clients", "#4F8EF7", "F2"); CategoryList.Add(p, "Family", "#3DBE8B", "F3"); CategoryList.Add(p, "Urgent", "#E5484D", "F4"); CategoryList.Add(p, "Receipts", "#D9A21B", null);
                var q1 = Put(c, "acc2", "INBOX", "Priya Shah", "priya@northwind.example", "Quote for the Harbour project", "Hi Alex,\n\nHere's the quote we talked about - can you check the numbers before Friday?\n\nPriya", 0.3); made.Add(q1);
                var q2 = Put(c, "acc1", "INBOX", "Mum", "mum@example.net", "Sunday lunch", "Lunch at ours on Sunday? Bring the kids.\n\nLove, Mum", 0.5); made.Add(q2);
                lock (p) { p.Labels[q1.Key] = new List<string> { "Clients", "Urgent" }; p.Labels[q2.Key] = new List<string> { "Family" }; }
                w.Tab = "people"; w.Show("inbox"); Open(w, "Quote for the Harbour project"); shot("categories-inbox"); narrow("categories-inbox-narrow");
                Snap.Save(CategoryList.CategoriesWindow(c, null), F("dialog-categories"), 520, 0); Snap.Save(CategoryList.CategoriesWindow(c, null), F("dialog-categories-narrow"), 420, 0);

                // ---- search options and recent searches
                p.RecentSearches.Clear(); foreach (var s in new[] { "from:priya has:attachment", "category:Receipts older_than:1y", "larger:5mb in:archive" }) p.RecentSearches.Add(s);
                var box = new TextBox { Text = "from:priya after:2026-11-01 larger:2mb category:Clients quote" };
                var pop = SearchBuilder.Panel(w, box); var child = pop.Child; pop.Child = null;
                var host = Dialogs.Make("Search options - Hallow Email", 420, null); host.Content = new Border { Padding = new Thickness(12), Child = child };
                Snap.Save(host, F("search-options"), 420, 0);
                w.Show("inbox"); w.Query = "quote"; w.Show("inbox"); shot("search-server-button"); w.Query = "";

                // ---- folders On this PC
                LocalFolders.Create(c.Store, "Taxes 2025"); LocalFolders.Create(c.Store, "Old projects");
                MailItem copy; LocalFolders.FromAccount(c, q1, "Old projects", false, out copy); if (copy != null) made.Add(copy);
                var r1 = Put(c, "acc1", "INBOX", "City Council", "tax@council.example", "Council tax receipt 2025", "Thank you - your payment of 1,240.00 has been received.", 24 * 200); made.Add(r1);
                LocalFolders.FromAccount(c, r1, "Taxes 2025", false, out copy); if (copy != null) made.Add(copy);
                w.Show("folder:" + LocalFolders.Id + "|Taxes 2025"); if (copy != null) Open(w, "Council tax receipt 2025"); shot("local-folder"); narrow("local-folder-narrow");
                var aw = LocalFolders.ArchiveWindow(w); Snap.Save(aw, F("dialog-archive-to-pc"), 480, 0); Snap.Save(LocalFolders.ArchiveWindow(w), F("dialog-archive-to-pc-narrow"), 400, 0);

                // ---- shared mailboxes
                var sbox = new SharedBox { Account = "acc2", Kind = "imap", Prefix = "Shared/support@northwind.example", Address = "support@northwind.example", Name = "Support", Send = "as" };
                lock (p) p.SharedBoxes.Add(sbox);
                var sh = Put(c, "acc2", "Shared/support@northwind.example/INBOX", "Kim Park", "kim@example.org", "Printer on floor 3 is jammed again", "Hi team,\n\nThe printer by the kitchen is jammed again. Could someone have a look?\n\nKim", 0.8); made.Add(sh);
                w.Show("folder:acc2|Shared/support@northwind.example/INBOX"); Open(w, "Printer on floor 3 is jammed again"); shot("shared-mailbox"); narrow("shared-mailbox-narrow");
                Snap.Save(SharedBoxes.Window(c, acc2, null), F("dialog-shared-mailboxes"), 560, 0); Snap.Save(SharedBoxes.Window(c, acc2, null), F("dialog-shared-mailboxes-narrow"), 440, 0);
                var st = new ComposeState { Account = "acc2", From = "support@northwind.example", To = "kim@example.org", Subject = "Re: Printer on floor 3 is jammed again", Text = "Hi Kim,\n\nSomeone from facilities is on the way.\n\nSupport" };
                var cw = new ComposeWindow(c, st); Snap.Save(cw, F("compose-shared-from"), 820, 600);

                // ---- server rules
                var srv = new Rule { Id = "snap-srv", Name = "Receipts to their folder", From = "orders@", MoveTo = "Receipts", MarkRead = true, Notify = true, On = true, Account = "acc2", RunsOn = "server", ServerDoes = new List<string> { "move" }, ServerNote = "Stays on this PC: mark as read (this server's Sieve has no imap4flags), notify me (only this PC can show a note)." };
                lock (p) p.Rules.Insert(0, srv);
                w.Show("rules"); shot("rules-server"); narrow("rules-server-narrow");
                var here = new Rule { Id = "snap-here", Name = "Newsletters", From = "news@", Label = "Receipts", SkipInbox = true, On = true, Account = "acc2" };
                Snap.Save(ServerRules.Dialog(w, here, null), F("dialog-run-on-server"), 500, 0); Snap.Save(ServerRules.Dialog(w, here, null), F("dialog-run-on-server-narrow"), 420, 0);
                var gm = new Rule { Id = "snap-gm", Name = "Trips", Subject = "booking", Label = "Travel", On = true, Account = "acc1" };
                Snap.Save(ServerRules.Dialog(w, gm, null), F("dialog-run-on-server-blocked"), 500, 0);

                // ---- meetings you organise
                var cs = Cal.Current;
                if (cs != null)
                {
                    var mon = SnapShots.Now.Date; while (mon.DayOfWeek != DayOfWeek.Monday) mon = mon.AddDays(-1);
                    var meet = new CalEvent { Summary = "Harbour project kick-off", CalendarId = "c-work", StartWall = mon.AddDays(3).AddHours(10), EndWall = mon.AddDays(3).AddHours(11.5), Location = "Meeting room 2", Reminders = new List<int> { 15 }, Categories = new List<string> { "Clients" } };
                    meet.Attendees.Add(new CalPerson { Email = "priya@northwind.example", Name = "Priya Shah", Status = "ACCEPTED" });
                    meet.Attendees.Add(new CalPerson { Email = "sam@example.org", Name = "Sam Lee", Status = "TENTATIVE", Optional = true });
                    meet.Attendees.Add(new CalPerson { Email = "riley@example.org", Name = "Riley Chen", Status = "NEEDS-ACTION" });
                    EventEditor.Form f; var ed = EventEditor.Make(w, cs, null, meet, out f); Snap.Save(ed, F("dialog-event-meeting"), 560, 0);
                    EventEditor.Form f2; var ed2 = EventEditor.Make(w, cs, null, meet, out f2); Snap.Save(ed2, F("dialog-event-meeting-narrow"), 440, 0);
                    Dialogs.AutoAnswer = t => false; Meetings.LastAsk = null; Meetings.Ask(w, p, cs, null, meet, meet.Attendees, "c-work"); Dialogs.AutoAnswer = keepAuto;
                    if (Meetings.LastAsk != null) { Snap.Save(Dialogs.ConfirmWindow(Meetings.LastAsk[0], Meetings.LastAsk[1], Meetings.LastAsk[2], false, null), F("dialog-send-invitation"), 520, 0); }
                    var rooms = new List<Rooms.Room> { new Rooms.Room { Email = "harbour@northwind.example", Name = "Harbour room", Capacity = 8, Status = "free" }, new Rooms.Room { Email = "lighthouse@northwind.example", Name = "Lighthouse", Capacity = 4, Status = "busy" }, new Rooms.Room { Email = "dock@northwind.example", Name = "The Dock", Capacity = 12, Status = "unknown" } };
                    Snap.Save(Rooms.Make(w, rooms, meet.StartWall, meet.EndWall), F("dialog-rooms"), 460, 0);
                    // calendar: the meeting with its category, a second time zone, birthdays
                    meet.Invite = true; meet.Organizer = "alex@northwind.example"; cs.Add(meet);
                    var sam = Contacts.Find(p, "sam@example.org"); var keepBd = sam == null ? null : sam.Birthday; if (sam != null) sam.Birthday = "1990-" + mon.AddDays(2).ToString("MM-dd");
                    c.S.CalSecondZone = "Pacific Standard Time";
                    var mode = CalendarPage.Mode; var anchor = CalendarPage.Anchor; CalendarPage.Mode = "week"; CalendarPage.Anchor = mon;
                    w.Show("calendar"); shot("calendar-second-zone"); narrow("calendar-second-zone-narrow");
                    c.S.CalSecondZone = null; CalendarPage.Mode = "month"; w.Show("calendar"); shot("calendar-birthdays-month");
                    CalendarPage.Mode = "day"; CalendarPage.Anchor = mon.AddDays(3); c.S.CalSecondZone = "Tokyo Standard Time"; w.Show("calendar"); shot("calendar-day-second-zone");
                    c.S.CalSecondZone = null; CalendarPage.Mode = mode; CalendarPage.Anchor = anchor;
                    Snap.Save(CalExtras.PrintWindow(w, cs, "week", mon), F("dialog-print-calendar"), 420, 0); Snap.Save(CalExtras.PrintWindow(w, cs, "month", mon), F("dialog-print-calendar-narrow"), 360, 0);
                    lock (cs.Lock) cs.Data.Events.Remove(meet);
                    if (sam != null) sam.Birthday = keepBd; CalExtras.SyncBirthdays(cs, p, c.S.BirthdaysOn);
                }

                // ---- mail merge
                var mw = MailMerge.Make(c, w, null);
                var load = mw.Tag as Action<string>; if (load != null) load("First name,Last name,Email,Company\nPriya,Shah,priya@northwind.example,Northwind\nSam,Lee,sam@example.org,Trail Club\nRiley,Chen,riley@example.org,Chen Design\n");
                var tb = FindBox(mw, "Subject"); if (tb != null) tb.Text = "Harbour project - next steps for {Company}";
                var bb = FindBox(mw, "Message"); if (bb != null) bb.Text = "Hi {first name},\n\nThanks for your time today. I'll send the notes for {Company} by Friday.\n\nAlex";
                Snap.Save(mw, F("dialog-mail-merge"), 640, 0); Snap.Save(mw, F("dialog-mail-merge-narrow"), 480, 0);
                var ppl = new List<MergePerson> { new MergePerson { Email = "priya@northwind.example" }, new MergePerson { Email = "sam@example.org" }, new MergePerson { Email = "riley@example.org" } };
                Snap.Save(Dialogs.ConfirmWindow("Send 3 emails?", MailMerge.ConfirmText(ppl, 5), "Send 3", false, null), F("dialog-mail-merge-confirm"), 520, 0);
                var run = new MergeRun { Id = "snap", Account = "acc2", Subject = "Harbour project - next steps for {Company}", Total = 3, Sent = 1, Seconds = 5, Started = SnapShots.Now.ToString("s") }; run.Ids.Add("x1"); run.Ids.Add("x2");
                lock (p) p.Merges.Add(run);
                w.Show("settings"); Snap.Save(w, F("settings-180-full"), 1360, 0); Snap.Save(w, F("settings-180-narrow-full"), 1000, 0);
                lock (p) p.Merges.Remove(run);
            }
            finally
            {
                Dialogs.AutoAnswer = keepAuto; c.S.CalSecondZone = keepZone;
                foreach (var m in made) c.Store.Remove(m.Account, x => x.Key == m.Key);
                var lidx = c.Store.Index(LocalFolders.Id); lock (c.Store.Lock) { lidx.Folders.Clear(); lidx.Items.Clear(); }
                var aidx = c.Store.Index("acc2"); lock (c.Store.Lock) aidx.Folders.RemoveAll(f => f.Name.StartsWith("Shared/"));
                lock (p) { p.SharedBoxes.Clear(); p.Categories.Clear(); p.Categories.AddRange(keepCats); p.Labels.Clear(); foreach (var kv in keepLabels) p.Labels[kv.Key] = kv.Value; p.Rules.Clear(); p.Rules.AddRange(keepRules); p.RecentSearches.Clear(); p.RecentSearches.AddRange(keepRecent); }
            }
        }
        static TextBox FindBox(DependencyObject root, string name)
        {
            if (root == null) return null;
            var tb = root as TextBox; if (tb != null && System.Windows.Automation.AutomationProperties.GetName(tb) == name) return tb;
            foreach (var ch in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) { var r = FindBox(ch, name); if (r != null) return r; }
            return null;
        }
    }
}
