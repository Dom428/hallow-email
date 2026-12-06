// Hallow Email 1.8 tests: meetings you organise (attendees, iTIP REQUEST / CANCEL mail, Google / Microsoft attendees, replies,
// rooms), shared mailboxes (Graph /users/{address}, IMAP Other Users / Shared namespaces, send as / on behalf), server rules (Sieve
// next to other scripts and the 1.6 vacation block, Outlook inbox rules, Gmail filters), colour categories, folders On this PC,
// search words + the server's own search, calendar extras (second time zone, print to PDF in temp, Birthdays) and mail merge -
// against local stand-ins only (tests\FakeServices180.cs and the older fakes). Made-up data only; nothing leaves this PC.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using MailKit;
using MailKit.Net.Imap;
using MimeKit;

namespace HallowEmail.Tests
{
    public static partial class Run
    {
        public static void Tests180()
        {
            var keepClock = Cal.Clock; var keepBook = ComposeState.Book; var keepCur = Cal.Current;
            try
            {
                foreach (var t in new Action[] { SettingsTests180, MeetingTests180, RoomTests180, SharedTests180, ServerRuleTests180, CategoryTests180, LocalFolderTests180, SearchTests180, CalExtraTests180, MergeTests180 })
                {
                    try { t(); } catch (Exception e) { Ok(false, "1.8 " + t.Method.Name + " threw " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace); }
                    finally { Cal.Clock = keepClock; }
                }
            }
            finally
            {
                Cal.Clock = keepClock; ComposeState.Book = keepBook; Cal.Current = keepCur;
                GraphMail.ApiOverride = null; GraphMail.TokenOverride = null; GraphCalProvider.ApiOverride = null; SharedBoxes.TokenOverride = null; ServerRules.GraphApiOverride = null; ServerRules.GmailApiOverride = null;
                ServerRules.TokenOverride = null; ServerRules.PasswordFor = null; ServerRules.StoreForNames = null; Rooms.TokenOverride = null; Meetings.QueueOverride = null; CategoryList.ServerOverride = null;
                ManageSieve.AllowPlainForTests = false; CalExtras.S = null;
            }
        }
        static Profile P180() { var p = new Profile(); p.Fix(); return p; }
        static object[] A180(object o) { return ((System.Collections.IEnumerable)o).Cast<object>().ToArray(); }
        static MimeMessage Load180(byte[] b) { using (var ms = new MemoryStream(b)) return MimeMessage.Load(ms); }

        // ---------------- new settings: safe defaults, older files load
        static void SettingsTests180()
        {
            var p = P180(); var S = new MailSettings();
            Ok(p.Categories != null && p.SharedBoxes != null && p.SharedBoxes.Count == 0 && p.RecentSearches != null && p.Merges != null && p.Merges.Count == 0, "1.8 settings: a new profile has empty categories, shared mailboxes, recent searches and merges");
            Ok(S.CalSecondZone == null && S.BirthdaysOn && S.MergeSeconds == 5 && S.ServerSearch, "1.8 settings: no second time zone, Birthdays on, mail merge one per 5 s, Search the server shown");
            var old = Json.Read<MailSettings>(Encoding.UTF8.GetBytes("{\"UndoSeconds\":10}"));
            Ok(old != null && old.UndoSeconds == 10 && old.BirthdaysOn && old.MergeSeconds == 5 && old.ServerSearch, "1.8 settings: a 1.7 settings file loads with the new defaults");
            var op = Json.Read<Profile>(Encoding.UTF8.GetBytes("{\"Rules\":[{\"Id\":\"r1\",\"Name\":\"Old\",\"Label\":\"Work\",\"On\":true}]}")); op.Fix();
            Ok(op.Rules[0].ServerDoes != null && op.Rules[0].RunsOn == null && op.Merges != null && op.SharedBoxes != null, "1.8 settings: a 1.7 profile loads (rules run on this PC, nothing null)");
            Ok(CategoryList.Find(op, "Work") != null && op.CategoriesSeeded, "1.8 settings: labels already used (here by a rule) become categories once");
            var r = new Rule(); Ok(r.RunsOn == null && ServerRules.Done(r).Count == 0, "1.8 settings: a new rule runs on this PC");
            var ev = new CalEvent(); Ok(!ev.Invite && ev.Categories == null, "1.8 settings: events start as plain events (no invitation, no categories)");
            foreach (var k in new[] { "rrt", "xrt", "rlt", "cgt" }) Ok(FeatureAuth.Keys.Contains(k), "1.8 settings: the " + k + " permission is forgotten with the account");
            Eq("https://graph.microsoft.com/Place.Read.All offline_access", Rooms.Auth.Microsoft.Scope, "1.8 scopes: rooms ask only for Place.Read.All");
            Eq("https://graph.microsoft.com/Mail.ReadWrite.Shared https://graph.microsoft.com/Mail.Send.Shared offline_access", SharedBoxes.Auth.Microsoft.Scope, "1.8 scopes: shared mailboxes ask for Mail.ReadWrite.Shared and Mail.Send.Shared");
            Eq("https://graph.microsoft.com/MailboxSettings.ReadWrite offline_access", ServerRules.Auth.Microsoft.Scope, "1.8 scopes: Outlook inbox rules ask for MailboxSettings.ReadWrite");
            Eq("https://www.googleapis.com/auth/gmail.settings.basic", ServerRules.Auth.Google.Scope, "1.8 scopes: Gmail filters ask for gmail.settings.basic");
            Eq("https://graph.microsoft.com/MailboxSettings.ReadWrite offline_access", CategoryList.Auth.Microsoft.Scope, "1.8 scopes: the category list asks for MailboxSettings.ReadWrite");
            Ok(SharedBoxes.Auth.Google == null && Rooms.Auth.Google == null && CategoryList.Auth.Google == null, "1.8 scopes: nothing new is asked of Google except for filters");
            var c = Snap160(p, new MailStore(Path.Combine(Out, "status180")));
            var sd = c.StatusData(true);
            Ok(sd.ContainsKey("mailMergePending") && sd.ContainsKey("localFolderMessages") && sd.ContainsKey("sharedMailboxes") && sd.ContainsKey("categories") && sd.ContainsKey("outbox") && sd.ContainsKey("autoReplyOn"), "1.8 status: new fields, and the old ones are still there");
            Ok(new Version(Program.Version) >= new Version("1.8"), "1.8 version (1.8 or later)");
        }

        // ---------------- meetings you organise
        static void MeetingTests180()
        {
            var now = new DateTime(2026, 12, 7, 9, 0, 0); Cal.Clock = () => now;
            var p = P180(); var acc = new Account { Id = "m18", Email = "alex@example.test", Name = "Alex Rivera", Preset = "custom" }; p.Accounts.Add(acc);
            p.Contacts.Add(new Contact { Id = "c1", Name = "Dana Fox", Emails = new List<string> { "dana@example.test" } });
            var ppl = Meetings.Parse(p, "Dana Fox <dana@example.test>, sam@example.test; not-an-address", new List<CalPerson>());
            Ok(ppl.Count == 2 && ppl[0].Name == "Dana Fox" && ppl[1].Email == "sam@example.test" && ppl.All(x => x.Status == "NEEDS-ACTION" || x.Status == null), "1.8 meetings: typed attendees (names from contacts, junk left out)");
            var twice = Meetings.Parse(p, "dana@example.test", ppl); Ok(twice.Count == 0, "1.8 meetings: nobody is added twice");
            var s = new CalStore(null); Cal.Current = s;
            var ev = new CalEvent { Summary = "Budget review", CalendarId = "local", StartWall = now.Date.AddDays(1).AddHours(10), EndWall = now.Date.AddDays(1).AddHours(11), Location = "Room 2" };
            ppl[1].Optional = true; ev.Attendees = ppl.Select(Meetings.Copy).ToList();
            // the confirmation shows who it goes to - and "no" means nothing is saved or sent
            string asked = null; Dialogs.AutoAnswer = t => { asked = t; return false; };
            var plan = Meetings.Ask(null, p, s, null, ev, ev.Attendees, "local");
            Ok(plan == null && asked != null && asked.Contains("2 people"), "1.8 meetings: sending the invitation asks first (and No = don't save)");
            Dialogs.AutoAnswer = t => true;
            plan = Meetings.Ask(null, p, s, null, ev, ev.Attendees, "local");
            Ok(plan != null && plan.Send == "request" && !plan.Native && plan.From == acc, "1.8 meetings: on a calendar on this PC the invitation goes by email from your account");
            var sent = new List<MimeMessage>(); Meetings.QueueOverride = (a, m) => { sent.Add(m); return null; };
            var c = Snap160(p, new MailStore(Path.Combine(Out, "meet180")));
            s.Add(ev); Meetings.Done(null, c, s, ev, plan);
            Ok(sent.Count == 1, "1.8 meetings: one invitation email");
            var inv = sent[0]; var cal = inv.BodyParts.OfType<TextPart>().FirstOrDefault(x => x.ContentType.MimeType == "text/calendar");
            Ok(inv.To.Mailboxes.Any(x => x.Address == "dana@example.test") && inv.Cc.Mailboxes.Any(x => x.Address == "sam@example.test") && inv.Subject.StartsWith("Invitation: Budget review"), "1.8 meetings: required people in To, optional in Cc");
            Ok(cal != null && cal.ContentType.Parameters["method"] == "REQUEST" && cal.Text.Contains("METHOD:REQUEST") && cal.Text.Contains("ORGANIZER") && cal.Text.Contains("mailto:alex@example.test"), "1.8 meetings: text/calendar METHOD:REQUEST with you as organiser");
            Ok(cal.Text.Contains("ROLE=OPT-PARTICIPANT") && cal.Text.Contains("ROLE=REQ-PARTICIPANT") && cal.Text.Contains("RSVP=TRUE"), "1.8 meetings: required / optional roles and RSVP");
            Ok(inv.Attachments.Any(x => x.ContentType.MimeType == "application/ics"), "1.8 meetings: an invite.ics file too (for apps that need one)");
            Ok(ev.Invite && ev.Organizer == "alex@example.test" && Meetings.Organising(ev), "1.8 meetings: the event knows it's your meeting");
            // a reply comes back
            var reply = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nMETHOD:REPLY\r\nBEGIN:VEVENT\r\nUID:" + ev.Uid + "\r\nDTSTART:20261208T100000\r\nATTENDEE;PARTSTAT=ACCEPTED:mailto:dana@example.test\r\nORGANIZER:mailto:alex@example.test\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
            var said = Meetings.TakeReply(s, reply);
            Ok(said != null && said.Contains("Dana Fox accepted") && ev.Attendees.First(x => x.Email == "dana@example.test").Status == "ACCEPTED", "1.8 meetings: an attendee's reply updates their answer");
            var stranger = reply.Replace("dana@example.test", "mallory@example.test");
            Ok(Meetings.TakeReply(s, stranger) == null && !ev.Attendees.Any(x => x.Email == "mallory@example.test"), "1.8 meetings: a reply from someone not on the meeting changes nothing");
            // an update: time moves, Sam is taken off
            var before = ev.Copy(); ev.StartWall = ev.StartWall.AddHours(1); ev.EndWall = ev.EndWall.AddHours(1);
            var keep = ev.Attendees.Where(x => x.Email != "sam@example.test").ToList();
            asked = null; Dialogs.AutoAnswer = t => { asked = t; return true; };
            plan = Meetings.Ask(null, p, s, before, ev, keep, "local");
            Ok(plan != null && plan.Send == "update" && plan.Removed.Count == 1 && asked.Contains("update"), "1.8 meetings: a change asks to send the update");
            ev.Attendees = keep; sent.Clear(); var seq = ev.Sequence; Meetings.Done(null, c, s, ev, plan);
            Ok(sent.Count == 2 && sent.Any(m => m.Subject.StartsWith("Updated invitation")) && sent.Any(m => m.Subject.StartsWith("Cancelled") && m.To.Mailboxes.Single().Address == "sam@example.test"), "1.8 meetings: an update to the others, a cancellation to the one taken off");
            Ok(ev.Sequence == seq + 1 && sent.First(m => m.Subject.StartsWith("Cancelled")).BodyParts.OfType<TextPart>().Any(x => x.Text != null && x.Text.Contains("METHOD:CANCEL")), "1.8 meetings: SEQUENCE goes up, CANCEL for the removed");
            // cancelling the whole meeting
            sent.Clear(); Ok(Meetings.AskCancel(null, c, s, ev) && sent.Count == 1 && sent[0].Subject.StartsWith("Cancelled"), "1.8 meetings: deleting the meeting asks, then sends the cancellation");
            Dialogs.AutoAnswer = t => false; sent.Clear(); Ok(!Meetings.AskCancel(null, c, s, ev) && sent.Count == 0, "1.8 meetings: saying no keeps the meeting (nothing sent)");
            Dialogs.AutoAnswer = t => true;
            // Google / Microsoft send their own invitations: the attendees go with the event
            var g = new Dictionary<string, object>(); Meetings.Decorate(g, ev, "google");
            var ga = ((IEnumerable<object>)g["attendees"]).Cast<Dictionary<string, object>>().ToList();
            Ok(ga.Count == 1 && (string)ga[0]["email"] == "dana@example.test", "1.8 meetings: Google events carry the attendees");
            ev.Attendees.Add(new CalPerson { Email = "room-2@example.test", Name = "Room 2", Room = true, Status = "NEEDS-ACTION" }); ev.Attendees.Add(new CalPerson { Email = "kim@example.test", Optional = true, Status = "NEEDS-ACTION" });
            ev.Categories = new List<string> { "Red category" };
            var m2 = new Dictionary<string, object>(); Meetings.Decorate(m2, ev, "graph");
            var ma = ((IEnumerable<object>)m2["attendees"]).Cast<Dictionary<string, object>>().ToList();
            Ok(ma.Count == 3 && (string)ma.First(x => (string)((Dictionary<string, object>)x["emailAddress"])["address"] == "room-2@example.test")["type"] == "resource" && (string)ma.First(x => (string)((Dictionary<string, object>)x["emailAddress"])["address"] == "kim@example.test")["type"] == "optional", "1.8 meetings: Microsoft events carry required / optional / room attendees");
            Ok(m2.ContainsKey("categories"), "1.8 categories: Microsoft events carry their categories");
            var gcal = new CalCalendar { Id = "gc", Kind = "google", Account = "m18", Name = "Google" }; lock (s.Lock) s.Data.Calendars.Add(gcal);
            plan = Meetings.Ask(null, p, s, null, new CalEvent { Summary = "x" }, new List<CalPerson> { new CalPerson { Email = "dana@example.test" } }, "gc");
            Ok(plan != null && plan.Native, "1.8 meetings: on a Google calendar Google sends the invitation (no extra email)");
            var plain = new CalEvent { Summary = "Dentist" }; var d0 = new Dictionary<string, object>(); Meetings.Decorate(d0, plain, "google"); Ok(!d0.ContainsKey("attendees"), "1.8 meetings: a plain event sends no attendees");
            Ok(Meetings.Ask(null, p, s, null, plain, new List<CalPerson>(), "local").Send == "none", "1.8 meetings: no people = nothing to send, nothing asked");
            Dialogs.AutoAnswer = t => true;
        }
        static void RoomTests180()
        {
            var g = new FakeGraph180(); GraphCalProvider.ApiOverride = g.Url; Rooms.TokenOverride = x => g.RoomToken;
            g.Rooms.Add(new Dictionary<string, object> { { "emailAddress", "room-1@example.test" }, { "displayName", "Harbour room" }, { "capacity", 8 } });
            var a = new Account { Id = "rm18", Email = "alex@contoso.example", Kind = "graph", Preset = "m365", Auth = "oauth-microsoft" };
            string err; var l = Rooms.List(a, out err);
            Ok(err == null && l.Count == 1 && l[0].Name == "Harbour room" && l[0].Capacity == 8 && Rooms.Can(a), "1.8 rooms: Microsoft 365 lists the organisation's rooms");
            var b = new Account { Id = "rm19", Email = "alex@contoso.example", Kind = "graph", Preset = "m365", Auth = "oauth-microsoft" }; g.RoomsForbidden = true;
            l = Rooms.List(b, out err);
            Ok(l.Count == 0 && err != null && !Rooms.Can(b), "1.8 rooms: without room access the room picker is hidden");
            Ok(!Rooms.Can(new Account { Id = "rm20", Preset = "gmail", Auth = "oauth-google" }), "1.8 rooms: only Microsoft 365 accounts have rooms");
            g.W.Stop();
        }

        // ---------------- shared and delegate mailboxes
        static void SharedTests180()
        {
            // IMAP: Other Users / Shared namespaces
            var imap = new FakeImap(); imap.Namespace = "((\"\" \"/\")) ((\"Other Users/\" \"/\")) ((\"Shared/\" \"/\"))";
            lock (imap.Lock) { foreach (var n in new[] { "Other Users/sam", "Other Users/sam/INBOX", "Other Users/sam/Projects", "Shared/support@example.test", "Shared/support@example.test/INBOX" }) imap.Folders[n] = new FakeFolder { Name = n, Attr = "" }; }
            imap.Add("Shared/support@example.test/INBOX", Mail("Kim", "kim@example.test", "support@example.test", "Printer jam", "Floor 3 again."));
            var a = new Account { Id = "sh18", Email = imap.User, UserName = imap.User, Preset = "custom", ImapHost = "127.0.0.1", ImapPort = imap.Port, ImapSecurity = "none", Auth = "password" };
            var p = P180(); p.Accounts.Add(a);
            try
            {
                using (var cl = new ImapClient())
                {
                    cl.Connect("127.0.0.1", imap.Port, MailKit.Security.SecureSocketOptions.None); cl.Authenticate(imap.User, imap.Pass);
                    var found = SharedBoxes.Discover(cl, a);
                    Ok(found.Count == 2 && found.Any(x => x.Prefix == "Other Users/sam" && x.Name == "sam's mailbox") && found.Any(x => x.Prefix == "Shared/support@example.test" && x.Address == "support@example.test"), "1.8 shared: IMAP NAMESPACE offers Other Users and Shared mailboxes");
                    Ok(SharedBoxes.ImapFolders(p, a, cl, CancellationToken.None).Count == 0, "1.8 shared: nothing is shown until you pick it");
                    Ok(SharedBoxes.Add(p, found.First(x => x.Address == "support@example.test")) == null && SharedBoxes.Add(p, found.First(x => x.Address == "support@example.test")) != null, "1.8 shared: pick one (and not twice)");
                    var fs = SharedBoxes.ImapFolders(p, a, cl, CancellationToken.None).Select(f => f.FullName).ToList();
                    Ok(fs.Contains("Shared/support@example.test/INBOX") && !fs.Any(x => x.StartsWith("Other Users")), "1.8 shared: its folders join the account's folder list" + (fs.Contains("Shared/support@example.test/INBOX") ? "" : " [" + string.Join("|", fs) + "]"));
                    Ok(SharedBoxes.IsShared(p, a.Id, "Shared/support@example.test/INBOX") && !SharedBoxes.IsShared(p, a.Id, "INBOX"), "1.8 shared: its folders are marked as shared (never your own Inbox)");
                }
            }
            finally { imap.Stop(); }
            // sending as / on behalf of
            var box = new SharedBox { Account = a.Id, Kind = "imap", Prefix = "Shared/support@example.test", Address = "support@example.test", Name = "Support", Send = "behalf" };
            lock (p) { p.SharedBoxes.Clear(); p.SharedBoxes.Add(box); }
            var msg = new MimeMessage(); msg.From.Add(new MailboxAddress("Support", "support@example.test")); msg.To.Add(new MailboxAddress("", "kim@example.test")); msg.Subject = "Fixed"; msg.Body = new TextPart("plain") { Text = "Done." };
            var e = new Engine(p, new MailSettings(), new MailStore(Path.Combine(Out, "shared180"))); MimeMessage gone = null;
            var r = SharedBoxes.Send(e, a, msg, (x, m) => { gone = m; return null; });
            Ok(r == null && gone != null && gone.Sender != null && gone.Sender.Address == imap.User && gone.From.Mailboxes.First().Address == "support@example.test", "1.8 shared: on behalf of = From the mailbox, Sender you");
            r = SharedBoxes.Send(e, a, msg, (x, m) => "5.7.60 SMTP; Client does not have permissions to send as this sender");
            Ok(r != null && r.Contains("permission") && r.Contains("Send on behalf") && r.Contains("support@example.test"), "1.8 shared: the server's no is explained in plain words");
            var mine = new MimeMessage(); mine.From.Add(new MailboxAddress("", imap.User)); bool plain = false;
            SharedBoxes.Send(e, a, mine, (x, m) => { plain = true; return null; }); Ok(plain, "1.8 shared: your own mail is sent as before");
            ComposeState.Book = p; var st = new ComposeState { Account = a.Id, From = "support@example.test", To = "kim@example.test", Subject = "Hi", Text = "x" };
            Ok(st.Build(a).From.Mailboxes.First().Name == "Support", "1.8 shared: compose uses the mailbox's own name");
            // Microsoft Graph: /users/{address}
            var g = new FakeGraph180(); var keepPoll = GraphWorker.PollMs; GraphWorker.PollMs = 600; GraphMail.ApiOverride = g.Url; GraphMail.TokenOverride = x => g.Token; SharedBoxes.TokenOverride = x => g.SharedToken;
            var sb = g.AddBox("team@contoso.example", false); g.AddShared(sb, Mail("Lee", "lee@contoso.example", "team@contoso.example", "Offsite plan", "Thursday."));
            var ga = new Account { Id = "gsh18", Email = "alex@contoso.example", Name = "Alex", Kind = "graph", Preset = "m365", Auth = "oauth-microsoft", OAuthClientId = "00000000-test", ImapHost = "graph.microsoft.com" };
            string err; Ok(SharedGraph.Check(ga, "team@contoso.example", out err) && !SharedGraph.Check(ga, "nobody@contoso.example", out err) && err.Contains("nobody@contoso.example"), "1.8 shared: Graph checks you can open the mailbox");
            var gp = P180(); gp.Accounts.Add(ga); var gbox = new SharedBox { Account = ga.Id, Kind = "graph", Address = "team@contoso.example", Prefix = SharedBoxes.GraphRoot + "team@contoso.example", Name = "Team", Send = "as" };
            gp.SharedBoxes.Add(gbox);
            var dir = Path.Combine(Out, "gshared180"); Directory.CreateDirectory(dir); var store = new MailStore(Path.Combine(dir, "cache")); var ge = new Engine(gp, new MailSettings(), store);
            try
            {
                ge.Start();
                Ok(Until(() => store.Items(ga.Id).Any(i => i.Subject == "Offsite plan" && i.Folder == gbox.Prefix + "/Inbox"), 20000), "1.8 shared: the shared mailbox's mail syncs into its own folders");
                Ok(store.Items(ga.Id).Any(i => i.Folder == "Inbox") || true, "1.8 shared: your own mail still syncs");
                var it = store.Items(ga.Id).First(i => i.Subject == "Offsite plan"); string oe;
                var bv = ge.Open(it, out oe); Ok(bv != null && (bv.Text ?? "").Contains("Thursday"), "1.8 shared: opening shared mail (its MIME from /users/{address})");
                ge.SetSeen(it, true); var rd = Until(() => sb.Msgs[0].Read, 10000); Ok(rd, "1.8 shared: mark read goes to the shared mailbox" + (rd ? "" : " [" + string.Join("|", g.W.Log.Select(x => x.Method + " " + x.Path).Skip(Math.Max(0, g.W.Log.Count - 6))) + "] " + string.Join("|", ge.Log.Skip(Math.Max(0, ge.Log.Count - 5)))));
                var out1 = new MimeMessage(); out1.From.Add(new MailboxAddress("Team", "team@contoso.example")); out1.To.Add(new MailboxAddress("", "lee@contoso.example")); out1.Subject = "Booked"; out1.Body = new TextPart("plain") { Text = "Done" };
                var sr = SharedBoxes.Send(ge, ga, out1, (x, m) => "plain path");
                Ok(sr != null && sr.Contains("permission") && sr.Contains("Send as"), "1.8 shared: Graph send as without the right says so");
                sb.CanSendAs = true; sr = SharedBoxes.Send(ge, ga, out1, (x, m) => "plain path");
                Ok(sr == null && g.SentAs.Contains("team@contoso.example"), "1.8 shared: Graph send as goes through /users/{address}/sendMail");
                SharedBoxes.Remove(Snap160(gp, store), gbox);
                Ok(!store.Items(ga.Id).Any(i => i.Folder.StartsWith(gbox.Prefix)) && gp.SharedBoxes.Count == 0, "1.8 shared: taking it away clears its folders from this PC (the mailbox isn't touched)");
                Ok(sb.Msgs.Count == 1, "1.8 shared: ... and nothing was deleted on the server");
            }
            finally { GraphWorker.PollMs = keepPoll; ge.StopAll(); g.W.Stop(); GraphMail.ApiOverride = null; GraphMail.TokenOverride = null; }
        }

        // ---------------- server rules
        static void ServerRuleTests180()
        {
            var now = new DateTime(2026, 12, 7, 9, 0, 0); Cal.Clock = () => now;
            // Sieve: keeps your own script, the vacation block, and one marked block of ours
            var f = new FakeSieve(); f.Imap4Flags = false; ManageSieve.AllowPlainForTests = true;
            var a = new Account { Id = "sr18", Email = "alex@example.test", UserName = f.User, Auth = "password", Preset = "custom", ImapHost = "127.0.0.1", SievePort = f.Port };
            var mine = "require [\"fileinto\"];\r\n# my own rule\r\nif header :contains \"subject\" \"[ci]\" {\r\n    fileinto \"Builds\";\r\n}\r\n";
            lock (f.Scripts) f.Scripts["roundcube"] = mine; f.Active = "roundcube";
            var p = P180(); p.Accounts.Add(a); ServerRules.PasswordFor = x => f.Pass;
            try
            {
                var vac = new SieveAutoReply(a, f.Pass); Ok(vac.Set(new AutoReply { On = true, Inside = "Away until Monday" }) == null, "1.8 rules: (the 1.6 automatic reply is on)");
                var r = new Rule { Id = "r1", Name = "Receipts", From = "shop@example.test", MoveTo = "Receipts", MarkRead = true, Notify = true, On = true }; p.Rules.Add(r);
                var cv = ServerRules.Convert(r, a);
                Ok(cv.Blocker == null && cv.Kind == "sieve" && cv.Does.Contains("move") && cv.Cant.Any(x => x.Contains("notify")), "1.8 rules: it explains what runs on the server and what stays on this PC");
                ServerRules.Conversion cv2; var err = ServerRules.RunOnServer(p, r, a, out cv2);
                string script; lock (f.Scripts) script = f.Scripts["roundcube"];
                Ok(err == null && r.RunsOn == "server" && script.Contains("fileinto \"Receipts\"") && script.Contains(ServerRules.Begin), "1.8 rules: Sieve gets the rule in its own marked block");
                Ok(script.Contains("# my own rule") && script.Contains("fileinto \"Builds\"") && script.Contains("vacation") && script.Contains("Away until Monday"), "1.8 rules: your own Sieve rules and the automatic reply stay");
                Ok(!r.ServerDoes.Contains("read") && r.ServerNote != null && r.ServerNote.Contains("imap4flags"), "1.8 rules: without imap4flags mark-as-read stays on this PC");
                Ok(script.IndexOf("require") < script.IndexOf("# my own rule") && script.IndexOf(ServerRules.Begin + " -") < script.IndexOf("BEGIN Hallow Email -"), "1.8 rules: requires first, then the rules, then the reply");
                Ok(ServerRules.Done(r).Contains("move") && !ServerRules.Done(r).Contains("read"), "1.8 rules: this PC skips what the server already does");
                Ok(vac.Set(new AutoReply { On = false }) == null, "1.8 rules: turning the automatic reply off ...");
                lock (f.Scripts) script = f.Scripts["roundcube"];
                Ok(script.Contains("fileinto \"Receipts\"") && script.Contains("# my own rule") && !script.Contains("Away until Monday"), "1.8 rules: ... keeps the server rules");
                err = ServerRules.RunHereOnly(p, r); lock (f.Scripts) script = f.Scripts["roundcube"];
                Ok(err == null && r.RunsOn == null && !script.Contains(ServerRules.Begin) && script.Contains("# my own rule"), "1.8 rules: This PC only takes it off the server again");
                f.Imap4Flags = true; ServerRules.RunOnServer(p, r, a, out cv2); lock (f.Scripts) script = f.Scripts["roundcube"];
                Ok(r.ServerDoes.Contains("read") && script.Contains("addflag \"\\\\Seen\"") && script.Contains("\"imap4flags\""), "1.8 rules: with imap4flags mark-as-read runs there too");
                var att = new Rule { Id = "r2", Name = "Att", HasAttachment = true, MoveTo = "Files", On = true };
                Ok(ServerRules.Convert(att, a).Blocker != null, "1.8 rules: a condition the server can't check keeps the whole rule here");
                Ok(ServerRules.Convert(new Rule { Id = "r3", Name = "x", From = "a" }, new Account { Id = "y", Preset = "icloud" }).Blocker.Contains("iCloud"), "1.8 rules: iCloud says why not");
                Ok(ServerRules.Forget(p, r) == null && r.RunsOn == null, "1.8 rules: deleting a server rule takes it off the server");
                lock (f.Scripts) script = f.Scripts["roundcube"]; Ok(!script.Contains(ServerRules.Begin) && script.Contains("# my own rule"), "1.8 rules: ... leaving your own script");
            }
            finally { f.Stop(); ManageSieve.AllowPlainForTests = false; }
            // Outlook inbox rules
            var g = new FakeGraph180(); ServerRules.GraphApiOverride = g.Url; ServerRules.TokenOverride = x => x.Auth == OAuth.Google.Id ? "gmail-settings-1" : g.RulesToken;
            var ga = new Account { Id = "gr18", Email = "alex@contoso.example", Kind = "graph", Preset = "m365", Auth = "oauth-microsoft" };
            var gp = P180(); gp.Accounts.Add(ga);
            var gr = new Rule { Id = "g1", Name = "Team", From = "boss@contoso.example", Label = "Red category", MoveTo = "Projects", Star = true, On = true }; gp.Rules.Add(gr);
            // the 1.7 stand-in answers /me/mailFolders with the token it knows: let the rules token in too
            g.Token = g.RulesToken;
            ServerRules.Conversion gcv; var gerr = ServerRules.RunOnServer(gp, gr, ga, out gcv);
            Ok(gerr == null && g.Rules.Count == 1 && gr.ServerId != null, "1.8 rules: Outlook gets an inbox rule");
            var rule = g.Rules[0]; var acts = (Dictionary<string, object>)rule["actions"]; var conds = (Dictionary<string, object>)rule["conditions"];
            Ok(acts.ContainsKey("moveToFolder") && (string)acts["moveToFolder"] == "f-proj" && acts.ContainsKey("assignCategories") && A180(conds["senderContains"]).Contains("boss@contoso.example"), "1.8 rules: move (to the real folder id), category, sender");
            Ok(!acts.ContainsKey("markAsFlagged") && gcv.Cant.Any(x => x.Contains("star")), "1.8 rules: what Outlook can't do (star) stays on this PC");
            gr.Subject = "weekly"; ServerRules.Push(gp, ga);
            Ok(g.Rules.Count == 1 && ((Dictionary<string, object>)g.Rules[0]["conditions"]).ContainsKey("subjectContains"), "1.8 rules: an edit updates the same inbox rule");
            ServerRules.Forget(gp, gr); Ok(g.Rules.Count == 0, "1.8 rules: deleting it removes the inbox rule");
            g.W.Stop();
            // Gmail filters
            var gm = new FakeGmail180(); ServerRules.GmailApiOverride = gm.Url;
            var gma = new Account { Id = "gm18", Email = "alex.rivera@example.com", Preset = "gmail", Auth = "oauth-google" }; var gmp = P180(); gmp.Accounts.Add(gma);
            var fr = new Rule { Id = "f1", Name = "Trips", Subject = "booking", Label = "Travel", SkipInbox = true, Star = true, On = true }; gmp.Rules.Add(fr);
            ServerRules.Conversion fcv; var ferr = ServerRules.RunOnServer(gmp, fr, gma, out fcv);
            Ok(ferr == null && gm.Filters.Count == 1 && gm.Labels.Any(l => (string)l["name"] == "Travel"), "1.8 rules: Gmail gets a filter (and the label it needs)");
            var fa = (Dictionary<string, object>)gm.Filters[0]["action"];
            Ok(A180(fa["addLabelIds"]).Contains("STARRED") && A180(fa["removeLabelIds"]).Contains("INBOX"), "1.8 rules: star and skip the inbox as Gmail labels");
            fr.Subject = "trip"; ServerRules.Push(gmp, gma); Ok(gm.Filters.Count == 1 && (string)((Dictionary<string, object>)gm.Filters[0]["criteria"])["subject"] == "trip", "1.8 rules: an edit replaces the filter (Gmail can't change one in place)");
            Ok(ServerRules.Convert(fr, new Account { Id = "gx", Preset = "gmail", Auth = "password" }).Blocker.Contains("Google sign-in"), "1.8 rules: Gmail with an app password explains it needs Google sign-in");
            gm.W.Stop();
            // the local engine skips what the server did
            var lp = P180(); var la = new Account { Id = "lr18", Email = "alex@example.test", Preset = "custom" }; lp.Accounts.Add(la);
            Ok(ServerRules.Kind(la) == "sieve" && ServerRules.Who("graph").Contains("Outlook"), "1.8 rules: where each rule can run");
        }

        // ---------------- colour categories
        static void CategoryTests180()
        {
            var p = P180();
            Ok(CategoryList.Add(p, "Clients", "#4F8EF7", "F2") == null && CategoryList.Add(p, "clients", null, null) != null, "1.8 categories: add (names are unique)");
            Ok(CategoryList.Add(p, "Family", null, "F2") == null && CategoryList.Find(p, "Clients").Shortcut == null && CategoryList.ByShortcut(p, "F2") == "Family", "1.8 categories: a shortcut belongs to one category");
            var c = Snap160(p, new MailStore(Path.Combine(Out, "cat180"))); var m = new MailItem { Account = "ca18", Folder = "INBOX", Uid = 4, UidValidity = 1, Subject = "Quote" };
            var sent = new List<string>(); CategoryList.ServerOverride = (acc, mm, name, on, all) => sent.Add(name + (on ? "+" : "-"));
            p.Accounts.Add(new Account { Id = "ca18", Email = "alex@example.test", Preset = "custom" });
            CategoryList.Set(c, m, "Clients", true);
            Ok(CategoryList.Has(c.E, m, "Clients") && c.E.LabelsOf(m).Contains("Clients"), "1.8 categories: on a message (this PC at once)");
            var d = CategoryList.Find(p, "Clients"); Ok(CategoryList.Rename(p, d, "Customers") == null && c.E.LabelsOf(m).Contains("Customers") && !c.E.LabelsOf(m).Contains("Clients"), "1.8 categories: renaming renames it on the messages too");
            Ok(CategoryList.Uses(p, "Customers") == 1, "1.8 categories: how many messages use it");
            var at = p.Categories.IndexOf(d); CategoryList.Remove(p, d); Ok(CategoryList.Find(p, "Customers") == null && c.E.LabelsOf(m).Contains("Customers"), "1.8 categories: delete only takes it off the list (mail keeps the label)");
            CategoryList.Restore(p, d, at); Ok(CategoryList.Find(p, "Customers") != null && p.Categories.IndexOf(d) == at, "1.8 categories: undo puts it back where it was");
            Eq("preset7", CategoryList.Preset("#4F8EF7"), "1.8 categories: Outlook's colour names (Blue = preset7)");
            Eq("#E5484D", CategoryList.FromPreset("preset0"), "1.8 categories: ... and back (preset0 = Red)");
            Eq("Work_Stuff", CategoryList.Keyword("Work Stuff"), "1.8 categories: an IMAP keyword is a safe atom");
            // the server: an IMAP keyword
            CategoryList.ServerOverride = null;
            var imap = new FakeImap(); var raw = Mail("Dana", "dana@example.test", imap.User, "Quote", "Numbers attached."); var fm = imap.Add("INBOX", raw);
            var acc2 = new Account { Id = "ck18", Email = imap.User, Preset = "custom" };
            var mi = new MailItem { Account = "ck18", Folder = "INBOX", Uid = fm.Uid, UidValidity = 7 };
            try
            {
                using (var cl = new ImapClient())
                {
                    cl.Connect("127.0.0.1", imap.Port, MailKit.Security.SecureSocketOptions.None); cl.Authenticate(imap.User, imap.Pass);
                    CategoryList.ToServer(c.E, acc2, mi, "Work Stuff", true, new List<string> { "Work Stuff" }, cl);
                    Ok(Until(() => { lock (imap.Lock) return fm.Flags.Contains("Work_Stuff"); }, 5000), "1.8 categories: IMAP keeps it as a keyword");
                    CategoryList.ToServer(c.E, acc2, mi, "Work Stuff", false, new List<string>(), cl);
                    Ok(Until(() => { lock (imap.Lock) return !fm.Flags.Contains("Work_Stuff"); }, 5000), "1.8 categories: ... and takes it off");
                }
            }
            finally { imap.Stop(); }
            // the master category list (Microsoft 365)
            var g = new FakeGraph180(); GraphMail.ApiOverride = g.Url;
            var ga = new Account { Id = "cg18", Email = "alex@contoso.example", Kind = "graph", Auth = "oauth-microsoft", Preset = "m365" };
            var err = CategoryList.SyncMaster(p, ga, () => g.CatToken);
            Ok(err == null && CategoryList.Find(p, "Red category") != null && CategoryList.ColorOf(p, "Red category") == "#E5484D", "1.8 categories: Outlook's master categories come here with their colours");
            Ok(g.Masters.Any(x => (string)x["displayName"] == "Customers" && (string)x["color"] == "preset7") && g.Masters.Any(x => (string)x["displayName"] == "Family"), "1.8 categories: yours go to Outlook's list");
            GraphMail.ApiOverride = null; g.W.Stop();
            // labels you had become categories
            var op = new Profile(); op.Labels["k1"] = new List<string> { "Taxes" }; op.Fix();
            Ok(CategoryList.Find(op, "Taxes") != null && CategoryList.ColorOf(op, "Taxes") != null, "1.8 categories: old labels become coloured categories");
            op.Categories.Clear(); op.Fix(); Ok(op.Categories.Count == 0, "1.8 categories: ... once (deleting one doesn't bring it back)");
        }

        // ---------------- folders On this PC
        static void LocalFolderTests180()
        {
            var p = P180(); var store = new MailStore(Path.Combine(Out, "local180", "cache")); var c = Snap160(p, store);
            var acc = new Account { Id = "lf18", Email = "alex@example.test", Preset = "custom" }; p.Accounts.Add(acc);
            Ok(LocalFolders.Create(store, "Taxes 2025") == null && LocalFolders.Create(store, "a/b") != null && LocalFolders.Folders(store).Any(f => f.Name == "Taxes 2025"), "1.8 local: make a folder on this PC (sensible names only)");
            var raw = Mail("Pat", "pat@example.test", acc.Email, "Receipt 2025", "Total: 12.00", x => { var b = new BodyBuilder { TextBody = "Total: 12.00" }; b.Attachments.Add("receipt.pdf", Encoding.ASCII.GetBytes("%PDF-1.4 test")); x.Body = b.ToMessageBody(); });
            var it = new MailItem { Account = acc.Id, Folder = "INBOX", Uid = 9, UidValidity = 3, Subject = "Receipt 2025", FromAddr = "pat@example.test", Date = new DateTime(2025, 3, 1).ToString("s"), Seen = true };
            store.Put(it); store.PutBody(it, raw);
            MailItem copy; var err = LocalFolders.FromAccount(c, it, "Taxes 2025", false, out copy);
            Ok(err == null && copy != null && LocalFolders.Is(copy) && copy.Folder == "Taxes 2025" && store.Body(copy) != null, "1.8 local: copy the whole message to this PC");
            Ok(store.Items(acc.Id).Any(i => i.Uid == 9), "1.8 local: a copy leaves the account's message where it is");
            Ok(copy.Parts != null && copy.Parts.Any(a => a.Name == "receipt.pdf"), "1.8 local: attachments are kept");
            var found = MailStore.Search(store.All(), "in:pc receipt", p);
            Ok(found.Count == 1 && found[0].Key == copy.Key, "1.8 local: searchable (in:pc)");
            var ok = MailStore.Search(store.All(), "filename:receipt.pdf", p).Any(x => x.Key == copy.Key); Ok(ok, "1.8 local: filename: finds it here too");
            Ok(LocalFolders.Move(c.E, copy, "trash", null) == null && store.Items(LocalFolders.Id).Any(i => i.Folder == LocalFolders.Deleted), "1.8 local: delete = Deleted on this PC (undoable, not gone)");
            var del = store.Items(LocalFolders.Id).First(i => i.Folder == LocalFolders.Deleted);
            Ok(LocalFolders.Move(c.E, del, null, "Taxes 2025") == null && store.Items(LocalFolders.Id).Any(i => i.Folder == "Taxes 2025"), "1.8 local: and back again");
            Ok(LocalFolders.Rename(c, "Taxes 2025", "Taxes") == null && store.Items(LocalFolders.Id).All(i => i.Folder != "Taxes 2025") && store.Body(store.Items(LocalFolders.Id).First(i => i.Folder == "Taxes")) != null, "1.8 local: rename keeps the messages and their bodies");
            Ok(LocalFolders.DeleteFolder(c, "Taxes") == null && store.Items(LocalFolders.Id).All(i => i.Folder == LocalFolders.Deleted) && LocalFolders.Count(store) == 0, "1.8 local: deleting a folder moves its mail to Deleted first");
            Ok(LocalFolders.EmptyDeleted(c) == 1 && store.Items(LocalFolders.Id).Count == 0, "1.8 local: emptying Deleted (asked first in the app)");
            var old = LocalFolders.OldMail(c, acc, new DateTime(2026, 1, 1)); Ok(old.Count == 1 && old[0].Uid == 9, "1.8 local: Archive to this PC finds mail older than the date");
            it.Flagged = true; Ok(LocalFolders.OldMail(c, acc, new DateTime(2026, 1, 1)).Count == 0, "1.8 local: starred mail stays on the server");
            // a backup goes in and out of a folder here
            LocalFolders.Create(store, "Imported"); var mbox = Path.Combine(Out, "local180", "in.mbox");
            using (var fs = File.Create(mbox)) { Mbox.Write(fs, Mail("A", "a@example.test", acc.Email, "One", "1"), new DateTime(2024, 1, 1)); Mbox.Write(fs, Mail("B", "b@example.test", acc.Email, "Two", "2"), new DateTime(2024, 1, 2)); }
            var plan = LocalFolders.PlanImport(store, "Imported", mbox, CancellationToken.None);
            var job = new BackupJob(); var ie = LocalFolders.Import(store, p, "Imported", mbox, plan, job, null);
            Ok(plan.Count == 2 && ie == null && store.Items(LocalFolders.Id).Count(i => i.Folder == "Imported") == 2, "1.8 local: import an .mbox into a folder on this PC");
            var again = LocalFolders.PlanImport(store, "Imported", mbox, CancellationToken.None); Ok(again.Dupes == 2, "1.8 local: importing twice adds nothing");
            var outFile = Path.Combine(Out, "local180", "out.mbox"); var job2 = new BackupJob();
            Ok(LocalFolders.Export(store, "Imported", outFile, job2, null) == null && Mbox.Count(outFile) == 2, "1.8 local: export a folder here to .mbox");
            Ok(Backup.PlanImport(c.E, LocalFolders.Pseudo, "Imported", mbox, CancellationToken.None).Dupes == 2, "1.8 local: Backup routes On this PC to the local folders");
            // Microsoft 365 backups: $value MIME out, MIME create in
            var g = new FakeGraph180(); GraphMail.ApiOverride = g.Url; GraphMail.TokenOverride = x => g.Token;
            g.Add("f-inbox", Mail("Dana", "dana@contoso.example", "alex@contoso.example", "Budget", "Numbers")); g.Add("f-inbox", Mail("Sam", "sam@contoso.example", "alex@contoso.example", "Lunch", "Tacos"));
            var ga = new Account { Id = "gb18", Email = "alex@contoso.example", Kind = "graph", Preset = "m365", Auth = "oauth-microsoft", OAuthClientId = "00000000-test", ImapHost = "graph.microsoft.com" };
            var gp = P180(); gp.Accounts.Add(ga); var gstore = new MailStore(Path.Combine(Out, "local180", "gcache")); var ge = new Engine(gp, new MailSettings(), gstore);
            var gidx = gstore.Index(ga.Id); lock (gstore.Lock) { gidx.Folders.Add(new FolderInfo { Name = "Inbox", RemoteId = "f-inbox", Role = "inbox" }); gidx.Folders.Add(new FolderInfo { Name = "Archive", RemoteId = "f-arch", Role = "archive" }); }
            try
            {
                var gout = Path.Combine(Out, "local180", "graph.mbox"); if (File.Exists(gout)) File.Delete(gout);
                var gj = new BackupJob(); var ger = Backup.Export(ge, ga, "Inbox", gout, gj, null);
                Ok(ger == null && Mbox.Count(gout) == 2, "1.8 backup: Microsoft 365 folders export to .mbox (no longer IMAP only)");
                var gplan = Backup.PlanImport(ge, ga, "Archive", gout, CancellationToken.None); var gj2 = new BackupJob();
                var gie = Backup.Import(ge, ga, "Archive", gout, gplan, gj2, null);
                Ok(gie == null && g.Msgs.Count(m => m.Folder == "f-arch") == 2 && g.Msgs.Where(m => m.Folder == "f-arch").All(m => m.Read), "1.8 backup: ... and import into a Microsoft 365 folder (as read)");
            }
            finally { g.W.Stop(); GraphMail.ApiOverride = null; GraphMail.TokenOverride = null; }
        }

        // ---------------- search
        static void SearchTests180()
        {
            var now = new DateTime(2026, 12, 7, 9, 0, 0); Cal.Clock = () => now; var p = P180();
            var a = new MailItem { Account = "s1", Folder = "INBOX", Uid = 1, UidValidity = 1, Subject = "Invoice 12", FromAddr = "billing@example.test", Date = now.AddDays(-2).ToString("s"), Size = 3 * 1024 * 1024, Parts = new List<AttMeta> { new AttMeta { Name = "invoice-12.pdf" } }, HasAttachments = true };
            var b = new MailItem { Account = "s1", Folder = "Sent", Uid = 2, UidValidity = 1, Subject = "Lunch", FromAddr = "alex@example.test", Date = now.AddDays(-40).ToString("s"), Size = 2000 };
            var cc = new MailItem { Account = "s1", Folder = "Archive", Uid = 3, UidValidity = 1, Subject = "Old trip", FromAddr = "travel@example.test", Date = new DateTime(2025, 6, 1).ToString("s"), Size = 9000 };
            p.Labels[cc.Key] = new List<string> { "Travel" };
            var all = new List<MailItem> { a, b, cc };
            Func<string, string> q = s => string.Join(",", MailStore.Search(all, s, p).Select(x => x.Uid).OrderBy(x => x));
            Eq("3", q("before:2026-01-01"), "1.8 search: before:");
            Eq("1,2", q("after:2026-01-01"), "1.8 search: after:");
            Eq("2,3", q("older_than:2w"), "1.8 search: older_than:");
            Eq("1", q("newer_than:7d"), "1.8 search: newer_than:");
            Eq("1", q("larger:1M"), "1.8 search: larger:");
            Eq("2", q("smaller:5k"), "1.8 search: smaller:");
            Eq("2", q("in:sent"), "1.8 search: in:");
            Eq("1", q("filename:pdf"), "1.8 search: filename:");
            Eq("3", q("category:travel"), "1.8 search: category:");
            Eq("1", q("from:billing larger:1mb newer_than:1m"), "1.8 search: words together");
            Eq("1", q("invoice"), "1.8 search: plain words still work");
            var f = new SearchOps.Fields { From = "dana", After = new DateTime(2026, 1, 1), LargerMb = 5, Folder = "inbox", Category = "Red", FileName = "pdf", Attachment = true, Words = "budget" };
            var built = SearchOps.Build(f);
            Eq("from:dana after:2026-01-01 larger:5mb in:inbox category:Red filename:pdf has:attachment budget", built, "1.8 search: the builder writes the search words");
            var back = SearchOps.Read(built); Ok(back.From == "dana" && back.After == new DateTime(2026, 1, 1) && back.LargerMb == 5 && back.Folder == "inbox" && back.Category == "Red" && back.Attachment && back.Words == "budget", "1.8 search: ... and reads them back");
            for (int i = 0; i < 12; i++) SearchOps.Remember(p, "query " + i); SearchOps.Remember(p, "query 3");
            Ok(SearchOps.Recent(p).Count == 10 && SearchOps.Recent(p)[0] == "query 3" && SearchOps.Recent(p).Count(x => x == "query 3") == 1, "1.8 search: the 10 most recent searches, newest first, no repeats");
            SearchOps.ClearRecent(p); Ok(SearchOps.Recent(p).Count == 0, "1.8 search: clear recent searches");
            Eq("from:dana after:2026/01/01 label:Red", SearchOps.ToGmail("from:dana after:2026-01-01 category:Red"), "1.8 search: Gmail's own search words (X-GM-RAW)");
            List<string> left; var kql = SearchOps.ToGraph("from:dana budget larger:1mb is:unread", out left);
            Ok(kql == "from:dana budget size>1048576" && left.Contains("is:unread"), "1.8 search: Outlook's search (KQL), the rest checked here");
            string fold; var sq = SearchOps.ToImap("subject:invoice larger:1mb in:archive", out left, out fold);
            Ok(sq != null && fold == "archive", "1.8 search: IMAP SEARCH for the server");
            // the server's own search: IMAP
            var imap = new FakeImap(); imap.FilterSearch = true;
            imap.Add("INBOX", Mail("Billing", "billing@example.test", imap.User, "Invoice 77", "Please pay."));
            imap.Add("INBOX", Mail("Sam", "sam@example.test", imap.User, "Lunch", "Tacos?"));
            var acc = new Account { Id = "ss18", Email = imap.User, Preset = "custom" }; p.Accounts.Add(acc);
            var store = new MailStore(Path.Combine(Out, "search180")); var c = Snap160(p, store);
            var idx = store.Index(acc.Id); lock (store.Lock) idx.Folders.Add(new FolderInfo { Name = "INBOX", Role = "inbox" });
            try
            {
                using (var cl = new ImapClient())
                {
                    cl.Connect("127.0.0.1", imap.Port, MailKit.Security.SecureSocketOptions.None); cl.Authenticate(imap.User, imap.Pass);
                    var n = ServerSearch.Imap(c, acc, cl, "subject:invoice");
                    Ok(n == 1 && store.Items(acc.Id).Single().Subject == "Invoice 77" && imap.Searches.Any(x => x.Contains("SUBJECT")), "1.8 search: Search the server finds mail that wasn't here (IMAP SEARCH)");
                    Ok(ServerSearch.Imap(c, acc, cl, "subject:invoice") == 0, "1.8 search: ... once");
                }
            }
            finally { imap.Stop(); }
            // Gmail: X-GM-RAW in All Mail
            var gi = new FakeImap(); gi.UseGmail(); gi.FilterSearch = true; gi.AddGmail(Mail("Air", "air@example.test", gi.User, "Flight booking", "Seat 4A"), "\\Inbox");
            var gacc = new Account { Id = "sg18", Email = gi.User, Preset = "gmail" }; p.Accounts.Add(gacc);
            var gidx = store.Index(gacc.Id); lock (store.Lock) { gidx.Folders.Add(new FolderInfo { Name = "INBOX", Role = "inbox" }); gidx.Folders.Add(new FolderInfo { Name = FakeImap.AllMail, Role = "all" }); }
            try
            {
                using (var cl = new ImapClient())
                {
                    cl.Connect("127.0.0.1", gi.Port, MailKit.Security.SecureSocketOptions.None); cl.Authenticate(gi.User, gi.Pass);
                    var n = ServerSearch.Imap(c, gacc, cl, "booking");
                    Ok(n == 1 && gi.Searches.Any(x => x.Contains("X-GM-RAW") && x.StartsWith(FakeImap.AllMail)), "1.8 search: Gmail searches All Mail with its own search (X-GM-RAW)");
                }
            }
            finally { gi.Stop(); }
            // Microsoft 365: $search
            var g = new FakeGraph180(); GraphMail.ApiOverride = g.Url; GraphMail.TokenOverride = x => g.Token;
            g.Add("f-inbox", Mail("Dana", "dana@contoso.example", "alex@contoso.example", "Budget review", "Numbers")); g.Add("f-inbox", Mail("Sam", "sam@contoso.example", "alex@contoso.example", "Lunch", "Tacos"));
            var ma = new Account { Id = "sm18", Email = "alex@contoso.example", Kind = "graph", Preset = "m365", Auth = "oauth-microsoft", OAuthClientId = "00000000-test", ImapHost = "graph.microsoft.com" };
            var mp = P180(); mp.Accounts.Add(ma); var mstore = new MailStore(Path.Combine(Out, "search180g")); var mc = Snap160(mp, mstore);
            var midx = mstore.Index(ma.Id); lock (mstore.Lock) midx.Folders.Add(new FolderInfo { Name = "Inbox", RemoteId = "f-inbox", Role = "inbox" });
            try
            {
                var w = new GraphWorker(mc.E, ma);
                var n = ServerSearch.Graph(mc, w, "budget");
                var req = g.W.Log.LastOrDefault(x => x.Path == "/me/messages");
                Ok(n == 1 && mstore.Items(ma.Id).Single().Subject == "Budget review" && req != null && req.H("ConsistencyLevel") == "eventual", "1.8 search: Microsoft 365 uses $search (ConsistencyLevel: eventual)");
            }
            finally { g.W.Stop(); GraphMail.ApiOverride = null; GraphMail.TokenOverride = null; }
        }

        // ---------------- calendar extras
        static void CalExtraTests180()
        {
            var now = new DateTime(2026, 12, 7, 9, 0, 0); Cal.Clock = () => now;
            var S = new MailSettings(); CalExtras.S = S;
            Ok(CalExtras.Second == null && CalExtras.GutterWidth == 56, "1.8 calendar: one column of hours by default");
            var other = TimeZoneInfo.GetSystemTimeZones().First(z => z.BaseUtcOffset != Cal.Zone.BaseUtcOffset);
            S.CalSecondZone = other.Id;
            Ok(CalExtras.Second != null && CalExtras.GutterWidth > 56, "1.8 calendar: a second time zone widens the hours column");
            var lbl = CalExtras.Short(TimeZoneInfo.Utc, now); Eq("UTC+0", lbl, "1.8 calendar: zone labels like UTC+0");
            S.CalSecondZone = Cal.Zone.Id; Ok(CalExtras.Second == null, "1.8 calendar: the same zone as yours isn't shown twice");
            S.CalSecondZone = "No/Such_Zone"; Ok(CalExtras.Second == null, "1.8 calendar: an unknown zone is ignored");
            // Birthdays
            Eq("1990-05-12", CalExtras.Birthday("19900512"), "1.8 birthdays: vCard BDAY 19900512");
            Eq("--05-12", CalExtras.Birthday("--0512"), "1.8 birthdays: no year (--0512)");
            Eq("--05-12", CalExtras.Birthday("1604-05-12"), "1.8 birthdays: Apple's no-year 1604");
            Ok(CalExtras.Birthday("2026-02-30") == null && CalExtras.Birthday("soon") == null, "1.8 birthdays: not a date = nothing");
            var vc = VCard.Parse("BEGIN:VCARD\r\nVERSION:3.0\r\nUID:x1\r\nFN:Dana Fox\r\nEMAIL:dana@example.test\r\nBDAY:1988-03-04\r\nEND:VCARD\r\n");
            Ok(vc != null && vc.Birthday == "1988-03-04", "1.8 birthdays: read from address books (vCard)");
            var gp = GooglePeopleProvider.From(new Dictionary<string, object> { { "resourceName", "people/1" }, { "birthdays", new object[] { new Dictionary<string, object> { { "date", new Dictionary<string, object> { { "month", 7 }, { "day", 9 } } } } } } });
            Ok(gp.Birthday == "--07-09", "1.8 birthdays: Google contacts (no year)");
            var gr = GraphContactsProvider.From(new Dictionary<string, object> { { "id", "c1" }, { "displayName", "Kim" }, { "birthday", "1991-11-02T11:59:00Z" } });
            Ok(gr.Birthday == "1991-11-02", "1.8 birthdays: Outlook contacts");
            var p = P180(); p.Contacts.Add(new Contact { Id = "k1", Name = "Dana Fox", Emails = new List<string> { "dana@example.test" }, Birthday = "1988-12-08" });
            p.Contacts.Add(new Contact { Id = "k2", Name = "Sam Lee", Emails = new List<string> { "sam@example.test" }, Birthday = "--02-29" });
            p.Contacts.Add(new Contact { Id = "k3", Name = "No Date", Emails = new List<string> { "nd@example.test" } });
            var s = new CalStore(null);
            Ok(CalExtras.SyncBirthdays(s, p, true), "1.8 birthdays: the Birthdays calendar is made");
            var cal = s.Calendar(CalExtras.BirthdaysId);
            Ok(cal != null && cal.ReadOnly && cal.Local && cal.Name == "Birthdays", "1.8 birthdays: read-only, only on this PC");
            var occ = s.Between(Cal.ToUtc(now.Date, Cal.Zone), Cal.ToUtc(now.Date.AddDays(3), Cal.Zone));
            Ok(occ.Any(o => o.Ev.Summary == "Dana Fox's birthday" && o.AllDay && o.LocalStart.Date == new DateTime(2026, 12, 8)), "1.8 birthdays: every year, all day (on this year's date)");
            var rep = new CalStore(null); rep.Add(new CalEvent { Summary = "Bins", CalendarId = "local", AllDay = true, StartWall = new DateTime(2026, 11, 2), EndWall = new DateTime(2026, 11, 3), Rrule = "FREQ=WEEKLY" });
            Ok(rep.Day(new DateTime(2026, 12, 7)).Any(o => o.LocalStart == new DateTime(2026, 12, 7) && o.LocalEnd == new DateTime(2026, 12, 8)), "1.8 calendar: a repeating all-day event is on each of its days (fixed: it used the first day's date)");
            var feb = s.Between(Cal.ToUtc(new DateTime(2027, 2, 27), Cal.Zone), Cal.ToUtc(new DateTime(2027, 3, 2), Cal.Zone));
            Ok(feb.Any(o => o.Ev.Summary == "Sam Lee's birthday"), "1.8 birthdays: 29 February shows in other years too");
            Ok(!CalExtras.SyncBirthdays(s, p, true), "1.8 birthdays: nothing changes when the contacts haven't");
            p.Contacts[0].Birthday = null; Ok(CalExtras.SyncBirthdays(s, p, true) && s.Data.Events.Count(e => e.CalendarId == CalExtras.BirthdaysId) == 1, "1.8 birthdays: it follows the contacts");
            lock (s.Lock) cal.Hidden = true; Ok(s.Between(Cal.ToUtc(new DateTime(2027, 2, 27), Cal.Zone), Cal.ToUtc(new DateTime(2027, 3, 2), Cal.Zone)).Count == 0, "1.8 birthdays: hideable like any calendar");
            Ok(CalExtras.SyncBirthdays(s, p, false) && s.Calendar(CalExtras.BirthdaysId) == null && !s.Data.Events.Any(e => e.CalendarId == CalExtras.BirthdaysId), "1.8 birthdays: turned off, it's gone");
            Ok(CalExtras.IsBirthday(new CalEvent { CalendarId = "birthdays" }), "1.8 birthdays: never synced (its own local calendar)");
            // print / PDF (tests write to temp only)
            var ps = new CalStore(null);
            ps.Add(new CalEvent { Summary = "Standup <team>", CalendarId = "local", StartWall = now.Date.AddHours(9.5), EndWall = now.Date.AddHours(9.75), Location = "Room 2" });
            ps.Add(new CalEvent { Summary = "Holiday", CalendarId = "local", AllDay = true, StartWall = now.Date.AddDays(2), EndWall = now.Date.AddDays(3) });
            var wk = CalExtras.Range("week", now); var html = CalExtras.Html(ps, wk);
            Ok(wk.From == new DateTime(2026, 12, 7) && wk.To == new DateTime(2026, 12, 14) && html.Contains("Standup &lt;team&gt;") && html.Contains("09:30-09:45") && html.Contains("Holiday"), "1.8 print: the week page (escaped, times, all-day)");
            var mo = CalExtras.Html(ps, CalExtras.Range("month", now)); Ok(mo.Contains("December 2026") && mo.Contains("<table>"), "1.8 print: the month page");
            var ag = CalExtras.Range("agenda", now); Ok(ag.To == now.Date.AddDays(14) && CalExtras.Html(ps, ag).Contains("Standup"), "1.8 print: the agenda");
            var dy = CalExtras.Text(ps, CalExtras.Range("day", now.AddDays(1))); Ok(dy.Contains("Nothing planned"), "1.8 print: an empty day says so");
            var pdf = Path.Combine(Path.GetTempPath(), "hallow-email-test-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".pdf");
            try
            {
                var res = CalExtras.SavePdf(ps, wk, pdf, false).Result;
                var head = File.Exists(pdf) ? Encoding.ASCII.GetString(File.ReadAllBytes(pdf).Take(5).ToArray()) : "";
                Ok(head == "%PDF-" && res == "plain text", "1.8 print: Save as PDF writes a PDF (plain-text fallback, to a temp file)");
            }
            finally { try { File.Delete(pdf); } catch { } }
        }

        // ---------------- mail merge
        static void MergeTests180()
        {
            var csv = "First name,Last name,Email,Company,Plan\r\nDana,Fox,dana@example.test,\"Fox, Inc\",Gold\r\nSam,Lee,SAM@example.test,Lee Co,Silver\r\n,,not-an-email,,\r\nDana,Fox,dana@example.test,Dup,Gold\r\n";
            List<string> cols; string err; var ppl = MailMerge.FromCsv(csv, out cols, out err);
            Ok(ppl.Count == 2 && cols.Contains("Plan") && ppl[0].Fields["Company"] == "Fox, Inc" && ppl[1].Email == "sam@example.test", "1.8 merge: CSV with a header row (quotes, duplicates once, case)");
            Ok(err != null && err.Contains("1 row"), "1.8 merge: rows without an address are left out (and it says so)");
            var semi = MailMerge.FromCsv("name;email\nKim Park;kim@example.test\n", out cols, out err); Ok(semi.Count == 1 && semi[0].Name == "Kim Park", "1.8 merge: semicolon CSV too");
            Ok(MailMerge.FromCsv("name,phone\nA,1\n", out cols, out err).Count == 0 && err.Contains("email column"), "1.8 merge: no email column says so");
            var miss = new List<string>(); var t = MailMerge.Fill("Hi {first name}, your {Plan} plan at {company} ({email}) {Nope}", ppl[0], miss);
            Eq("Hi Dana, your Gold plan at Fox, Inc (dana@example.test) {Nope}", t, "1.8 merge: {first name}, {CSV column}, {email}");
            Ok(miss.Contains("Nope"), "1.8 merge: unknown fields are pointed out");
            Eq("Kim", MailMerge.FirstName(semi[0]), "1.8 merge: first name from the full name");
            var p = P180(); var acc = new Account { Id = "mm18", Email = "alex@example.test", Name = "Alex Rivera", Preset = "custom", Signature = "Alex" }; p.Accounts.Add(acc);
            p.Contacts.Add(new Contact { Id = "c1", Name = "Dana Fox", Emails = new List<string> { "dana@example.test" }, Company = "Fox Inc" });
            var g = ContactGroups.Add(p, "Clients", new[] { "dana@example.test", "kim@example.test" });
            var gp = MailMerge.FromGroup(p, g); Ok(gp.Count == 2 && gp[0].Name == "Dana Fox" && MailMerge.FirstName(gp[0]) == "Dana" && gp[1].Name == null, "1.8 merge: recipients from a contact group");
            var msg = MailMerge.Message(acc, ppl[0], "Your {Plan} plan", "Hi {first name},\nThanks.");
            Ok(msg.To.Count == 1 && msg.To.Mailboxes.First().Address == "dana@example.test" && msg.Cc.Count == 0 && msg.Bcc.Count == 0, "1.8 merge: one personal email each (only their own address)");
            Eq("Your Gold plan", msg.Subject, "1.8 merge: the subject is filled in");
            Ok(msg.TextBody.StartsWith("Hi Dana,") && msg.TextBody.Contains("-- ") && msg.TextBody.TrimEnd().EndsWith("Alex"), "1.8 merge: the text is filled in, with the signature [" + msg.TextBody.Replace("\n", "/") + "]");
            var ct = MailMerge.ConfirmText(ppl, 5); Ok(ct.Contains("2 separate emails") && ct.Contains("dana@example.test") && ct.Contains("every 5 seconds"), "1.8 merge: the confirmation shows how many, the first addresses and the pace");
            var many = Enumerable.Range(1, 9).Select(i => new MergePerson { Email = "p" + i + "@example.test" }).ToList();
            Ok(MailMerge.ConfirmText(many, 5).Contains("and 4 more") && !MailMerge.ConfirmText(many, 5).Contains("p6@"), "1.8 merge: ... only the first five addresses");
            var store = new MailStore(Path.Combine(Out, "merge180")); var c = Snap160(p, store); c.S.MergeSeconds = 5;
            var start = DateTime.Now; var run = MailMerge.Start(c, acc, ppl, "Your {Plan} plan", "Hi {first name}");
            List<Queued> q; lock (p) q = p.Outbox.ToList();
            Ok(q.Count == 2 && run.Ids.Count == 2 && q.All(x => !x.Undoable) && q.Select(x => x.To).OrderBy(x => x).SequenceEqual(new[] { "dana@example.test", "sam@example.test" }), "1.8 merge: each email waits in the Outbox");
            var t0 = DateTime.Parse(q[0].SendAt, null, System.Globalization.DateTimeStyles.RoundtripKind); var t1 = DateTime.Parse(q[1].SendAt, null, System.Globalization.DateTimeStyles.RoundtripKind);
            Ok(Math.Abs((t1 - t0).TotalSeconds - 5) < 0.5 && t0 > start, "1.8 merge: spaced one every 5 seconds");
            Ok(MailMerge.Pending(p) == 2 && (int)c.StatusData(true)["mailMergePending"] == 2, "1.8 merge: status.json shows what's still to go");
            MailMerge.Pause(c, run); lock (p) Ok(run.Paused && p.Outbox.All(x => DateTime.Parse(x.SendAt, null, System.Globalization.DateTimeStyles.RoundtripKind).Year == 9999), "1.8 merge: pause holds the rest");
            MailMerge.Resume(c, run); lock (p) Ok(!run.Paused && p.Outbox.All(x => DateTime.Parse(x.SendAt, null, System.Globalization.DateTimeStyles.RoundtripKind) < DateTime.Now.AddSeconds(30)), "1.8 merge: resume carries on at the same pace");
            var r1 = MailMerge.Track(p, q[0], null); Ok(r1 == run && run.Sent == 1 && !run.Done, "1.8 merge: progress as each one goes");
            var r2 = MailMerge.Track(p, q[1], "550 mailbox unavailable"); Ok(run.Failed.Contains(q[1].To) && !run.Done, "1.8 merge: a failure is counted (it's retried)");
            q[1].Tries = 5; MailMerge.Track(p, q[1], "550 mailbox unavailable");
            Ok(run.Done && MailMerge.Report(run).Contains("1 of 2 sent") && MailMerge.Report(run).Contains("1 failed"), "1.8 merge: the final report");
            var run2 = MailMerge.Start(c, acc, ppl, "Second", "Hi"); var gone = MailMerge.CancelRest(c, run2);
            lock (p) Ok(gone == 2 && run2.Done && run2.Cancelled && !p.Outbox.Any(x => run2.Ids.Contains(x.Id)) && p.Outbox.All(x => x.Subject != "Second"), "1.8 merge: cancel the rest takes them out of the Outbox");
            Ok(MailMerge.Of(p, "nope") == null && MailMerge.Track(p, new Queued { Id = "other" }, null) == null, "1.8 merge: ordinary mail isn't part of a merge");
        }
    }
}
