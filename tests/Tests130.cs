// Hallow Email 1.3 tests: contacts and autocomplete, calendar invites (.ics parsing, time zones, iTIP replies), snooze that comes back
// to the inbox, send later catch-up, rules that delete / run on a folder, templates and signatures. Made-up people and mail only, and
// the 1.3 IMAP test runs against the local stand-in on 127.0.0.1 (tests\FakeServers.cs) - never a real account.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MimeKit;

namespace HallowEmail.Tests
{
    public static partial class Run
    {
        static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");

        static string Ics(string method, string evLines, string extra = "")
        {
            return "BEGIN:VCALENDAR\r\nPRODID:-//Example//Test//EN\r\nVERSION:2.0\r\n" + (method == null ? "" : "METHOD:" + method + "\r\n") + extra +
                   "BEGIN:VEVENT\r\n" + evLines + "END:VEVENT\r\nEND:VCALENDAR\r\n";
        }
        const string NyEvent = "UID:inv-123@example.org\r\nSEQUENCE:2\r\nDTSTAMP:20261201T120000Z\r\nDTSTART;TZID=America/New_York:20261210T090000\r\nDTEND;TZID=America/New_York:20261210T100000\r\n" +
            "SUMMARY:Planning\\, Q1\r\nLOCATION:Room 4\\; second floor\r\nDESCRIPTION:Agenda:\\n1. Budget\\n2. Hiring - this line is long enough that the sender folded i\r\n t across two lines\r\n" +
            "ORGANIZER;CN=\"Jordan Park\":mailto:jordan@example.org\r\nATTENDEE;CN=Alex;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:alex@example.test\r\n" +
            "ATTENDEE;CN=Riley;PARTSTAT=ACCEPTED:mailto:riley@example.org\r\nRRULE:FREQ=WEEKLY;COUNT=4\r\n";
        const string OfficeZone = "BEGIN:VTIMEZONE\r\nTZID:Office Time\r\nBEGIN:STANDARD\r\nDTSTART:19701025T030000\r\nRRULE:FREQ=YEARLY;BYMONTH=10;BYDAY=-1SU\r\nTZOFFSETFROM:+0200\r\nTZOFFSETTO:+0100\r\nEND:STANDARD\r\n" +
            "BEGIN:DAYLIGHT\r\nDTSTART:19700329T020000\r\nRRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=-1SU\r\nTZOFFSETFROM:+0100\r\nTZOFFSETTO:+0200\r\nEND:DAYLIGHT\r\nEND:VTIMEZONE\r\n";

        public static void Tests130()
        {
            InviteTests130(); ContactTests130(); TemplateTests130(); SnoozeRuleTests130();
            try { ImapTests130(); } catch (Exception e) { Ok(false, "1.3 imap threw " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace); }
        }

        // ---------------- calendar invites
        static void InviteTests130()
        {
            var keepZone = Invites.LocalZone; Invites.LocalZone = London;
            try
            {
                var inv = Invites.Parse(Ics("REQUEST", NyEvent));
                Ok(inv != null && inv.IsRequest && !inv.Cancelled && inv.Uid == "inv-123@example.org" && inv.Sequence == 2, "1.3 ics: a meeting request parses (UID, SEQUENCE)");
                Eq("Thu 10 Dec 2026, 14:00 - 15:00", inv.WhenText(), "1.3 ics: 09:00 New York shows as 14:00 in London");
                Ok((inv.TheirTime() ?? "").StartsWith("09:00 - 10:00 for the organiser (America/New York)"), "1.3 ics: the organiser's own clock is shown too: " + inv.TheirTime());
                Eq("Planning, Q1", inv.Summary, "1.3 ics: escaped comma");
                Eq("Room 4; second floor", inv.Location, "1.3 ics: escaped semicolon");
                Ok(inv.Description.Contains("\n1. Budget") && inv.Description.Contains("folded it across"), "1.3 ics: \\n and folded lines");
                Ok(inv.OrganizerEmail == "jordan@example.org" && inv.OrganizerName == "Jordan Park" && inv.Organizer == "Jordan Park <jordan@example.org>", "1.3 ics: organiser (quoted CN)");
                Ok(inv.Attendees.Count == 2 && inv.Me(new[] { "ALEX@example.test" }) != null && inv.Me(new[] { "ALEX@example.test" }).Rsvp, "1.3 ics: attendees; you are found whatever the case");
                Eq("Repeats every week", inv.Repeats, "1.3 ics: repeating");
                Invites.UseIcu = false;
                try { var inv2 = Invites.Parse(Ics("REQUEST", NyEvent)); Eq("Thu 10 Dec 2026, 14:00 - 15:00", inv2.WhenText(), "1.3 ics: the same without icu.dll (built-in IANA list)"); }
                finally { Invites.UseIcu = true; }
                var moz = Invites.Parse(Ics("REQUEST", NyEvent.Replace("TZID=America/New_York", "TZID=/mozilla.org/20050126_1/America/New_York")));
                Eq("Thu 10 Dec 2026, 14:00 - 15:00", moz.WhenText(), "1.3 ics: Mozilla-style TZID path");
                var utc = Invites.Parse(Ics("REQUEST", "UID:u2\r\nDTSTART:20260715T130000Z\r\nDURATION:PT1H30M\r\nSUMMARY:Call\r\nORGANIZER:mailto:jordan@example.org\r\n"));
                Eq("Wed 15 Jul 2026, 14:00 - 15:30", utc.WhenText(), "1.3 ics: UTC time + DURATION, summer time in London");
                var summer = Invites.Parse(Ics("REQUEST", "UID:u3\r\nDTSTART;TZID=Office Time:20260715T100000\r\nDTEND;TZID=Office Time:20260715T110000\r\nSUMMARY:Summer\r\n", OfficeZone));
                var winter = Invites.Parse(Ics("REQUEST", "UID:u4\r\nDTSTART;TZID=Office Time:20260115T100000\r\nSUMMARY:Winter\r\n", OfficeZone));
                Ok(summer.Start.Value.UtcDateTime.Hour == 8 && winter.Start.Value.UtcDateTime.Hour == 9 && !summer.ZoneUnknown, "1.3 ics: an unknown TZID uses the file's VTIMEZONE rules (+02:00 in July, +01:00 in January)");
                var unknown = Invites.Parse(Ics("REQUEST", "UID:u5\r\nDTSTART;TZID=Nowhere Time:20260115T100000\r\nSUMMARY:Where\r\n"));
                Ok(unknown.ZoneUnknown && unknown.WhenText().Contains("10:00"), "1.3 ics: a zone nobody knows is shown as written (and marked)");
                var allDay = Invites.Parse(Ics("REQUEST", "UID:u6\r\nDTSTART;VALUE=DATE:20261224\r\nDTEND;VALUE=DATE:20261226\r\nSUMMARY:Holiday\r\n"));
                Eq("Thu 24 - Fri 25 Dec 2026 (2 days)", allDay.WhenText(), "1.3 ics: all-day, two days (DTEND is exclusive)");
                var one = Invites.Parse(Ics("PUBLISH", "UID:u7\r\nDTSTART;VALUE=DATE:20261224\r\nSUMMARY:Eve\r\n"));
                Eq("Thu 24 Dec 2026, all day", one.WhenText(), "1.3 ics: all-day, one day");
                var cancel = Invites.Parse(Ics("CANCEL", NyEvent));
                Ok(cancel.Cancelled && !cancel.IsRequest, "1.3 ics: a cancellation isn't a request");
                Ok(Invites.Parse("hello") == null && Invites.Parse("BEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n") == null, "1.3 ics: nonsense / no event -> nothing");
                Eq(TimeSpan.FromMinutes(90), Invites.Duration("PT1H30M").Value, "1.3 ics: duration");
                Eq(TimeSpan.FromDays(8), Invites.Duration("P1W1D").Value, "1.3 ics: duration in weeks and days");

                // the iTIP reply
                var reply = Invites.ReplyIcs(inv, "DECLINED", "alex@example.test", "Alex", new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc));
                var rl = reply.Replace("\r\n ", "").Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                Ok(rl.Contains("METHOD:REPLY") && rl.Contains("UID:inv-123@example.org") && rl.Contains("SEQUENCE:2") && rl.Contains("DTSTAMP:20261205T100000Z"), "1.3 itip: REPLY with the same UID and SEQUENCE");
                Ok(rl.Count(l => l.StartsWith("ATTENDEE")) == 1 && rl.Contains("ATTENDEE;PARTSTAT=DECLINED;CN=\"Alex\":mailto:alex@example.test"), "1.3 itip: only your own ATTENDEE line, with PARTSTAT");
                Ok(rl.Any(l => l.StartsWith("ORGANIZER") && l.Contains("jordan@example.org")) && rl.Contains("DTSTART;TZID=America/New_York:20261210T090000"), "1.3 itip: organiser and start copied");
                Ok(reply.Split(new[] { "\r\n" }, StringSplitOptions.None).All(l => Encoding.UTF8.GetByteCount(l) <= 75), "1.3 itip: no line over 75 octets");
                var zr = Invites.ReplyIcs(summer, "ACCEPTED", "alex@example.test", null, DateTime.UtcNow);
                Ok(zr.Contains("BEGIN:VTIMEZONE") && zr.Contains("TZID:Office Time") && zr.Contains("END:DAYLIGHT"), "1.3 itip: the VTIMEZONE it uses goes along");
                var longLine = "DESCRIPTION:" + new string('x', 70) + "ééé" + new string('y', 100);
                var folded = Invites.Fold(longLine);
                Ok(folded.Split(new[] { "\r\n" }, StringSplitOptions.None).All(l => Encoding.UTF8.GetByteCount(l) <= 75) && folded.Replace("\r\n ", "") == longLine, "1.3 itip: folding keeps characters whole and unfolds back");
                var msg = Invites.ReplyMessage(new Account { Name = "Alex", Email = "alex@example.test" }, "alex@example.test", inv, "TENTATIVE", "<req@example.org>", DateTime.UtcNow);
                var cal = msg.BodyParts.OfType<TextPart>().FirstOrDefault(p => p.ContentType.MimeType == "text/calendar");
                Ok(msg.To.Mailboxes.Single().Address == "jordan@example.org" && msg.Subject == "Tentative: Planning, Q1" && msg.InReplyTo == "req@example.org", "1.3 itip: the email goes to the organiser");
                Ok(cal != null && cal.ContentType.Parameters["method"] == "REPLY" && cal.Text.Contains("PARTSTAT=TENTATIVE") && msg.BodyParts.OfType<TextPart>().Any(p => p.IsPlain), "1.3 itip: text/calendar; method=REPLY with a plain-text part");
                var pub = Invites.CalendarFile(inv);
                Ok(pub.Contains("METHOD:PUBLISH") && !pub.Contains("ATTENDEE") && pub.Contains("DTSTART;TZID=America/New_York:20261210T090000") && pub.Contains("RRULE:FREQ=WEEKLY"), "1.3 add to calendar: PUBLISH, no attendees, same times");
                string path; Ok(Invites.SaveForCalendar(inv, out path) == null && File.Exists(path) && path.StartsWith(MailSettings.Dir) && path.EndsWith(".ics"), "1.3 add to calendar: saved in the data folder (not opened in tests)");
                // finding it in a message
                var part = new TextPart("calendar") { Text = Ics(null, NyEvent) }; part.ContentType.Parameters.Add("method", "REQUEST");
                Ok(Invites.Parse(Invites.CalendarText(part)).IsRequest, "1.3 ics: Content-Type method= is used when the file doesn't say");
                var att = new MimePart("application", "ics") { FileName = "invite.ics", Content = new MimeContent(new MemoryStream(Encoding.UTF8.GetBytes(Ics("REQUEST", NyEvent)))) };
                Ok(Invites.CalendarText(att) != null && Invites.CalendarText(new TextPart("plain") { Text = "BEGIN:VCALENDAR" }) == null, "1.3 ics: .ics attachments too, plain text isn't");
            }
            finally { Invites.LocalZone = keepZone; }
        }

        // ---------------- contacts and autocomplete
        static void ContactTests130()
        {
            var p = new Profile(); p.Fix();
            p.Accounts.Add(new Account { Id = "a", Email = "alex@example.test", SendAs = new List<string> { "me@home.example" } });
            Ok(Contacts.Learn(p, "Sam@Example.org", "\"Sam Lee\"", false, "2026-11-01T10:00:00") != null, "1.3 contacts: learned from received mail");
            Ok(Contacts.Learn(p, "no-reply@shop.example", "Shop", false, null) == null && Contacts.Learn(p, "notifications@forum.example", "Forum", false, null) == null, "1.3 contacts: no-reply senders aren't people");
            Ok(Contacts.Learn(p, "alex@example.test", "Alex", true, null) == null && Contacts.Learn(p, "me@home.example", "Me", true, null) == null, "1.3 contacts: your own addresses aren't contacts");
            Ok(Contacts.Learn(p, "not an address", "x", true, null) == null, "1.3 contacts: nonsense isn't learned");
            Contacts.LearnSent(p, "\"Pat Kim\" <pat@example.org>, sam@example.org", "riley@example.org", "2026-11-20T09:00:00");
            var sam = Contacts.Find(p, "SAM@example.org");
            Ok(sam != null && sam.Name == "Sam Lee" && sam.Received == 1 && sam.Sent == 1 && sam.Last == "2026-11-20T09:00:00", "1.3 contacts: counts both ways, newest date, name kept");
            Ok(Contacts.Find(p, "pat@example.org").Name == "Pat Kim" && Contacts.Find(p, "riley@example.org") != null, "1.3 contacts: everyone you write to (To and Cc)");
            var news = new MailItem { FromAddr = "editor@weekly.example", FromName = "Weekly", Category = "newsletters" };
            Contacts.LearnReceived(p, news); Ok(Contacts.Find(p, "editor@weekly.example") == null, "1.3 contacts: newsletters aren't learned");
            Contacts.LearnReceived(p, new MailItem { FromAddr = "list@club.example", FromName = "Club", Category = "people", ListUnsubscribe = "<mailto:u@club.example>" }); Ok(Contacts.Find(p, "list@club.example") == null, "1.3 contacts: mailing lists aren't learned");
            // suggestions
            var s1 = Contacts.Suggest(p, "sa");
            Ok(s1.Count == 1 && s1[0].Email == "sam@example.org" && s1[0].Text.Contains("Sam Lee") && s1[0].Text.Contains("<sam@example.org>"), "1.3 autocomplete: by the start of a name");
            Ok(Contacts.Suggest(p, "kim").Any(x => x.Email == "pat@example.org"), "1.3 autocomplete: by a later word of the name");
            Ok(Contacts.Suggest(p, "riley@").Any(x => x.Email == "riley@example.org"), "1.3 autocomplete: by address");
            Ok(Contacts.Suggest(p, "").Count == 0 && Contacts.Suggest(p, "zzz").Count == 0, "1.3 autocomplete: nothing typed / nothing matches");
            Ok(Contacts.Suggest(p, "sa", 6, Contacts.InField("Sam <sam@example.org>, ")).Count == 0, "1.3 autocomplete: people already in the field aren't offered again");
            var pat = Contacts.Find(p, "pat@example.org"); var riley = Contacts.Find(p, "riley@example.org");
            Ok(Contacts.Suggest(p, "example")[0].Email == "sam@example.org", "1.3 autocomplete: the people you write to most come first");
            riley.Favourite = true; Ok(Contacts.Suggest(p, "example")[0].Email == "riley@example.org", "1.3 autocomplete: favourites first");
            int st, en; AutoComplete.Token("pat@example.org, sa", 19, out st, out en);
            Ok(st == 16 && en == 19, "1.3 autocomplete: the word being typed (" + st + "-" + en + ")");
            int caret; var ins = AutoComplete.Insert("pat@example.org, sa", 19, "Sam Lee <sam@example.org>", out caret);
            Eq("pat@example.org, Sam Lee <sam@example.org>, ", ins, "1.3 autocomplete: the pick replaces what was typed");
            Ok(caret == ins.Length, "1.3 autocomplete: the cursor ends after it");
            Eq("Sam Lee <sam@example.org>, riley@example.org", AutoComplete.Insert("sa, riley@example.org", 2, "Sam Lee <sam@example.org>", out caret), "1.3 autocomplete: in the middle of the field");
            // editing, merging, deleting
            var c2 = new Contact(); Ok(Contacts.Save(p, c2, "Sam Lee", "sam.lee@work.example", "Work address", false) == null && p.Contacts.Contains(c2) && c2.Edited, "1.3 contacts: add one by hand");
            Ok((Contacts.Save(p, new Contact(), "X", "pat@example.org", null, false) ?? "").Contains("already belongs to Pat Kim"), "1.3 contacts: an address can only belong to one contact");
            Ok((Contacts.Save(p, new Contact(), "X", "not-an-address", null, false) ?? "").Contains("isn't an email address") && Contacts.Save(p, new Contact(), "X", " ", null, false) != null, "1.3 contacts: addresses are checked");
            var dups = Contacts.Duplicates(p); Ok(dups.Count == 1 && dups[0].Count == 2, "1.3 contacts: the same name twice is offered for merging");
            Contacts.Merge(p, sam, c2);
            Ok(!p.Contacts.Contains(c2) && sam.Emails.SequenceEqual(new[] { "sam@example.org", "sam.lee@work.example" }) && sam.Note == "Work address" && Contacts.Duplicates(p).Count == 0, "1.3 contacts: merged (both addresses, the note)");
            Contacts.Learn(p, "sam.lee@work.example", "S. Lee", false, null); Eq("Sam Lee", sam.Name, "1.3 contacts: an edited name isn't overwritten by mail");
            Contacts.Delete(p, pat); Ok(Contacts.Find(p, "pat@example.org") == null && Contacts.Learn(p, "pat@example.org", "Pat", true, null) == null, "1.3 contacts: deleted ones stay deleted (not learned again)");
            Ok(Contacts.Save(p, new Contact(), "Pat Kim", "pat@example.org", null, true) == null && Contacts.Find(p, "pat@example.org").Favourite, "1.3 contacts: adding them back by hand works");
            var items = new List<MailItem> { Item("Sam Lee", "sam@example.org", "Hike", "", i => { i.Date = "2026-11-02T10:00:00"; i.MessageId = "h1@example.org"; }), Item("Alex", "alex@example.test", "Re: Hike", "", i => { i.To = "sam.lee@work.example"; i.Date = "2026-11-03T10:00:00"; i.MessageId = "h2@example.org"; }), Item("Riley", "riley@example.org", "Other") };
            var rec = Contacts.Recent(items, sam, 5); Ok(rec.Count == 2 && rec[0].Subject == "Re: Hike", "1.3 contact card: recent mail with them, both ways, newest first");
            Eq(2, MailStore.Search(items, "with:sam", p).Count, "1.3 search: with: finds mail from and to someone");
            Ok(Json.Read<Profile>(Json.Bytes(p)).Contacts.Count == p.Contacts.Count, "1.3 contacts: saved with the profile");
            // the first start: built from mail already in the cache
            var p2 = new Profile(); p2.Fix(); p2.Accounts.Add(new Account { Id = "b", Email = "alex@example.test" }); p2.Trusted.Add("old.friend@example.org");
            var store = new MailStore(Path.Combine(Out, "contacts130")); var idx = store.Index("b");
            lock (store.Lock) { idx.Folders.Add(new FolderInfo { Name = "INBOX", Role = "inbox" }); idx.Folders.Add(new FolderInfo { Name = "Sent", Role = "sent" }); idx.Folders.Add(new FolderInfo { Name = "Junk", Role = "junk" }); }
            store.Put(new MailItem { Account = "b", Folder = "INBOX", Uid = 1, UidValidity = 1, FromAddr = "sam@example.org", FromName = "Sam Lee", Category = "people", Date = "2026-11-01T10:00:00" });
            store.Put(new MailItem { Account = "b", Folder = "Sent", Uid = 2, UidValidity = 1, FromAddr = "alex@example.test", To = "Jo <jo@example.org>", Date = "2026-11-02T10:00:00" });
            store.Put(new MailItem { Account = "b", Folder = "Junk", Uid = 3, UidValidity = 1, FromAddr = "win@prize.example", FromName = "Winner", Category = "people", Date = "2026-11-02T10:00:00" });
            Contacts.Rebuild(p2, store);
            Ok(p2.ContactsBuilt && Contacts.Find(p2, "sam@example.org") != null && Contacts.Find(p2, "jo@example.org").Name == "Jo" && Contacts.Find(p2, "old.friend@example.org") != null && Contacts.Find(p2, "win@prize.example") == null, "1.3 contacts: the first start learns from the cache (not from Junk)");
        }

        // ---------------- templates and signatures
        static void TemplateTests130()
        {
            var p = new Profile(); p.Fix();
            Templates.Seed(p); Eq(3, p.Templates.Count, "1.3 templates: three quick replies to start with");
            p.Templates.Clear(); Templates.Seed(p); Eq(0, p.Templates.Count, "1.3 templates: deleted ones don't come back");
            Eq("Thanks, Sam!", Templates.Fill("Thanks, {first name}!", "Sam"), "1.3 templates: {first name}");
            Eq("Thanks!", Templates.Fill("Thanks, {first name}!", null), "1.3 templates: no name - the comma goes too");
            Eq("Sam", Templates.FirstName("\"Sam Lee\" <sam@example.org>, pat@example.org"), "1.3 templates: first name of the first recipient");
            Eq("Sam", Templates.FirstName("\"Lee, Sam\" <sam@example.org>"), "1.3 templates: \"Last, First\"");
            Ok(Templates.FirstName("sam@example.org") == null && Templates.FirstName("") == null, "1.3 templates: no name, no guess");
            Eq("Sam", TemplatesPage.FirstOf(new MailItem { FromName = "Sam Lee" }), "1.3 quick reply: the sender's first name");
            var home = new Account { Signature = "Alex\r\nSent from home" }; var work = new Account { Signature = "Alex Doe\nExample Ltd" }; var none = new Account();
            Eq("-- \nAlex\nSent from home", Templates.SigText(home), "1.3 signature: the standard \"-- \" line, Windows line ends tidied");
            Ok(Templates.SigText(none) == null && Templates.SigHtml(none) == "", "1.3 signature: none");
            Eq("Hi\n\n-- \nAlex Doe\nExample Ltd", Templates.SwapSig("Hi\n\n-- \nAlex\nSent from home", home, work), "1.3 signature: swapped when you pick another account");
            Eq("Hi\n\n-- \nAlex Doe\nExample Ltd\n\nOn Mon, Sam wrote:\n> hello", Templates.SwapSig("Hi\n\nOn Mon, Sam wrote:\n> hello", none, work), "1.3 signature: added above the quote when there was none");
            Eq("Hi\n\nOn Mon, Sam wrote:\n> x", Templates.SwapSig("Hi\n\n-- \nAlex\nSent from home\n\nOn Mon, Sam wrote:\n> x", home, none), "1.3 signature: removed when the new account has none");
            Ok(Templates.SigHtml(work).Contains("Example Ltd") && Templates.SigHtml(work).Contains("-- "), "1.3 signature: rich text too");
            Ok(Json.Read<Profile>(Json.Bytes(p)).TemplatesSeeded, "1.3 templates: remembered with the profile");
        }

        // ---------------- snooze choices, rules that delete / run by hand, sorting by "back from snooze"
        static void SnoozeRuleTests130()
        {
            var sat = new DateTime(2026, 12, 5, 10, 0, 0);   // a Saturday
            var c = SnoozeChoices.For(sat);
            Ok(c.Any(x => x.Item1 == "Later today" && x.Item2 == sat.AddHours(3)) && !c.Any(x => x.Item1 == "This weekend") && c.Any(x => x.Item1 == "Next week" && x.Item2 == new DateTime(2026, 12, 7, 8, 0, 0)), "1.3 snooze: Saturday morning choices");
            var fri = new DateTime(2026, 12, 4, 19, 0, 0);
            var f = SnoozeChoices.For(fri);
            Ok(!f.Any(x => x.Item1 == "Later today") && f.Any(x => x.Item1 == "This evening" && x.Item2 == new DateTime(2026, 12, 5, 18, 0, 0)) && f.Any(x => x.Item1 == "This weekend" && x.Item2 == new DateTime(2026, 12, 5, 9, 0, 0)) && f.Any(x => x.Item1 == "Tomorrow morning" && x.Item2 == new DateTime(2026, 12, 5, 8, 0, 0)), "1.3 snooze: Friday evening choices");
            Ok(SnoozeChoices.For(new DateTime(2026, 12, 7, 9, 0, 0)).Any(x => x.Item1 == "Next week" && x.Item2 == new DateTime(2026, 12, 14, 8, 0, 0)), "1.3 snooze: on a Monday, next week is the Monday after");
            var it = new MailItem { Date = "2026-11-01T10:00:00", Back = "2026-12-05T09:00:00" };
            Ok(it.Sort == new DateTime(2026, 12, 5, 9, 0, 0) && new MailItem { Date = "2026-11-01T10:00:00" }.Sort == new DateTime(2026, 11, 1, 10, 0, 0), "1.3 snooze: mail back from snooze sorts as new");
            var r = new Rule { Name = "Flash sales", From = "deals@", Delete = true, On = false };
            Ok(Rules.Describe(r).Contains("delete (to Trash)"), "1.3 rules: delete is described");
            var on = Engine.Active(r); Ok(on.On && !r.On && on.Delete && on.From == "deals@", "1.3 rules: Run now uses a switched-on copy (the rule stays off)");
            Ok(Rules.Matches(on, new MailItem { FromAddr = "deals@shop.example", Subject = "Sale" }) && !Rules.Matches(on, new MailItem { FromAddr = "sam@example.org", Subject = "Sale" }), "1.3 rules: matching for Run now");
            Eq("Run \"Flash sales\" on 3 messages in Inbox?", RuleRun.Question(r, 3, "Inbox"), "1.3 rules: Run now asks with the count");
            Eq("delete (to Trash)", RuleRun.What(r), "1.3 rules: what it will do");
            Ok(Json.Read<Rule>(Json.Bytes(r)).Delete, "1.3 rules: Delete is saved");
            Ok(MailStore.Search(new[] { new MailItem { Subject = "a", HasInvite = true }, new MailItem { Subject = "b" } }, "has:invite", new Profile()).Count == 1, "1.3 search: has:invite");
        }

        // ---------------- 1.3 against the stand-in server: invites answered, contacts learned, rules delete / run on a folder,
        // a snoozed (archived) message comes back to the inbox after a restart, mail due while closed goes out at the next start
        static void ImapTests130()
        {
            var imap = new FakeImap(); var smtp = new FakeSmtp(); var dir = Path.Combine(Out, "imap130"); Directory.CreateDirectory(dir);
            var me = "alex@example.test";
            imap.Add("INBOX", Mail("Jordan Park", "jordan@example.org", me, "Invitation: Planning, Q1", "You're invited.", m =>
            {
                var cal = new TextPart("calendar") { Text = Ics("REQUEST", NyEvent) }; cal.ContentType.Parameters.Add("method", "REQUEST");
                var alt = new MultipartAlternative(); alt.Add(new TextPart("plain") { Text = "You're invited to Planning, Q1." }); alt.Add(cal); m.Body = alt;
            }, null, "req-1@example.org"), "\\Seen");
            imap.Add("INBOX", Mail("Sam Lee", "sam@example.org", me, "Saturday hike", "Bring the map.", null, null, "hike-130@example.org"), "\\Seen");
            imap.Add("Archive", Mail("Shop", "orders@shop.example", me, "Your old receipt", "Thanks for your order."), "\\Seen");
            imap.Add("Sent", Mail("Alex", me, "pat@example.org", "Hello Pat", "Hi"), "\\Seen");
            var p = new Profile(); p.Fix(); var S = new MailSettings();
            var acc = new Account { Id = "t13", Email = me, Name = "Alex", Label = "Test", Preset = "custom", ImapHost = "127.0.0.1", ImapPort = imap.Port, ImapSecurity = "none", SmtpHost = "127.0.0.1", SmtpPort = smtp.Port, SmtpSecurity = "none", SendAs = new List<string>() };
            p.Accounts.Add(acc); Secrets.Set("pw:t13", imap.Pass);
            var store = new MailStore(Path.Combine(dir, "cache"));
            var E = new Engine(p, S, store); Engine E2 = null;
            try
            {
                E.Start(); var w = E.W("t13");
                Ok(Until(() => w.State == "idle", 15000), "1.3 imap: synced and idling");
                Ok(Contacts.Find(p, "sam@example.org") != null && Contacts.Find(p, "pat@example.org") != null, "1.3 imap: contacts learned from the inbox and from Sent");
                var invMail = store.Items("t13").FirstOrDefault(i => i.Subject.StartsWith("Invitation"));
                Ok(invMail != null && invMail.HasInvite, "1.3 imap: the invite is marked in the list");
                string err; var body = E.Open(invMail, out err);
                var inv = body == null || body.Calendar == null ? null : Invites.Parse(body.Calendar);
                Ok(inv != null && inv.IsRequest && inv.OrganizerEmail == "jordan@example.org", "1.3 imap: the invite is read from the message");
                Ok(Invites.SendAnswer(E, acc, invMail, inv, "ACCEPTED") == null && p.InviteReplies["inv-123@example.org"] == "ACCEPTED", "1.3 imap: Accept queues the answer and remembers it");
                Ok(Until(() => { E.Tick(); return smtp.Count >= 1; }, 15000), "1.3 imap: the answer is sent");
                var sent = smtp.Mail.Last();
                Ok(sent[1].Contains("jordan@example.org") && sent[2].Contains("text/calendar") && sent[2].Contains("method=REPLY") && sent[2].Contains("PARTSTAT=ACCEPTED") && sent[2].Contains("UID:inv-123@example.org"), "1.3 imap: an iTIP REPLY (text/calendar; method=REPLY, PARTSTAT=ACCEPTED) to the organiser");
                // a rule that deletes new mail
                p.Rules.Add(new Rule { Id = "r13", Name = "Flash sales", From = "deals@", Delete = true, On = true });
                imap.Add("INBOX", Mail("Deals", "deals@shop.example", me, "Flash sale today", "50% off"));
                Ok(Until(() => imap.Find("Trash", "Flash sale today") != null, 10000), "1.3 rules: Delete moves new mail to Trash on the server");
                Ok(imap.Find("INBOX", "Flash sale today") == null && p.Rules[0].Hits == 1, "1.3 rules: and it's out of the inbox, hit counted");
                // Run now on the Archive folder
                var rr = new Rule { Id = "r14", Name = "Receipts", From = "orders@", MoveTo = "Receipts", MarkRead = true, On = false };
                p.Rules.Add(rr);
                Ok(Until(() => store.Items("t13").Any(i => i.Folder == "Archive"), 5000), "1.3 rules: the archive is in the cache");
                var inArchive = store.Items("t13").Where(i => i.Folder == "Archive").ToList();
                Eq(1, E.RuleMatches(rr, inArchive).Count, "1.3 rules: Run now counts what matches in the folder");
                Eq(1, E.RunRule(rr, inArchive), "1.3 rules: Run now ran on one message");
                Ok(Until(() => imap.Find("Receipts", "Your old receipt") != null && imap.Find("Archive", "Your old receipt") == null, 10000), "1.3 rules: Run now moved it on the server");
                Ok(rr.Hits == 1 && !rr.On, "1.3 rules: counted, and the switched-off rule stays off");
                // snooze an archived message, close Hallow Email, and start again after it's due
                var hike = store.Items("t13").First(i => i.Subject == "Saturday hike");
                Ok(E.Move(hike, "archive", null, true) == null && Until(() => imap.Find("Archive", "Saturday hike") != null, 5000), "1.3 snooze: the message is archived first");
                MailItem archived = null; Ok(Until(() => (archived = store.Items("t13").FirstOrDefault(i => i.Subject == "Saturday hike" && i.Folder == "Archive")) != null, 10000), "1.3 snooze: and synced");
                E.SnoozeIt(archived, DateTime.Now.AddMinutes(30));
                Ok(p.Snoozed.Any(s => s.MessageId == "hike-130@example.org" && s.Account == "t13"), "1.3 snooze: remembered with its Message-ID");
                var mail = new MimeMessage(); mail.From.Add(new MailboxAddress("Alex", me)); mail.To.Add(new MailboxAddress("Riley", "riley@example.org")); mail.Subject = "Send later test"; mail.Body = new TextPart("plain") { Text = "Hi Riley" };
                E.Queue(acc, mail, DateTime.Now.AddMinutes(30), false);
                E.StopAll();
                // ... later: both came due while it was closed
                lock (p) { foreach (var s in p.Snoozed) s.Until = DateTime.Now.AddMinutes(-5).ToString("s"); foreach (var q in p.Outbox) q.SendAt = DateTime.Now.AddMinutes(-5).ToString("o"); }
                int before = smtp.Count;
                E2 = new Engine(p, S, store); var newMail = new List<MailItem>(); E2.NewMail += l => { lock (newMail) newMail.AddRange(l); };
                E2.Start();
                Ok(Until(() => { E2.Tick(); return smtp.Count > before; }, 15000), "1.3 send later: mail due while closed goes out at the next start");
                Ok(smtp.Mail.Last()[2].Contains("Send later test") && p.Outbox.Count == 0, "1.3 send later: it's the queued one, and the outbox is empty");
                Ok(p.Snoozed.Count == 0, "1.3 snooze: due snoozes are handled at the next start");
                Ok(Until(() => imap.Find("INBOX", "Saturday hike") != null && imap.Find("Archive", "Saturday hike") == null, 10000), "1.3 snooze: the archived message is moved back to the inbox on the server");
                Ok(Until(() => !imap.Find("INBOX", "Saturday hike").Flags.Contains("\\Seen"), 5000), "1.3 snooze: and it's unread again");
                MailItem back = null;
                Ok(Until(() => (back = store.Items("t13").FirstOrDefault(i => i.Subject == "Saturday hike" && i.Folder == "INBOX")) != null, 10000), "1.3 snooze: back in the inbox in the cache");
                Ok(back != null && !back.Seen && !string.IsNullOrEmpty(back.Back) && back.Sort > DateTime.Now.AddMinutes(-2), "1.3 snooze: unread and sorted as new (" + (back == null ? "" : back.Back) + ")");
                Ok(!newMail.Any(i => i.Subject == "Saturday hike") && p.Returning.Count == 0, "1.3 snooze: not announced as new mail, rules / spam filter not run again");
            }
            finally { E.StopAll(); if (E2 != null) E2.StopAll(); imap.Stop(); smtp.Stop(); Secrets.RemoveAccount("t13"); }
        }
    }
}
