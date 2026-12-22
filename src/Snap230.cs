// Hallow Email 2.3 - the --snap pictures for protected subjects (an encrypted email whose real subject shows in the list and the reader,
// a signed one whose outer subject was changed) and the keys page with keys from Hallow Email Sync. Made-up keys, made here, in memory.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MimeKit;
using Org.BouncyCastle.Bcpg.OpenPgp;

namespace HallowEmail
{
    public static class Snap230
    {
        static MailItem Put(Controller c, MimeMessage m, uint uid)
        {
            byte[] raw; using (var ms = new MemoryStream()) { m.WriteTo(ms); raw = ms.ToArray(); }
            var fi = c.Store.Index("acc1").Folders.First(f => f.Role == "inbox");
            var it = Parse.Item("acc1", fi, new MailKit.UniqueId(1, uid), MailKit.MessageFlags.None, m.Headers, raw.Length, null);
            it.Category = "people"; it.Classified = true; it.Screened = false; it.Seen = false;
            c.Store.Put(it); c.Store.PutBody(it, raw);
            try { Worker.Fill(it, Parse.Body(raw)); c.Store.Put(it); } catch { }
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
            var p = c.P; var acc1 = p.Accounts.First(a => a.Id == "acc1");
            Action<string> shot = n => Snap.Save(w, F(n), 1360, 840); Action<string> narrow = n => Snap.Save(w, F(n), 1000, 640);
            var keepBook = Pgp.Book; var keepS = Pgp.S; var keepPeers = p.PgpPeers.ToList(); var keepSync = p.PgpSyncKeys.ToList();
            try
            {
                Pgp.Book = p; Pgp.S = c.S; PgpStore.Reset(); p.PgpPeers.Clear();
                const string alexPass = "snap-only passphrase 230", samPass = "snap-only sam 230";
                var alexRing = Pgp.Generate("Alex Rivera", acc1.Email, alexPass, false); var alex = PgpStore.Add(alexRing); Pgp.Unlock(alex, alexPass);
                var samRing = Pgp.Generate("Sam Lee", "sam@example.org", samPass, false);
                PgpPeers.Offer(p, "sam@example.org", Pgp.Armor(Pgp.PublicRing(samRing).GetEncoded()), "autocrypt");
                // keys from your other PC: Priya's (used here), and a different key for Jo than the one this PC has
                var priya = Pgp.Generate("Priya Shah", "priya@northwind.example", "snap priya", false);
                lock (p) p.PgpPeers.Add(new PgpPeer { Email = "priya@northwind.example", Fp = Pgp.Fp(priya.GetPublicKey()), Key = Pgp.Armor(Pgp.PublicRing(priya).GetEncoded()), Source = "sync", Added = SnapShots.Now.ToString("s") });
                PgpPeers.Offer(p, "jo@example.org", Pgp.Armor(Pgp.PublicRing(Pgp.Generate("Jo Banks", "jo@example.org", "snap jo", false)).GetEncoded()), "import");
                var jo2 = Pgp.Generate("Jo Banks", "jo@example.org", "snap jo 2", false);
                var jx = PgpPeers.Find(p, "jo@example.org"); lock (p) { jx.NewFp = Pgp.Fp(jo2.GetPublicKey()); jx.NewKey = Pgp.Armor(Pgp.PublicRing(jo2).GetEncoded()); jx.NewSource = "sync"; jx.NewAdded = SnapShots.Now.ToString("s"); }
                w.Show("settings"); Snap.Save(w, F("settings-encryption-sync-full"), 1360, 0); Snap.Save(w, F("settings-encryption-sync-narrow-full"), 1000, 0);

                // Sam writes encrypted, the way Thunderbird does: "..." outside, the real subject inside (and its legacy display part)
                var samKey = new MyPgpKey { Secret = Pgp.Armor(samRing.GetEncoded()), Fp = Pgp.Fp(samRing.GetPublicKey()) }; Pgp.Unlock(samKey, samPass); var samSigner = Pgp.SignerFor(samKey);
                var inner = new MimeMessage(); inner.From.Add(new MailboxAddress("Sam Lee", "sam@example.org")); inner.To.Add(new MailboxAddress("Alex Rivera", acc1.Email)); inner.Subject = "Cabin door code and parking";
                inner.Date = new DateTimeOffset(SnapShots.Now.AddHours(-0.4)); inner.MessageId = "snap230-cabin@example.org";
                var mixed = new Multipart("mixed");
                mixed.Add(new TextPart("plain") { Text = "Hi Alex,\n\nThe door code is 4711, and you can park behind the shed.\n\nSam" });
                ProtectedHeaders.Add(mixed, inner);
                var outer = new MimeMessage(); outer.From.Add(new MailboxAddress("Sam Lee", "sam@example.org")); outer.To.Add(new MailboxAddress("Alex Rivera", acc1.Email)); outer.Subject = ProtectedHeaders.Placeholder;
                outer.Date = inner.Date; outer.MessageId = inner.MessageId;
                outer.Body = Pgp.Protect(mixed, samSigner, new List<PgpPublicKey> { Pgp.EncryptionKey(Pgp.PublicRing(alexRing)), Pgp.EncryptionKey(Pgp.PublicRing(samRing)) });
                Put(c, outer, 9901);
                // signed only, the outer subject changed on the way
                var sm = new MimeMessage(); sm.From.Add(new MailboxAddress("Sam Lee", "sam@example.org")); sm.To.Add(new MailboxAddress("Alex Rivera", acc1.Email)); sm.Subject = "Trail club fee";
                sm.Date = new DateTimeOffset(SnapShots.Now.AddHours(-0.8)); sm.MessageId = "snap230-fee@example.org";
                var sb = new TextPart("plain") { Text = "Hi Alex,\n\nThe trail club fee is due on Friday - same account as last year.\n\nSam" };
                ProtectedHeaders.Add(sb, sm); sm.Body = Pgp.Protect(sb, samSigner, null); sm.Subject = "Trail club fee - URGENT new bank details";
                Put(c, sm, 9902);
                Pgp.Lock(samKey);
                w.Tab = "people"; w.Show("inbox"); shot("inbox-pgp-subject"); narrow("inbox-pgp-subject-narrow");
                Open(w, "Cabin door code and parking"); shot("reader-pgp-protected-subject"); narrow("reader-pgp-protected-subject-narrow");
                Open(w, "Trail club fee"); shot("reader-pgp-signed-subject-changed"); narrow("reader-pgp-signed-subject-changed-narrow");
            }
            finally
            {
                Pgp.Forget(); PgpStore.Reset(); Pgp.Book = keepBook; Pgp.S = keepS; p.PgpPeers.Clear(); p.PgpPeers.AddRange(keepPeers); p.PgpSyncKeys.Clear(); p.PgpSyncKeys.AddRange(keepSync);
            }
        }
    }
}
