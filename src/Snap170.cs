// Hallow Email 1.7 - the --snap pictures for Microsoft 365 work accounts, Find a time and shared calendars, S/MIME, the default mail
// app, the full offline copy and Gmail labels. Made-up data and self-made in-memory certificates only, never the network, nothing saved.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using System.Windows.Controls;
using MimeKit;

namespace HallowEmail
{
    public static class Snap170
    {
        static X509Certificate2 Cert(string name, string email, string issuer)
        {
            using (var rsa = RSA.Create())
            {
                rsa.KeySize = 2048;
                var req = new CertificateRequest("CN=" + name + (issuer != null ? ", O=" + issuer : ""), rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var san = new SubjectAlternativeNameBuilder(); san.AddEmailAddress(email); req.CertificateExtensions.Add(san.Build());
                using (var c = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-30), DateTimeOffset.Now.AddYears(2)))
                    return new X509Certificate2(c.Export(X509ContentType.Pfx, "snap"), "snap", X509KeyStorageFlags.Exportable);
            }
        }
        // a message straight into the snap cache (list entry + body)
        static MailItem Put(Controller c, string acc, string fromName, string from, string subject, MimeEntity body, double hours)
        {
            var m = new MimeMessage(); m.From.Add(new MailboxAddress(fromName, from)); m.To.Add(new MailboxAddress("Alex Rivera", acc == "acc1" ? "alex.rivera@example.com" : "alex@northwind.example"));
            m.Subject = subject; m.Date = new DateTimeOffset(SnapShots.Now.AddHours(-hours)); m.MessageId = "snap170-" + subject.GetHashCode().ToString("x") + "@example.com"; m.Body = body;
            byte[] raw; using (var ms = new MemoryStream()) { m.WriteTo(ms); raw = ms.ToArray(); }
            var fi = c.Store.Index(acc).Folders.First(f => f.Role == "inbox");
            var it = Parse.Item(acc, fi, new MailKit.UniqueId(1, (uint)(9000 + Math.Abs(subject.GetHashCode() % 900))), MailKit.MessageFlags.None, m.Headers, raw.Length, null);
            it.Category = "people"; it.Classified = true; it.Screened = false; it.Seen = false;
            c.Store.Put(it); c.Store.PutBody(it, raw); try { var v = Parse.Body(raw); it.Text = v.Text; it.Preview = Parse.Preview(v.Text ?? ""); c.Store.Put(it); } catch { }
            return it;
        }
        static void Open(MainWindow w, string subject)
        {
            w.Tab = "people"; w.Show("inbox");
            var cv = w.Conversations().FirstOrDefault(x => x.Items.Any(i => i.Subject == subject));
            if (cv != null) w.Open(cv.Items.First(i => i.Subject == subject), cv);
        }

        public static void Shots(Controller c, MainWindow w, Func<string, string> F)
        {
            var p = c.P; var acc1 = p.Accounts.First(a => a.Id == "acc1"); var acc2 = p.Accounts.First(a => a.Id == "acc2");
            Action<string> shot = n => Snap.Save(w, F(n), 1360, 840); Action<string> narrow = n => Snap.Save(w, F(n), 1000, 640);
            var keepStore = Smime.Store; var keepBook = Smime.Book; var keepChain = Smime.CheckChain;
            var made = new List<MailItem>();
            try
            {
                // ---- S/MIME: self-made certificates, in memory
                var alex = Cert("Alex Rivera", "alex.rivera@example.com", "Rivera Family"); var sam = Cert("Sam Lee", "sam@example.org", "Trail Club"); var work = Cert("Alex Rivera", "alex@northwind.example", "Northwind Traders");
                var mem = new MemoryCertStore(); mem.Certs.Add(alex); mem.Certs.Add(work); Smime.Store = mem; Smime.CheckChain = false; Smime.Book = null;
                var signed = Smime.Protect(new TextPart("plain") { Text = "Hi Alex,\n\nHere are the trail maps for Saturday - this one's signed so you know it's really from me.\n\nSam" }, sam, null);
                made.Add(Put(c, "acc1", "Sam Lee", "sam@example.org", "Trail maps (signed)", signed, 0.6));
                var enc = Smime.Protect(new TextPart("plain") { Text = "The door code for the cabin is in the attached note. Please don't forward this one.\n\nSam" }, null, new List<X509Certificate2> { new X509Certificate2(alex.RawData) });
                made.Add(Put(c, "acc1", "Sam Lee", "sam@example.org", "Cabin door code (encrypted)", enc, 0.8));
                var tampered = Smime.Protect(new TextPart("plain") { Text = "Please pay the invoice to the account below." }, sam, null);
                var mm = new MimeMessage(); mm.Body = tampered; string rawT; using (var ms = new MemoryStream()) { mm.WriteTo(ms); rawT = System.Text.Encoding.ASCII.GetString(ms.ToArray()); }
                MimeMessage bent; using (var ms = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(rawT.Replace("invoice to the account below", "invoice to my NEW account below")))) bent = MimeMessage.Load(ms);
                made.Add(Put(c, "acc1", "Sam Lee", "sam@example.org", "Invoice (changed after signing)", bent.Body, 1.0));
                Open(w, "Trail maps (signed)"); shot("reader-smime-signed"); narrow("reader-smime-signed-narrow");
                Open(w, "Cabin door code (encrypted)"); shot("reader-smime-encrypted");
                Open(w, "Invoice (changed after signing)"); shot("reader-smime-tampered"); narrow("reader-smime-tampered-narrow");
                // compose with Sign / Encrypt
                acc1.SmimeCert = alex.Thumbprint; acc1.SmimeSign = true;
                var st = new ComposeState { Account = "acc1", From = acc1.Email, To = "sam@example.org", Subject = "Re: Cabin door code", Html = "<p>Got it, thanks - see you Saturday.</p>" };
                var cw = new ComposeWindow(c, st); Snap.Save(cw, F("compose-smime"), 820, 600); Snap.Save(cw, F("compose-smime-narrow"), 620, 600);
                // the certificate picker
                Snap.Save(SmimeUi.Window(c, acc1, null), F("dialog-certificate"), 560, 0); Snap.Save(SmimeUi.Window(c, acc1, null), F("dialog-certificate-narrow"), 440, 0);
                Smime.Store = new MemoryCertStore(); Snap.Save(SmimeUi.Window(c, acc2, null), F("dialog-certificate-none"), 560, 0); Smime.Store = mem;

                // ---- Gmail labels
                // like Gmail: All Mail stands in for Archive, each message has one X-GM-MSGID in every folder it shows in
                var idx = c.Store.Index("acc1"); FolderInfo arch; lock (c.Store.Lock) arch = idx.Folders.FirstOrDefault(f => f.Name == "Archive");
                lock (c.Store.Lock) { if (arch != null) idx.Folders.Remove(arch); idx.Folders.Add(new FolderInfo { Name = "Hiking", UidValidity = 1 }); idx.Folders.Add(new FolderInfo { Name = "Friends", UidValidity = 1 }); idx.Folders.Add(new FolderInfo { Name = "[Gmail]/All Mail", Role = "archive", UidValidity = 1 }); }
                var gmail = c.Store.All().Where(i => i.Account == "acc1" && (i.Folder == "INBOX")).ToList(); ulong gid = 0x17a0000001; var copies = new List<MailItem>();
                foreach (var it in gmail)
                {
                    it.GmId = gid++; it.GmLabels = it.Subject == "Re: Saturday hike" ? new List<string> { "\\Inbox", "Hiking", "Friends" } : new List<string> { "\\Inbox" }; c.Store.Put(it);
                    var cp = Json.Read<MailItem>(Json.Bytes(it)); cp.Folder = "[Gmail]/All Mail"; cp.Uid = it.Uid + 50000; c.Store.Put(cp); copies.Add(cp);
                    if (it.Subject == "Re: Saturday hike") foreach (var lf in new[] { "Hiking", "Friends" }) { var lc = Json.Read<MailItem>(Json.Bytes(it)); lc.Folder = lf; lc.Uid = it.Uid + (lf == "Hiking" ? 60000u : 70000u); c.Store.Put(lc); copies.Add(lc); }
                }
                var hike = gmail.Where(i => i.Subject == "Re: Saturday hike").OrderByDescending(i => i.When).FirstOrDefault() ?? gmail.First();
                Open(w, hike.Subject); shot("reader-gmail-labels"); narrow("reader-gmail-labels-narrow");
                Snap.Save(GmailLabels.Window(c, hike, null), F("dialog-gmail-labels"), 440, 0); Snap.Save(GmailLabels.Window(c, hike, null), F("dialog-gmail-labels-narrow"), 380, 0);
                w.Show("folder:acc1|[Gmail]/All Mail"); shot("gmail-all-mail");
                foreach (var cp in copies) c.Store.Remove("acc1", x => x.Key == cp.Key);
                foreach (var it in gmail) { it.GmId = 0; it.GmLabels = null; c.Store.Put(it); }
                lock (c.Store.Lock) { idx.Folders.RemoveAll(f => f.Name == "Hiking" || f.Name == "Friends" || f.Name == "[Gmail]/All Mail"); if (arch != null) idx.Folders.Add(arch); }

                // ---- Settings: Certificate..., Storage (offline copy), Apps (default mail app), a Microsoft 365 account
                var m365 = new Account { Id = "acc3", Email = "alex.rivera@contoso.example", Name = "Alex Rivera", Label = "Contoso", Preset = "m365", Kind = "graph", Auth = OAuth.Microsoft.Id, ImapHost = "graph.microsoft.com", SmtpHost = "graph.microsoft.com", SendAs = new List<string>() };
                p.Accounts.Add(m365); c.Store.Index("acc3");
                acc1.OfflineScope = "all"; acc2.OfflineScope = "3months"; OfflineCopy.SnapNumbers = null;
                DefaultApp.SnapRegistered = false;
                w.Show("settings"); Snap.Save(w, F("settings-170-full"), 1360, 0); Snap.Save(w, F("settings-170-narrow-full"), 1000, 0);
                DefaultApp.SnapRegistered = true; OfflineCopy.SnapNumbers = new OfflineCopy.Progress { Done = 1204, Total = 3310, Bytes = 412L << 20, TotalBytes = 1180L << 20, Paused = true };
                w.Show("settings"); Snap.Save(w, F("settings-170-registered-paused-full"), 1360, 0);
                // the Microsoft 365 account in the wizard
                var wiz = new AccountWizard(c, null, "m365"); Snap.Save(wiz, F("wizard-m365"), 640, 0); Snap.Save(wiz, F("wizard-m365-narrow"), 480, 0);
                p.Accounts.Remove(m365); acc1.OfflineScope = null; acc2.OfflineScope = null; OfflineCopy.SnapNumbers = null; DefaultApp.SnapRegistered = false;
                acc1.SmimeCert = null; acc1.SmimeSign = false;

                // ---- calendar: shared with me, Find a time
                var cs = Cal.Current;
                if (cs != null)
                {
                    var shared = new CalCalendar { Id = "c-sam", Account = "acc1", Kind = "google", Name = "Sam Lee", Owner = "sam@example.org", Shared = true, ReadOnly = true, Color = Cal.Colors[4 % Cal.Colors.Length], RemoteId = "sam@example.org" };
                    var team = new CalCalendar { Id = "c-room", Account = "acc2", Kind = "caldav", Name = "Meeting room 2", Owner = "facilities", Shared = true, Color = Cal.Colors[5 % Cal.Colors.Length], RemoteId = "https://dav.northwind.example/cal/room2/" };
                    lock (cs.Lock) { cs.Data.Calendars.Add(shared); cs.Data.Calendars.Add(team); }
                    var mon = SnapShots.Now.Date; while (mon.DayOfWeek != DayOfWeek.Monday) mon = mon.AddDays(-1);
                    cs.Add(new CalEvent { CalendarId = "c-sam", Summary = "Sam - dentist", StartWall = mon.AddDays(2).AddHours(10), EndWall = mon.AddDays(2).AddHours(11) });
                    cs.Add(new CalEvent { CalendarId = "c-room", Summary = "Room booked: Design review", StartWall = mon.AddDays(1).AddHours(14), EndWall = mon.AddDays(1).AddHours(15.5) });
                    var mode = CalendarPage.Mode; CalendarPage.Mode = "week"; w.Show("calendar"); shot("calendar-shared"); narrow("calendar-shared-narrow"); CalendarPage.Mode = mode;
                    // Find a time
                    var monday = FindTime.SnapFill();
                    var ft = FindTime.Make(w, FindTime.SnapPeople, monday, (a, b, ppl) => { }); FindTime.Lookup(c, FindTime.Last, x => { });
                    Snap.Save(ft, F("dialog-find-a-time"), 760, 0); Snap.Save(ft, F("dialog-find-a-time-narrow"), 560, 0);
                    var ft2 = FindTime.Make(w, "", monday, (a, b, ppl) => { }); Snap.Save(ft2, F("dialog-find-a-time-empty"), 760, 0);
                    // the event editor's Find a time... button
                    var fresh = new CalEvent { Summary = "Trail club planning", CalendarId = "c-personal", StartWall = monday.AddHours(11.5), EndWall = monday.AddHours(12.5), Description = "With: sam.lee@example.com, priya@example.com", Reminders = new List<int> { 15 } };
                    EventEditor.Form f; var ed = EventEditor.Make(w, cs, null, fresh, out f); Snap.Save(ed, F("dialog-event-find-a-time"), 560, 0);
                    lock (cs.Lock) { cs.Data.Calendars.Remove(shared); cs.Data.Calendars.Remove(team); cs.Data.Events.RemoveAll(e => e.CalendarId == "c-sam" || e.CalendarId == "c-room"); }
                    FindTime.SnapData = null;
                }
            }
            finally
            {
                foreach (var m in made) c.Store.Remove(m.Account, x => x.Key == m.Key);
                Smime.Store = keepStore; Smime.Book = keepBook; Smime.CheckChain = keepChain;
            }
        }
    }
}
