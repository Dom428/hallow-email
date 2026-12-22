// Hallow Email 2.2 tests: PGP (OpenPGP with BouncyCastle) - Curve25519 and RSA keys, PGP/MIME encrypt / decrypt with an attachment,
// sign / verify, a changed email shown red, wrong key / no key / locked key, inline PGP and cleartext signatures, armored import and
// export, the secret key file on disk, a changed recipient key, WKD URLs (z-base-32 of SHA-1, advanced and direct) and answers through a
// stand-in (never the network), Autocrypt headers, RFC 9580's own sample key and signature (made by another implementation) - and
// Proton Mail Bridge: the preset, the localhost-only certificate pinning with made-up certificates, "Bridge isn't running", folder names.
// Only made-up keys made here, or the RFC's published public test vector. Never a real key, account, server or the user's data folder.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using MimeKit;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;

namespace HallowEmail.Tests
{
    public static partial class Run
    {
        static void Tests220()
        {
            var keepSnap = Snap.On; var keepBook = Pgp.Book; var keepS = Pgp.S; var keepHttp = Wkd.Http; var keepAsk = ProtonBridge.Ask; var keepDir = MailSettings.OverrideDir; var keepPbBook = ProtonBridge.Book;
            Wkd.Http = u => { throw new InvalidOperationException("no network in tests: " + u); };
            foreach (var t in new Action[] { KeyTests220, MimeTests220, InlineTests220, PeerTests220, WkdTests220, AutocryptTests220, VectorTests220, BridgeTests220, UiTests220, VersionTests220 })
            {
                if (Only.Count > 0 && !Only.Contains(t.Method.Name)) continue;
                try { t(); } catch (Exception e) { Ok(false, "2.2 " + t.Method.Name + " threw " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace); }
                finally
                {
                    Snap.On = keepSnap; Pgp.Book = keepBook; Pgp.S = keepS; Wkd.Http = u => { throw new InvalidOperationException("no network in tests: " + u); }; ProtonBridge.Ask = keepAsk; ProtonBridge.Book = keepPbBook; ProtonBridge.ForgetDeclined();
                    PgpUi.AutoPass = null; PgpUi.AutoSaveTo = null; MailSettings.OverrideDir = keepDir; PgpStore.Reset(); Pgp.Clock = () => DateTime.UtcNow;
                }
            }
            Wkd.Http = keepHttp;
        }
        // a fresh data folder for PGP keys, and a profile for other people's keys
        static Profile PgpLab(string name)
        {
            MailSettings.OverrideDir = Fresh("pgp-" + name); Directory.CreateDirectory(MailSettings.OverrideDir); PgpStore.Reset();
            var p = new Profile(); p.Fix(); Pgp.Book = p; Pgp.S = new MailSettings(); Pgp.S.Fix(); return p;
        }
        const string Pass220 = "correct horse battery staple";
        static PgpSecretKeyRing alexRing, samRing, kimRing;   // made once (Curve25519) and used by several parts
        static void Rings220()
        {
            if (alexRing != null) return;
            alexRing = Pgp.Generate("Alex Rivera", "alex@example.test", Pass220, false);
            samRing = Pgp.Generate("Sam Lee", "sam@example.org", "sam's own passphrase", false);
            kimRing = Pgp.Generate("Kim Park", "kim@example.net", "kim pass 123", false);
        }
        static byte[] Raw220(MimeMessage m) { using (var ms = new MemoryStream()) { m.WriteTo(ms); return ms.ToArray(); } }
        static MimeMessage Msg220(string from, string to, string subject, MimeEntity body)
        {
            var m = new MimeMessage(); m.From.Add(new MailboxAddress("", from)); m.To.Add(new MailboxAddress("", to)); m.Subject = subject; m.Date = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero); m.MessageId = Guid.NewGuid().ToString("N") + "@example.test"; m.Body = body; return m;
        }

        // ---------------- making, storing, locking keys; import and export
        static void KeyTests220()
        {
            var p = PgpLab("keys"); Rings220();
            var pub = alexRing.GetPublicKey();
            Ok(pub.Algorithm == PublicKeyAlgorithmTag.EdDsa_Legacy && pub.IsMasterKey && Pgp.Emails(pub).SequenceEqual(new[] { "alex@example.test" }) && Pgp.NameOf(pub) == "Alex Rivera", "2.2 keys: Curve25519 - an Ed25519 primary key for Alex Rivera <alex@example.test>");
            var enc = Pgp.EncryptionKey(Pgp.PublicRing(alexRing));
            Ok(enc != null && !enc.IsMasterKey && enc.Algorithm == PublicKeyAlgorithmTag.ECDH, "2.2 keys: ...with an X25519 (ECDH) subkey for encryption");
            Eq(40, Pgp.Fp(pub).Length, "2.2 keys: a v4 fingerprint (40 hex digits)");
            var sw = Stopwatch.StartNew(); var rsa = Pgp.Generate("Alex Rivera", "alex.rsa@example.test", Pass220, true); sw.Stop();
            Ok(rsa.GetPublicKey().Algorithm == PublicKeyAlgorithmTag.RsaGeneral && rsa.GetPublicKey().BitStrength == 4096 && Pgp.EncryptionKey(Pgp.PublicRing(rsa)) != null && !Pgp.EncryptionKey(Pgp.PublicRing(rsa)).IsMasterKey, "2.2 keys: RSA 4096 (primary and encryption subkey) in " + sw.Elapsed.TotalSeconds.ToString("0.0") + " s (" + rsa.GetPublicKey().Algorithm + " " + rsa.GetPublicKey().BitStrength + ", enc " + (Pgp.EncryptionKey(Pgp.PublicRing(rsa)) == null ? "none" : Pgp.EncryptionKey(Pgp.PublicRing(rsa)).IsMasterKey ? "master" : "sub") + ")");
            // kept on disk: DPAPI around the armored ring, the ring itself still passphrase-protected
            var k = PgpStore.Add(alexRing); var k2 = PgpStore.Add(rsa);
            var file = PgpStore.FilePath; var bytes = File.ReadAllBytes(file); var asText = Encoding.ASCII.GetString(bytes);
            Ok(File.Exists(file) && !asText.Contains("BEGIN PGP") && !asText.Contains("alex@example.test") && !asText.Contains("Secret"), "2.2 keys: pgp-keys.dat isn't readable as a key (DPAPI) - no armor, no address, no field names");
            var secrets = new List<PgpSecretKeyRing>(); Pgp.ReadKeys(bytes, secrets, null); Ok(secrets.Count == 0, "2.2 keys: ...and no OpenPGP parser finds a key in it");
            var inner = Encoding.UTF8.GetString(ProtectedData.Unprotect(bytes, Encoding.UTF8.GetBytes("HallowEmail.pgp.v1"), DataProtectionScope.CurrentUser));
            var bag = Json.Read<MyPgpBag>(Encoding.UTF8.GetBytes(inner)); var ring = Pgp.SecretRing(bag.Keys.First(x => x.Fp == k.Fp));
            bool locked = true; foreach (var o in ring.GetSecretKeys()) { var sk = (PgpSecretKey)o; if (sk.S2kUsage == 0 || sk.KeyEncryptionAlgorithm == SymmetricKeyAlgorithmTag.Null) locked = false; try { sk.ExtractPrivateKeyUtf8("wrong".ToCharArray()); locked = false; } catch (PgpException) { } }
            Ok(locked, "2.2 keys: even opened with DPAPI, every secret key is still encrypted by the passphrase (AES-256 S2K) - a wrong passphrase gets nothing");
            Ok(bag.Keys.First(x => x.Fp == k.Fp).Secret.Contains("PRIVATE KEY BLOCK") && ring.GetSecretKey().KeyEncryptionAlgorithm == SymmetricKeyAlgorithmTag.Aes256, "2.2 keys: the ring inside is an AES-256-protected secret key block");
            PgpStore.Reset(); Ok(PgpStore.All().Count == 2 && PgpStore.For("ALEX@example.test").Fp == k.Fp && PgpStore.For("alex.rsa@example.test").Fp == k2.Fp, "2.2 keys: read back after a restart, found by address (any case)");
            // locking
            Ok(!Pgp.IsUnlocked(k) && Pgp.SignerFor(k) == null, "2.2 keys: locked after a restart");
            Ok(!Pgp.Unlock(k, "not it"), "2.2 keys: a wrong passphrase doesn't unlock");
            Ok(Pgp.Unlock(k, Pass220) && Pgp.IsUnlocked(k) && Pgp.SignerFor(k) != null, "2.2 keys: the right passphrase unlocks");
            var now = DateTime.UtcNow; Pgp.Clock = () => now.AddMinutes(16);
            Ok(!Pgp.IsUnlocked(k), "2.2 keys: forgotten after 15 minutes (the default)");
            Pgp.Clock = () => now; Pgp.S.PgpRememberMinutes = 60; Pgp.Unlock(k, Pass220); Pgp.Clock = () => now.AddMinutes(30); Ok(Pgp.IsUnlocked(k), "2.2 keys: ...or kept for an hour when you choose 60 minutes");
            Pgp.Forget(); Ok(!Pgp.IsUnlocked(k), "2.2 keys: Forget (the lock screen) locks it at once");
            Pgp.Clock = () => DateTime.UtcNow;
            // export / import (armored)
            var pubArm = Pgp.PublicArmor(k);
            Ok(pubArm.Contains("-----BEGIN PGP PUBLIC KEY BLOCK-----") && !pubArm.Contains("PRIVATE") && !pubArm.Contains("Version:"), "2.2 export: the public key is an armored public key block (no secret part, no version header)");
            var pr = Pgp.PublicRings(Encoding.ASCII.GetBytes(pubArm)); Ok(pr.Count == 1 && Pgp.Fp(pr[0].GetPublicKey()) == k.Fp, "2.2 export: ...that reads back to the same fingerprint");
            var outDir = Fresh("pgp-export"); Directory.CreateDirectory(outDir); PgpUi.AutoSaveTo = n => Path.Combine(outDir, n);
            var r1 = PgpUi.ExportPublic(null, k); var r2 = PgpUi.ExportSecret(null, k);
            var files = Directory.GetFiles(outDir).Select(Path.GetFileName).ToList();
            Ok(r1 != null && r2 != null && files.Count == 2 && files.Any(f => f.EndsWith("_SECRET.asc")) && File.ReadAllText(Directory.GetFiles(outDir).First(f => f.EndsWith("_SECRET.asc"))).Contains("PRIVATE KEY BLOCK"), "2.2 export: Export public key / Export secret key (after its warning) write .asc files");
            // import both into a fresh PC: the secret key is still locked by its passphrase there
            var p2 = PgpLab("import"); var c2 = new Controller(true, true, p2, new MailStore(Path.Combine(Out, "unused220")) { Memory = true });
            var both = Encoding.ASCII.GetBytes(File.ReadAllText(Directory.GetFiles(outDir).First(f => f.EndsWith("_SECRET.asc"))) + "\n" + Pgp.Armor(Pgp.PublicRing(samRing).GetEncoded()));
            var said = PgpUi.ImportBytes(c2, null, both);
            Ok(said.Contains("your key for alex@example.test") && said.Contains("sam@example.org") && PgpStore.For("alex@example.test") != null && PgpPeers.Find(p2, "sam@example.org") != null, "2.2 import: one file with a secret key and someone's public key - both kept (" + said + ")");
            Ok(!Pgp.IsUnlocked(PgpStore.For("alex@example.test")) && Pgp.Unlock(PgpStore.For("alex@example.test"), Pass220), "2.2 import: the imported secret key opens with its own passphrase");
            Ok(PgpUi.ImportBytes(c2, null, Encoding.ASCII.GetBytes("hello")) == "That file has no PGP keys in it.", "2.2 import: a file without keys says so");
            PgpStore.Remove(PgpStore.For("alex@example.test").Fp); Ok(PgpStore.For("alex@example.test") == null, "2.2 keys: Delete removes it");
        }

        // ---------------- PGP/MIME: encrypt + sign with an attachment, sign only, a changed email, wrong / no key, locked
        static void MimeTests220()
        {
            var p = PgpLab("mime"); Rings220(); var S = Pgp.S;
            var alex = PgpStore.Add(alexRing); Ok(PgpPeers.Offer(p, "sam@example.org", Pgp.Armor(Pgp.PublicRing(samRing).GetEncoded()), "import") == "added", "2.2 mime: Sam's public key added");
            var att = new byte[3000]; new Random(7).NextBytes(att);
            Func<MimeEntity> body = () => { var mixed = new Multipart("mixed"); mixed.Add(new TextPart("plain") { Text = "The door code is 4711.\nSee you Saturday." }); mixed.Add(new MimePart("application", "octet-stream") { Content = new MimeContent(new MemoryStream(att)), ContentDisposition = new ContentDisposition(ContentDisposition.Attachment), ContentTransferEncoding = ContentEncoding.Base64, FileName = "map-route.gpx" }); return mixed; };
            // encrypting needs the key unlocked only to sign; encrypt + sign asks for the passphrase
            var asked = 0; PgpUi.AutoPass = (k, why) => { asked++; return Pass220; };
            var m = Msg220("alex@example.test", "sam@example.org", "Cabin", body());
            var err = Pgp.Apply(p, S, m, true, true, false, k => PgpUi.AskPass(null, k, "to sign this email"));
            Eq<string>(null, err, "2.2 mime: Encrypt (PGP) + Sign (PGP) - sent");
            Ok(asked == 1, "2.2 mime: ...after asking for the passphrase once");
            var raw = Raw220(m); var rawText = Encoding.ASCII.GetString(raw);
            var mp = m.Body as Multipart;
            Ok(mp != null && mp.ContentType.MimeType == "multipart/encrypted" && mp.ContentType.Parameters["protocol"] == "application/pgp-encrypted" && mp.Count == 2 && mp[0].ContentType.MimeType == "application/pgp-encrypted" && mp[1].ContentType.MimeType == "application/octet-stream", "2.2 mime: RFC 3156 multipart/encrypted (application/pgp-encrypted + application/octet-stream)");
            Ok(rawText.Contains("Version: 1") && rawText.Contains("-----BEGIN PGP MESSAGE-----") && !rawText.Contains("4711") && !rawText.Contains("map-route.gpx") && rawText.Contains("Subject: ...") && !rawText.Contains("Cabin"), "2.2 mime: the text and the attachment (even its name) are encrypted - and since 2.3 the subject (\"...\" outside)");
            Ok(rawText.Contains("Autocrypt: addr=alex@example.test; keydata="), "2.2 mime: the Autocrypt header carries Alex's key");
            // Sam reads it: only Sam's key on that PC (and Alex's public key, to check the signature)
            var pSam = PgpLab("mime-sam"); var sam = PgpStore.Add(samRing); PgpPeers.Offer(pSam, "alex@example.test", Pgp.Armor(Pgp.PublicRing(alexRing).GetEncoded()), "import");
            var v = Parse.Body(raw);
            Ok(v.Pgp != null && v.Pgp.Encrypted && !v.Pgp.Decrypted && v.Pgp.Locked && v.Pgp.LockedFp == sam.Fp && v.Text.Contains("Unlock your key"), "2.2 mime: Sam's key is locked - \"Unlock your key to read this\", nothing shown");
            Ok(PgpUi.Headline(v.Pgp, "alex@example.test").Contains("unlock your key") && PgpUi.Tone(v.Pgp, "alex@example.test") == "Amber", "2.2 mime: ...the card says so (amber)");
            Pgp.Unlock(sam, "sam's own passphrase"); v = Parse.Body(raw);
            Ok(v.Pgp.Encrypted && v.Pgp.Decrypted && v.Text.Contains("The door code is 4711."), "2.2 mime: unlocked - decrypted, the text is there");
            Ok(v.Attachments.Count == 1 && v.Attachments[0].Name == "map-route.gpx" && v.Attachments[0].Data.SequenceEqual(att), "2.2 mime: ...and the attachment, byte for byte");
            Ok(v.Pgp.Signed && v.Pgp.Known && v.Pgp.Valid && v.Pgp.SignerEmail == "alex@example.test" && v.Pgp.SignerName == "Alex Rivera" && v.Pgp.SignerFp == alex.Fp, "2.2 mime: signed inside the encryption - by Alex Rivera <alex@example.test>, checked");
            Ok(PgpUi.Headline(v.Pgp, "alex@example.test") == "Encrypted with PGP  |  Signed by Alex Rivera <alex@example.test>" && PgpUi.Lines(v.Pgp, "alex@example.test")[0].StartsWith("Signed by Alex Rivera <alex@example.test> - key " + Pgp.Short(alex.Fp)) && PgpUi.Tone(v.Pgp, "alex@example.test") == "Green", "2.2 mime: \"Encrypted with PGP\", \"Signed by Alex Rivera <alex@example.test> - key " + Pgp.Short(alex.Fp) + "\" (green)");
            // Alex can read the Sent copy (it's encrypted to Alex too)
            PgpLab("mime-alex2"); var alex2 = PgpStore.Add(alexRing); Pgp.Unlock(alex2, Pass220);
            Ok(Parse.Body(raw).Text.Contains("4711"), "2.2 mime: Alex can open the Sent copy (encrypted to the sender too)");
            // Kim has neither key: no key
            PgpLab("mime-kim"); PgpStore.Add(kimRing); Pgp.Unlock(PgpStore.For("kim@example.net"), "kim pass 123");
            v = Parse.Body(raw); Ok(v.Pgp.Encrypted && v.Pgp.NoKey && !v.Pgp.Decrypted && !v.Text.Contains("4711") && PgpUi.Headline(v.Pgp, "alex@example.test").Contains("can't be opened here"), "2.2 mime: someone else's key - \"can't be opened here\", nothing shown");
            // sign only (multipart/signed), then the same email changed after signing
            p = PgpLab("mime-sign"); alex = PgpStore.Add(alexRing); Pgp.Unlock(alex, Pass220);
            var ms2 = Msg220("alex@example.test", "sam@example.org", "Invoice", new TextPart("plain") { Text = "Please pay the invoice to the account below.\n\nAlex" });
            Eq<string>(null, Pgp.Apply(p, S, ms2, true, false, false, null), "2.2 mime: Sign (PGP) only - sent");
            var smp = ms2.Body as Multipart;
            Ok(smp != null && smp.ContentType.MimeType == "multipart/signed" && smp.ContentType.Parameters["protocol"] == "application/pgp-signature" && smp.ContentType.Parameters["micalg"] == "pgp-sha256" && smp[1].ContentType.MimeType == "application/pgp-signature", "2.2 mime: RFC 3156 multipart/signed (application/pgp-signature, micalg=pgp-sha256)");
            var raw2 = Raw220(ms2); PgpLab("mime-sign-read"); var pr = Pgp.Book; PgpPeers.Offer(pr, "alex@example.test", Pgp.Armor(Pgp.PublicRing(alexRing).GetEncoded()), "import");
            v = Parse.Body(raw2); Ok(v.Pgp != null && v.Pgp.Signed && v.Pgp.Valid && !v.Pgp.Encrypted && v.Text.Contains("Please pay the invoice"), "2.2 mime: the signature checks with Alex's public key");
            var bent = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(raw2).Replace("to the account below", "to my NEW account below"));
            v = Parse.Body(bent);
            Ok(v.Pgp.Signed && v.Pgp.Known && !v.Pgp.Valid && PgpUi.Tone(v.Pgp, "alex@example.test") == "Red" && PgpUi.Headline(v.Pgp, "alex@example.test").Contains("Signature doesn't match") && PgpUi.Lines(v.Pgp, "alex@example.test").Any(l => l.StartsWith("Signature doesn't match - the email was changed after it was signed")), "2.2 mime: changed after signing - \"Signature doesn't match - the email was changed after it was signed\" (red)");
            // signed with a key you don't have
            PgpLab("mime-unknown"); v = Parse.Body(raw2);
            Ok(v.Pgp.Signed && !v.Pgp.Known && !v.Pgp.Valid && v.Pgp.SignerKeyId != 0 && PgpUi.Headline(v.Pgp, "alex@example.test") == "Signed with a key you don't have" && PgpUi.Tone(v.Pgp, "alex@example.test") == "Amber", "2.2 mime: a key you don't have - \"Signed with a key you don't have\" (amber, not red)");
            Ok(v.PgpOffers.Count == 1 && v.PgpOffers[0].Email == "alex@example.test" && v.PgpOffers[0].Source == "autocrypt" && !v.PgpOffers[0].Changed && PgpPeers.Find(Pgp.Book, "alex@example.test") == null, "2.2 mime: ...its Autocrypt key is offered (Add key) - not added by itself");
            // Attach my key
            p = PgpLab("mime-attach"); alex = PgpStore.Add(alexRing);
            var ms3 = Msg220("alex@example.test", "sam@example.org", "My key", new TextPart("plain") { Text = "Here's my key." });
            S.PgpAutocrypt = false; Eq<string>(null, Pgp.Apply(p, S, ms3, false, false, true, null), "2.2 mime: Attach my key - no passphrase needed");
            var am = ms3.Body as Multipart; Ok(am != null && am.Count == 2 && am[1].ContentType.MimeType == "application/pgp-keys" && ((MimePart)am[1]).FileName == "OpenPGP_0x" + alex.Fp.Substring(24) + ".asc", "2.2 mime: ...attached as application/pgp-keys (OpenPGP_0x<key id>.asc)");
            PgpLab("mime-attach-read"); v = Parse.Body(Raw220(ms3)); Ok(v.PgpOffers.Any(o => o.Source == "attached" && o.Email == "alex@example.test"), "2.2 mime: the attached key is offered with Add key"); S.PgpAutocrypt = true;
            // missing keys and the "not both" rule
            p = PgpLab("mime-missing"); PgpStore.Add(alexRing);
            var ms4 = Msg220("alex@example.test", "sam@example.org", "Hi", new TextPart("plain") { Text = "x" }); ms4.Cc.Add(new MailboxAddress("", "kim@example.net"));
            var e4 = Pgp.Apply(p, S, ms4, false, true, false, null);
            Ok(e4 != null && e4.StartsWith("Can't encrypt to sam@example.org, kim@example.net yet") && ms4.Body is TextPart, "2.2 mime: Encrypt (PGP) without their keys says who's missing, and sends nothing (" + e4 + ")");
            var ms5 = Msg220("nobody@example.test", "sam@example.org", "Hi", new TextPart("plain") { Text = "x" });
            Ok(Pgp.Apply(p, S, ms5, true, false, false, null).StartsWith("Make or import a PGP key for nobody@example.test"), "2.2 mime: no key for the From address - says to make one");
            Ok(Pgp.Apply(p, S, ms5, false, false, false, null) == null && !ms5.Headers.Contains("Autocrypt"), "2.2 mime: nothing asked, no key - the email is untouched");
            S.PgpAutocrypt = false; var ms6 = Msg220("alex@example.test", "sam@example.org", "Hi", new TextPart("plain") { Text = "x" }); Pgp.Apply(p, S, ms6, false, false, false, null);
            Ok(!ms6.Headers.Contains("Autocrypt"), "2.2 mime: Autocrypt off - no header"); S.PgpAutocrypt = true;
            PgpUi.AutoPass = (k, why) => null; var ms7 = Msg220("alex@example.test", "sam@example.org", "Hi", new TextPart("plain") { Text = "x" });
            Ok(Pgp.Apply(p, S, ms7, true, false, false, k => PgpUi.AskPass(null, k, "to sign")).StartsWith("Unlock your PGP key to sign"), "2.2 mime: passphrase prompt cancelled - not sent, says why");
        }

        // ---------------- inline PGP (-----BEGIN PGP MESSAGE-----) and cleartext signatures
        static void InlineTests220()
        {
            var p = PgpLab("inline"); Rings220(); var sam = PgpStore.Add(samRing); Pgp.Unlock(sam, "sam's own passphrase");
            PgpPeers.Offer(p, "alex@example.test", Pgp.Armor(Pgp.PublicRing(alexRing).GetEncoded()), "import");
            // Alex (another PGP app) writes inline PGP to Sam, signed
            var alexKeyHere = new MyPgpKey { Secret = Pgp.Armor(alexRing.GetEncoded()) }; Pgp.Unlock(alexKeyHere, Pass220); var signer = Pgp.SignerFor(alexKeyHere);
            var armored = Encoding.ASCII.GetString(Pgp.Seal(Encoding.UTF8.GetBytes("Inline secret: the boat leaves at 7 - café"), new List<PgpPublicKey> { Pgp.EncryptionKey(Pgp.PublicRing(samRing)) }, signer));
            Pgp.Lock(alexKeyHere);
            var m = Msg220("alex@example.test", "sam@example.org", "Boat", new TextPart("plain") { Text = "Hi Sam,\n\n" + armored + "\n" });
            var v = Parse.Body(Raw220(m));
            Ok(v.Pgp != null && v.Pgp.Inline && v.Pgp.Encrypted && v.Pgp.Decrypted && v.Text.Contains("Inline secret: the boat leaves at 7 - café") && v.Text.StartsWith("Hi Sam,") && !v.Text.Contains("BEGIN PGP"), "2.2 inline: -----BEGIN PGP MESSAGE----- decrypted in place (UTF-8 kept)");
            Ok(v.Pgp.Signed && v.Pgp.Valid && v.Pgp.SignerEmail == "alex@example.test", "2.2 inline: ...and its signature checked");
            // cleartext-signed
            Pgp.Unlock(alexKeyHere, Pass220); var clear = Pgp.ClearSign("Meet at the lake.\n-- \nAlex  \nFrom the trail club", Pgp.SignerFor(alexKeyHere));
            Ok(clear.Contains("-----BEGIN PGP SIGNED MESSAGE-----") && clear.Contains("- -- ") && clear.Contains("- From the trail club"), "2.2 inline: a cleartext signature, dash-escaped like GnuPG");
            v = Parse.Body(Raw220(Msg220("alex@example.test", "sam@example.org", "Lake", new TextPart("plain") { Text = clear })));
            Ok(v.Pgp != null && v.Pgp.Inline && v.Pgp.Signed && v.Pgp.Valid && !v.Pgp.Encrypted && v.Text.Contains("Meet at the lake.") && v.Text.Contains("\nFrom the trail club") && !v.Text.Contains("BEGIN PGP"), "2.2 inline: cleartext-signed mail verifies, shown without the armor");
            v = Parse.Body(Raw220(Msg220("alex@example.test", "sam@example.org", "Lake", new TextPart("plain") { Text = clear.Replace("lake", "LAKE") })));
            Ok(v.Pgp.Signed && v.Pgp.Known && !v.Pgp.Valid && PgpUi.Tone(v.Pgp, "alex@example.test") == "Red", "2.2 inline: a changed cleartext-signed text doesn't verify (red)");
            // garbage in the armor
            v = Parse.Body(Raw220(Msg220("x@example.test", "sam@example.org", "Junk", new TextPart("plain") { Text = "-----BEGIN PGP MESSAGE-----\n\nbm90IGEgbWVzc2FnZQ==\n-----END PGP MESSAGE-----\n" })));
            Ok(v.Pgp != null && v.Pgp.Damaged && !v.Pgp.Decrypted && PgpUi.Tone(v.Pgp, "x@example.test") == "Red", "2.2 inline: a broken PGP message is red, never a crash");
        }

        // ---------------- other people's keys: a changed key is a warning, not a silent swap
        static void PeerTests220()
        {
            var p = PgpLab("peers"); Rings220(); PgpStore.Add(alexRing);
            var sam1 = Pgp.Armor(Pgp.PublicRing(samRing).GetEncoded()); var sam2Ring = Pgp.Generate("Sam Lee", "sam@example.org", "another", false); var sam2 = Pgp.Armor(Pgp.PublicRing(sam2Ring).GetEncoded());
            Eq("added", PgpPeers.Offer(p, "sam@example.org", sam1, "autocrypt"), "2.2 peers: Sam's first key - added");
            Eq("same", PgpPeers.Offer(p, "SAM@example.org", sam1, "wkd"), "2.2 peers: the same key again - nothing changes");
            Eq("changed", PgpPeers.Offer(p, "sam@example.org", sam2, "autocrypt"), "2.2 peers: a different key for Sam - \"changed\"");
            var x = PgpPeers.Find(p, "sam@example.org");
            Ok(x.Fp == Pgp.Fp(samRing.GetPublicKey()) && x.NewFp == Pgp.Fp(sam2Ring.GetPublicKey()) && Pgp.KeyFor(p, "sam@example.org").KeyId == Pgp.EncryptionKey(Pgp.PublicRing(samRing)).KeyId, "2.2 peers: ...the old key stays in use, the new one waits");
            var m = Msg220("alex@example.test", "sam@example.org", "Hi", new TextPart("plain") { Text = "x" });
            var e = Pgp.Apply(p, Pgp.S, m, false, true, false, null);
            Ok(e != null && e.Contains("The PGP key for sam@example.org changed") && m.Body is TextPart, "2.2 peers: encrypting to Sam stops and says the key changed (" + e + ")");
            // the reader offers the new one as "changed"
            var mm = Msg220("sam@example.org", "alex@example.test", "New key", new TextPart("plain") { Text = "hi" }); mm.Headers.Add(Autocrypt.Header("sam@example.org", Pgp.PublicRing(Pgp.Generate("Sam Lee", "sam@example.org", "third", false))));
            var v = Parse.Body(Raw220(mm)); Ok(v.PgpOffers.Count == 1 && v.PgpOffers[0].Changed, "2.2 peers: an email with yet another key for Sam - offered as a changed key");
            PgpPeers.KeepOld(p, "sam@example.org"); Ok(PgpPeers.Find(p, "sam@example.org").NewKey == null && PgpPeers.Find(p, "sam@example.org").Fp == Pgp.Fp(samRing.GetPublicKey()), "2.2 peers: Keep the old one");
            PgpPeers.Offer(p, "sam@example.org", sam2, "autocrypt"); PgpPeers.UseNew(p, "sam@example.org");
            Ok(PgpPeers.Find(p, "sam@example.org").Fp == Pgp.Fp(sam2Ring.GetPublicKey()) && PgpPeers.Find(p, "sam@example.org").NewKey == null, "2.2 peers: Use the new key");
            Ok(PgpPeers.Offer(p, "sam@example.org", "not a key", "import") == "That isn't a PGP public key.", "2.2 peers: rubbish isn't a key");
            PgpPeers.Remove(p, "sam@example.org"); Ok(PgpPeers.Find(p, "sam@example.org") == null, "2.2 peers: Remove");
            // in the profile file, not in Sync
            Ok(SyncTypes.All.Count(t => t.Name.IndexOf("pgp", StringComparison.OrdinalIgnoreCase) >= 0) == 1 && SyncTypes.Find("pgpkey") != null, "2.2 peers: one PGP record type in Hallow Email Sync - 2.3's public keys (your secret keys stay on this PC)");
        }

        // ---------------- WKD: z-base-32 of SHA-1 of the lower-cased local part; advanced then direct; only the recipient's domain
        static void WkdTests220()
        {
            PgpLab("wkd"); Rings220();
            Eq("iy9q119eutrkn8s1mk4r39qejnbu3n5q", Wkd.Hash("Joe.Doe"), "2.2 wkd: the draft's example - Joe.Doe hashes to iy9q119eutrkn8s1mk4r39qejnbu3n5q");
            Eq("ybndrfg8ejkmcpqxot1uwisza345h769".Length, 32, "2.2 wkd: z-base-32 alphabet");
            Eq("yy", Wkd.ZBase32(new byte[] { 0 }), "2.2 wkd: z-base-32 of one zero byte");
            var u = Wkd.Urls("Joe.Doe@Example.ORG");
            Eq("https://openpgpkey.example.org/.well-known/openpgpkey/example.org/hu/iy9q119eutrkn8s1mk4r39qejnbu3n5q?l=Joe.Doe", u[0], "2.2 wkd: the advanced URL");
            Eq("https://example.org/.well-known/openpgpkey/hu/iy9q119eutrkn8s1mk4r39qejnbu3n5q?l=Joe.Doe", u[1], "2.2 wkd: the direct URL");
            Ok(Wkd.Urls("not-an-address").Length == 0, "2.2 wkd: no URL for something that isn't an address");
            var asked = new List<string>(); var samBin = Pgp.PublicRing(samRing).GetEncoded();
            Wkd.Http = url => { asked.Add(url); return url.StartsWith("https://example.org/") ? samBin : null; };
            var r = Wkd.Lookup("sam@example.org");
            Ok(r != null && Pgp.Fp(r.GetPublicKey()) == Pgp.Fp(samRing.GetPublicKey()), "2.2 wkd: the advanced address has nothing, the direct one has Sam's key (binary) - found");
            Ok(asked.Count == 2 && asked.All(x => new Uri(x).Host == "openpgpkey.example.org" || new Uri(x).Host == "example.org") && asked[0].Contains("openpgpkey."), "2.2 wkd: only Sam's own mail domain was asked, advanced first");
            asked.Clear(); var armored = Encoding.ASCII.GetBytes(Pgp.Armor(samBin)); Wkd.Http = url => { asked.Add(url); return armored; };
            Ok(Wkd.Lookup("sam@example.org") != null && asked.Count == 1, "2.2 wkd: an armored answer from the advanced address - found, the direct one not asked");
            Wkd.Http = url => samBin; Ok(Wkd.Lookup("kim@example.org") == null, "2.2 wkd: a key whose user id is someone else's address is refused");
            Wkd.Http = url => Encoding.ASCII.GetBytes("<html>404</html>"); Ok(Wkd.Lookup("sam@example.org") == null, "2.2 wkd: a web page instead of a key - nothing");
            Wkd.Http = url => { throw new WebException("offline"); }; Ok(Wkd.Lookup("sam@example.org") == null, "2.2 wkd: offline - nothing, no crash");
            // the real one never runs in tests
            Wkd.Http = u2 => { throw new InvalidOperationException(); };
            var keep = Wkd.Http; Ok(typeof(Wkd).GetMethod("Get", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, new object[] { "https://example.org/x" }) == null, "2.2 wkd: the real web request refuses to run in the tests");
        }

        // ---------------- Autocrypt
        static void AutocryptTests220()
        {
            PgpLab("autocrypt"); Rings220(); var ring = Pgp.PublicRing(alexRing);
            var h = Autocrypt.Header("alex@example.test", ring);
            var m = Msg220("alex@example.test", "sam@example.org", "Hi", new TextPart("plain") { Text = "x" }); m.Headers.Add(h);
            var raw = Encoding.ASCII.GetString(Raw220(m)); var line = raw.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            Ok(raw.Contains("Autocrypt: addr=alex@example.test; keydata=") && line.All(l => l.Length <= 78), "2.2 autocrypt: the header (folded, every line within 78 characters)");
            MimeMessage back; using (var ms = new MemoryStream(Encoding.ASCII.GetBytes(raw))) back = MimeMessage.Load(ms);
            var parsed = Autocrypt.Parse(back.Headers["Autocrypt"]);
            Ok(parsed != null && parsed.Item1 == "alex@example.test" && parsed.Item2.SequenceEqual(ring.GetEncoded()), "2.2 autocrypt: reads back - the address and the key, byte for byte");
            Ok(Autocrypt.Parse("addr=a@example.test; prefer-encrypt=mutual; _future=1; keydata=" + Convert.ToBase64String(ring.GetEncoded())) != null, "2.2 autocrypt: prefer-encrypt and _underscore attributes are fine");
            Ok(Autocrypt.Parse("addr=a@example.test; colour=blue; keydata=" + Convert.ToBase64String(ring.GetEncoded())) == null, "2.2 autocrypt: an unknown attribute makes it invalid (as the spec says)");
            Ok(Autocrypt.Parse("addr=a@example.test") == null, "2.2 autocrypt: no keydata - invalid");
            // only the From address's header counts
            var m2 = Msg220("mallory@example.test", "sam@example.org", "Hi", new TextPart("plain") { Text = "x" }); m2.Headers.Add(Autocrypt.Header("alex@example.test", ring));
            Ok(Parse.Body(Raw220(m2)).PgpOffers.Count == 0, "2.2 autocrypt: a header for an address that isn't the sender's is ignored");
        }

        // ---------------- interop: RFC 9580's sample version 4 Ed25519Legacy key and signature (Appendix A.1, A.2), made by another
        // implementation and published as test vectors - pasted here as text
        const string Rfc9580Key = "-----BEGIN PGP PUBLIC KEY BLOCK-----\n\nxjMEU/NfCxYJKwYBBAHaRw8BAQdAPwmJlL3ZFu1AUxl5NOSofIBzOhKA1i+AEJku\nQ+47JAY=\n-----END PGP PUBLIC KEY BLOCK-----\n";
        const string Rfc9580Sig = "-----BEGIN PGP SIGNATURE-----\n\niF4EABYIAAYFAlX5X5UACgkQjP3hIZeWWpr2IgD/VvkMypjiECY3vZg/2xbBMd/S\nftgr9N3lYG4NdWrtM2YBANCcT6EVJ/A44PV/IgHYLy6iyQMyZfps60iehUuuYbQE\n-----END PGP SIGNATURE-----\n";
        static void VectorTests220()
        {
            var p = PgpLab("rfc9580");
            var rings = Pgp.PublicRings(Encoding.ASCII.GetBytes(Rfc9580Key));
            Ok(rings.Count == 1, "2.2 interop: RFC 9580 A.1's sample key reads");
            var key = rings[0].GetPublicKey();
            Eq("C959BDBAFA32A2F89A153B678CFDE12197965A9A", Pgp.Fp(key), "2.2 interop: ...its fingerprint is the RFC's C959 BDBA FA32 A2F8 9A15  3B67 8CFD E121 9796 5A9A");
            Ok(key.Algorithm == PublicKeyAlgorithmTag.EdDsa_Legacy && key.CreationTime == new DateTime(2014, 8, 19, 14, 28, 27, DateTimeKind.Utc), "2.2 interop: ...Ed25519Legacy, made 2014-08-19 14:28:27");
            // the key has no user id, so it goes straight into the profile the way a stored key would be kept
            lock (p) p.PgpPeers.Add(new PgpPeer { Email = "rfc9580@example.test", Fp = Pgp.Fp(key), Key = Rfc9580Key, Source = "import" });
            var s = Pgp.VerifyDetached(Encoding.ASCII.GetBytes("OpenPGP"), Encoding.ASCII.GetBytes(Rfc9580Sig));
            Ok(s.Known && s.Valid && s.KeyId == unchecked((long)0x8CFDE12197965A9AUL) && s.Fp == "C959BDBAFA32A2F89A153B678CFDE12197965A9A", "2.2 interop: RFC 9580 A.2's signature over \"OpenPGP\" verifies with that key (key id 8CFD E121 9796 5A9A)");
            var bad = Pgp.VerifyDetached(Encoding.ASCII.GetBytes("OpenPGQ"), Encoding.ASCII.GetBytes(Rfc9580Sig));
            Ok(bad.Known && !bad.Valid, "2.2 interop: ...and not over any other text");
            // a PGP/MIME email signed by that signature can't be faked by changing the data
            var none = PgpLab("rfc9580-none"); var s2 = Pgp.VerifyDetached(Encoding.ASCII.GetBytes("OpenPGP"), Encoding.ASCII.GetBytes(Rfc9580Sig));
            Ok(!s2.Known && !s2.Valid && s2.KeyId == unchecked((long)0x8CFDE12197965A9AUL), "2.2 interop: without the key it's \"a key you don't have\" (with the right key id)");
        }

        // ---------------- Proton Mail Bridge
        static X509Certificate2 Cert220(string cn)
        {
            using (var rsa = RSA.Create())
            {
                rsa.KeySize = 2048;
                var req = new CertificateRequest("CN=" + cn, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using (var c = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(1))) return new X509Certificate2(c.RawData);
            }
        }
        static void BridgeTests220()
        {
            var pr = ProtonBridge.Preset;
            Ok(Preset.All.Contains(pr) && Preset.Get("proton") == pr && pr.Name == "Proton Mail (via Bridge)", "2.2 bridge: \"Proton Mail (via Bridge)\" is an Add account choice");
            Ok(pr.Imap == "127.0.0.1" && pr.ImapPort == 1143 && pr.ImapSec == "starttls" && pr.Smtp == "127.0.0.1" && pr.SmtpPort == 1025 && pr.SmtpSec == "starttls", "2.2 bridge: IMAP 127.0.0.1:1143 STARTTLS, SMTP 127.0.0.1:1025 STARTTLS");
            Ok(pr.Help.Contains("Bridge password") && pr.Help.Contains("not your Proton password") && pr.Help.Contains("IMAP/SMTP") && pr.Help.Contains("decrypts it"), "2.2 bridge: the form says to use the Bridge password (not the Proton one), where Bridge shows it, and that Bridge decrypts on this PC");
            var p = new Profile(); p.Fix(); ProtonBridge.Book = p;
            var a = new Account { Id = "pb", Email = "alex@proton.me", Preset = "proton", ImapHost = "127.0.0.1", ImapPort = 1143, ImapSecurity = "starttls", SmtpHost = "127.0.0.1", SmtpPort = 1025, SmtpSecurity = "starttls", SendAs = new List<string>() };
            p.Accounts.Add(a);
            var cert1 = Cert220("127.0.0.1"); var cert2 = Cert220("127.0.0.1");
            var asks = new List<Tuple<string, bool>>(); bool answer = true;
            ProtonBridge.Ask = (acc, fp, changed) => { asks.Add(Tuple.Create(fp, changed)); return answer; };
            var bad = SslPolicyErrors.RemoteCertificateChainErrors;
            Ok(ProtonBridge.Check(a, "127.0.0.1", cert1, bad) && asks.Count == 1 && !asks[0].Item2 && asks[0].Item1 == ProtonBridge.Sha256(cert1) && a.BridgeCert == ProtonBridge.Sha256(cert1), "2.2 bridge: first connect - asks once with the SHA-256 fingerprint, you say yes, it's pinned");
            Ok(Regex220(a.BridgeCert), "2.2 bridge: the pin is a SHA-256 fingerprint (32 bytes, colon separated)");
            Ok(ProtonBridge.Check(a, "127.0.0.1", cert1, bad) && asks.Count == 1, "2.2 bridge: the pinned certificate is accepted without asking");
            answer = false;
            Ok(!ProtonBridge.Check(a, "localhost", cert2, bad) && asks.Count == 2 && asks[1].Item2 && a.BridgeCert == ProtonBridge.Sha256(cert1), "2.2 bridge: a different certificate (Bridge reinstalled) asks again, as changed - no keeps the old pin and doesn't connect");
            Ok(!ProtonBridge.Check(a, "::1", cert2, bad) && asks.Count == 2, "2.2 bridge: ...and isn't asked about again in this run");
            ProtonBridge.ForgetDeclined(); answer = true;
            Ok(ProtonBridge.Check(a, "[::1]", cert2, bad) && a.BridgeCert == ProtonBridge.Sha256(cert2), "2.2 bridge: yes to the new one - the new certificate is pinned");
            answer = false; Ok(!ProtonBridge.Check(a, "127.0.0.1", cert1, bad) && a.BridgeCert == ProtonBridge.Sha256(cert2), "2.2 bridge: ...and the old one isn't accepted any more");
            // never for a server that isn't this PC, or an account that isn't Bridge
            asks.Clear(); answer = true; var far = new Account { Id = "x", Email = "alex@proton.me", Preset = "proton", ImapHost = "mail.example.test" };
            Ok(!ProtonBridge.Check(far, "mail.example.test", cert1, bad) && asks.Count == 0 && far.BridgeCert == null, "2.2 bridge: a Bridge account pointed at another server - the normal check, never asked, never pinned");
            Ok(ProtonBridge.Check(far, "mail.example.test", cert1, SslPolicyErrors.None), "2.2 bridge: ...a certificate Windows trusts is fine there as usual");
            var plain = new Account { Id = "y", Email = "alex@example.test", Preset = "custom", ImapHost = "127.0.0.1" };
            Ok(!ProtonBridge.Check(plain, "127.0.0.1", cert1, bad) && asks.Count == 0 && plain.BridgeCert == null, "2.2 bridge: a non-Bridge account on 127.0.0.1 - never pinned, never asked");
            var ic = new MailKit.Net.Imap.ImapClient(); ProtonBridge.Secure(ic, plain, "127.0.0.1"); Ok(ic.ServerCertificateValidationCallback == null, "2.2 bridge: Secure leaves other accounts' clients alone");
            ProtonBridge.Secure(ic, far, "mail.example.test"); Ok(ic.ServerCertificateValidationCallback == null, "2.2 bridge: ...and Bridge accounts on another server");
            ProtonBridge.Secure(ic, a, "127.0.0.1"); Ok(ic.ServerCertificateValidationCallback != null, "2.2 bridge: ...and hooks the pin into a Bridge client on this PC");
            ic.Dispose();
            // nothing listening: "Bridge isn't running"
            var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
            var closed = new Account { Id = "pc", Email = "alex@proton.me", Preset = "proton", ImapHost = "127.0.0.1", ImapPort = port, ImapSecurity = "starttls", SmtpHost = "127.0.0.1", SmtpPort = port, SmtpSecurity = "starttls", Auth = "password", SendAs = new List<string>() };
            Eq(ProtonBridge.NotRunning, AccountTest.Run(closed, "bridge-pass", null, null), "2.2 bridge: nothing on the port - \"" + ProtonBridge.NotRunning + "\"");
            Ok(ProtonBridge.Explain(new Account { Preset = "custom" }, new SocketException((int)SocketError.ConnectionRefused)) == null, "2.2 bridge: other accounts keep their usual message");
            // folders and labels
            Ok(ProtonBridge.Name(a, new FolderInfo { Name = "Folders/Trips/2026" }) == "Trips / 2026" && ProtonBridge.Name(a, new FolderInfo { Name = "Labels/Receipts" }) == "Receipts" && ProtonBridge.IsLabel(a, new FolderInfo { Name = "Labels/Receipts" }) && ProtonBridge.IsContainer(a, new FolderInfo { Name = "Labels" }) && ProtonBridge.Name(a, new FolderInfo { Name = "INBOX" }) == "Inbox", "2.2 bridge: \"Folders/Trips/2026\" shows as Trips / 2026, \"Labels/Receipts\" as Receipts (a label), the Folders / Labels holders are hidden");
            Ok(ProtonBridge.Name(plain, new FolderInfo { Name = "Folders/Work" }) == "Work" && !ProtonBridge.IsContainer(plain, new FolderInfo { Name = "Labels" }), "2.2 bridge: other accounts' folders are unchanged");
        }
        static bool Regex220(string fp) { return fp != null && System.Text.RegularExpressions.Regex.IsMatch(fp, "^([0-9A-F]{2}:){31}[0-9A-F]{2}$"); }
        // ---------------- on screen: Settings > Encryption, the composer, the reader, the wizard
        static void UiTests220()
        {
            EnsureApp200(); Snap.On = true; var keepClock = Cal.Clock; Cal.Clock = () => Now200;
            try
            {
                Profile p; MailStore store; var c = UiController200(out p, out store);
                MailSettings.OverrideDir = Fresh("pgp-ui"); Directory.CreateDirectory(MailSettings.OverrideDir); PgpStore.Reset(); Pgp.Book = p; Rings220();
                var dir = Path.Combine(Out, "ui220"); Directory.CreateDirectory(dir);
                var w = new MainWindow(c); c.Main = w; w.Show("settings"); var texts = TextsIn((DependencyObject)w.Content);
                Ok(texts.Contains("ENCRYPTION"), "2.2 ui: Settings has an Encryption section");
                Ok(texts.Any(t => t != null && t.StartsWith("No PGP keys yet")), "2.2 ui: ...that says there are no PGP keys yet");
                var k = PgpStore.Add(Pgp.Generate("Alex Rivera", "alex@example.test", Pass220, false)); PgpPeers.Offer(p, "sam@example.org", Pgp.Armor(Pgp.PublicRing(samRing).GetEncoded()), "wkd");
                PgpPeers.Offer(p, "sam@example.org", Pgp.Armor(Pgp.PublicRing(kimRing).GetEncoded()), "autocrypt");   // a different key for Sam: a warning
                w.Show("settings"); texts = TextsIn((DependencyObject)w.Content);
                Ok(texts.Any(t => t != null && t.Contains("Fingerprint " + Pgp.Pretty(k.Fp))) && texts.Any(t => t != null && t.StartsWith("Curve25519")), "2.2 ui: your key with its fingerprint and kind");
                var all = texts.Concat(AllContent220(w.Content)).ToList(); Ok(all.Any(t => t == "Export public key...") && all.Any(t => t == "Export secret key...") && all.Any(t => t == "Delete") && all.Any(t => t == "Create a key...") && all.Any(t => t == "Import a key..."), "2.2 ui: Create, Import, Export public / secret, Delete");
                Ok(texts.Any(t => t != null && t.StartsWith("Look up recipients' keys (WKD)")) && texts.Any(t => t != null && t.Contains("learns that someone looked up")), "2.2 ui: the WKD switch says what it reveals");
                Ok(texts.Any(t => t != null && t.Contains("never your own secret keys or passphrases")) && texts.Any(t => t != null && t.Contains("Not who it's from and to")), "2.2 ui: says what goes through Sync (2.3: public keys only), and what PGP doesn't hide");
                var un = A11y.Unnamed(w.Content); Ok(un.Count == 0, "2.2 accessibility: Settings with PGP keys - every control named" + (un.Count == 0 ? "" : ": " + string.Join(", ", un.Take(4))));
                Snap.Save(w, Path.Combine(dir, "settings-encryption.png"), 1360, 0);
                // the composer
                var st = new ComposeState { Account = "u1", From = "alex@example.test", To = "sam@example.org", Subject = "Cabin", Text = "See you there." };
                var cw = new ComposeWindow(c, st); var pills = new List<System.Windows.Controls.Primitives.ToggleButton>(); var stack = new Stack<object>(); stack.Push(cw.Content);
                while (stack.Count > 0) { var x = stack.Pop(); var tb = x as System.Windows.Controls.Primitives.ToggleButton; if (tb != null) pills.Add(tb); var d = x as DependencyObject; if (d != null) foreach (var ch in LogicalTreeHelper.GetChildren(d)) stack.Push(ch); }
                Ok(pills.Any(x => (x.Content as string) == "Encrypt (PGP)") && pills.Any(x => (x.Content as string) == "Sign (PGP)") && pills.Any(x => (x.Content as string) == "Attach my key"), "2.2 ui: the composer has Encrypt (PGP), Sign (PGP) and Attach my key");
                var st2 = new ComposeState { Account = "u1", From = "nokey@example.test", To = "sam@example.org", Subject = "x" }; var cw2 = new ComposeWindow(c, st2);
                Ok(!TextsIn((DependencyObject)cw2.Content).Any(t => t == "Encrypt (PGP)") && !AllContent220(cw2.Content).Contains("Encrypt (PGP)"), "2.2 ui: ...not when you have no PGP key for the From address");
                // the reader card
                Ok(PgpUi.Headline(new PgpInfo { Encrypted = true, Decrypted = true, Signed = true, Known = true, Valid = true, SignerName = "Sam Lee", SignerEmail = "sam@example.org" }, "sam@example.org") == "Encrypted with PGP  |  Signed by Sam Lee <sam@example.org>", "2.2 ui: the reader says \"Encrypted with PGP | Signed by Sam Lee <sam@example.org>\"");
                Ok(PgpUi.Tone(new PgpInfo { Signed = true, Known = true, Valid = true, SignerEmail = "other@example.org" }, "sam@example.org") == "Amber" && PgpUi.Lines(new PgpInfo { Signed = true, Known = true, Valid = true, SignerEmail = "other@example.org" }, "sam@example.org").Any(l => l.Contains("be careful")), "2.2 ui: signed by a key for another address - amber, be careful");
                // the wizard
                var wz = new AccountWizard(c, null, "proton"); var wt = TextsIn((DependencyObject)wz.Content);
                Ok(wt.Any(t => t == "Bridge password") && wt.Any(t => t != null && t.StartsWith("Not your Proton password")) && wt.Any(t => t == "IMAP port, security") && AllFields220(wz.Content).Contains("1143") && AllFields220(wz.Content).Contains("1025") && AllFields220(wz.Content).Contains("127.0.0.1"), "2.2 ui: the Proton form - Bridge password (not the Proton one), editable ports 1143 / 1025 on 127.0.0.1");
                A11y.Name(wz.Content); un = A11y.Unnamed(wz.Content); Ok(un.Count == 0, "2.2 accessibility: the Proton form - every control named" + (un.Count == 0 ? "" : ": " + string.Join(", ", un.Take(4))));
                Snap.Save(wz, Path.Combine(dir, "wizard-proton.png"), 640, 0);
                var cr = PgpUi.CreateWindow(c, null, "alex@example.test"); A11y.Name(cr.Content); un = A11y.Unnamed(cr.Content); Ok(un.Count == 0, "2.2 accessibility: Create a PGP key - every control named" + (un.Count == 0 ? "" : ": " + string.Join(", ", un.Take(4))));
                var pw = PgpUi.PassWindow(k, "to read this email", null, null, null); A11y.Name(pw.Content); un = A11y.Unnamed(pw.Content); Ok(un.Count == 0, "2.2 accessibility: the passphrase prompt - every control named" + (un.Count == 0 ? "" : ": " + string.Join(", ", un.Take(4))));
                // What's new
                c.S.WhatsNewSeen = "pending:" + Program.Version; w.Show("inbox"); w.Rebuild(); texts = TextsIn((DependencyObject)w.Content);
                Ok(texts.Contains("What's new in Hallow Email " + Program.Version) && texts.Any(x => x != null && x.StartsWith("PGP")) && texts.Any(x => x != null && x.StartsWith("Proton Mail")), "2.2 what's new: the card leads with PGP and Proton Mail");
                Ok(Welcome.History.Any(h => h[0] == "2.2") && Welcome.History.Any(h => h[0] == "2.1.1"), "2.2 what's new: the version history has 2.2 and 2.1.1");
                Welcome.Dismiss(c.S);
            }
            finally { Cal.Clock = keepClock; }
        }
        static List<string> AllFields220(object root)
        {
            var l = new List<string>(); var st = new Stack<object>(); st.Push(root);
            while (st.Count > 0) { var x = st.Pop(); var tb = x as System.Windows.Controls.TextBox; if (tb != null) l.Add(tb.Text); var d = x as DependencyObject; if (d != null) foreach (var ch in LogicalTreeHelper.GetChildren(d)) st.Push(ch); }
            return l;
        }
        static List<string> AllContent220(object root)
        {
            var l = new List<string>(); var st = new Stack<object>(); st.Push(root);
            while (st.Count > 0) { var x = st.Pop(); var cc = x as System.Windows.Controls.ContentControl; if (cc != null && cc.Content is string) l.Add((string)cc.Content); var d = x as DependencyObject; if (d != null) foreach (var ch in LogicalTreeHelper.GetChildren(d)) st.Push(ch); }
            return l;
        }

        // ---------------- the version, the DLL next to the exe
        static void VersionTests220()
        {
            Ok(new Version(Program.Version) >= new Version("2.2"), "2.2 version (or later)");
            var exeDir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(Run).Assembly.Location), ".."));
            var fv = FileVersionInfo.GetVersionInfo(Path.Combine(exeDir, "HallowEmail.exe")).FileVersion; Eq(Program.Version + ".0.0", fv, "2.2 version: HallowEmail.exe's FileVersion matches");
            var bc = Path.Combine(exeDir, "BouncyCastle.Cryptography.dll");
            Ok(File.Exists(bc) && FileVersionInfo.GetVersionInfo(bc).FileVersion.StartsWith("2.7.0"), "2.2 version: BouncyCastle.Cryptography.dll 2.7.0 sits next to the exe");
            Ok(typeof(PgpSecretKeyRing).Assembly.GetName().Version.Major == 2, "2.2 version: the BouncyCastle 2.x assembly loads");
            Ok(File.Exists(Path.Combine(exeDir, "licenses", "BouncyCastle-LICENSE.txt")) && File.ReadAllText(Path.Combine(exeDir, "licenses", "BouncyCastle-LICENSE.txt")).Contains("Legion of the Bouncy Castle"), "2.2 version: BouncyCastle's MIT licence is in licenses\\");
            var inst = File.ReadAllText(Path.Combine(exeDir, "package", "Install.ps1"));
            Ok(inst.Contains("'.exe', '.dll'") && inst.Contains("licenses"), "2.2 version: the installer copies every DLL and the licences next to the exe (so an update brings the new DLL too)");
        }
    }
}
