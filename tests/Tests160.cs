// Hallow Email 1.6 tests: tasks (store, due words, repeats, reminders, VTODO, CalDAV / Google Tasks / Microsoft To Do sync with offline
// edits and conflicts), contacts sync (vCard 3 / 4, CardDAV, Google People, Graph contacts, merged with learned contacts by address),
// contact groups, automatic replies (Graph, Gmail, ManageSieve keeping your own script intact), read receipts (RFC 8098), writing
// (custom dictionary, pictures in the text, tables, mention links), saved searches and Quick Steps, drafts saved with their new UID, and
// the new settings - against local stand-ins only (tests\FakeServices160.cs, FakeCal140.cs, FakeServers.cs). Made-up data only.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MailKit;
using MimeKit;

namespace HallowEmail.Tests
{
    public static partial class Run
    {
        public static void Tests160()
        {
            var keepClock = Cal.Clock; var keepTasks = TaskStore.Current; var keepBook = ComposeState.Book;
            try
            {
                foreach (var t in new Action[] { TaskTests160, CalDavTaskTests160, GoogleTaskTests160, TodoTests160, ContactTests160, CardDavTests160, PeopleTests160, AutoReplyTests160, SieveTests160, ReceiptTests160, WritingTests160, SettingsTests160, ImapTests160 })
                {
                    try { t(); } catch (Exception e) { Ok(false, "1.6 " + t.Method.Name + " threw " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace); }
                    finally { Cal.Clock = keepClock; }
                }
            }
            finally { Cal.Clock = keepClock; TaskStore.Current = keepTasks; ComposeState.Book = keepBook; ManageSieve.AllowPlainForTests = false; }
        }
        static Controller Snap160(Profile p, MailStore store) { return new Controller(true, true, p, store); }

        // ---------------- tasks on this PC
        static void TaskTests160()
        {
            var wed = new DateTime(2026, 12, 9, 10, 0, 0); Cal.Clock = () => wed;
            var path = Path.Combine(Out, "tasks160.bin"); var s = new TaskStore(path); TaskStore.Current = s;
            Ok(s.Lists().Count == 1 && s.Lists()[0].Id == "local" && s.Lists()[0].Name == "On this PC", "1.6 tasks: an \"On this PC\" list to start with");
            Ok(TaskUi.DueFor("today") == wed.Date && TaskUi.DueFor("tomorrow") == wed.Date.AddDays(1) && TaskUi.DueFor("this week") == new DateTime(2026, 12, 11) && TaskUi.DueFor("next week") == new DateTime(2026, 12, 14) && TaskUi.DueFor("none") == null, "1.6 tasks: today / tomorrow / this week (Friday) / next week (Monday) / no date");
            var t = s.Add(new TaskItem { Title = "Book the dentist", DueDate = wed.Date, Notes = "Ask about Saturdays", Steps = { new TaskStep { Title = "Find the number" }, new TaskStep { Title = "Call them" } } });
            Ok(t.Id != null && t.Uid != null && t.ListId == "local" && !t.Dirty && t.Steps.All(x => x.Id != null), "1.6 tasks: a task on this PC (not waiting to sync), steps get ids");
            Ok(TaskUi.Due(t) == "Today" && s.DueBy(wed.Date).Count == 1, "1.6 tasks: due today, in \"what's due\"");
            Ok(!File.ReadAllText(path, Encoding.GetEncoding(28591)).Contains("dentist"), "1.6 tasks: tasks.bin is encrypted (the title isn't readable)");
            var again = new TaskStore(path); Ok(again.All().Any(x => x.Title == "Book the dentist" && x.Steps.Count == 2), "1.6 tasks: kept across restarts");
            // a weekly repeat moves on; the done one stays as a done copy
            t.Repeat = "FREQ=WEEKLY"; t.ReminderAt = wed.Date.AddHours(9); t.Steps[0].Done = true; s.Update(t);
            var done = s.Complete(t, true);
            Ok(done != null && done.Done && done.Repeat == null && t.DueDate == new DateTime(2026, 12, 16) && !t.Done && t.ReminderAt == new DateTime(2026, 12, 16, 9, 0, 0) && t.Steps.All(x => !x.Done), "1.6 tasks: repeating - the next one is due a week later (reminder and steps reset)");
            Ok(TaskRepeat.Next(new DateTime(2026, 12, 11), "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR") == new DateTime(2026, 12, 14) && TaskRepeat.Next(new DateTime(2026, 1, 31), "FREQ=MONTHLY") == new DateTime(2026, 2, 28) && TaskRepeat.Next(wed.Date, "FREQ=DAILY;INTERVAL=3") == wed.Date.AddDays(3), "1.6 tasks: weekdays skip the weekend; monthly; every 3 days");
            Ok(TaskRepeat.Describe("FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR") == "Every weekday" && TaskRepeat.Describe("FREQ=DAILY;INTERVAL=3") == "Every 3 days", "1.6 tasks: repeats in words");
            // reminders
            Ok(s.RemindersDue(wed).Count == 0, "1.6 tasks: no reminder before it's time");
            var r = s.Add(new TaskItem { Title = "Call Mum", ReminderAt = wed.AddMinutes(-5) });
            Ok(s.RemindersDue(wed).Count == 1, "1.6 tasks: a reminder that came due");
            s.ReminderShown(r); Ok(s.RemindersDue(wed.AddMinutes(1)).Count == 0, "1.6 tasks: shown once");
            // delete and undo
            var copy = s.Delete(r); Ok(s.Get(r.Id) == null, "1.6 tasks: delete (on this PC: gone at once)");
            s.Restore(copy); Ok(s.Get(r.Id) != null && s.Get(r.Id).Title == "Call Mum", "1.6 tasks: Undo brings it back");
            // a hidden list's tasks don't nag
            var l = s.AddList("Garden"); var g = s.Add(new TaskItem { Title = "Rake leaves", ListId = l.Id, DueDate = wed.Date.AddDays(-2) });
            Ok(TaskUi.Due(g).StartsWith("Overdue") && s.DueBy(wed.Date).Any(x => x.Id == g.Id), "1.6 tasks: overdue");
            l.Hidden = true; Ok(!s.DueBy(wed.Date).Any(x => x.Id == g.Id), "1.6 tasks: a hidden list stays out of Next up");
            // flag a message as a task
            var p = new Profile(); p.Fix(); p.Accounts.Add(new Account { Id = "tm1", Email = "alex@example.test" }); var c = Snap160(p, new MailStore(Path.Combine(Out, "unused160")) { Memory = true });
            var m = new MailItem { Account = "tm1", Folder = "INBOX", UidValidity = 1, Uid = 7, MessageId = "plan@example.org", Subject = "Plan the trip", FromName = "Sam Lee", FromAddr = "sam@example.org" };
            var ft = TaskUi.FromMail(c, m, "tomorrow", null);
            Ok(ft != null && ft.Title == "Plan the trip" && ft.MailId == "plan@example.org" && ft.DueDate == wed.Date.AddDays(1) && ft.ListId == "local", "1.6 tasks: flag a message - a task due tomorrow that points back at it");
            var pill = TaskUi.Pill(m); Ok(pill != null && pill.Item1 == "Task - Tomorrow", "1.6 tasks: the list's pill");
            var ft2 = TaskUi.FromMail(c, m, "this week", wed.Date.AddDays(2).AddHours(8));
            Ok(ft2.Id == ft.Id && s.All().Count(x => x.MailId == "plan@example.org") == 1 && ft2.DueDate == new DateTime(2026, 12, 11) && ft2.ReminderAt == new DateTime(2026, 12, 11, 8, 0, 0), "1.6 tasks: flagging again moves the same task (no duplicate), with a reminder");
            s.Complete(ft2, true); Ok(TaskUi.Pill(m).Item1 == "Task done", "1.6 tasks: done shows as done");
            // VTODO round trip
            var v = new TaskItem { Uid = "vt-1@example.test", Title = "Pay rent, today", Notes = "Line one\nLine two; with a semicolon", Due = "2026-12-24", Repeat = "FREQ=MONTHLY", Important = true, MailId = "rent@example.org", Reminder = "2026-12-24T09:00:00", Steps = { new TaskStep { Title = "Check the amount", Done = true }, new TaskStep { Title = "Transfer" } } };
            var back = TaskIcs.Parse(TaskIcs.ToIcs(v));
            Ok(back != null && back.Uid == v.Uid && back.Title == v.Title && back.Notes == v.Notes && back.Due == "2026-12-24" && back.Repeat == "FREQ=MONTHLY" && back.Important && back.MailId == "rent@example.org" && back.Reminder == v.Reminder, "1.6 tasks: VTODO round trip (title, notes, due, repeat, priority, reminder, the message link)");
            Ok(back != null && back.Steps.Count == 2 && back.Steps[0].Done && back.Steps[1].Title == "Transfer", "1.6 tasks: steps survive the round trip");
            v.Done = true; v.Completed = "2026-12-20T10:00:00"; var ics = TaskIcs.ToIcs(v); Ok(ics.Contains("STATUS:COMPLETED") && ics.Contains("COMPLETED:") && TaskIcs.Parse(ics).Done, "1.6 tasks: completed");
            TaskStore.Current = null; Ok(TaskUi.Pill(m) == null, "1.6 tasks: no store, no pill");
        }

        // ---------------- CalDAV task lists (VTODO)
        static void CalDavTaskTests160()
        {
            var f = new FakeCalDav(); f.Cols["/cal/alex/tasks/"] = new Dictionary<string, FakeCalDav.Obj>();
            var a = new Account { Id = "tk1", Email = f.User, Preset = "custom", UserName = f.User, TasksOn = true, CalDavUrl = f.Url }; Secrets.Set("pw:tk1", f.Pass);
            try
            {
                Cal.Clock = () => new DateTime(2026, 12, 9, 10, 0, 0);
                f.Put("/cal/alex/tasks/", "r1.ics", TaskIcs.ToIcs(new TaskItem { Uid = "r1@example.test", Title = "Pay the gas bill", Due = "2026-12-10", Steps = { new TaskStep { Title = "Find the meter reading" } } }));
                var s = new TaskStore(null); var pr = new CalDavTaskProvider(a);
                TaskSync.SyncAccount(s, a, pr);
                var lists = s.Lists().Where(x => x.Account == "tk1").ToList();
                Ok(lists.Count == 1 && lists[0].Name == "Tasks" && lists[0].Kind == "caldav", "1.6 caldav tasks: only the collection that takes VTODOs becomes a list");
                var gas = s.All().FirstOrDefault(x => x.Title == "Pay the gas bill");
                Ok(gas != null && gas.ListId == lists[0].Id && gas.Due == "2026-12-10" && gas.Steps.Count == 1 && !gas.Dirty, "1.6 caldav tasks: pulled with its due date and step");
                // made here: goes up
                var mine = s.Add(new TaskItem { Title = "Renew the parking permit", ListId = lists[0].Id, DueDate = new DateTime(2026, 12, 20) });
                Ok(mine.Dirty, "1.6 caldav tasks: a new task waits to sync");
                TaskSync.SyncAccount(s, a, pr);
                Ok(!mine.Dirty && mine.RemoteId != null && f.Cols["/cal/alex/tasks/"].Count == 2 && f.Find(new Uri(mine.RemoteId).AbsolutePath).Ics.Contains("SUMMARY:Renew the parking permit"), "1.6 caldav tasks: PUT to the server");
                // changed there
                f.Put("/cal/alex/tasks/", "r1.ics", TaskIcs.ToIcs(new TaskItem { Uid = "r1@example.test", Title = "Pay the gas bill (online)", Due = "2026-12-11" }));
                TaskSync.SyncAccount(s, a, pr);
                gas = s.Get(gas.Id); Ok(gas != null && gas.Title == "Pay the gas bill (online)" && gas.Due == "2026-12-11", "1.6 caldav tasks: an edit there comes down");
                // changed here and there: a conflict to settle
                gas.Title = "Pay the gas bill - mine"; s.Update(gas);
                f.Put("/cal/alex/tasks/", "r1.ics", TaskIcs.ToIcs(new TaskItem { Uid = "r1@example.test", Title = "Pay the gas bill - theirs", Due = "2026-12-11" }));
                TaskSync.SyncAccount(s, a, pr);
                Ok(gas.Conflict && gas.Theirs != null && gas.Title == "Pay the gas bill - mine", "1.6 caldav tasks: edited on both sides = a conflict (nothing lost)");
                TaskSync.Resolve(s, gas, true); TaskSync.SyncAccount(s, a, pr);
                Ok(!gas.Conflict && !gas.Dirty && f.Cols["/cal/alex/tasks/"].Values.Any(o => o.Ics.Contains("SUMMARY:Pay the gas bill - mine")), "1.6 caldav tasks: Keep mine sends mine");
                // offline: the edit waits, then goes
                var sync = new TaskSync(s, () => new List<Account> { a }, null) { Factory = x => pr };
                f.W.Down = true; mine.Done = true; s.Update(mine); sync.RunOnce(); string kind; TaskSync.State(s, "tk1", out kind);
                Ok(kind == "offline" && mine.Dirty, "1.6 caldav tasks: offline - the change waits");
                f.W.Down = false; sync.RunOnce(); TaskSync.State(s, "tk1", out kind);
                Ok(kind == "ok" && !mine.Dirty && f.Find(new Uri(mine.RemoteId).AbsolutePath).Ics.Contains("STATUS:COMPLETED"), "1.6 caldav tasks: back online - it goes up");
                // deleted here: deleted there
                var href = new Uri(mine.RemoteId).AbsolutePath; s.Delete(mine);
                Ok(s.Get(mine.Id) != null && s.Get(mine.Id).PendingDelete && !s.All().Any(x => x.Id == mine.Id), "1.6 caldav tasks: delete waits for the server (hidden at once)");
                TaskSync.SyncAccount(s, a, pr);
                Ok(f.Find(href) == null && s.Get(mine.Id) == null, "1.6 caldav tasks: and is deleted there");
                // a wrong password says so
                Secrets.Set("pw:tk1", "wrong"); sync.Factory = x => new CalDavTaskProvider(x); sync.RunOnce(); TaskSync.State(s, "tk1", out kind); Ok(kind == "signin", "1.6 caldav tasks: a wrong password asks to sign in again");
                Secrets.Set("pw:tk1", f.Pass);
                // tasks turned off: the list goes, unsent tasks move to this PC
                var waiting = s.Add(new TaskItem { Title = "Not sent yet", ListId = lists[0].Id });
                a.TasksOn = false; sync.RunOnce();
                Ok(!s.Lists().Any(x => x.Account == "tk1") && s.Get(waiting.Id) != null && s.Get(waiting.Id).ListId == "local", "1.6 caldav tasks: turned off - the list goes, an unsent task moves to \"On this PC\"");
            }
            finally { f.W.Stop(); Secrets.Set("pw:tk1", null); }
        }

        // ---------------- Google Tasks: sub-tasks are steps; reminder and repeat stay on this PC
        static void GoogleTaskTests160()
        {
            var g = new FakeGoogleTasks(); var keep = GoogleTasksProvider.ApiOverride; GoogleTasksProvider.ApiOverride = g.Url;
            try
            {
                var a = new Account { Id = "tk2", Email = "alex@example.test", Auth = OAuth.Google.Id, TasksOn = true };
                var parent = g.Add("gl1", new Dictionary<string, object> { { "title", "Plan the party" }, { "due", "2026-12-18T00:00:00.000Z" }, { "notes", "Saturday" } });
                g.Add("gl1", new Dictionary<string, object> { { "title", "Invite people" }, { "parent", parent["id"] }, { "status", "completed" } });
                var s = new TaskStore(null); var pr = new GoogleTasksProvider(a, () => "feature-access-1");
                TaskSync.SyncAccount(s, a, pr);
                var t = s.All().FirstOrDefault(x => x.Title == "Plan the party");
                Ok(s.Lists().Any(l => l.Account == "tk2" && l.Name == "My Tasks") && t != null && t.Due == "2026-12-18" && t.Notes == "Saturday", "1.6 google tasks: lists and tasks come down");
                Ok(t != null && t.Steps.Count == 1 && t.Steps[0].Title == "Invite people" && t.Steps[0].Done && s.All().Count(x => x.ListId == t.ListId) == 1, "1.6 google tasks: sub-tasks become steps (not tasks of their own)");
                // made here, with steps, a reminder and a repeat
                var n = s.Add(new TaskItem { Title = "Order the cake", ListId = t.ListId, DueDate = new DateTime(2026, 12, 16), Repeat = "FREQ=YEARLY", ReminderAt = new DateTime(2026, 12, 16, 9, 0, 0), Steps = { new TaskStep { Title = "Pick a flavour" }, new TaskStep { Title = "Pay the deposit" } } });
                TaskSync.SyncAccount(s, a, pr);
                var gc = g.Find("Order the cake");
                Ok(gc != null && (string)gc["due"] == "2026-12-16T00:00:00.000Z" && g.Tasks["gl1"].Count(x => x.ContainsKey("parent") && (string)x["parent"] == (string)gc["id"]) == 2, "1.6 google tasks: POSTed with its steps as sub-tasks");
                TaskSync.SyncAccount(s, a, pr); n = s.Get(n.Id);
                Ok(n.Repeat == "FREQ=YEARLY" && n.ReminderAt == new DateTime(2026, 12, 16, 9, 0, 0) && n.Steps.Count == 2, "1.6 google tasks: the reminder and repeat Google can't keep stay on this PC");
                // a removed step is deleted there
                n.Steps.RemoveAt(1); s.Update(n); TaskSync.SyncAccount(s, a, pr);
                Ok(g.Tasks["gl1"].Count(x => x.ContainsKey("parent") && (string)x["parent"] == (string)gc["id"]) == 1, "1.6 google tasks: a removed step goes there too");
                // completed there
                gc["status"] = "completed"; g.Touch(gc); TaskSync.SyncAccount(s, a, pr);
                Ok(s.Get(n.Id).Done, "1.6 google tasks: completed there = completed here");
                g.Token = "other"; var sync = new TaskSync(s, () => new List<Account> { a }, null) { Factory = x => pr }; sync.RunOnce(); string kind; TaskSync.State(s, "tk2", out kind);
                Ok(kind == "signin", "1.6 google tasks: a refused token asks to allow access again");
            }
            finally { g.W.Stop(); GoogleTasksProvider.ApiOverride = keep; }
        }

        // ---------------- Microsoft To Do: checklist items, a link back to the message, recurrence
        static void TodoTests160()
        {
            var f = new FakeTodo(); var keep = GraphTodoProvider.ApiOverride; GraphTodoProvider.ApiOverride = f.Url;
            var wed = new DateTime(2026, 12, 9, 10, 0, 0); Cal.Clock = () => wed;
            try
            {
                var a = new Account { Id = "tk3", Email = "alex@contoso.example", Auth = OAuth.Microsoft.Id, TasksOn = true };
                var s = new TaskStore(null); TaskStore.Current = s; var pr = new GraphTodoProvider(a, () => f.Token);
                TaskSync.SyncAccount(s, a, pr);
                Ok(s.Lists().Any(l => l.Account == "tk3" && l.Kind == "graph" && l.Name == "Tasks"), "1.6 to do: the default list");
                Ok(s.DefaultFor("tk3").Account == "tk3" && s.DefaultFor("nobody").Id == "local", "1.6 to do: flagged mail from this account goes to its list (others: on this PC)");
                var p = new Profile(); p.Fix(); p.Accounts.Add(a); var c = Snap160(p, new MailStore(Path.Combine(Out, "unused160b")) { Memory = true });
                var m = new MailItem { Account = "tk3", Folder = "INBOX", UidValidity = 1, Uid = 3, MessageId = "budget@contoso.example", Subject = "Budget review", FromName = "Dana", FromAddr = "dana@contoso.example" };
                var t = TaskUi.FromMail(c, m, "today", wed.Date.AddHours(15)); t.Steps.Add(new TaskStep { Title = "Read the numbers" }); t.Repeat = "FREQ=WEEKLY"; s.Update(t);
                TaskSync.SyncAccount(s, a, pr);
                var x = f.Find("Budget review");
                var lr = x == null ? null : ((System.Collections.IEnumerable)x["linkedResources"]).Cast<Dictionary<string, object>>().FirstOrDefault();
                Ok(lr != null && (string)lr["externalId"] == "budget@contoso.example" && (string)lr["applicationName"] == "Hallow Email", "1.6 to do: a flagged message's task links back to it (linkedResources)");
                Ok(x != null && (bool)x["isReminderOn"] && ((System.Collections.IEnumerable)x["checklistItems"]).Cast<object>().Count() == 1, "1.6 to do: the reminder, and the step as a checklist item");
                var pat = x == null ? null : (Dictionary<string, object>)((Dictionary<string, object>)x["recurrence"])["pattern"];
                Ok(pat != null && (string)pat["type"] == "weekly", "1.6 to do: weekly recurrence");
                TaskSync.SyncAccount(s, a, pr); t = s.Get(t.Id);
                Ok(t.MailId == "budget@contoso.example" && t.Steps.Count == 1 && t.Steps[0].RemoteId != null && t.Repeat == "FREQ=WEEKLY", "1.6 to do: comes back the same");
                // To Do makes the next repeat itself: here it's only marked done
                var before = s.All().Count; s.Complete(t, true);
                Ok(t.Done && s.All().Count == before, "1.6 to do: completing a repeating task doesn't copy it (To Do makes the next one)");
                TaskSync.SyncAccount(s, a, pr); Ok((string)f.Find("Budget review")["status"] == "completed", "1.6 to do: completed there");
                // a step ticked off there
                x = f.Find("Budget review"); ((Dictionary<string, object>)((System.Collections.IEnumerable)x["checklistItems"]).Cast<object>().First())["isChecked"] = true; f.Touch(x);
                TaskSync.SyncAccount(s, a, pr); Ok(s.Get(t.Id).Steps[0].Done, "1.6 to do: a step ticked there");
                // conflict: edited on both sides
                t = s.Get(t.Id); t.Title = "Budget review (mine)"; s.Update(t); x["title"] = "Budget review (theirs)"; f.Touch(x);
                TaskSync.SyncAccount(s, a, pr); t = s.Get(t.Id);
                Ok(t.Conflict && t.Title == "Budget review (mine)", "1.6 to do: a conflict waits for you");
                TaskSync.Resolve(s, t, false); Ok(!t.Conflict && t.Title == "Budget review (theirs)" && !t.Dirty, "1.6 to do: Keep theirs takes theirs");
            }
            finally { f.W.Stop(); GraphTodoProvider.ApiOverride = keep; }
        }

        // ---------------- vCard, groups, the address book's own edits
        static void ContactTests160()
        {
            var v3 = VCard.Write(new RemoteContact { Uid = "u1", Name = "Sam Lee", Emails = { "sam@example.org", "sam.lee@trailclub.example" }, Phone = "+44 20 7946 0000", Company = "Trail Club, Ltd", Note = "Hikes; maps\nSaturdays" });
            var r3 = VCard.Parse(v3);
            Ok(v3.Contains("VERSION:3.0") && v3.Contains("EMAIL;TYPE=INTERNET:sam@example.org") && v3.Contains("ORG:Trail Club\\, Ltd") && r3.Name == "Sam Lee" && r3.Emails.Count == 2 && r3.Phone == "+44 20 7946 0000" && r3.Company == "Trail Club, Ltd" && r3.Note == "Hikes; maps\nSaturdays", "1.6 vcard: 3.0 round trip (escaping, two addresses, phone, company, note)");
            var v4 = VCard.Write(new RemoteContact { Uid = "u2", Name = "Priya Shah", Emails = { "priya@northwind.example" }, Phone = "+1 555 0100" }, "4.0");
            Ok(v4.Contains("VERSION:4.0") && v4.Contains("TEL;VALUE=uri:tel:+1 555 0100") && VCard.Parse(v4).Phone == "+1 555 0100", "1.6 vcard: 4.0 (tel: URI)");
            var odd = VCard.Parse("BEGIN:VCARD\r\nVERSION:3.0\r\nN:Chen;Riley;;;\r\nitem1.EMAIL;type=INTERNET:Riley@Example.org\r\nPHOTO;ENCODING=b;TYPE=JPEG:QUJD\r\n REVG\r\nEND:VCARD\r\n");
            Ok(odd.Name == "Riley Chen" && odd.Emails[0] == "riley@example.org" && odd.Photo == "QUJDREVG", "1.6 vcard: name from N, grouped EMAIL, folded base64 photo");
            Ok(VCard.Parse("BEGIN:VCARD\r\nVERSION:4.0\r\nFN:Kim\r\nEMAIL:mailto:kim@example.net\r\nPHOTO:data:image/png;base64,iVBO\r\nEND:VCARD").Photo == "iVBO", "1.6 vcard: 4.0 data: photo");
            // groups
            var p = new Profile(); p.Fix(); p.Accounts.Add(new Account { Id = "g1", Email = "alex@example.test", Name = "Alex" });
            Contacts.Learn(p, "sam@example.org", "Sam Lee", true, "2026-12-01T10:00:00"); Contacts.Learn(p, "jo@example.org", "Jo Park", true, "2026-12-01T10:00:00");
            var grp = ContactGroups.Add(p, "Hiking club", new[] { "sam@example.org", "Jo@Example.org", "not an address" });
            Ok(grp.Members.Count == 2 && grp.Members.Contains("jo@example.org"), "1.6 groups: members (lower case, only real addresses)");
            var tok = ContactGroups.Token(grp); Ok(ContactGroups.Find(p, MailboxAddress.Parse(tok).Address) == grp, "1.6 groups: the chip's address finds the group");
            string err; var exp = ContactGroups.Expand(p, tok + ", sam@example.org, pat@example.org", out err);
            InternetAddressList el; InternetAddressList.TryParse(exp, out el);
            Ok(err == null && el != null && el.Mailboxes.Count() == 3 && el.Mailboxes.Count(x => x.Address == "sam@example.org") == 1 && !exp.Contains(ContactGroups.Domain) && el.Mailboxes.First(x => x.Address == "sam@example.org").Name == "Sam Lee", "1.6 groups: expanded on send - members once each, with their names");
            ContactGroups.Expand(p, "\"Old (group)\" <gdead0000@group.invalid>", out err); Ok(err != null && err.Contains("Old"), "1.6 groups: a deleted group is an error, not a silent drop");
            var sug = Contacts.Suggest(p, "hik"); Ok(sug.Count > 0 && sug[0].Group == grp && sug[0].Text == tok, "1.6 groups: suggested while typing (first)");
            Ok(ContactGroups.In(p, "x@example.org, " + tok).Single() == grp, "1.6 groups: shown as a chip");
            ComposeState.Book = p;
            var st = new ComposeState { Account = "g1", To = tok, Subject = "Saturday", Text = "See you there" };
            var msg = st.Build(p.Accounts[0]);
            Ok(msg.To.Mailboxes.Count() == 2 && msg.To.Mailboxes.Any(x => x.Address == "jo@example.org") && !msg.ToString().Contains("group.invalid"), "1.6 groups: the sent message has the members, never the group address");
            bool threw = false; try { new ComposeState { Account = "g1", To = "\"Gone (group)\" <gzz999@group.invalid>" }.Build(p.Accounts[0]); } catch (FormatException) { threw = true; }
            Ok(threw, "1.6 groups: sending to a deleted group stops with a message");
            ComposeState.Book = null;
            // edits and deletes made in Hallow Email go to the address books
            var sam = Contacts.Find(p, "sam@example.org"); sam.Links.Add(new ContactLink { Account = "g1", Book = "b1", RemoteId = "/card/sam.vcf", ETag = "\"1\"" });
            Ok(Contacts.Save(p, sam, "Sam Lee-Park", "sam@example.org", null, false) == null && sam.Dirty && sam.Updated != null, "1.6 contacts: an edit waits to go up");
            var jo = Contacts.Find(p, "jo@example.org"); jo.Links.Add(new ContactLink { Account = "g1", Book = "b1", RemoteId = "/card/jo.vcf" });
            Contacts.Merge(p, sam, jo); Ok(p.ContactDeletes.Any(l => l.RemoteId == "/card/jo.vcf") && sam.Emails.Contains("jo@example.org"), "1.6 contacts: merging deletes the other card there");
            Contacts.Delete(p, sam); Ok(p.ContactDeletes.Any(l => l.RemoteId == "/card/sam.vcf"), "1.6 contacts: deleting deletes it there too");
        }

        static RemoteContact Rc(string name, string mail) { return new RemoteContact { Uid = Guid.NewGuid().ToString(), Name = name, Emails = { mail } }; }
        // ---------------- CardDAV
        static void CardDavTests160()
        {
            var f = new FakeCardDav(); var a = new Account { Id = "cd1", Email = f.User, Preset = "custom", UserName = f.User, ContactsOn = true, CardDavUrl = f.Url }; Secrets.Set("pw:cd1", f.Pass);
            try
            {
                f.Put("sam.vcf", VCard.Write(new RemoteContact { Uid = "sam-1", Name = "Sam Lee", Emails = { "sam@example.org" }, Phone = "+44 7700 900123", Company = "Trail Club" }));
                f.Put("pat.vcf", VCard.Write(Rc("Pat Doe", "pat@example.net")));
                f.Put("plumber.vcf", "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Plumber\r\nTEL:+44 1632 960000\r\nEND:VCARD\r\n");
                var p = new Profile(); p.Fix(); p.Accounts.Add(a);
                Contacts.Learn(p, "sam@example.org", "Sam", true, "2026-12-01T10:00:00");
                var pr = new CardDavProvider(a);
                ContactSync.SyncAccount(p, a, pr, false);
                Ok(p.Books.Count == 1 && p.Books[0].Name == "Contacts" && p.Books[0].Account == "cd1", "1.6 carddav: the address book is found (principal > home > book)");
                var sams = p.Contacts.Where(x => x.Has("sam@example.org")).ToList();
                Ok(sams.Count == 1 && sams[0].Name == "Sam Lee" && sams[0].Phone == "+44 7700 900123" && sams[0].Company == "Trail Club" && sams[0].Sent == 1 && sams[0].Links.Count == 1, "1.6 carddav: merged with the contact learned from mail by address - no duplicate");
                Ok(Contacts.Find(p, "pat@example.net") != null && !p.Contacts.Any(x => x.Name == "Plumber"), "1.6 carddav: new people come in; phone-only cards (nothing to mail) don't");
                // a contact made by hand goes to the chosen address book
                p.NewContactsAccount = "cd1"; var pri = new Contact(); Contacts.Save(p, pri, "Priya Shah", "priya@northwind.example", "Design lead", false);
                ContactSync.SyncAccount(p, a, pr, false);
                Ok(f.Cards.Count == 4 && f.Cards.Values.Any(cv => cv[0].Contains("FN:Priya Shah") && cv[0].Contains("NOTE:Design lead")) && !pri.Dirty && pri.Links.Count == 1, "1.6 carddav: a new contact goes to the address book picked for new contacts");
                var learned = Contacts.Learn(p, "riley@example.org", "Riley", false, "2026-12-02T10:00:00"); ContactSync.SyncAccount(p, a, pr, false);
                Ok(f.Cards.Count == 4, "1.6 carddav: contacts learned from mail stay on this PC");
                // an edit goes up (If-Match)
                var sam = sams[0]; Contacts.Save(p, sam, "Sam Lee-Park", "sam@example.org", null, false); ContactSync.SyncAccount(p, a, pr, false);
                Ok(f.Cards["/card/alex/main/sam.vcf"][0].Contains("FN:Sam Lee-Park") && f.Cards["/card/alex/main/sam.vcf"][0].Contains("TEL") && !sam.Dirty, "1.6 carddav: an edit updates the same card (phone kept)");
                // changed there
                f.Put("pat.vcf", VCard.Write(new RemoteContact { Uid = "pat", Name = "Pat Doe-Smith", Emails = { "pat@example.net" } })); ContactSync.SyncAccount(p, a, pr, false);
                Ok(Contacts.Find(p, "pat@example.net").Name == "Pat Doe-Smith", "1.6 carddav: an edit there comes down");
                // deleted there: a card that only lived there goes
                lock (f.W) { f.Cards.Remove("/card/alex/main/pat.vcf"); f.CTag++; } ContactSync.SyncAccount(p, a, pr, false);
                Ok(Contacts.Find(p, "pat@example.net") == null, "1.6 carddav: deleted there - gone here (it never mailed you)");
                // deleted here
                Contacts.Delete(p, sam); ContactSync.SyncAccount(p, a, pr, false);
                Ok(!f.Cards.ContainsKey("/card/alex/main/sam.vcf") && p.ContactDeletes.Count == 0, "1.6 carddav: deleted here - deleted there");
                // photos only when asked for
                f.Put("kim.vcf", "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Kim\r\nEMAIL:kim@example.net\r\nPHOTO;ENCODING=b;TYPE=PNG:iVBORw0KGgo=\r\nEND:VCARD\r\n");
                ContactSync.SyncAccount(p, a, pr, false); Ok(Contacts.Find(p, "kim@example.net").Photo == null, "1.6 carddav: no photos unless Settings > Contacts says so");
                f.CTag++; ContactSync.SyncAccount(p, a, pr, true); Ok(Contacts.Find(p, "kim@example.net").Photo == "iVBORw0KGgo=", "1.6 carddav: photos when turned on");
                // the sync engine: state, and turning it off keeps the cards
                var cs = new ContactSync(p, new MailSettings(), null) { Factory = x => pr }; cs.RunOnce(); string kind; ContactSync.State(p, "cd1", out kind);
                Ok(kind == "ok", "1.6 carddav: synced state");
                Secrets.Set("pw:cd1", "wrong"); cs.Factory = x => new CardDavProvider(x); cs.RunOnce(); ContactSync.State(p, "cd1", out kind); Ok(kind == "signin", "1.6 carddav: a wrong password asks to sign in again");
                a.ContactsOn = false; cs.RunOnce();
                Ok(p.Books.Count == 0 && Contacts.Find(p, "priya@northwind.example") != null && Contacts.Find(p, "priya@northwind.example").Links.Count == 0, "1.6 carddav: turned off - the links go, the cards stay");
            }
            finally { f.W.Stop(); Secrets.Set("pw:cd1", null); }
        }

        // ---------------- Google People and Graph contacts
        static void PeopleTests160()
        {
            var g = new FakePeople(); var m = new FakeGraphMisc(); var k1 = GooglePeopleProvider.ApiOverride; var k2 = GraphContactsProvider.ApiOverride; GooglePeopleProvider.ApiOverride = g.Url; GraphContactsProvider.ApiOverride = m.Url;
            try
            {
                var ga = new Account { Id = "pg1", Email = "alex@gmail.example", Auth = OAuth.Google.Id, ContactsOn = true };
                var p = new Profile(); p.Fix(); p.Accounts.Add(ga);
                Contacts.Learn(p, "sam@example.org", "Sam", true, "2026-12-01T10:00:00");
                g.Add("Sam Lee", "Sam@Example.org"); g.Add("Jordan Blake", "jordan@example.com");
                var pr = new GooglePeopleProvider(ga, () => g.Token); ContactSync.SyncAccount(p, ga, pr, false);
                Ok(p.Contacts.Count(x => x.Has("sam@example.org")) == 1 && Contacts.Find(p, "sam@example.org").Name == "Sam Lee" && Contacts.Find(p, "jordan@example.com") != null, "1.6 google contacts: pulled and merged by address");
                p.NewContactsAccount = "pg1"; Contacts.Save(p, new Contact(), "Priya Shah", "priya@northwind.example", null, false); ContactSync.SyncAccount(p, ga, pr, false);
                Ok(g.People.Any(x => ((System.Collections.IEnumerable)x["names"]).Cast<Dictionary<string, object>>().Any(n => (string)n["displayName"] == "Priya Shah")), "1.6 google contacts: createContact");
                var sam = Contacts.Find(p, "sam@example.org"); Contacts.Save(p, sam, "Sam Lee (hiking)", "sam@example.org", null, false); ContactSync.SyncAccount(p, ga, pr, false);
                Ok(g.People.Any(x => ((System.Collections.IEnumerable)x["names"]).Cast<Dictionary<string, object>>().Any(n => (string)n["displayName"] == "Sam Lee (hiking)")) && !sam.Dirty, "1.6 google contacts: updateContact with the etag");
                // a stale etag is a conflict, not a crash: theirs comes down next time
                sam.Links[0].ETag = "%stale"; Contacts.Save(p, sam, "Sam (stale)", "sam@example.org", null, false);
                ContactSync.Push(p, ga, pr, p.Books[0]); Ok(sam.Dirty, "1.6 google contacts: a stale etag waits (no overwrite)");
                // Graph
                var ma = new Account { Id = "pm1", Email = "alex@contoso.example", Auth = OAuth.Microsoft.Id, ContactsOn = true }; p.Accounts.Add(ma);
                m.AddContact("Dana White", "dana@contoso.example");
                var mp = new GraphContactsProvider(ma, () => m.Token); ContactSync.SyncAccount(p, ma, mp, false);
                Ok(Contacts.Find(p, "dana@contoso.example") != null && p.Books.Any(b => b.Account == "pm1"), "1.6 outlook contacts: pulled");
                var dana = Contacts.Find(p, "dana@contoso.example"); Contacts.Delete(p, dana); ContactSync.SyncAccount(p, ma, mp, false);
                Ok(m.Contacts.Count == 0, "1.6 outlook contacts: deleted there too");
            }
            finally { g.W.Stop(); m.W.Stop(); GooglePeopleProvider.ApiOverride = k1; GraphContactsProvider.ApiOverride = k2; }
        }

        // ---------------- automatic replies: Graph and Gmail
        static void AutoReplyTests160()
        {
            var f = new FakeGraphMisc(); var k1 = GraphAutoReply.ApiOverride; var k2 = GmailAutoReply.ApiOverride; GraphAutoReply.ApiOverride = f.Url; GmailAutoReply.ApiOverride = f.Url;
            var now = new DateTime(2026, 12, 9, 10, 0, 0); Cal.Clock = () => now;
            try
            {
                var ma = new Account { Id = "ar1", Email = "alex@contoso.example", Auth = OAuth.Microsoft.Id };
                var g = new GraphAutoReply(ma, () => "feature-access-1");
                var r = new AutoReply { On = true, Start = "2026-12-20T08:00:00", End = "2026-12-28T08:00:00", Inside = "I'm away until the 28th.", Outside = "Away - back on the 28th.", Audience = "contacts" };
                Ok(g.Set(r) == null && f.LastPatch.Contains("\"status\":\"scheduled\"") && f.LastPatch.Contains("contactsOnly") && f.LastPatch.Contains("scheduledStartDateTime") && f.LastPatch.Contains("away until the 28th"), "1.6 auto reply (Graph): PATCH automaticRepliesSetting (scheduled, contacts only)");
                var back = g.Get(); Ok(back.On && back.Start == r.Start && back.End == r.End && back.Audience == "contacts" && back.Inside == r.Inside && back.Outside == r.Outside, "1.6 auto reply (Graph): read back the same");
                r.On = false; g.Set(r); Ok(f.LastPatch.Contains("\"status\":\"disabled\"") && !g.Get().On, "1.6 auto reply (Graph): turned off");
                r.On = true; r.Start = null; r.End = null; g.Set(r); Ok(f.LastPatch.Contains("alwaysEnabled"), "1.6 auto reply (Graph): on until turned off");
                var ga = new Account { Id = "ar2", Email = "alex@gmail.example", Auth = OAuth.Google.Id };
                var gm = new GmailAutoReply(ga, () => "feature-access-1");
                var v = new AutoReply { On = true, Start = "2026-12-20T08:00:00", End = "2026-12-28T08:00:00", Subject = "Away", Inside = "Back on the 28th.", Audience = "contacts" };
                Ok(gm.Set(v) == null && f.LastPut.Contains("\"enableAutoReply\":true") && f.LastPut.Contains("\"restrictToContacts\":true") && f.LastPut.Contains("startTime"), "1.6 auto reply (Gmail): PUT settings/vacation");
                var vb = gm.Get(); Ok(vb.On && vb.Start == v.Start && vb.End == v.End && vb.Subject == "Away" && vb.Inside == "Back on the 28th." && vb.Audience == "contacts", "1.6 auto reply (Gmail): read back the same");
                f.Token = "old"; bool auth = false; try { gm.Get(); } catch (CalAuthException) { auth = true; } Ok(auth, "1.6 auto reply: a refused token asks to allow access again"); f.Token = "feature-access-1";
                // where it isn't possible
                Ok(AutoReplyProvider.NotHere(new Account { Preset = "icloud", Auth = "password" }).Contains("icloud.com") && AutoReplyProvider.NotHere(new Account { Preset = "yahoo", Auth = "password" }).Contains("Yahoo") && AutoReplyProvider.NotHere(new Account { Preset = "gmail", Auth = "password" }).Contains("Sign in with Google") && AutoReplyProvider.NotHere(new Account { Preset = "custom", Auth = "password" }) == null && AutoReplyProvider.NotHere(ga) == null, "1.6 auto reply: providers that can't explain why (iCloud, Yahoo, app-password Gmail); others try Sieve");
                // the app's side: saved, the banner's "on" check, status
                var p = new Profile(); p.Fix(); p.Accounts.Add(ma); var c = Snap160(p, new MailStore(Path.Combine(Out, "unused160c")) { Memory = true });
                var keepF = AutoReplies.Factory; AutoReplies.Factory = x => g;
                try
                {
                    var on = new AutoReply { On = true, Start = "2026-12-09T08:00:00", End = "2026-12-12T08:00:00", Inside = "Out until Saturday." };
                    Ok(AutoReplies.Save(c, ma, on) == null && AutoReplies.Of(p, "ar1").Synced != null && AutoReplies.Active(p, now).Count == 1, "1.6 auto reply: saved and on now (the banner shows)");
                    Ok(AutoReplies.Active(p, new DateTime(2026, 12, 13)).Count == 0 && AutoReplies.Active(p, new DateTime(2026, 12, 8)).Count == 0, "1.6 auto reply: not on outside its dates");
                    Ok((bool)c.StatusData(true)["autoReplyOn"], "1.6 status: autoReplyOn");
                    AutoReplies.Factory = x => { throw new System.Net.WebException("offline"); };
                    var e2 = AutoReplies.Save(c, ma, new AutoReply { On = false }); Ok(e2 != null && AutoReplies.Of(p, "ar1").On, "1.6 auto reply: a failed save says so and changes nothing");
                }
                finally { AutoReplies.Factory = keepF; }
            }
            finally { f.W.Stop(); GraphAutoReply.ApiOverride = k1; GmailAutoReply.ApiOverride = k2; }
        }

        // ---------------- ManageSieve: our block in and out, your own script untouched
        static void SieveTests160()
        {
            var f = new FakeSieve(); var now = new DateTime(2026, 12, 9, 10, 0, 0); Cal.Clock = () => now;
            var a = new Account { Id = "sv1", Email = "alex@example.test", UserName = f.User, Auth = "password", Preset = "custom", ImapHost = "127.0.0.1", SievePort = f.Port };
            var mine = "require [\"fileinto\"];\r\n# my own rule\r\nif header :contains \"subject\" \"[ci]\" {\r\n    fileinto \"Builds\";\r\n}\r\n";
            lock (f.Scripts) f.Scripts["roundcube"] = mine; f.Active = "roundcube";
            try
            {
                var pr = new SieveAutoReply(a, f.Pass);
                ManageSieve.AllowPlainForTests = false; string err = null; try { err = pr.Set(new AutoReply { On = true, Inside = "Away" }); } catch (Exception e) { err = e.Message; }
                Ok(err != null && err.Contains("encryption") && f.Scripts["roundcube"] == mine, "1.6 sieve: no STARTTLS = no password sent (refused)");
                ManageSieve.AllowPlainForTests = true;
                var r = new AutoReply { On = true, Start = "2026-12-20T08:00:00", End = "2026-12-28T08:00:00", Subject = "Away", Inside = "I'm away until the 28th - \"urgent\" things to Sam." };
                Ok(pr.Set(r) == null, "1.6 sieve: set");
                var now1 = f.Scripts["roundcube"];
                Ok(f.Active == "roundcube" && f.Scripts.Count == 1, "1.6 sieve: written into your active script (no second script)");
                Ok(now1.StartsWith("# BEGIN Hallow Email (requires)\nrequire [\"vacation\", \"date\", \"relational\"];") && now1.Contains("fileinto \"Builds\";") && now1.Contains("vacation :days 1 :subject \"Away\" :addresses [\"alex@example.test\"]") && now1.Contains("currentdate :value \"ge\" \"iso8601\" \"2026-12-20T08:00:00\""), "1.6 sieve: requires first, your rule kept, the vacation rule with its dates");
                var got = pr.Get(); Ok(got.On && got.Start == r.Start && got.End == r.End && got.Subject == "Away" && got.Inside == r.Inside, "1.6 sieve: read back the same (quotes escaped)");
                pr.Set(new AutoReply { On = false });
                Ok(f.Scripts["roundcube"].Replace("\r\n", "\n") == mine.Replace("\r\n", "\n"), "1.6 sieve: turned off - your script is exactly as it was");
                // no script yet: ours, activated
                lock (f.Scripts) f.Scripts.Clear(); f.Active = null;
                Ok(pr.Set(new AutoReply { On = false }) == null && f.Scripts.Count == 0, "1.6 sieve: off with nothing there changes nothing");
                pr.Set(new AutoReply { On = true, Inside = "Away" }); Ok(f.Active == SieveScript.ScriptName && f.Scripts[SieveScript.ScriptName].Contains("vacation"), "1.6 sieve: no script yet - one is made and activated");
                f.NoVacation = true; var nv = pr.Set(new AutoReply { On = true, Inside = "Away" }); Ok(nv != null && nv.Contains("vacation"), "1.6 sieve: a server without the vacation extension says so"); f.NoVacation = false;
                var bad = new SieveAutoReply(a, "wrong"); bool auth = false; try { bad.Get(); } catch (CalAuthException) { auth = true; } Ok(auth, "1.6 sieve: a wrong password says so");
                var none = new SieveAutoReply(new Account { Id = "sv2", Email = "x@example.test", ImapHost = "127.0.0.1", SievePort = 1 }, "x"); string ne = null; try { none.Get(); } catch (Exception e) { ne = e.Message; }
                Ok(ne != null && ne.Contains("No Sieve server"), "1.6 sieve: no server on 4190 explains it can't be set from here");
            }
            finally { f.Stop(); ManageSieve.AllowPlainForTests = false; }
        }

        // ---------------- read receipts (RFC 8098)
        static void ReceiptTests160()
        {
            var p = new Profile(); p.Fix(); var acc = new Account { Id = "rr1", Email = "alex@example.test", Name = "Alex" }; p.Accounts.Add(acc);
            Contacts.Learn(p, "sam@example.org", "Sam Lee", true, "2026-12-01T10:00:00");
            var c = Snap160(p, new MailStore(Path.Combine(Out, "unused160d")) { Memory = true }); var keep = c.S.ReadReceipts;
            try
            {
                Eq("ask", new MailSettings().ReadReceipts, "1.6 receipts: Ask is the default");
                Func<string, Action<MailItem>, MailItem> mk = (id, f) => { var m = new MailItem { Account = "rr1", Folder = "INBOX", UidValidity = 1, Uid = 1, MessageId = id, Subject = "Minutes", FromName = "Sam Lee", FromAddr = "sam@example.org", Dnt = "sam@example.org", Category = "people", Date = "2026-12-08T09:00:00" }; if (f != null) f(m); return m; };
                c.S.ReadReceipts = "ask"; Eq("ask", Receipts.Plan(c, mk("m1", null)), "1.6 receipts: asked about (a bar)");
                c.S.ReadReceipts = "always"; Eq("auto", Receipts.Plan(c, mk("m2", null)), "1.6 receipts: Always - someone you've written to gets one");
                Eq("ask", Receipts.Plan(c, mk("m3", m => m.ListUnsubscribe = "<mailto:leave@example.org>")), "1.6 receipts: Always - never by itself to a newsletter");
                Eq("ask", Receipts.Plan(c, mk("m4", m => { m.FromAddr = "stranger@example.net"; m.Dnt = "stranger@example.net"; })), "1.6 receipts: Always - never by itself to someone unknown");
                Eq("ask", Receipts.Plan(c, mk("m5", m => m.Dnt = "tracking@example.net")), "1.6 receipts: Always - never by itself to another address");
                Eq("ask", Receipts.Plan(c, mk("m6", m => m.AutoSubmitted = "auto-generated")), "1.6 receipts: Always - never by itself to automatic mail");
                c.S.ReadReceipts = "never"; Ok(Receipts.Plan(c, mk("m7", null)) == null, "1.6 receipts: Never");
                c.S.ReadReceipts = "ask"; Ok(Receipts.Plan(c, mk("m8", m => m.Dnt = null)) == null && Receipts.Plan(c, mk("m9", m => { m.FromAddr = "alex@example.test"; m.Dnt = "alex@example.test"; })) == null, "1.6 receipts: nothing asked / my own mail - nothing shown");
                var mm = mk("mdn-1@example.org", null); var msg = Receipts.Build(acc, mm, true); var txt = msg.ToString();
                Ok(msg.Body.ContentType.MimeType == "multipart/report" && msg.Body.ContentType.Parameters["report-type"] == "disposition-notification" && txt.Contains("Content-Type: message/disposition-notification"), "1.6 receipts: an RFC 8098 MDN (multipart/report)");
                Ok(txt.Contains("Original-Message-ID: <mdn-1@example.org>") && txt.Contains("Disposition: manual-action/MDN-sent-manually; displayed") && txt.Contains("Final-Recipient: rfc822;alex@example.test") && msg.To.Mailboxes.Single().Address == "sam@example.org" && msg.Subject == "Read: Minutes" && msg.InReplyTo == "mdn-1@example.org", "1.6 receipts: says which message, that it was displayed, to whom");
                Ok(Receipts.Build(acc, mm, false).ToString().Contains("automatic-action/MDN-sent-automatically") && msg.Headers["Auto-Submitted"] == "auto-replied", "1.6 receipts: automatic ones say so; marked Auto-Submitted");
                int before = p.Outbox.Count; Ok(Receipts.Send(c, mm, true) == null && p.Outbox.Count == before + 1 && Receipts.Answer(p, mm) == "sent", "1.6 receipts: Send queues it (once)");
                Ok(Receipts.Plan(c, mm) == null, "1.6 receipts: not asked again");
                var m2 = mk("mdn-2@example.org", null); Receipts.Decline(c, m2); Ok(Receipts.Answer(p, m2) == "declined" && Receipts.Plan(c, m2) == null && p.Outbox.Count == before + 1, "1.6 receipts: Don't send is remembered, nothing goes");
                // writing: ask for one
                var st = new ComposeState { Account = "rr1", To = "sam@example.org", Subject = "Contract", Text = "Signed copy attached.", ReadReceipt = true };
                var sent = st.Build(acc); Ok(sent.Headers["Disposition-Notification-To"] != null && sent.Headers["Disposition-Notification-To"].Contains("alex@example.test"), "1.6 receipts: \"Ask for a read receipt\" adds Disposition-Notification-To");
                Ok(ComposeState.FromMime("rr1", sent).ReadReceipt && !ComposeState.FromMime("rr1", new ComposeState { Account = "rr1", To = "x@example.org", Text = "x" }.Build(acc)).ReadReceipt, "1.6 receipts: kept in a saved draft");
                // reading the header from mail
                var raw = new MimeMessage(); raw.From.Add(new MailboxAddress("Sam Lee", "sam@example.org")); raw.To.Add(MailboxAddress.Parse("alex@example.test")); raw.Subject = "Please confirm"; raw.Headers.Add("Disposition-Notification-To", "Sam Lee <Sam@Example.org>");
                var it = Parse.Item("rr1", new FolderInfo { Name = "INBOX", Role = "inbox" }, new UniqueId(1, 9), MessageFlags.None, raw.Headers, 100, null);
                Eq("sam@example.org", it.Dnt, "1.6 receipts: Disposition-Notification-To read from the headers");
            }
            finally { c.S.ReadReceipts = keep; }
        }

        static byte[] Png160(int w, int h)
        {
            var px = new byte[w * h * 4]; for (int i = 0; i < px.Length; i += 4) { px[i] = 0x40; px[i + 1] = 0x90; px[i + 2] = 0xE0; px[i + 3] = 0xFF; }
            var bs = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4); var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bs));
            using (var ms = new MemoryStream()) { enc.Save(ms); return ms.ToArray(); }
        }
        // ---------------- writing: dictionary, pictures, tables, mention links
        static void WritingTests160()
        {
            try { if (File.Exists(Spelling.LexPath)) File.Delete(Spelling.LexPath); } catch { }
            Ok(Spelling.Add("Hallowmail") && Spelling.Add("Hallowmail") && Spelling.Words().Count(w => w == "Hallowmail") == 1, "1.6 spelling: Add to dictionary (once)");
            Ok(Spelling.LexPath.StartsWith(MailSettings.Dir) && File.Exists(Spelling.LexPath) && !Spelling.Add("two words") && !Spelling.Add(""), "1.6 spelling: custom.lex in the data folder; only single words");
            // a picture in the text: a cid: part of multipart/related, kept in drafts
            var png = Png160(40, 30); var cid = "img1.ab12@hallow";
            var st = new ComposeState { Account = "w1", To = "sam@example.org", Subject = "The view", Rich = true, Html = "<p>Look at this:</p><p><img src=\"cid:" + cid + "\" width=\"120\" alt=\"\"></p>", Text = "Look at this:" };
            st.Images.Add(new[] { cid, "view.png", Convert.ToBase64String(png) }); st.Images.Add(new[] { "unused@hallow", "gone.png", Convert.ToBase64String(png) });
            var acc = new Account { Id = "w1", Email = "alex@example.test", Name = "Alex" };
            var msg = st.Build(acc);
            var part = msg.BodyParts.OfType<MimePart>().FirstOrDefault(x => x.ContentId == cid);
            Ok(part != null && part.ContentType.MediaType == "image" && !part.IsAttachment && msg.ToString().Contains("multipart/related") && !msg.BodyParts.OfType<MimePart>().Any(x => x.ContentId == "unused@hallow"), "1.6 pictures: sent inline (cid:) in multipart/related; a removed picture isn't sent");
            var again = ComposeState.FromMime("w1", msg); Ok(again.Images.Count == 1 && again.Images[0][0] == cid && again.MessageId == msg.MessageId, "1.6 pictures: a saved draft keeps its pictures and Message-ID");
            var msg2 = again.Build(acc); Ok(msg2.MessageId == msg.MessageId, "1.6 drafts: every save keeps the same Message-ID");
            var doc = ComposeWindow.HtmlToDoc(st.Html, id => id == cid ? png : null);
            var ui = doc.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<InlineUIContainer>().FirstOrDefault();
            var img = ui == null ? null : ui.Child as System.Windows.Controls.Image;
            Ok(img != null && Math.Abs(img.Width - 120) < 0.5 && (string)img.Tag == cid, "1.6 pictures: shown in the editor at its size");
            var html = ComposeWindow.DocToHtml(doc); Ok(html.Contains("<img src=\"cid:" + cid + "\" width=\"120\""), "1.6 pictures: written back with its size (resize kept)");
            // a table
            var tdoc = ComposeWindow.HtmlToDoc("<p>Plan:</p><table><tr><th>Day</th><th>Where</th></tr><tr><td>Sat</td><td>Lake &amp; hills</td></tr></table><p>After</p>");
            var table = tdoc.Blocks.OfType<Table>().FirstOrDefault();
            Ok(table != null && table.RowGroups[0].Rows.Count == 2 && table.RowGroups[0].Rows[1].Cells.Count == 2 && tdoc.Blocks.LastBlock is Paragraph, "1.6 tables: read into the editor (2 x 2)");
            var th = ComposeWindow.DocToHtml(tdoc);
            Ok(th.Contains("<table") && th.Contains("Lake &amp; hills") && th.IndexOf("<td", StringComparison.Ordinal) > 0 && th.Contains("<b>Day</b>") && th.IndexOf("After", StringComparison.Ordinal) > th.IndexOf("</table>", StringComparison.Ordinal), "1.6 tables: written back as an HTML table");
            // an @mention is a bold mailto link
            var mdoc = ComposeWindow.HtmlToDoc("<p>Thanks <a href=\"mailto:sam@example.org\"><b>@Sam Lee</b></a>!</p>");
            var mh = ComposeWindow.DocToHtml(mdoc); Ok(mh.Contains("<a href=\"mailto:sam@example.org\">") && mh.Contains("@Sam Lee") && mh.Contains("<b>"), "1.6 mentions: a bold mailto link that survives a draft");
        }

        // ---------------- settings, pages, permissions, saved searches, Quick Steps (no server)
        static void SettingsTests160()
        {
            var s = new MailSettings();
            Ok(s.ReadingPane == "right" && s.Density == "comfortable" && s.Conversations && s.SpellCheck && s.ReadReceipts == "ask" && s.ReplyNotes && !s.ContactPhotos, "1.6 settings: safe defaults (pane right, comfortable, conversations on, spell check on, receipts Ask, photos off)");
            var old = Json.Read<MailSettings>(Encoding.UTF8.GetBytes("{\"UndoSeconds\":5}"));
            Ok(old.ReadingPane == "right" && old.Density == "comfortable" && old.Conversations && old.ReadReceipts == "ask" && old.UndoSeconds == 5, "1.6 settings: a 1.5 settings file gets the same defaults");
            var acc = new Account(); Ok(!acc.TasksOn && !acc.ContactsOn && acc.SievePort == 0, "1.6 accounts: tasks / contacts sync off until turned on");
            var p = new Profile(); p.Fix(); p.Searches = null; p.QuickSteps = null; p.Groups = null; p.Books = null; p.AutoReplies = null; p.Receipts = null; p.ContactDeletes = null; p.Fix();
            Ok(p.Searches != null && p.QuickSteps != null && p.Groups != null && p.Books != null && p.AutoReplies != null && p.Receipts != null && p.ContactDeletes != null, "1.6 profile: new lists are never null after an older profile loads");
            Ok(MainWindow.PageId("todo") == "tasks" && MainWindow.PageId("Tasks") == "tasks" && MainWindow.PageId("search:ab12") == "search:ab12" && MainWindow.Pages.Any(x => x[0] == "tasks") && MainWindow.PageId("calendar") == "calendar", "1.6 pages: Tasks (and \"todo\"), saved searches; the old pages still work");
            // permissions: asked for one by one, only when turned on
            Eq("https://www.googleapis.com/auth/tasks", TaskAuth.Auth.Google.Scope, "1.6 permissions: tasks (Google)");
            Eq("https://graph.microsoft.com/Tasks.ReadWrite offline_access", TaskAuth.Auth.Microsoft.Scope, "1.6 permissions: tasks (Microsoft)");
            Eq("https://www.googleapis.com/auth/contacts", ContactAuth.Auth.Google.Scope, "1.6 permissions: contacts (Google)");
            Eq("https://graph.microsoft.com/Contacts.ReadWrite offline_access", ContactAuth.Auth.Microsoft.Scope, "1.6 permissions: contacts (Microsoft)");
            Eq("https://www.googleapis.com/auth/gmail.settings.basic", AutoReplyAuth.Auth.Google.Scope, "1.6 permissions: automatic replies (Google)");
            Eq("https://graph.microsoft.com/MailboxSettings.ReadWrite offline_access", AutoReplyAuth.Auth.Microsoft.Scope, "1.6 permissions: automatic replies (Microsoft)");
            Ok(!OAuth.Google.Scope.Contains("tasks") && !OAuth.Google.Scope.Contains("contacts") && !OAuth.Microsoft.Scope.Contains("Tasks") && !OAuth.Microsoft.Scope.Contains("Contacts") && !OAuth.Microsoft.Scope.Contains("MailboxSettings"), "1.6 permissions: signing in for mail asks for none of them");
            var ga = new Account { Id = "perm1", Auth = OAuth.Google.Id }; var pa = new Account { Id = "perm2", Auth = "password" };
            Ok(!TaskAuth.Auth.Granted(ga) && TaskAuth.Auth.Granted(pa) && TaskAuth.Auth.For(pa) == null, "1.6 permissions: a Google account has to allow tasks first; app-password accounts don't");
            Secrets.Set("trt:perm1", "rt"); Secrets.Set("pct:perm1", "rt"); Ok(TaskAuth.Auth.Granted(ga) && ContactAuth.Auth.Granted(ga), "1.6 permissions: allowed");
            Secrets.RemoveAccount("perm1"); Ok(!TaskAuth.Auth.Granted(ga) && !ContactAuth.Auth.Granted(ga), "1.6 permissions: removing the account forgets them");
            // saved searches
            var store = Store150("search160", "ss1"); p.Accounts.Add(new Account { Id = "ss1", Email = "alex@example.test" });
            var when = new DateTime(2026, 12, 8, 9, 0, 0);
            Put150(store, "ss1", "INBOX", "Shop", "orders@shop.example", "Invoice 1001", "i1@shop.example", when, i => i.Seen = false);
            Put150(store, "ss1", "Archive", "Shop", "orders@shop.example", "Invoice 1000", "i0@shop.example", when.AddDays(-30));
            Put150(store, "ss1", "Trash", "Shop", "orders@shop.example", "Invoice 999", "i9@shop.example", when.AddDays(-60), i => i.Seen = false);
            Put150(store, "ss1", "INBOX", "Sam", "sam@example.org", "Lunch", "l1@example.org", when);
            var ss = SavedSearches.Add(p, "Invoices", "subject:invoice");
            var found = SavedSearches.Run(p, store, ss);
            Ok(found.Count == 2 && !found.Any(i => i.Folder == "Trash") && SavedSearches.Unread(p, store, ss) == 1, "1.6 saved searches: every folder but Trash / Junk / Drafts, with an unread count");
            Ok(MainWindow.SearchOf(p, "search:" + ss.Id) == ss && MainWindow.SearchOf(p, "search:nope") == null && MainWindow.SearchOf(p, "inbox") == null, "1.6 saved searches: a page per search");
            // Quick Steps
            var q = new Profile(); q.Fix(); QuickSteps.Seed(q); QuickSteps.Seed(q);
            Ok(q.QuickSteps.Count == 3 && q.QuickSteps.Select(x => x.Name).SequenceEqual(new[] { "Reply and archive", "Move to Receipts and mark read", "To my manager..." }), "1.6 quick steps: the three starters, once");
            Ok(QuickSteps.Usable(q).Count == 2 && q.QuickSteps[2].NeedsSetup && !q.QuickSteps[2].Usable, "1.6 quick steps: \"To my manager...\" waits until it has an address");
            Ok(QuickSteps.Describe(q.QuickSteps[1]) == "Mark as read, then Move to folder Receipts" && QuickSteps.Describe(q.QuickSteps[2]).Contains("not set yet"), "1.6 quick steps: described in words");
            q.QuickSteps[2].Actions[0].Arg = "dana@contoso.example"; Ok(QuickSteps.Usable(q).Count == 3, "1.6 quick steps: set up = usable");
            var c = Snap160(q, store); var m = store.All().First(i => i.Subject == "Lunch");
            Ok(QuickSteps.Run(c, new QuickStep { Name = "Off one", Off = true, Actions = { new QuickAction { Kind = "read" } } }, m, null).Contains("is off"), "1.6 quick steps: a switched-off one says so");
        }

        // ---------------- against the IMAP stand-in: Quick Steps, drafts saved with their new UID, the read receipt header
        static void ImapTests160()
        {
            var imap = new FakeImap(); var smtp = new FakeSmtp(); var dir = Path.Combine(Out, "imap160"); Directory.CreateDirectory(dir);
            var me = "alex@example.test";
            imap.Add("INBOX", Mail("Northwind Shop", "orders@shop.example", me, "Your receipt 4471", "Thanks for your order.", null, null, "rc-4471@shop.example"));
            imap.Add("INBOX", Mail("Sam Lee", "sam@example.org", me, "Lunch on Friday?", "Are you free?", null, null, "lunch-160@example.org"));
            imap.Add("INBOX", Mail("Gas Co", "bills@gas.example", me, "Your December bill", "Amount due: 41.20", null, null, "bill-12@gas.example"));
            imap.Add("INBOX", Mail("Jo Park", "jo@example.org", me, "Minutes - please confirm", "Attached.", m => m.Headers.Add("Disposition-Notification-To", "jo@example.org"), null, "min-1@example.org"));
            var p = new Profile(); p.Fix(); var S = new MailSettings();
            var acc = new Account { Id = "t16", Email = me, Name = "Alex", Label = "Test", Preset = "custom", ImapHost = "127.0.0.1", ImapPort = imap.Port, ImapSecurity = "none", SmtpHost = "127.0.0.1", SmtpPort = smtp.Port, SmtpSecurity = "none", SendAs = new List<string>() };
            p.Accounts.Add(acc); Secrets.Set("pw:t16", imap.Pass);
            var store = new MailStore(Path.Combine(dir, "cache")); var E = new Engine(p, S, store);
            var keepHook = QuickSteps.ComposeHook; var s = new TaskStore(null); TaskStore.Current = s;
            try
            {
                E.Start(); var w = E.W("t16");
                Ok(Until(() => w.State == "idle" && store.Items("t16").Count >= 4, 15000), "1.6 imap: synced");
                var c = Snap160(p, store); typeof(Controller).GetField("E").SetValue(c, E);
                QuickSteps.Seed(p); var opened = new List<ComposeState>(); QuickSteps.ComposeHook = st => opened.Add(st);
                Func<string, MailItem> item = subj => store.Items("t16").FirstOrDefault(i => i.Subject == subj);
                Eq("jo@example.org", item("Minutes - please confirm").Dnt, "1.6 imap: the read receipt request is seen");
                // Move to Receipts and mark read
                Ok(QuickSteps.Run(c, p.QuickSteps.First(x => x.Id == "qs-receipts"), item("Your receipt 4471"), null) == null, "1.6 quick steps: Move to Receipts and mark read - ran");
                Ok(Until(() => { var fm = imap.Find("Receipts", "Your receipt 4471"); return fm != null && fm.Flags.Contains("\\Seen") && imap.Find("INBOX", "Your receipt 4471") == null; }, 10000), "1.6 quick steps: marked read first, then moved (on the server)");
                // Reply and archive
                Ok(QuickSteps.Run(c, p.QuickSteps.First(x => x.Id == "qs-reply-archive"), item("Lunch on Friday?"), null) == null && opened.Count == 1 && opened[0].To.Contains("sam@example.org") && opened[0].Subject == "Re: Lunch on Friday?", "1.6 quick steps: Reply and archive opens the reply");
                Ok(Until(() => imap.Find("Archive", "Lunch on Friday?") != null && imap.Find("INBOX", "Lunch on Friday?") == null, 10000), "1.6 quick steps: and archives");
                // a step of your own: a task, a label, then a folder that doesn't exist yet
                var mineQ = new QuickStep { Id = "q4", Name = "Bills", Actions = { new QuickAction { Kind = "move", Arg = "Bills" }, new QuickAction { Kind = "task", Arg = "tomorrow" }, new QuickAction { Kind = "star" } } };
                var bill = item("Your December bill");
                Ok(QuickSteps.Run(c, mineQ, bill, null) == null && s.ForMail("bill-12@gas.example") != null, "1.6 quick steps: Make a task");
                Ok(Until(() => { var fm = imap.Find("Bills", "Your December bill"); return fm != null && fm.Flags.Contains("\\Flagged"); }, 10000), "1.6 quick steps: starred, then moved to a folder made for it on the server");
                // forward to my manager
                p.QuickSteps.First(x => x.Id == "qs-manager").Actions[0].Arg = "dana@contoso.example";
                QuickSteps.Run(c, p.QuickSteps.First(x => x.Id == "qs-manager"), item("Minutes - please confirm"), null);
                Ok(opened.Count == 2 && opened[1].To == "dana@contoso.example" && opened[1].Subject.StartsWith("Fwd:"), "1.6 quick steps: To my manager forwards to the address you set");
                // drafts: each save replaces the last copy (autosave)
                var st1 = new ComposeState { Account = "t16", To = "sam@example.org", Subject = "Draft one", Text = "First words" };
                uint u1; Ok(E.SaveDraft("t16", st1.Build(acc), 0, out u1) == null && u1 > 0 && imap.Count("Drafts") == 1, "1.6 drafts: saved, with its new UID");
                st1.Text = "First words and more"; uint u2; E.SaveDraft("t16", st1.Build(acc), u1, out u2);
                Ok(u2 > 0 && u2 != u1 && imap.Count("Drafts") == 1 && imap.Find("Drafts", "Draft one") != null && Encoding.UTF8.GetString(imap.Find("Drafts", "Draft one").Raw).Contains("and more"), "1.6 drafts: the next save replaces it (one copy, the newest)");
                Ok((int)c.StatusData(true)["tasksDue"] >= 0, "1.6 status: tasksDue");
            }
            finally { QuickSteps.ComposeHook = keepHook; E.StopAll(); imap.Stop(); smtp.Stop(); Secrets.RemoveAccount("t16"); }
        }
    }
}
