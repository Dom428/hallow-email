// Hallow Email 1.5 tests: follow-ups (waiting for a reply, reminders to yourself, cleared by a reply, held during games, catch-up),
// pin and mute, the Attachments view (kinds, filters, BODYSTRUCTURE), clean up by sender with Undo, save as .eml / PDF (WebView2's
// PrintToPdf into the test folder only - nothing is ever printed), and .mbox backup / import - against the local IMAP stand-in
// (tests\FakeServers.cs). Made-up data only; everything is written under tests\out.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using MailKit;
using MimeKit;

namespace HallowEmail.Tests
{
    public static partial class Run
    {
        public static void Tests150()
        {
            var keepClock = Engine.Clock;
            try
            {
                foreach (var t in new Action[] { FollowUpTests150, PinMuteTests150, AttachmentTests150, MboxTests150, SavePrintTests150, ImapTests150, PdfTests150 })
                {
                    try { t(); } catch (Exception e) { Ok(false, "1.5 " + t.Method.Name + " threw " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace); }
                }
            }
            finally { Engine.Clock = keepClock; }
        }

        static MailStore Store150(string name, string acc)
        {
            var store = new MailStore(Path.Combine(Out, name)); var idx = store.Index(acc);
            lock (store.Lock) foreach (var f in new[] { new[] { "INBOX", "inbox" }, new[] { "Sent", "sent" }, new[] { "Archive", "archive" }, new[] { "Junk", "junk" }, new[] { "Trash", "trash" }, new[] { "Drafts", "drafts" } }) idx.Folders.Add(new FolderInfo { Name = f[0], Role = f[1] });
            return store;
        }
        static uint uid150 = 100;
        static MailItem Put150(MailStore s, string acc, string folder, string fromName, string from, string subject, string id, DateTime when, Action<MailItem> f = null)
        {
            var it = new MailItem { Account = acc, Folder = folder, UidValidity = 1, Uid = uid150++, FromName = fromName, FromAddr = from, Subject = subject, MessageId = id, Date = when.ToString("s"), Seen = true, Category = "people", Thread = "t:" + id };
            if (f != null) f(it); s.Put(it); return it;
        }

        // ---------------- follow-ups
        static void FollowUpTests150()
        {
            var me = "alex@example.test"; var now = new DateTime(2026, 12, 7, 9, 0, 0); Engine.Clock = () => now;
            var p = new Profile(); p.Fix(); p.Accounts.Add(new Account { Id = "f1", Email = me, Name = "Alex", SendAs = new List<string> { "alex@home.example" } });
            var store = Store150("follow150", "f1"); var E = new Engine(p, new MailSettings(), store);
            var sent = Put150(store, "f1", "Sent", "Alex", me, "Quarterly numbers", "qn1@example.test", now.AddDays(-1), i => i.To = "Sam Lee <sam@example.org>");
            var f = E.AddFollowUp("reply", "f1", sent.MessageId, null, sent.Subject, sent.To, sent.When, now.AddDays(2), null, null);
            Eq(1, E.WaitingCount(), "1.5 follow-up: waiting for a reply");
            Ok(E.CheckFollowUps(now).Count == 0 && E.DueKeys().Count == 0 && !f.IsDue, "1.5 follow-up: nothing comes back before it's due");
            var chip = FollowUpUi.Chip(E, sent, "waiting"); Ok(chip != null && chip.Item1.StartsWith("Waiting - ") && chip.Item2 == "Lilac", "1.5 follow-up: the Waiting view's chip");
            Ok(FollowUpUi.Chip(E, sent, "inbox") == null, "1.5 follow-up: no chip in the inbox while it waits");
            // my own message in the conversation (a nudge from another of my addresses) doesn't count as an answer
            Put150(store, "f1", "Sent", "Alex", "alex@home.example", "Re: Quarterly numbers", "qn2@example.test", now.AddHours(1), i => { i.InReplyTo = "qn1@example.test"; i.Thread = "t:qn1@example.test"; });
            now = now.AddDays(3);
            var fired = E.CheckFollowUps(now);
            Ok(fired.Count == 1 && fired[0].Id == f.Id && f.IsDue, "1.5 follow-up: due with no reply - it comes back (my own mail in the thread isn't a reply)");
            Ok(E.DueKeys().Contains(sent.Key) && store.Find(sent.Key).Back == now.ToString("s"), "1.5 follow-up: the sent message goes to the top of the inbox (sorted by when it came back)");
            chip = FollowUpUi.Chip(E, sent, "inbox"); Ok(chip != null && chip.Item1 == "No reply yet" && chip.Item2 == "Amber", "1.5 follow-up: \"No reply yet\" chip");
            Eq(1, E.FollowUpsDueCount(), "1.5 follow-up: followUpsDue count");
            var note = HeldNotes.For(f); Ok(note[0] == "No reply yet" && note[1].Contains("Quarterly numbers") && note[1].Contains("Sam Lee"), "1.5 follow-up: the quiet note says what and to whom");
            Ok(E.CheckFollowUps(now.AddMinutes(1)).Count == 0, "1.5 follow-up: comes back once (no repeated notes)");
            // Sam answers: cleared by itself
            Put150(store, "f1", "INBOX", "Sam Lee", "sam@example.org", "Re: Quarterly numbers", "qn3@example.org", now.AddHours(1), i => { i.InReplyTo = "qn2@example.test"; i.References = new List<string> { "qn1@example.test", "qn2@example.test" }; });
            E.CheckFollowUps(now.AddHours(2));
            Ok(E.FollowUpsList().Count == 0 && E.DueKeys().Count == 0, "1.5 follow-up: a reply clears it automatically");
            // a reply by subject-less threading (same conversation id) also counts
            var s2 = Put150(store, "f1", "Sent", "Alex", me, "Dinner plans", "dp1@example.test", now, i => i.To = "jo@example.org");
            E.AddFollowUp("reply", "f1", s2.MessageId, null, s2.Subject, s2.To, now, now.AddDays(1), null, null);
            Put150(store, "f1", "INBOX", "Jo", "jo@example.org", "Re: Dinner plans", "dp2@example.org", now.AddHours(3), i => i.Thread = "t:dp1@example.test");
            E.CheckFollowUps(now.AddHours(4)); Ok(E.FollowUpsList().Count == 0, "1.5 follow-up: a reply in the same conversation clears it");
            // a reply in Spam doesn't count
            var s3 = Put150(store, "f1", "Sent", "Alex", me, "Invoice 12", "in1@example.test", now, i => i.To = "billing@example.org");
            var f3 = E.AddFollowUp("reply", "f1", s3.MessageId, null, s3.Subject, s3.To, now, now.AddDays(1), null, null);
            Put150(store, "f1", "Junk", "Billing", "billing@example.org", "Re: Invoice 12", "in2@example.org", now.AddHours(1), i => i.InReplyTo = "in1@example.test");
            Ok(E.CheckFollowUps(now.AddDays(2)).Count == 1, "1.5 follow-up: a \"reply\" in Spam doesn't clear it");
            E.StopFollowUp(f3.Id); Eq(0, E.FollowUpsList().Count, "1.5 follow-up: Done takes it off the list");
            // still in the Outbox (Send later / Undo send): never comes back, and Undo send takes it away
            p.Outbox.Add(new Queued { Id = "q150", Account = "f1", SendAt = now.AddDays(5).ToString("o"), Subject = "Later", Mime = "" });
            var fq = E.AddFollowUp("reply", "f1", "later1@example.test", null, "Later", "kim@example.org", now, now.AddHours(1), null, "q150");
            Ok(E.CheckFollowUps(now.AddDays(1)).Count == 0, "1.5 follow-up: not while the message is still in the Outbox");
            Ok(E.Undo("q150") && !E.FollowUpsList().Any(x => x.Id == fq.Id), "1.5 follow-up: Undo send takes the follow-up away too");
            // "Remind me" on a received message: a reminder to yourself, cleared when you answer
            var got = Put150(store, "f1", "INBOX", "Riley", "riley@example.org", "Can you check this?", "rc1@example.org", now);
            var self = E.RemindMe(got, now.AddDays(1));
            Ok(self.Kind == "self" && self.Key == got.Key, "1.5 remind me: on someone else's mail it's a reminder to yourself");
            Put150(store, "f1", "INBOX", "Riley", "riley@example.org", "Re: Can you check this?", "rc2@example.org", now.AddHours(1), i => i.InReplyTo = "rc1@example.org");
            Ok(E.CheckFollowUps(now.AddHours(2)).Count == 0 && E.FollowUpsList().Count == 1, "1.5 remind me: their second message doesn't clear your reminder");
            var catchUp = new Engine(p, new MailSettings(), store); var evt = new List<FollowUp>(); catchUp.FollowUpsDue += l => evt.AddRange(l);
            now = now.AddDays(2); catchUp.Tick();
            Ok(evt.Count == 1 && evt[0].Kind == "self" && HeldNotes.For(evt[0])[0] == "Follow up", "1.5 remind me: catch-up - a reminder due while the app was closed comes back at the first tick");
            Put150(store, "f1", "Sent", "Alex", me, "Re: Can you check this?", "rc3@example.test", now.AddHours(1), i => i.InReplyTo = "rc1@example.org");
            E.CheckFollowUps(now.AddHours(2)); Eq(0, E.FollowUpsList().Count, "1.5 remind me: answering it clears the reminder");
            var mine = E.RemindMe(s2, now.AddDays(1)); Ok(mine.Kind == "reply" && mine.To == "jo@example.org", "1.5 remind me: on your own sent mail it waits for a reply");
            E.StopFollowUp(mine.Id);
            // kept with the profile (profile.bin is encrypted like snoozes)
            E.AddFollowUp("reply", "f1", "keep1@example.test", null, "Secret project budget", "x@example.org", now, now.AddDays(3), null, null);
            Ok(Json.Read<Profile>(Json.Bytes(p)).FollowUps.Count == 1, "1.5 follow-up: saved with the profile");
            var bin = Path.Combine(MailSettings.Dir, "profile.bin"); Ok(File.Exists(bin) && !Encoding.UTF8.GetString(File.ReadAllBytes(bin)).Contains("Secret project budget"), "1.5 follow-up: stored encrypted (profile.bin)");
            // held during games, sent when the game ends
            var held = new HeldNotes(); held.Add("No reply yet", "x"); var sentNotes = new List<string>(); bool game = true;
            Ok(held.Flush(false, () => game, (t, x) => sentNotes.Add(t)) == 0 && held.Count == 1 && sentNotes.Count == 0, "1.5 notes: held while a game runs");
            Ok(held.Flush(true, () => game, (t, x) => sentNotes.Add(t)) == 1 && sentNotes.Count == 1, "1.5 notes: \"also while a game is running\" lets it through");
            held.Add("Follow up", "y"); game = false; Ok(held.Flush(false, () => game, (t, x) => sentNotes.Add(t)) == 1 && held.Count == 0, "1.5 notes: sent when the game ends");
            // compose: Off / 1 / 3 / 7 days / a date
            var st = new ComposeState { RemindDays = 3 }; Ok(FollowUpUi.DueFor(st, now) == now.AddDays(3) && FollowUpUi.ComposeLabel(st) == "Remind me in 3 days", "1.5 compose: remind in 3 days");
            st.RemindAt = new DateTime(2026, 12, 24, 9, 0, 0); Ok(FollowUpUi.DueFor(st, now) == st.RemindAt && FollowUpUi.ComposeLabel(st).StartsWith("Remind me Thu 24 Dec"), "1.5 compose: a picked date wins");
            Ok(FollowUpUi.DueFor(new ComposeState(), now) == null && FollowUpUi.ComposeLabel(new ComposeState()) == "Remind me", "1.5 compose: off by default");
            Ok(Engine.FollowDays.SequenceEqual(new[] { 1, 3, 7 }), "1.5 compose: 1, 3 or 7 days");
            var msg = new ComposeState { To = "sam@example.org", Subject = "Hi", Text = "x", Rich = false }.Build(new Account { Email = me, Name = "Alex" });
            Ok(!string.IsNullOrEmpty(msg.MessageId), "1.5 compose: every message has a Message-ID (replies are matched by it)");
            Ok(FollowUpUi.ShortTo("\"Sam Lee\" <sam@example.org>, pat@example.org") == "Sam Lee +1", "1.5 follow-up: short recipient list");
            var ch = FollowUpUi.Choices(new DateTime(2026, 12, 7, 9, 0, 0)); Ok(ch.Count == 4 && ch[0].Item2 == new DateTime(2026, 12, 8, 8, 0, 0) && ch[3].Item2 == new DateTime(2026, 12, 14, 8, 0, 0), "1.5 remind me: choices (tomorrow morning ... next Monday)");
        }

        // ---------------- pin and mute
        static void PinMuteTests150()
        {
            var p = new Profile(); p.Fix(); p.Accounts.Add(new Account { Id = "m1", Email = "alex@example.test" }); p.Accounts.Add(new Account { Id = "m2", Email = "alex@work.example" });
            var store = Store150("pin150", "m1"); var E = new Engine(p, new MailSettings(), store); var now = new DateTime(2026, 12, 7, 9, 0, 0);
            var a = Put150(store, "m1", "INBOX", "Sam", "sam@example.org", "Trip", "tr1@example.org", now, i => i.Thread = "t:tr1");
            var b = Put150(store, "m1", "INBOX", "Jo", "jo@example.org", "Re: Trip", "tr2@example.org", now.AddHours(1), i => { i.Thread = "t:tr1"; i.InReplyTo = "tr1@example.org"; });
            var other = Put150(store, "m1", "INBOX", "Kim", "kim@example.org", "Other", "ot1@example.org", now);
            var conv = new List<MailItem> { b, a };
            Ok(E.TogglePin(conv) && E.IsPinned(conv) && E.IsPinned(new List<MailItem> { a }) && !E.IsPinned(new List<MailItem> { other }), "1.5 pin: a conversation is pinned (and only that one)");
            Ok(Json.Read<Profile>(Json.Bytes(p)).Pinned.Count == 1, "1.5 pin: kept with the profile (survives restarts)");
            var later = Put150(store, "m1", "INBOX", "Sam", "sam@example.org", "Re: Trip", "tr3@example.org", now.AddHours(2), i => i.Thread = "t:tr1");
            Ok(E.IsPinned(new List<MailItem> { later }), "1.5 pin: new mail in the conversation stays pinned");
            Ok(!E.IsPinned(new List<MailItem> { new MailItem { Account = "m2", Thread = "t:tr1", MessageId = "tr1@example.org" } }), "1.5 pin: per account");
            Ok(!E.TogglePin(conv) && !E.IsPinned(conv), "1.5 pin: unpin");
            // mute: replies skip the inbox
            lock (p) p.Muted.Add(Engine.MarkOf(conv));
            Ok(E.IsMuted(conv), "1.5 mute: muted");
            var reply = new MailItem { Account = "m1", MessageId = "tr9@example.org", InReplyTo = "tr2@example.org", References = new List<string> { "tr1@example.org" } };
            Ok(E.MutedReply(reply), "1.5 mute: a new reply (by In-Reply-To / References) is recognised");
            Ok(E.MutedReply(new MailItem { Account = "m1", MessageId = "tr10@example.org", InReplyTo = "tr9@example.org" }), "1.5 mute: and a reply to that reply");
            Ok(!E.MutedReply(new MailItem { Account = "m1", MessageId = "x@example.org", InReplyTo = "ot1@example.org" }) && !E.MutedReply(new MailItem { Account = "m2", InReplyTo = "tr1@example.org" }) && !E.MutedReply(new MailItem { Account = "m1" }), "1.5 mute: other conversations, other accounts and new threads aren't caught");
            Ok(Json.Read<Profile>(Json.Bytes(p)).Muted.Count == 1, "1.5 mute: kept with the profile");
            E.Unmute(conv); Ok(!E.IsMuted(conv) && !E.MutedReply(reply), "1.5 mute: unmute");
            Eq("pinned", MainWindow.PageId("waiting") == "waiting" && MainWindow.PageId("attachments") == "attachments" ? "pinned" : "no", "1.5 pages: open waiting / open attachments are page ids");
        }

        // ---------------- the Attachments view
        static void AttachmentTests150()
        {
            Eq("other", AttachmentsPage.Kind("invoice.pdf.exe", "application/pdf"), "1.5 attachments: the real (last) extension decides - invoice.pdf.exe is not a PDF");
            Eq("images", AttachmentsPage.Kind("Photo.JPG", null), "1.5 attachments: images");
            Eq("pdfs", AttachmentsPage.Kind("statement", "application/pdf"), "1.5 attachments: no extension - the type decides");
            Eq("documents", AttachmentsPage.Kind("report.docx", null), "1.5 attachments: documents");
            Eq("archives", AttachmentsPage.Kind("photos.7z", null), "1.5 attachments: archives");
            Eq("other", AttachmentsPage.Kind("setup.msi", null), "1.5 attachments: other");
            var now = new DateTime(2026, 12, 7, 9, 0, 0);
            var m1 = new MailItem { Account = "a", Folder = "INBOX", Uid = 1, Subject = "Plan", FromAddr = "sam@example.org", Date = now.ToString("s"), HasAttachments = true, Parts = new List<AttMeta> { new AttMeta { Name = "plan.pdf", Type = "application/pdf", Size = 2000 }, new AttMeta { Name = "map.png", Type = "image/png", Size = 90000 } } };
            var m2 = new MailItem { Account = "a", Folder = "INBOX", Uid = 2, Subject = "Old", FromAddr = "jo@example.org", Date = now.AddDays(-3).ToString("s"), HasAttachments = true, Parts = new List<AttMeta> { new AttMeta { Name = "budget.xlsx", Type = "application/vnd.ms-excel", Size = 500000 } } };
            var m3 = new MailItem { Account = "b", Folder = "INBOX", Uid = 3, Subject = "Not loaded yet", FromAddr = "kim@example.org", Date = now.AddDays(-1).ToString("s"), HasAttachments = true };
            var all = new[] { m1, m2, m3 };
            var rows = AttachmentsPage.Rows(all, "all", "", "date");
            Ok(rows.Count == 4 && rows[0].Part.Name == "plan.pdf" && rows[2].Kind == "unknown" && rows[3].Part.Name == "budget.xlsx", "1.5 attachments: every attachment, newest first, across accounts (unknown ones say so)");
            Ok(AttachmentsPage.Rows(all, "images", "", "date").Single().Part.Name == "map.png", "1.5 attachments: Images filter");
            Ok(AttachmentsPage.Rows(all, "documents", "", "date").Single().Part.Name == "budget.xlsx", "1.5 attachments: Documents filter");
            Ok(AttachmentsPage.Rows(all, "all", "BUDG", "date").Single().Mail == m2, "1.5 attachments: search by name");
            Ok(AttachmentsPage.Rows(all, "all", "", "size")[0].Part.Name == "budget.xlsx", "1.5 attachments: sort by size");
            Eq("1.9 MB", AttachmentsPage.Size(2000000), "1.5 attachments: sizes");
            Eq("evil_.exe", AttachmentActions.SafeName("evil‮/.exe", "x"), "1.5 attachments: unsafe names are cleaned before writing");
            // a 1.4 cache with bodies but no list: filled in from the body
            var store = Store150("att150", "a"); var raw = Mail("Sam", "sam@example.org", "alex@example.test", "With file", "see file", m => { var b = new BodyBuilder { TextBody = "see file" }; b.Attachments.Add("notes.txt", Encoding.UTF8.GetBytes("hello")); m.Body = b.ToMessageBody(); });
            var it = new MailItem { Account = "a", Folder = "INBOX", UidValidity = 1, Uid = 9, Subject = "With file", HasAttachments = true, Date = now.ToString("s") }; store.Put(it); store.PutBody(it, raw); it.BodyCached = true; store.Put(it);
            Ok(AttachmentsPage.Backfill(store, 50) == 1 && store.Find(it.Key).Parts.Single().Name == "notes.txt" && store.Find(it.Key).PartsFromBody, "1.5 attachments: lists from cached bodies are filled in once");
            string err; var v = AttachmentActions.Load(new Engine(new Profile(), new MailSettings(), store), store.Find(it.Key), out err);
            var part = AttachmentActions.Find(v, store.Find(it.Key).Parts[0], 0); Ok(part != null && Encoding.UTF8.GetString(part.Data) == "hello", "1.5 attachments: the row opens the right part");
            var path = AttachmentActions.Write(part); Ok(path.StartsWith(AttachmentActions.TempDir) && File.ReadAllText(path) == "hello", "1.5 attachments: Open writes it to the scan folder first");
            var stand = Path.Combine(Path.GetDirectoryName(typeof(Run).Assembly.Location), "FakeMpCmdRun.exe"); Defender.Override = stand;
            try { bool clean; Defender.Scan(path, out clean); Ok(clean, "1.5 attachments: and Defender (stand-in) scans it before it opens"); } finally { Defender.Override = null; }
        }

        // ---------------- mbox
        static void MboxTests150()
        {
            var a = Encoding.ASCII.GetBytes("From: sam@example.org\r\nSubject: one\r\nMessage-ID: <m1@example.org>\r\n\r\nHello\r\nFrom the desk of Sam\r\n>From quoted\r\n");
            var b = Encoding.ASCII.GetBytes("From: jo@example.org\r\nSubject: two\r\nMessage-ID: <m2@example.org>\r\n\r\nLast line without a newline");
            var path = Path.Combine(Out, "t150.mbox");
            using (var fs = File.Create(path)) { Mbox.Write(fs, a, new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc)); Mbox.Write(fs, b, DateTime.MinValue); }
            var text = File.ReadAllText(path);
            Ok(text.StartsWith("From MAILER-DAEMON Tue Dec 1 10:00:00 2026\n") && text.Contains("\n>From the desk of Sam\n") && text.Contains("\n>>From quoted\n") && !text.Contains("\r"), "1.5 mbox: From lines, mboxrd escaping, Unix line ends");
            var back = Mbox.Read(path).ToList();
            Ok(back.Count == 2 && back[0].SequenceEqual(a) && Encoding.ASCII.GetString(back[1]) == Encoding.ASCII.GetString(b) + "\r\n", "1.5 mbox: read back exactly (escaping undone)");
            Eq("m1@example.org", Backup.IdOf(back[0]), "1.5 mbox: Message-ID read from the headers");
            Eq(2, Mbox.Count(path), "1.5 mbox: count");
        }

        // ---------------- save / print
        static void SavePrintTests150()
        {
            var m = new MailItem { Subject = "Trip (draft) \\ plan", FromName = "Sam Lee", FromAddr = "sam@example.org", To = "alex@example.test", Date = "2026-12-07T09:00:00" };
            Eq("Trip (draft) _ plan.eml", SavePrint.FileName(m, ".eml"), "1.5 save: file name from the subject (cleaned)");
            var pdf = SavePrint.TextPdf(m.Subject, SavePrint.HeadLines(m), string.Join("\n", Enumerable.Range(1, 120).Select(i => "Line " + i + " (with brackets) and a long tail of words to wrap around the edge of the page")));
            var s = Encoding.GetEncoding(1252).GetString(pdf);
            Ok(s.StartsWith("%PDF-1.4") && s.TrimEnd().EndsWith("%%EOF") && s.Contains("(Trip \\(draft\\) \\\\ plan)") && s.Contains("/Count "), "1.5 PDF (plain text): a valid PDF with the subject escaped");
            Ok(int.Parse(System.Text.RegularExpressions.Regex.Match(s, @"/Count (\d+)").Groups[1].Value) >= 3, "1.5 PDF (plain text): long mail runs over several pages");
            var xref = s.IndexOf("\nxref\n"); var sx = int.Parse(System.Text.RegularExpressions.Regex.Match(s, @"startxref\n(\d+)").Groups[1].Value); Ok(sx == xref + 1, "1.5 PDF (plain text): the cross-reference table is where it says");
            var v = new BodyView { Html = "<p>Hi <img src=\"https://tracker.example/p.gif\"><script>alert(1)</script><b>there</b></p>" };
            var h = SavePrint.PrintHtml(m, v);
            Ok(h.Contains("Trip (draft) \\ plan") && h.Contains("From: Sam Lee &lt;sam@example.org&gt;") && !h.Contains("<script") && !h.Contains("src=\"https://tracker.example") && h.Contains("@media print"), "1.5 print: cleaned HTML, remote images blocked, headers on top");
            Ok(SavePrint.PrintHtml(m, new BodyView { Text = "plain <b>text</b>" }).Contains("plain &lt;b&gt;text&lt;/b&gt;"), "1.5 print: plain-text mail is escaped");
            var store = Store150("save150", "s1"); var it = new MailItem { Account = "s1", Folder = "INBOX", UidValidity = 1, Uid = 5, Subject = "x" }; store.Put(it);
            var raw = Mail("Sam", "sam@example.org", "alex@example.test", "x", "body"); store.PutBody(it, raw);
            Ok(SavePrint.Eml(new Engine(new Profile(), new MailSettings(), store), it, null).SequenceEqual(raw), "1.5 save as .eml: the message exactly as cached");
            var doc = SavePrint.TextDocument(m, new BodyView { Text = "hello" }); Ok(doc.Blocks.Count >= 4, "1.5 print (plain text): a printable document is laid out (nothing is printed)");
        }

        // ---------------- PDF through WebView2 (PrintToPdf into the test folder - never a printer)
        static void PdfTests150()
        {
            if (!Reader.WebView2Available()) { Ok(true, "1.5 PDF: WebView2 runtime not found - skipped"); return; }
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            CoreEnv150 = null; Exception err = null;
            Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, Path.Combine(Out, "wv2-pdf"), new Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions("--disable-background-networking --no-pings --mute-audio"))
                .ContinueWith(t => { if (t.Exception != null) err = t.Exception.InnerException; else CoreEnv150 = t.Result; }, TaskScheduler.FromCurrentSynchronizationContext());
            Pump150(() => CoreEnv150 != null || err != null, 30000);
            if (CoreEnv150 == null) { Ok(false, "1.5 PDF: environment " + (err == null ? "timed out" : err.Message)); return; }
            var m = new MailItem { Subject = "Quarterly numbers", FromName = "Sam Lee", FromAddr = "sam@example.org", To = "alex@example.test", Date = "2026-12-07T09:00:00" };
            var html = SavePrint.PrintHtml(m, new BodyView { Html = "<h1>Numbers</h1><p>Revenue up.</p><img src=\"https://images.example/chart.png\">" });
            var path = Path.Combine(Out, "print150.pdf"); string res = "pending";
            SavePrint.HtmlToPdf(CoreEnv150, html, path).ContinueWith(t => res = t.Exception != null ? t.Exception.InnerException.Message : t.Result, TaskScheduler.FromCurrentSynchronizationContext());
            Pump150(() => res != "pending", 40000);
            Ok(res == null && File.Exists(path) && Encoding.ASCII.GetString(File.ReadAllBytes(path).Take(5).ToArray()) == "%PDF-", "1.5 PDF: Save as PDF writes a PDF (WebView2 PrintToPdf, test folder only) " + (res ?? ""));
        }
        static Microsoft.Web.WebView2.Core.CoreWebView2Environment CoreEnv150;
        static bool Pump150(Func<bool> done, int ms)
        {
            var end = DateTime.Now.AddMilliseconds(ms);
            while (DateTime.Now < end)
            {
                if (done()) return true;
                var f = new DispatcherFrame(); var t = new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Background, (s, e) => f.Continue = false, Dispatcher.CurrentDispatcher); t.Start();
                Dispatcher.PushFrame(f); t.Stop();
            }
            return done();
        }

        // ---------------- against the IMAP stand-in: BODYSTRUCTURE, mute, follow-up cleared by a reply, clean up + Undo, export / import
        static void ImapTests150()
        {
            var imap = new FakeImap(); var smtp = new FakeSmtp(); var dir = Path.Combine(Out, "imap150"); Directory.CreateDirectory(dir);
            var me = "alex@example.test";
            imap.Add("INBOX", Mail("Sam Lee", "sam@example.org", me, "Project plan", "Attached.", m =>
            {
                var b = new BodyBuilder { TextBody = "Attached." }; b.Attachments.Add("plan.pdf", Encoding.ASCII.GetBytes("%PDF-1.4 fake plan")); b.Attachments.Add("photo.jpg", new byte[3000]); m.Body = b.ToMessageBody();
            }, null, "pp1@example.org"), "\\Seen");
            imap.Add("INBOX", Mail("Riley", "riley@example.org", me, "Team lunch", "Friday?\r\nFrom the desk of Riley", null, null, "tl1@example.org"));
            for (int i = 1; i <= 6; i++) imap.Add("INBOX", Mail("Letters", "news@letters.example", me, "Weekly digest " + i, "Issue " + i, null, null, "wd" + i + "@letters.example"), "\\Seen");
            imap.Add("Sent", Mail("Alex", me, "sam@example.org", "Quarterly numbers", "Here they are.", null, null, "qn1@example.test"), "\\Seen");
            var p = new Profile(); p.Fix(); var S = new MailSettings();
            var acc = new Account { Id = "t15", Email = me, Name = "Alex", Label = "Test", Preset = "custom", ImapHost = "127.0.0.1", ImapPort = imap.Port, ImapSecurity = "none", SmtpHost = "127.0.0.1", SmtpPort = smtp.Port, SmtpSecurity = "none", SendAs = new List<string>() };
            p.Accounts.Add(acc); Secrets.Set("pw:t15", imap.Pass);
            var store = new MailStore(Path.Combine(dir, "cache"));
            var E = new Engine(p, S, store); var newMail = new List<MailItem>(); E.NewMail += l => { lock (newMail) newMail.AddRange(l); };
            try
            {
                E.Start(); var w = E.W("t15");
                Ok(Until(() => w.State == "idle", 15000), "1.5 imap: synced and idling");
                var plan = store.Items("t15").FirstOrDefault(i => i.Subject == "Project plan");
                Ok(plan != null && plan.Parts != null && plan.Parts.Select(x => x.Name).OrderBy(x => x).SequenceEqual(new[] { "photo.jpg", "plan.pdf" }), "1.5 attachments: listed at sync (BODYSTRUCTURE / body)");
                // BODYSTRUCTURE alone (no body download)
                using (var c = Backup.Connect(E, acc, CancellationToken.None))
                {
                    var f = c.Inbox; f.Open(FolderAccess.ReadOnly);
                    var s = f.Fetch(new List<UniqueId> { new UniqueId(1) }, MessageSummaryItems.UniqueId | MessageSummaryItems.BodyStructure).Single();
                    var parts = Parse.PartsOf(s);
                    Ok(parts != null && parts.Count == 2 && parts.Any(x => x.Name == "plan.pdf" && x.Type == "application/pdf" && x.Size > 10) && parts.Any(x => x.Name == "photo.jpg" && x.Size >= 2900 && x.Size <= 3100), "1.5 attachments: names, types and sizes from BODYSTRUCTURE only" + (parts == null ? " (no structure: " + (s.Body == null ? "none" : s.Body.ToString()) + ")" : " (" + string.Join(", ", parts.Select(x => x.Name + " " + x.Type + " " + x.Size)) + ")"));
                    c.Disconnect(true);
                }
                // mute: archived now, and its replies skip the inbox quietly
                var lunch = store.Items("t15").First(i => i.Subject == "Team lunch");
                var n = E.Mute(new List<MailItem> { lunch });
                Ok(n == 1 && Until(() => imap.Find("Archive", "Team lunch") != null && imap.Find("INBOX", "Team lunch") == null, 10000), "1.5 mute: the conversation leaves the inbox (archived on the server)");
                Ok(Until(() => { var x = imap.Find("Archive", "Team lunch"); return x != null && x.Flags.Contains("\\Seen"); }, 5000), "1.5 mute: and is marked read");
                // a follow-up on my sent mail, then Sam replies (in a muted conversation, to show a muted reply still counts)
                var qn = store.Items("t15").First(i => i.Subject == "Quarterly numbers");
                var fu = E.AddFollowUp("reply", "t15", qn.MessageId, null, qn.Subject, qn.To, qn.When, DateTime.Now.AddDays(3), null, null);
                lock (newMail) newMail.Clear();
                imap.Add("INBOX", Mail("Riley", "riley@example.org", me, "Re: Team lunch", "Yes!", m => m.InReplyTo = "tl1@example.org", null, "tl2@example.org"));
                imap.Add("INBOX", Mail("Sam Lee", "sam@example.org", me, "Re: Quarterly numbers", "Thanks", m => m.InReplyTo = "qn1@example.test", null, "qn2@example.org"));
                Ok(Until(() => imap.Find("Archive", "Re: Team lunch") != null && imap.Find("INBOX", "Re: Team lunch") == null, 15000), "1.5 mute: a new reply skips the inbox (archived on the server)");
                Ok(Until(() => { var x = imap.Find("Archive", "Re: Team lunch"); return x != null && x.Flags.Contains("\\Seen"); }, 5000), "1.5 mute: read, kept in the archive");
                Ok(Until(() => { lock (newMail) return newMail.Any(i => i.Subject == "Re: Quarterly numbers"); }, 10000), "1.5 imap: the reply to my mail arrives as new mail");
                lock (newMail) Ok(!newMail.Any(i => i.Subject == "Re: Team lunch"), "1.5 mute: no new-mail note for it");
                E.CheckFollowUps(DateTime.Now.AddDays(4));
                Ok(!E.FollowUpsList().Any(x => x.Id == fu.Id), "1.5 follow-up: the reply (synced from the server) cleared it");
                // clean up by sender: keep the newest 2, archive the rest - then Undo
                var mine = E.FromSender("news@letters.example"); Eq(6, mine.Count, "1.5 clean up: counts their mail");
                var targets = E.CleanupTargets(mine, "keep", 2); Eq(4, targets.Count, "1.5 clean up: keep the newest 2");
                Eq("Archive 4 messages from Letters?", CleanupDialog.Question(4, "keep", "Letters"), "1.5 clean up: asks first with the count");
                var progress = new List<int>(); var u = E.Cleanup(targets, Engine.DestRole("keep"), "Letters", (d, t) => progress.Add(d), CancellationToken.None);
                Ok(u.Count == 4 && u.Error == null && progress.Count > 0 && progress.Last() == 4, "1.5 clean up: moved with progress");
                Ok(imap.Subjects("INBOX").Count(x => x.StartsWith("Weekly digest")) == 2 && imap.Subjects("Archive").Count(x => x.StartsWith("Weekly digest")) == 4, "1.5 clean up: on the server - 2 newest kept, 4 archived");
                Ok(u.Moves.All(x => x.NewUid != 0) && u.Until > DateTime.Now.AddMinutes(9), "1.5 clean up: Undo knows where each went (10 minutes)");
                var ue = E.UndoCleanup(u, null);
                Ok(ue == null && u.Undone && Until(() => imap.Subjects("INBOX").Count(x => x.StartsWith("Weekly digest")) == 6 && imap.Subjects("Archive").Count(x => x.StartsWith("Weekly digest")) == 0, 10000), "1.5 clean up: Undo moves them all back");
                Ok(Until(() => E.FromSender("news@letters.example").Count(i => i.Folder == "INBOX") == 6, 15000), "1.5 clean up: and the cache follows");
                var u2 = E.Cleanup(E.FromSender("news@letters.example"), Engine.DestRole("trash"), "Letters", null, CancellationToken.None);
                Ok(u2.Count == 6 && imap.Subjects("Trash").Count(x => x.StartsWith("Weekly digest")) == 6, "1.5 clean up: Move all to Trash (never deleted for good)");
                Ok(E.UndoCleanup(u2, null) == null && Until(() => imap.Subjects("INBOX").Count(x => x.StartsWith("Weekly digest")) == 6, 10000), "1.5 clean up: Undo from Trash too");
                var stopped = new CancellationTokenSource(); stopped.Cancel();
                Ok(E.Cleanup(E.FromSender("news@letters.example"), "archive", "Letters", null, stopped.Token).Count == 0, "1.5 clean up: Stop before a batch moves nothing more");
                var rule = Engine.CleanupRule("news@letters.example", "trash"); Ok(rule.From == "news@letters.example" && rule.Delete, "1.5 clean up: \"the same with future mail\" makes a rule (to Trash)");
                var rule2 = Engine.CleanupRule("news@letters.example", "archive"); Ok(rule2.SkipInbox && !rule2.Delete, "1.5 clean up: archive rule");
                Ok(Until(() => E.FromSender("news@letters.example").Count == 6, 15000), "1.5 clean up: synced again");
                // export INBOX to .mbox, stop after 2, resume
                var mbox = Path.Combine(dir, "inbox.mbox"); var job = new BackupJob();
                var r1 = Backup.Export(E, acc, "INBOX", mbox, job, () => { if (job.Done >= 2) job.Cts.Cancel(); });
                var mk = Backup.LoadMark(mbox);
                Ok(r1 == "stopped" && mk != null && mk.Done == 2 && Mbox.Count(mbox) == 2, "1.5 export: Stop part way leaves a resumable file (" + r1 + ")");
                var job2 = new BackupJob(); var r2 = Backup.Export(E, acc, "INBOX", mbox, job2, null);
                var inboxCount = imap.Count("INBOX"); var ids = Mbox.Read(mbox).Select(Backup.IdOf).ToList();
                Ok(r2 == null && ids.Count == inboxCount && ids.Distinct().Count() == inboxCount && job2.Done == inboxCount && !File.Exists(Backup.MarkPath(mbox)), "1.5 export: resumed - every message once (" + ids.Count + " of " + inboxCount + ")");
                var lunchRaw = Mbox.Read(mbox).Select(x => Encoding.UTF8.GetString(x)).FirstOrDefault(x => x.Contains("Subject: Project plan"));
                Ok(lunchRaw != null && lunchRaw.Contains("plan.pdf"), "1.5 export: attachments are inside");
                // the whole account: one file per folder, no Trash / Spam
                var whole = Path.Combine(dir, "whole"); Directory.CreateDirectory(whole);
                var r3 = Backup.Export(E, acc, null, whole, new BackupJob(), null);
                var files = Directory.GetFiles(whole, "*.mbox").Select(Path.GetFileName).ToList();
                Ok(r3 == null && files.Contains("Inbox.mbox") && files.Contains("Sent.mbox") && files.Contains("Archive.mbox") && !files.Contains("Trash.mbox") && !files.Contains("Junk.mbox"), "1.5 export: whole account - one .mbox per folder, not Trash or Spam (" + string.Join(", ", files) + ")");
                // import: a folder of .eml files into the inbox - one is already there
                var emls = Path.Combine(dir, "emls"); Directory.CreateDirectory(emls);
                File.WriteAllBytes(Path.Combine(emls, "a.eml"), Mail("Old Friend", "old@example.org", me, "From 2019", "hello again", null, null, "old1@example.org"));
                File.WriteAllBytes(Path.Combine(emls, "b.eml"), Mail("Old Friend", "old@example.org", me, "From 2020", "and again", null, null, "old2@example.org"));
                File.WriteAllBytes(Path.Combine(emls, "c.eml"), Mail("Sam Lee", "sam@example.org", me, "Project plan", "dupe", null, null, "pp1@example.org"));
                var ip = Backup.PlanImport(E, acc, "INBOX", emls, CancellationToken.None);
                Ok(ip.Error == null && ip.Count == 3 && ip.Dupes == 1, "1.5 import: counts first, finds the one already there (" + ip.Count + "/" + ip.Dupes + ")");
                var before = imap.Count("INBOX"); var ij = new BackupJob();
                var ir = Backup.Import(E, acc, "INBOX", emls, ip, ij, null);
                Ok(ir == null && imap.Count("INBOX") == before + 2 && ij.Skipped == 1 && imap.Find("INBOX", "From 2019") != null && imap.Find("INBOX", "From 2019").Flags.Contains("\\Seen"), "1.5 import: added as read, the duplicate skipped");
                // the exported .mbox into another folder, then again (all duplicates now)
                var ip2 = Backup.PlanImport(E, acc, "Receipts", mbox, CancellationToken.None);
                var ir2 = Backup.Import(E, acc, "Receipts", mbox, ip2, new BackupJob(), null);
                Ok(ir2 == null && imap.Count("Receipts") == ip2.Count && ip2.Count == inboxCount, "1.5 import: an .mbox file into a folder (" + imap.Count("Receipts") + ")");
                var ip3 = Backup.PlanImport(E, acc, "Receipts", mbox, CancellationToken.None); Ok(ip3.Count == ip3.Dupes && ip3.Count > 0, "1.5 import: importing it again finds only duplicates");
                var cj = new BackupJob(); cj.Cts.Cancel(); var cr = Backup.Import(E, acc, "Drafts", emls, Backup.PlanImport(E, acc, "Drafts", emls, CancellationToken.None), cj, null);
                Ok(cr == "stopped" && imap.Count("Drafts") == 0, "1.5 import: Stop adds nothing more");
            }
            finally { E.StopAll(); imap.Stop(); smtp.Stop(); Secrets.RemoveAccount("t15"); }
        }
    }
}
