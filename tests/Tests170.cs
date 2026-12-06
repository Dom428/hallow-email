// Hallow Email 1.7 tests: Microsoft 365 work accounts over Microsoft Graph (folders, delta sync, flags / categories, moves, drafts,
// sendMail and upload sessions), Find a time (Graph getSchedule, Google freeBusy, the CalDAV schedule outbox, suggested slots) and
// shared calendars, S/MIME (sign / encrypt / read / tampering / remembered certificates) with self-made certificates in memory only,
// the default mail app through a stand-in registry, the full offline copy, and Gmail labels as folders (X-GM-EXT-1) - against local
// stand-ins only (tests\FakeServices170.cs, FakeCal140.cs, FakeServers.cs). Made-up data only; no real certificate store or registry.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MailKit;
using MimeKit;

namespace HallowEmail.Tests
{
    public static partial class Run
    {
        public static void Tests170()
        {
            var keepClock = Cal.Clock; var keepStore = Smime.Store; var keepBook = Smime.Book; var keepChain = Smime.CheckChain;
            var keepReg = DefaultApp.Reg; var keepLaunch = DefaultApp.Launch; var keepTok = FreeBusy.TokenFor; var keepPw = FreeBusy.PasswordFor;
            try
            {
                foreach (var t in new Action[] { SettingsTests170, SmimeTests170, DefaultAppTests170, FreeBusyTests170, SharedCalTests170, OfflineTests170, GmailTests170, GraphTests170 })
                {
                    try { t(); } catch (Exception e) { Ok(false, "1.7 " + t.Method.Name + " threw " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace); }
                    finally { Cal.Clock = keepClock; }
                }
            }
            finally
            {
                Cal.Clock = keepClock; Smime.Store = keepStore; Smime.Book = keepBook; Smime.CheckChain = keepChain; DefaultApp.Reg = keepReg; DefaultApp.Launch = keepLaunch;
                FreeBusy.TokenFor = keepTok; FreeBusy.PasswordFor = keepPw; GraphMail.ApiOverride = null; GraphMail.TokenOverride = null; GraphCalProvider.ApiOverride = null; GoogleCalProvider.ApiOverride = null;
            }
        }

        // ---------------- new settings have safe defaults
        static void SettingsTests170()
        {
            var a = new Account(); var p = new Profile(); p.Fix();
            Ok(a.Kind == null && a.SmimeCert == null && !a.SmimeSign && !a.SmimeEncrypt && a.OfflineScope == null && !a.OfflinePaused, "1.7 settings: new account fields start off (IMAP, no certificate, no offline copy)");
            Ok(p.SmimeCerts != null && p.SmimeCerts.Count == 0, "1.7 settings: no remembered certificates to start with");
            Ok(OfflineCopy.ScopeOf(a) == "newest400" && !OfflineCopy.On(a), "1.7 settings: the offline copy starts at the newest 400 (as before)");
            var st = new ComposeState(); Ok(!st.Sign && !st.Encrypt && !st.SmimeSet, "1.7 settings: compose starts unsigned / unencrypted");
            var m365 = Preset.Get("m365"); Ok(m365.Id == "m365" && m365.Graph && m365.OAuth == "oauth-microsoft" && m365.Name.Contains("Microsoft 365"), "1.7 settings: a Microsoft 365 (work or school) account choice");
            Ok(Preset.All.Last().Id == "custom", "1.7 settings: Other (IMAP / SMTP) is still last");
            Eq("https://graph.microsoft.com/Mail.ReadWrite https://graph.microsoft.com/Mail.Send offline_access", GraphMail.Scope, "1.7 settings: Microsoft 365 mail asks for Mail.ReadWrite, Mail.Send and offline_access only");
            Ok(GraphMail.Is(new Account { Kind = "graph" }) && !GraphMail.Is(new Account { Auth = "oauth-microsoft" }), "1.7 settings: only Microsoft 365 accounts use Graph for mail (Outlook.com sign-in stays IMAP)");
            var c = Snap160(p, new MailStore(Path.Combine(Out, "status170"))); DefaultApp.Reg = new MemoryRegistry();
            var sd = c.StatusData(true); Ok(sd.ContainsKey("offlineCopyDownloading") && sd.ContainsKey("defaultMailApp") && (bool)sd["defaultMailApp"] == false, "1.7 status: offlineCopyDownloading and defaultMailApp");
            Ok(new Version(Program.Version) >= new Version("1.7"), "1.7 version (1.7 or later)");
        }

        // ---------------- S/MIME with self-made certificates (memory only - never a Windows certificate store)
        static X509Certificate2 Cert170(string name, string email)
        {
            using (var rsa = RSA.Create())
            {
                rsa.KeySize = 2048;
                var req = new CertificateRequest("CN=" + name, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var san = new SubjectAlternativeNameBuilder(); san.AddEmailAddress(email); req.CertificateExtensions.Add(san.Build());
                req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
                using (var c = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(1)))
                    return new X509Certificate2(c.Export(X509ContentType.Pfx, "t170"), "t170", X509KeyStorageFlags.Exportable);
            }
        }
        static byte[] Bytes170(MimeMessage m) { using (var ms = new MemoryStream()) { m.WriteTo(ms); return ms.ToArray(); } }
        static void SmimeTests170()
        {
            var alex = Cert170("Alex Rivera", "alex@example.test"); var sam = Cert170("Sam Lee", "sam@example.org");
            var p = new Profile(); p.Fix(); Smime.Book = p; Smime.CheckChain = false;
            var store = new MemoryCertStore(); Smime.Store = store;
            Eq("sam@example.org", Smime.EmailOf(sam), "1.7 smime: the address in a certificate");
            // Sam signs; we read it
            var m = new MimeMessage(); m.From.Add(new MailboxAddress("Sam Lee", "sam@example.org")); m.To.Add(new MailboxAddress("Alex", "alex@example.test")); m.Subject = "Signed hello"; m.Date = DateTimeOffset.Now;
            m.Body = new TextPart("plain") { Text = "Hello from Sam - this one is signed." };
            m.Body = Smime.Protect(m.Body, sam, null);
            var raw = Bytes170(m);
            Ok(Encoding.ASCII.GetString(raw).Contains("multipart/signed") && Encoding.ASCII.GetString(raw).Contains("application/pkcs7-signature"), "1.7 smime: signing makes multipart/signed with a pkcs7 signature");
            var v = Parse.Body(raw);
            Ok(v.Security != null && v.Security.Signed && v.Security.Valid && v.Security.SignerEmail == "sam@example.org" && (v.Text ?? "").Contains("this one is signed"), "1.7 smime: a signed email reads as signed and valid, with its text");
            Ok(Smime.CertFor(p, "sam@example.org") != null && Smime.CertFor(p, "SAM@example.org").Thumbprint == sam.Thumbprint, "1.7 smime: the sender's certificate is remembered (for encrypting to them)");
            // tampering
            var bad = Encoding.ASCII.GetString(raw).Replace("this one is signed", "this one is CHANGED");
            var vb = Parse.Body(Encoding.ASCII.GetBytes(bad));
            Ok(vb.Security != null && vb.Security.Signed && !vb.Security.Valid && vb.Security.Error != null, "1.7 smime: a changed email shows the signature doesn't match");
            // Alex signs and encrypts to Sam (and to Alex, so the Sent copy opens)
            store.Certs.Add(alex);
            var acc = new Account { Id = "s17", Email = "alex@example.test", Name = "Alex", SmimeCert = alex.Thumbprint, SendAs = new List<string>() };
            Ok(Smime.Own(acc) != null && Smime.Own(new Account { SmimeCert = "00" }) == null, "1.7 smime: your certificate is found by its thumbprint");
            var st = new ComposeState { Account = "s17", From = acc.Email, To = "Sam Lee <sam@example.org>", Subject = "Secret plan", Text = "Meet at the usual place.", Rich = false, Sign = true, Encrypt = true };
            var msg = st.Build(acc);
            Ok(Smime.Apply(p, acc, msg, true, true) == null, "1.7 smime: sign and encrypt");
            var enc = Bytes170(msg); var es = Encoding.ASCII.GetString(enc);
            Ok(es.Contains("application/pkcs7-mime") && es.Contains("enveloped-data") && !es.Contains("usual place"), "1.7 smime: encrypted as enveloped-data (the text isn't readable)");
            var ve = Parse.Body(enc);
            Ok(ve.Security != null && ve.Security.Encrypted && ve.Security.Decrypted && ve.Security.Signed && ve.Security.Valid && (ve.Text ?? "").Contains("usual place"), "1.7 smime: your own copy opens (decrypted with your certificate, signature valid)");
            store.Certs.Clear();
            var vn = Parse.Body(enc);
            Ok(vn.Security != null && vn.Security.Encrypted && !vn.Security.Decrypted && vn.Security.Error != null && !(vn.Text ?? "").Contains("usual place"), "1.7 smime: without the certificate it stays closed, with a clear note");
            store.Certs.Add(alex);
            // can't encrypt to someone we have no certificate for
            var st2 = new ComposeState { Account = "s17", From = acc.Email, To = "pat@example.net", Subject = "Hi", Text = "x", Rich = false };
            var m2 = st2.Build(acc); var err = Smime.Apply(p, acc, m2, false, true);
            Ok(err != null && err.Contains("pat@example.net") && Smime.Missing(p, m2).SequenceEqual(new[] { "pat@example.net" }), "1.7 smime: encrypting to someone without their certificate asks for a signed email first");
            Ok(Smime.Apply(p, new Account { Id = "x" }, st2.Build(acc), true, false) != null, "1.7 smime: signing without a certificate says to pick one");
            Ok(Smime.Apply(p, acc, st2.Build(acc), false, false) == null, "1.7 smime: neither = the message is untouched");
            // signed only (opaque signed-data, as some clients send)
            var cms = new System.Security.Cryptography.Pkcs.SignedCms(new System.Security.Cryptography.Pkcs.ContentInfo(Encoding.ASCII.GetBytes("Content-Type: text/plain\r\n\r\nOpaque hello\r\n")), false);
            cms.ComputeSignature(new System.Security.Cryptography.Pkcs.CmsSigner(sam));
            var om = new MimeMessage(); om.From.Add(new MailboxAddress("Sam", "sam@example.org")); om.Subject = "Opaque";
            var op = new MimePart("application", "pkcs7-mime") { Content = new MimeContent(new MemoryStream(cms.Encode())), ContentTransferEncoding = ContentEncoding.Base64 }; op.ContentType.Parameters["smime-type"] = "signed-data"; om.Body = op;
            var vo = Parse.Body(Bytes170(om));
            Ok(vo.Security != null && vo.Security.Signed && vo.Security.Valid && (vo.Text ?? "").Contains("Opaque hello"), "1.7 smime: opaque signed-data reads too");
            Ok(Parse.Body(Mail("Jo", "jo@example.org", "alex@example.test", "Plain", "No S/MIME here")).Security == null, "1.7 smime: ordinary mail has no Security card");
        }

        // ---------------- default mail app (a stand-in registry - the real one is never touched)
        static void DefaultAppTests170()
        {
            var reg = new MemoryRegistry(); DefaultApp.Reg = reg; var launched = new List<string>(); DefaultApp.Launch = u => launched.Add(u);
            Ok(!DefaultApp.Registered(), "1.7 default app: not registered to start with");
            var exe = @"C:\Apps\Hallow Email\HallowEmail.exe";
            Ok(DefaultApp.MakeDefault(exe) == null && DefaultApp.Registered(), "1.7 default app: Make default registers Hallow Email");
            Eq("Hallow Email", reg.Get(@"Software\Clients\Mail\Hallow Email", null), "1.7 default app: HKCU\\Software\\Clients\\Mail\\Hallow Email");
            Eq("HallowEmail.mailto", reg.Get(@"Software\Clients\Mail\Hallow Email\Capabilities\URLAssociations", "mailto"), "1.7 default app: Capabilities > URLAssociations > mailto");
            Eq(@"Software\Clients\Mail\Hallow Email\Capabilities", reg.Get(@"Software\RegisteredApplications", "Hallow Email"), "1.7 default app: listed in RegisteredApplications");
            Eq("\"" + exe + "\" \"%1\"", reg.Get(@"Software\Classes\HallowEmail.mailto\shell\open\command", null), "1.7 default app: mailto links open Hallow Email with the link");
            Ok(reg.Get(@"Software\Classes\HallowEmail.mailto", "URL Protocol") != null, "1.7 default app: the handler is a URL protocol");
            Ok(launched.Count == 1 && launched[0] == "ms-settings:defaultapps?registeredAppUser=Hallow%20Email", "1.7 default app: then Windows' Default apps page opens for it");
            DefaultApp.Unregister();
            Ok(!DefaultApp.Registered() && reg.Keys.Keys.All(k => !k.Contains("Hallow Email") && !k.Contains("HallowEmail.mailto")) && reg.Get(@"Software\RegisteredApplications", "Hallow Email") == null, "1.7 default app: Undo takes every key away");
            var un = File.ReadAllText(Path.Combine(Path.GetDirectoryName(typeof(Run).Assembly.Location), "..", "package", "Uninstall.ps1"));
            Ok(un.Contains(@"HKCU:\Software\Clients\Mail\Hallow Email") && un.Contains(@"HKCU:\Software\Classes\HallowEmail.mailto") && un.Contains("RegisteredApplications"), "1.7 default app: Uninstall.ps1 removes the keys too");
            var st = ComposeState.New(Snap160(new Profile { Accounts = { new Account { Id = "d1", Email = "alex@example.test" } } }, new MailStore(Path.Combine(Out, "dapp170"))), "sam@example.org?subject=Hello%20there");
            Ok(st.To == "sam@example.org" && st.Subject == "Hello there", "1.7 default app: a mailto: link opens a filled-in email");
        }

        // ---------------- Find a time: free/busy from Graph, Google and CalDAV; suggested times
        static string U170(DateTime utc) { return utc.ToString("yyyy-MM-ddTHH:mm:ss"); }
        static string Ics170(DateTime utc) { return utc.ToString("yyyyMMdd'T'HHmmss'Z'"); }
        static void FreeBusyTests170()
        {
            var day = new DateTime(2026, 12, 7); var from = Cal.ToUtc(day, Cal.Zone).UtcDateTime; var to = from.AddDays(5);
            Func<double, DateTime> at = h => Cal.ToUtc(day.AddHours(h), Cal.Zone).UtcDateTime;
            // Graph
            var gc = new FakeGraphCal(); GraphCalProvider.ApiOverride = gc.Url; FreeBusy.TokenFor = a => () => "cal-access-1";
            gc.Busy["sam@contoso.example"] = new List<string[]> { new[] { U170(at(9)), U170(at(10)), "busy" }, new[] { U170(at(13)), U170(at(14)), "tentative" }, new[] { U170(at(15)), U170(at(16)), "free" } };
            gc.Busy["alex@contoso.example"] = new List<string[]> { new[] { U170(at(10)), U170(at(11.5)), "busy" } };
            var ga = new Account { Id = "fb1", Email = "alex@contoso.example", Auth = "oauth-microsoft" };
            try
            {
                var r = FreeBusy.Query(ga, new List<string> { "alex@contoso.example", "sam@contoso.example", "nobody@elsewhere.example" }, from, to);
                Ok(r.Count == 3 && r[1].Busy.Count == 2 && r[1].Busy[0].Start == at(9) && r[1].Busy[1].Status == "tentative" && r[2].Error != null, "1.7 find a time: Graph getSchedule (busy, tentative; free skipped; outsiders not shared)");
                var req = gc.W.Log.Last(); Ok(req.Path == "/me/calendar/getSchedule" && req.Body.Contains("\"timeZone\":\"UTC\"") && req.Body.Contains("availabilityViewInterval"), "1.7 find a time: asks in UTC, half-hour view");
                var slots = FreeBusy.Suggest(r, day, 5, TimeSpan.FromHours(1), DateTime.MinValue);
                Ok(slots.Count > 0 && slots[0].Start == day.AddHours(11.5) && slots[0].BusyCount == 0, "1.7 find a time: the first hour everyone's free (11:30, after both meetings)");
                Ok(!slots.Any(s => s.Start < day.AddHours(13) && s.End > day.AddHours(13) && s.Start.Date == day), "1.7 find a time: a maybe-busy time isn't suggested");
                Ok(FreeBusy.StatusAt(r[1], day.AddHours(13), day.AddHours(13.5)) == "tentative" && FreeBusy.StatusAt(r[1], day.AddHours(9), day.AddHours(9.5)) == "busy" && FreeBusy.StatusAt(r[1], day.AddHours(15), day.AddHours(15.5)) == "free" && FreeBusy.StatusAt(r[2], day, day.AddHours(1)) == "unknown", "1.7 find a time: the grid's cells");
            }
            finally { gc.W.Stop(); GraphCalProvider.ApiOverride = null; }
            // Google
            var gg = new FakeGoogleCal(); GoogleCalProvider.ApiOverride = gg.Url;
            gg.Busy["priya@example.com"] = new List<string[]> { new[] { U170(at(9)) + "Z", U170(at(12)) + "Z", "" } };
            try
            {
                var r = FreeBusy.Query(new Account { Id = "fb2", Email = "alex@example.test", Auth = "oauth-google" }, new List<string> { "priya@example.com", "jordan@partner.example" }, from, to);
                Ok(r.Count == 2 && r[0].Busy.Count == 1 && r[0].Busy[0].End == at(12) && r[1].Error == "notFound", "1.7 find a time: Google freeBusy (and who doesn't share)");
                Ok(gg.W.Log.Last().Path == "/freeBusy" && gg.W.Log.Last().Body.Contains("timeMin"), "1.7 find a time: POST /freeBusy");
            }
            finally { gg.W.Stop(); GoogleCalProvider.ApiOverride = null; }
            // CalDAV schedule outbox
            var dav = new FakeCalDav(); FreeBusy.PasswordFor = a => dav.Pass;
            dav.Busy["kim@example.net"] = new List<string[]> { new[] { Ics170(at(9)), "PT1H", "BUSY" }, new[] { Ics170(at(14)), Ics170(at(15)), "BUSY-TENTATIVE" } };
            try
            {
                var da = new Account { Id = "fb3", Email = "alex@example.test", Auth = "password", CalDavUrl = dav.Url, CalUser = dav.User };
                var r = FreeBusy.Query(da, new List<string> { "kim@example.net", "lee@example.net" }, from, to);
                Ok(r.Count == 2 && r[0].Busy.Count == 2 && r[0].Busy[0].End == at(10) && r[0].Busy[1].Status == "tentative" && r[1].Error != null, "1.7 find a time: CalDAV schedule outbox (VFREEBUSY, durations, tentative)");
                var post = dav.W.Log.Last(); Ok(post.Method == "POST" && post.Path == "/cal/alex/outbox/" && post.Body.Contains("METHOD:REQUEST") && post.Body.Contains("ATTENDEE:mailto:kim@example.net") && post.H("Originator") == "mailto:alex@example.test", "1.7 find a time: the request goes to the outbox with Originator / Recipient");
            }
            finally { dav.W.Stop(); }
            // parsing and slots
            var fb = FreeBusy.ParseFreeBusy("BEGIN:VFREEBUSY\r\nFREEBUSY;FBTYPE=FREE:20261207T080000Z/20261207T090000Z\r\nFREEBUSY:20261207T090000Z/PT30M,20261207T1\r\n 10000Z/20261207T120000Z\r\nEND:VFREEBUSY");
            Ok(fb.Count == 2 && fb[0].End == new DateTime(2026, 12, 7, 9, 30, 0) && fb[1].Start == new DateTime(2026, 12, 7, 11, 0, 0), "1.7 find a time: FREEBUSY lines (folded, durations, FREE ignored)");
            Ok(FreeBusy.Suggest(new List<Availability> { new Availability { Who = "a" } }, new DateTime(2026, 12, 12), 2, TimeSpan.FromHours(1), DateTime.MinValue).Count == 0, "1.7 find a time: no weekend suggestions");
            var allDay = new Availability { Who = "a", Busy = { new BusyTime { Start = at(0), End = at(23) } } };
            var s2 = FreeBusy.Suggest(new List<Availability> { allDay, new Availability { Who = "b" } }, day, 1, TimeSpan.FromHours(1), DateTime.MinValue);
            Ok(s2.Count == 3 && s2.All(x => x.BusyCount == 1 && x.Busy.SequenceEqual(new[] { "a" })), "1.7 find a time: nobody free together - the times that suit the most people");
            Ok(FreeBusy.Suggest(new List<Availability> { new Availability { Who = "a" } }, day, 1, TimeSpan.FromHours(1), day.AddHours(15)).Select(x => x.Start).SequenceEqual(new[] { day.AddHours(15), day.AddHours(15.5), day.AddHours(16) }), "1.7 find a time: nothing in the past, nothing after 17:00");
            Eq("With: sam@example.org, priya@example.com\nBring the slides", FindTime.AddWith("With: old@example.org\nBring the slides", new List<string> { "sam@example.org", "priya@example.com" }), "1.7 find a time: \"With: ...\" goes into the notes (replacing an older one)");
            Ok(FindTime.Who("Sam <sam@example.org>, priya@example.com; nope").SequenceEqual(new[] { "sam@example.org", "priya@example.com" }), "1.7 find a time: the people field");
        }

        // ---------------- shared calendars: marked when discovered, read-only where needed
        static void SharedCalTests170()
        {
            var gc = new FakeGraphCal { WithShared = true };
            try
            {
                var l = new GraphCalProvider(new Account { Id = "sc1", Email = "alex@example.test" }, () => "cal-access-1"); GraphCalProvider.ApiOverride = gc.Url;
                var cals = l.Discover();
                var sam = cals.FirstOrDefault(c => c.RemoteId == "cal-sam"); var main = cals.FirstOrDefault(c => c.RemoteId == "cal-main");
                Ok(sam != null && sam.Shared && sam.Owner == "Sam Lee" && sam.ReadOnly && main != null && !main.Shared, "1.7 shared calendars: Graph - another owner = shared with me (read-only)");
            }
            finally { gc.W.Stop(); GraphCalProvider.ApiOverride = null; }
            var gg = new FakeGoogleCal { WithShared = true };
            try
            {
                GoogleCalProvider.ApiOverride = gg.Url; var cals = new GoogleCalProvider(new Account { Id = "sc2", Email = "alex@example.test" }, () => "cal-access-1").Discover();
                var sam = cals.FirstOrDefault(c => c.RemoteId == "sam@example.org");
                Ok(sam != null && sam.Shared && sam.ReadOnly && !cals.First(c => c.RemoteId == "alex@example.test").Shared, "1.7 shared calendars: Google - a person's calendar that isn't yours");
            }
            finally { gg.W.Stop(); GoogleCalProvider.ApiOverride = null; }
            var gh = new FakeGoogleCal();
            try { GoogleCalProvider.ApiOverride = gh.Url; Ok(!new GoogleCalProvider(new Account { Id = "sc3", Email = "alex@example.test" }, () => "cal-access-1").Discover().Any(c => c.Shared), "1.7 shared calendars: Google - holiday calendars aren't 'shared with me'"); }
            finally { gh.W.Stop(); GoogleCalProvider.ApiOverride = null; }
            var dav = new FakeCalDav();
            try
            {
                var cals = new CalDavProvider(new Account { Id = "sc4", Email = "alex@example.test", CalDavUrl = dav.Url, CalUser = dav.User }, dav.Pass).Discover();
                var club = cals.FirstOrDefault(c => c.Name == "Club (shared)"); var home = cals.FirstOrDefault(c => c.Name == "Home");
                Ok(club != null && club.Shared && club.Owner == "club" && club.ReadOnly && home != null && !home.Shared, "1.7 shared calendars: CalDAV - owned by another principal");
            }
            finally { dav.W.Stop(); }
            var s = new CalStore(null);
            var cs = new CalCalendar { Id = "x1", Account = "a1", Kind = "graph", Name = "Sam's calendar", Shared = true, Owner = "Sam Lee", ReadOnly = true };
            var copy = Json.Read<CalCalendar>(Json.Bytes(cs)); Ok(copy.Shared && copy.Owner == "Sam Lee", "1.7 shared calendars: kept across restarts");
        }

        // ---------------- the full offline copy (live, against the IMAP stand-in)
        static void OfflineTests170()
        {
            var imap = new FakeImap(); var smtp = new FakeSmtp(); var dir = Path.Combine(Out, "offline170"); Directory.CreateDirectory(dir); var me = "alex@example.test";
            for (int i = 0; i < 12; i++)
            {
                var old = i < 4; var when = old ? DateTimeOffset.Now.AddDays(-400 + i) : DateTimeOffset.Now.AddDays(-20 + i);
                var raw = Mail("Sender " + i, "s" + i + "@example.org", me, (old ? "Old " : "New ") + i, "Body text number " + i + (old ? " from long ago" : ""), mm => mm.Date = when);
                var fm = imap.Add("INBOX", raw); fm.Date = when.UtcDateTime;
            }
            var p = new Profile(); p.Fix(); var S = new MailSettings();
            var acc = new Account { Id = "o17", Email = me, Name = "Alex", Label = "Test", Preset = "custom", ImapHost = "127.0.0.1", ImapPort = imap.Port, ImapSecurity = "none", SmtpHost = "127.0.0.1", SmtpPort = smtp.Port, SmtpSecurity = "none", SendAs = new List<string>(), OfflineScope = "3months" };
            p.Accounts.Add(acc); Secrets.Set("pw:o17", imap.Pass);
            var store = new MailStore(Path.Combine(dir, "cache")); var E = new Engine(p, S, store) { MaxPerFolder = 5, PrefetchBodies = 0 };
            var keepBatch = OfflineCopy.Batch; OfflineCopy.Batch = 3;
            try
            {
                Ok(OfflineCopy.Since(acc) != null && Math.Abs((OfflineCopy.Since(acc).Value - DateTime.Now.AddMonths(-3)).TotalHours) < 1 && OfflineCopy.Keep(E, acc) == int.MaxValue, "1.7 offline: 3 months = from three months ago, no 400 limit");
                E.Start(); var w = E.W("o17");
                Func<List<MailItem>> inbox = () => store.Items("o17").Where(i => i.Folder == "INBOX").ToList();
                Ok(Until(() => inbox().Count == 8 && inbox().All(i => i.BodyCached), 20000), "1.7 offline: the last 3 months listed (8 - more than the newest 5) and their bodies downloaded in the background");
                Ok(!inbox().Any(i => i.Subject.StartsWith("Old")), "1.7 offline: older mail stays on the server");
                var c = Snap160(p, store); typeof(Controller).GetField("E").SetValue(c, E);
                var stt = OfflineCopy.Status(E, acc); Ok(stt.Finished && stt.Done == stt.Total && stt.Bytes > 0 && OfflineCopy.Describe(stt).Contains("complete"), "1.7 offline: progress says complete, with the size");
                // everything (paused first: nothing downloads)
                OfflineCopy.Pause(c, acc, true); OfflineCopy.SetScope(c, acc, "all"); OfflineCopy.Pause(c, acc, true);
                Ok(Until(() => inbox().Count == 12, 20000), "1.7 offline: Everything lists all the mail");
                System.Threading.Thread.Sleep(800);
                Ok(inbox().Count(i => !i.BodyCached) == 4 && OfflineCopy.Status(E, acc).Paused && OfflineCopy.Describe(OfflineCopy.Status(E, acc)).Contains("paused"), "1.7 offline: Pause holds the download");
                OfflineCopy.Pause(c, acc, false);
                Ok(Until(() => inbox().All(i => i.BodyCached), 20000), "1.7 offline: Resume finishes it");
                var hit = SavedSearches.Run(p, store, new SavedSearch { Query = "long ago" });
                Ok(hit.Count == 4 && hit.All(i => i.Subject.StartsWith("Old")), "1.7 offline: search finds words inside the older mail kept offline");
                Ok(store.Body(inbox().First(i => i.Subject == "Old 0")) != null && !File.ReadAllText(Directory.GetFiles(Path.Combine(dir, "cache"), "*", SearchOption.AllDirectories).First(f => new FileInfo(f).Length > 0), Encoding.GetEncoding(28591)).Contains("long ago"), "1.7 offline: the copy is in the encrypted cache");
                OfflineCopy.SetScope(c, acc, "newest400"); Ok(acc.OfflineScope == null && !OfflineCopy.On(acc), "1.7 offline: back to the newest 400");
            }
            finally { OfflineCopy.Batch = keepBatch; E.StopAll(); imap.Stop(); smtp.Stop(); Secrets.RemoveAccount("o17"); }
        }

        // ---------------- Gmail labels as folders (X-GM-EXT-1)
        static void GmailTests170()
        {
            var imap = new FakeImap(); imap.UseGmail(); var smtp = new FakeSmtp(); var dir = Path.Combine(Out, "gmail170"); Directory.CreateDirectory(dir); var me = "alex@example.test";
            var g1 = imap.AddGmail(Mail("Dana", "dana@contoso.example", me, "Quarterly numbers", "See attached."), "\\Inbox", "Work");
            var g2 = imap.AddGmail(Mail("Sam Lee", "sam@example.org", me, "Weekend hike", "Saturday at 9?"), "\\Inbox");
            var g3 = imap.AddGmail(Mail("Air Example", "trips@air.example", me, "Your flight", "Booking ABC123"), "Travel");
            var p = new Profile(); p.Fix(); var S = new MailSettings();
            var acc = new Account { Id = "g17m", Email = me, Name = "Alex", Label = "Gmail", Preset = "gmail", ImapHost = "127.0.0.1", ImapPort = imap.Port, ImapSecurity = "none", SmtpHost = "127.0.0.1", SmtpPort = smtp.Port, SmtpSecurity = "none", SendAs = new List<string>() };
            p.Accounts.Add(acc); Secrets.Set("pw:g17m", imap.Pass);
            var store = new MailStore(Path.Combine(dir, "cache")); var E = new Engine(p, S, store);
            try
            {
                E.Start(); var w = E.W("g17m");
                Func<List<MailItem>> all = () => store.Items("g17m");
                Ok(Until(() => w.State == "idle" && all().Count(i => i.Folder == FakeImap.AllMail) == 3 && all().Count(i => i.Folder == "INBOX") == 2, 20000), "1.7 gmail: All Mail is synced, with the label folders");
                var c = Snap160(p, store); typeof(Controller).GetField("E").SetValue(c, E);
                var q1 = all().Where(i => i.Subject == "Quarterly numbers").ToList();
                Ok(q1.Count == 3 && q1.All(i => i.GmId == g1) && q1.All(i => i.GmLabels != null && i.GmLabels.Contains("Work")), "1.7 gmail: every copy has the same X-GM-MSGID and its labels");
                Ok(GmailLabels.UserLabels(q1[0]).SequenceEqual(new[] { "Work" }), "1.7 gmail: \\Inbox isn't shown as a label");
                var idx = store.Index("g17m"); Func<MailItem, string> role = i => { lock (store.Lock) { var f = idx.Folders.FirstOrDefault(x => x.Name == i.Folder); return f == null ? null : f.Role; } };
                var view = GmailLabels.Dedupe(all(), role);
                Ok(view.Count == 3 && view.First(i => i.GmId == g1).Folder == "INBOX" && view.First(i => i.GmId == g3).Folder == "Travel", "1.7 gmail: unified views show each message once (the inbox copy first)");
                Ok(GmailLabels.Known(c, "g17m").Contains("Work") && GmailLabels.Known(c, "g17m").Contains("Travel") && !GmailLabels.Known(c, "g17m").Any(l => l.StartsWith("[Gmail]")), "1.7 gmail: the labels to pick from");
                // add a label
                var hike = all().First(i => i.GmId == g2 && i.Folder == "INBOX");
                Ok(GmailLabels.Set(c, hike, new List<string> { "Work" }, null) == null, "1.7 gmail: add a label");
                Ok(imap.FoldersOf(g2).Contains("Work") && imap.Copies(g2).All(x => x.Labels.Contains("Work")), "1.7 gmail: on the server the message is in Work too");
                Ok(Until(() => all().Any(i => i.GmId == g2 && i.Folder == "Work"), 15000) && all().Where(i => i.GmId == g2).All(i => i.GmLabels.Contains("Work")), "1.7 gmail: and here");
                // take one away
                var q = all().First(i => i.GmId == g1 && i.Folder == "INBOX");
                Ok(GmailLabels.Set(c, q, null, new List<string> { "Work" }) == null && !imap.FoldersOf(g1).Contains("Work") && imap.FoldersOf(g1).Contains("INBOX"), "1.7 gmail: remove a label (the inbox copy stays)");
                Ok(Until(() => !all().Any(i => i.GmId == g1 && i.Folder == "Work"), 15000), "1.7 gmail: its copy in that label's folder goes");
                // archive keeps the labels
                hike = all().First(i => i.GmId == g2 && i.Folder == "INBOX");
                Ok(E.Archive(hike) == null, "1.7 gmail: archive");
                Ok(Until(() => !imap.FoldersOf(g2).Contains("INBOX") && imap.FoldersOf(g2).Contains(FakeImap.AllMail) && imap.FoldersOf(g2).Contains("Work"), 15000), "1.7 gmail: archiving takes only the Inbox label away (it stays in All Mail and Work)");
                Ok(imap.Count(FakeImap.AllMail) == 3, "1.7 gmail: no duplicates in All Mail");
                Ok(Until(() => !all().Any(i => i.GmId == g2 && i.Folder == "INBOX") && all().Count(i => i.GmId == g2 && i.Folder == FakeImap.AllMail) == 1, 15000), "1.7 gmail: and here: out of the inbox, once in All Mail");
            }
            finally { E.StopAll(); imap.Stop(); smtp.Stop(); Secrets.RemoveAccount("g17m"); }
        }

        // ---------------- Microsoft 365 over Microsoft Graph
        static void GraphTests170()
        {
            var g = new FakeGraphMail(); GraphMail.ApiOverride = g.Url; GraphMail.TokenOverride = a => g.Token; var keepPoll = GraphWorker.PollMs; GraphWorker.PollMs = 600;
            var me = "alex@contoso.example";
            g.Add("f-inbox", Mail("Dana Fox", "dana@contoso.example", me, "Budget review", "Can we meet on Tuesday?"));
            g.Add("f-inbox", Mail("Sam Lee", "sam@contoso.example", me, "Team lunch", "Pizza or tacos?"));
            g.Add("f-inbox", Mail("Priya Shah", "priya@contoso.example", me, "Design notes", "Notes from today."), true);
            g.Add("f-proj-q1", Mail("Dana Fox", "dana@contoso.example", me, "Q1 plan", "Draft attached."), true);
            g.Add("f-sent", Mail("Alex", me, "dana@contoso.example", "Re: Budget", "Sure."), true);
            var p = new Profile(); p.Fix(); var S = new MailSettings();
            var acc = new Account { Id = "m17", Email = me, Name = "Alex", Label = "Work", Preset = "m365", Kind = "graph", Auth = "oauth-microsoft", OAuthClientId = "00000000-test", ImapHost = "graph.microsoft.com", SmtpHost = "graph.microsoft.com", SentSavedByServer = true, SendAs = new List<string>() };
            p.Accounts.Add(acc);
            var dir = Path.Combine(Out, "graph170"); Directory.CreateDirectory(dir);
            var store = new MailStore(Path.Combine(dir, "cache")); var E = new Engine(p, S, store);
            try
            {
                Ok(GraphMail.Test(acc) == null, "1.7 graph: Test and save checks the inbox answers");
                Ok(AccountTest.Run(acc, null, null, E) != null && AccountTest.Run(acc, null, "rt", E) == null, "1.7 graph: the account test needs the Microsoft sign-in, then uses Graph (not IMAP)");
                E.Start(); var w = E.W("m17");
                Ok(w is GraphWorker, "1.7 graph: a Microsoft 365 account gets the Graph worker");
                Func<List<MailItem>> all = () => store.Items("m17");
                Ok(Until(() => all().Count(i => i.Folder == "Inbox") == 3 && all().Any(i => i.Folder == "Projects/Q1") && all().Any(i => i.Folder == "Sent Items"), 20000), "1.7 graph: folders (and sub-folders) and their mail synced, in pages");
                var idx = store.Index("m17"); List<FolderInfo> fs; lock (store.Lock) fs = idx.Folders.ToList();
                Ok(fs.First(f => f.Name == "Inbox").Role == "inbox" && fs.First(f => f.Name == "Sent Items").Role == "sent" && fs.First(f => f.Name == "Deleted Items").Role == "trash" && fs.First(f => f.Name == "Archive").Role == "archive" && fs.First(f => f.Name == "Junk Email").Role == "junk", "1.7 graph: the well-known folders get their roles");
                Func<string, MailItem> item = subj => all().FirstOrDefault(i => i.Subject == subj);
                var budget = item("Budget review");
                Ok(budget.FromAddr == "dana@contoso.example" && !budget.Seen && item("Design notes").Seen && budget.RemoteId != null, "1.7 graph: sender, read state, ids");
                Ok(Until(() => store.Body(budget) != null, 10000) && (budget.Text ?? "").Contains("Tuesday"), "1.7 graph: bodies come from the MIME ($value)");
                string err; var bv = E.Open(item("Q1 plan"), out err); Ok(bv != null && (bv.Text ?? "").Contains("Draft attached"), "1.7 graph: opening a message");
                // flags, star, categories
                E.SetSeen(budget, true); Ok(Until(() => g.Find("Budget review").Read, 10000), "1.7 graph: mark read (isRead)");
                E.SetStar(budget, true); Ok(Until(() => g.Find("Budget review").Flagged, 10000), "1.7 graph: star (flag)");
                E.AddLabel(budget, "Finance"); E.Do("m17", cl => E.W("m17").Keywords(cl, budget, new List<string> { "Finance" }));
                Ok(Until(() => g.Find("Budget review").Cats.Contains("Finance"), 10000), "1.7 graph: labels are categories");
                // changes on the server come in through the delta link
                var lunch = g.Find("Team lunch"); lunch.Read = true; lunch.Cats.Add("Social"); g.Change(lunch);
                Ok(Until(() => item("Team lunch").Seen && E.LabelsOf(item("Team lunch")).Contains("Social"), 10000), "1.7 graph: read and categories changed elsewhere come back (delta)");
                Ok(g.W.Log.Any(r => (r.Query ?? "").Contains("deltatoken")), "1.7 graph: later syncs use the delta link");
                g.Add("f-inbox", Mail("Jo Park", "jo@contoso.example", me, "New hire", "Starts Monday."));
                Ok(Until(() => item("New hire") != null, 10000), "1.7 graph: new mail arrives");
                g.Gone(g.Find("Design notes"));
                Ok(Until(() => item("Design notes") == null, 10000), "1.7 graph: deleted elsewhere = gone here (@removed)");
                g.ExpireNextDelta = true; g.Add("f-inbox", Mail("Lee", "lee@contoso.example", me, "After reset", "Hello."));
                Ok(Until(() => item("After reset") != null, 10000) && all().Count(i => i.Subject == "Team lunch") == 1, "1.7 graph: an expired delta link starts over without duplicates");
                // move (a new id), archive, trash
                var nh = item("New hire"); E.Archive(nh);
                Ok(Until(() => { var m = g.Find("New hire"); return m != null && m.Folder == "f-arch"; }, 10000), "1.7 graph: archive moves it on the server");
                Ok(Until(() => { var x = item("New hire"); return x != null && x.Folder == "Archive" && x.RemoteId == g.Find("New hire").Id; }, 10000), "1.7 graph: and here, with its new id");
                E.Trash(item("Team lunch")); Ok(Until(() => { var m = g.Find("Team lunch"); return m != null && m.Folder == "f-del"; }, 10000), "1.7 graph: delete goes to Deleted Items");
                var q1 = item("Q1 plan"); E.Do("m17", cl => E.W("m17").MoveMsg(cl, q1, new FolderInfo { Name = "Clients" }));   // as a rule or Quick Step does
                Ok(Until(() => { var m = g.Find("Q1 plan"); return m != null && g.Folders.Any(f => f.Name == "Clients" && f.Id == m.Folder); }, 10000), "1.7 graph: moving to a new folder makes it on the server");
                // drafts
                var st = new ComposeState { Account = "m17", From = me, To = "dana@contoso.example", Subject = "Draft for Dana", Text = "Thinking...", Rich = false };
                uint du; Ok(E.SaveDraft("m17", st.Build(acc), 0, out du) == null && du > 0 && g.Msgs.Any(m => m.Folder == "f-drafts" && FakeGraphMail.Subject(m) == "Draft for Dana"), "1.7 graph: drafts are saved on the server");
                // sending: small (sendMail)
                var small = new ComposeState { Account = "m17", From = me, To = "sam@contoso.example", Subject = "Small one", Text = "Hi Sam", Rich = false };
                Ok(E.SendNow(acc, small.Build(acc)) == null && g.Sent.Any(m => FakeGraphMail.Subject(m) == "Small one"), "1.7 graph: sending (sendMail)");
                Ok(!g.Msgs.Any(m => m.Folder == "f-sent" && FakeGraphMail.Subject(m) == "Small one" && g.Sent.Count(x => FakeGraphMail.Subject(x) == "Small one") > 1), "1.7 graph: one copy in Sent Items (Graph keeps it)");
                // big: a draft, a small attachment as JSON, a big one in upload-session pieces, then send
                var bigData = new byte[4 * 1024 * 1024 + 12345]; new Random(17).NextBytes(bigData);
                var big = new ComposeState { Account = "m17", From = me, To = "dana@contoso.example", Subject = "Big files", Text = "Two files.", Rich = false };
                big.Files.Add(new[] { "notes.txt", Convert.ToBase64String(Encoding.UTF8.GetBytes("small file")) }); big.Files.Add(new[] { "video.bin", Convert.ToBase64String(bigData) });
                var bm = big.Build(acc);
                Ok(E.SendNow(acc, bm) == null, "1.7 graph: sending a big email");
                var sent = g.Sent.LastOrDefault();
                Ok(sent != null && FakeGraphMail.Subject(sent) == "Big files" && sent.Atts.Count == 2, "1.7 graph: it went out with both attachments");
                Ok(sent != null && sent.Atts.Any(a => a.Name == "video.bin" && a.Data.SequenceEqual(bigData)) && sent.Atts.Any(a => a.Name == "notes.txt" && Encoding.UTF8.GetString(a.Data) == "small file"), "1.7 graph: the attachments arrived whole");
                var up = g.Uploads.Values.LastOrDefault();
                Ok(up != null && up.Ranges.Count == 2 && up.Ranges[0] == "bytes 0-3276799/" + bigData.Length, "1.7 graph: the big one went up in 3.2 MB pieces (multiples of 320 KiB)");
                Ok(sent != null && Encoding.ASCII.GetString(sent.Mime).Length < 1024 * 1024, "1.7 graph: the draft itself was sent without the attachments");
                // can't back it up over IMAP
                bool threw = false; try { Backup.Connect(E, acc, System.Threading.CancellationToken.None); } catch (InvalidOperationException) { threw = true; }
                Ok(threw, "1.7 graph: Backup says it works with IMAP accounts");
            }
            finally { GraphWorker.PollMs = keepPoll; E.StopAll(); g.W.Stop(); GraphMail.ApiOverride = null; GraphMail.TokenOverride = null; }
        }
    }
}
