// Hallow Email 2.2 - the --snap pictures for PGP (Settings > Encryption, the composer with Encrypt (PGP) on, an encrypted and signed
// email, a changed one shown red) and the Proton Mail (via Bridge) form. Keys made here for the pictures only, kept in memory.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MimeKit;
using Org.BouncyCastle.Bcpg.OpenPgp;

namespace HallowEmail
{
    public static class Snap220
    {
        static MailItem Put(Controller c, string acc, string fromName, string from, string subject, MimeEntity body, double hours, string to)
        {
            var m = new MimeMessage(); m.From.Add(new MailboxAddress(fromName, from)); m.To.Add(new MailboxAddress("Alex Rivera", to));
            m.Subject = subject; m.Date = new DateTimeOffset(SnapShots.Now.AddHours(-hours)); m.MessageId = "snap220-" + subject.GetHashCode().ToString("x") + "@example.com"; m.Body = body;
            if (body is Multipart && ((Multipart)body).ContentType.MimeType != "multipart/mixed") m.Headers.Add(Autocrypt.Header(from, Pgp.PublicRings(System.Text.Encoding.ASCII.GetBytes(samPub))[0]));
            byte[] raw; using (var ms = new MemoryStream()) { m.WriteTo(ms); raw = ms.ToArray(); }
            return Raw(c, acc, subject, m, raw);
        }
        static MailItem Raw(Controller c, string acc, string subject, MimeMessage m, byte[] raw)
        {
            var fi = c.Store.Index(acc).Folders.First(f => f.Role == "inbox");
            var it = Parse.Item(acc, fi, new MailKit.UniqueId(1, (uint)(9500 + Math.Abs(subject.GetHashCode() % 400))), MailKit.MessageFlags.None, m.Headers, raw.Length, null);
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
        static string samPub;

        public static void Shots(Controller c, MainWindow w, Func<string, string> F)
        {
            var p = c.P; var acc1 = p.Accounts.First(a => a.Id == "acc1");
            Action<string> shot = n => Snap.Save(w, F(n), 1360, 840); Action<string> narrow = n => Snap.Save(w, F(n), 1000, 640);
            var keepBook = Pgp.Book; var keepS = Pgp.S; var keepPeers = p.PgpPeers.ToList();
            try
            {
                Pgp.Book = p; Pgp.S = c.S; PgpStore.Reset();
                // made-up keys: Alex's own (Curve25519, and an RSA one for the work address), and Sam's
                const string alexPass = "snap-only passphrase", samPass = "snap-only sam";
                var alexRing = Pgp.Generate("Alex Rivera", acc1.Email, alexPass, false);
                var samRing = Pgp.Generate("Sam Lee", "sam@example.org", samPass, false);
                var alex = PgpStore.Add(alexRing);
                samPub = Pgp.Armor(Pgp.PublicRing(samRing).GetEncoded());
                PgpPeers.Offer(p, "sam@example.org", samPub, "autocrypt");
                PgpPeers.Offer(p, "kim@example.net", Pgp.Armor(Pgp.PublicRing(Pgp.Generate("Kim Park", "kim@example.net", "snap kim", false)).GetEncoded()), "wkd");
                // Jo's key changed: the amber box
                PgpPeers.Offer(p, "jo@example.org", Pgp.Armor(Pgp.PublicRing(Pgp.Generate("Jo Banks", "jo@example.org", "snap jo", false)).GetEncoded()), "import");
                PgpPeers.Offer(p, "jo@example.org", Pgp.Armor(Pgp.PublicRing(Pgp.Generate("Jo Banks", "jo@example.org", "snap jo 2", false)).GetEncoded()), "autocrypt");
                Pgp.Unlock(alex, alexPass);
                w.Show("settings"); Snap.Save(w, F("settings-encryption-full"), 1360, 0); Snap.Save(w, F("settings-encryption-narrow-full"), 1000, 0);

                // Sam writes to Alex: encrypted and signed, with an attachment
                var samKey = new MyPgpKey { Secret = Pgp.Armor(samRing.GetEncoded()), Fp = Pgp.Fp(samRing.GetPublicKey()) }; Pgp.Unlock(samKey, samPass); var samSigner = Pgp.SignerFor(samKey);
                var mixed = new Multipart("mixed");
                mixed.Add(new TextPart("plain") { Text = "Hi Alex,\n\nThe door code for the cabin is 4711. The map is attached.\n\nSee you Saturday,\nSam" });
                mixed.Add(new MimePart("application", "gpx+xml") { Content = new MimeContent(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<gpx version=\"1.1\"><trk><name>Cabin</name></trk></gpx>"))), ContentDisposition = new ContentDisposition(ContentDisposition.Attachment), ContentTransferEncoding = ContentEncoding.Base64, FileName = "cabin-route.gpx" });
                var enc = Pgp.Protect(mixed, samSigner, new List<PgpPublicKey> { Pgp.EncryptionKey(Pgp.PublicRing(alexRing)), Pgp.EncryptionKey(Pgp.PublicRing(samRing)) });
                Put(c, "acc1", "Sam Lee", "sam@example.org", "Cabin (encrypted with PGP)", enc, 0.5, acc1.Email);
                // signed only, then changed after signing
                var signedMsg = new MimeMessage(); signedMsg.From.Add(new MailboxAddress("Sam Lee", "sam@example.org")); signedMsg.To.Add(new MailboxAddress("Alex Rivera", acc1.Email));
                signedMsg.Subject = "Trail club invoice (changed after signing)"; signedMsg.Date = new DateTimeOffset(SnapShots.Now.AddHours(-0.9)); signedMsg.MessageId = "snap220-tampered@example.com";
                signedMsg.Body = Pgp.Protect(new TextPart("plain") { Text = "Hi Alex,\n\nPlease pay this year's trail club fee to the account below.\n\nSam" }, samSigner, null);
                string rawT; using (var ms = new MemoryStream()) { signedMsg.WriteTo(ms); rawT = System.Text.Encoding.ASCII.GetString(ms.ToArray()); }
                var bentRaw = System.Text.Encoding.ASCII.GetBytes(rawT.Replace("to the account below", "to my NEW account below"));
                MimeMessage bent; using (var ms = new MemoryStream(bentRaw)) bent = MimeMessage.Load(ms);
                Raw(c, "acc1", signedMsg.Subject, bent, bentRaw);
                Pgp.Lock(samKey);
                Open(w, "Cabin (encrypted with PGP)"); shot("reader-pgp-encrypted-signed"); narrow("reader-pgp-encrypted-signed-narrow");
                Open(w, "Trail club invoice (changed after signing)"); shot("reader-pgp-tampered"); narrow("reader-pgp-tampered-narrow");
                // locked: "Unlock your key to read this"
                Pgp.Lock(alex);
                Open(w, "Cabin (encrypted with PGP)"); shot("reader-pgp-locked");
                Pgp.Unlock(alex, alexPass);

                // compose with Encrypt (PGP) and Sign (PGP) on
                var st = new ComposeState { Account = "acc1", From = acc1.Email, To = "sam@example.org", Subject = "Re: Cabin", Html = "<p>Got it, thanks - see you Saturday.</p>", PgpEncrypt = true, PgpSign = true };
                var cw = new ComposeWindow(c, st); Snap.Save(cw, F("compose-pgp"), 820, 600); Snap.Save(cw, F("compose-pgp-narrow"), 620, 600);
                var st2 = new ComposeState { Account = "acc1", From = acc1.Email, To = "sam@example.org, dana@example.net", Subject = "Plans", Html = "<p>Hi both</p>", PgpEncrypt = true };
                Snap.Save(new ComposeWindow(c, st2), F("compose-pgp-missing"), 820, 600);
                // the dialogs
                Snap.Save(PgpUi.CreateWindow(c, null, acc1.Email), F("dialog-pgp-create"), 520, 0);
                Snap.Save(PgpUi.PassWindow(alex, "to read this email", null, null, null), F("dialog-pgp-passphrase"), 460, 0);

                // the Proton Mail (via Bridge) form
                var wiz = new AccountWizard(c, null, "proton"); Snap.Save(wiz, F("wizard-proton"), 640, 0); Snap.Save(wiz, F("wizard-proton-narrow"), 480, 0);
            }
            finally
            {
                Pgp.Forget(); PgpStore.Reset(); Pgp.Book = keepBook; Pgp.S = keepS; p.PgpPeers.Clear(); p.PgpPeers.AddRange(keepPeers);
            }
        }
    }
}
