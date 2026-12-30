// Hallow Email 2.3 tests: PGP protected headers (sending: the real headers inside, "..." outside for encrypted mail, signed-only keeps
// its subject; reading: the inner subject in the list, the reader, search and replies) with hand-made samples in the shapes Thunderbird,
// Enigmail, Proton and RFC 9788 write - and other people's public keys in Hallow Email Sync (the "pgpkey" record, merged by fingerprint,
// the newer copy wins, nothing deleted that another PC still has unless you removed it, never a secret key). Only keys made here (or the
// RFC 9580 sample public key), stand-in sync folders in the test output, never a real key, account, server or the user's data folder.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using MimeKit;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;

namespace HallowEmail.Tests
{
    public static partial class Run
    {
        static void Tests230()
        {
            var keepSnap = Snap.On; var keepBook = Pgp.Book; var keepS = Pgp.S; var keepHttp = Wkd.Http; var keepDir = MailSettings.OverrideDir; var keepNow = Hlc.NowMs;
            Wkd.Http = u => { throw new InvalidOperationException("no network in tests: " + u); };
            foreach (var t in new Action[] { SendTests230, InteropTests230, SignedTests230, ListTests230, ContractTests230, RecordTests230, SyncTests230, RemoveTests230, OldVersionTests230, UiTests230, VersionTests230 })
            {
                if (Only.Count > 0 && !Only.Contains(t.Method.Name)) continue;
                try { t(); } catch (Exception e) { Ok(false, "2.3 " + t.Method.Name + " threw " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace); }
                finally
                {
                    Snap.On = keepSnap; Pgp.Book = keepBook; Pgp.S = keepS; Wkd.Http = u => { throw new InvalidOperationException("no network in tests: " + u); };
                    PgpUi.AutoPass = null; MailSettings.OverrideDir = keepDir; PgpStore.Reset(); Pgp.Clock = () => DateTime.UtcNow; Hlc.NowMs = keepNow;
                }
            }
            Wkd.Http = keepHttp;
        }
        static string Pub230(PgpSecretKeyRing r) { return Pgp.Armor(Pgp.PublicRing(r).GetEncoded()); }
        // Alex's lab: his own key (unlocked), Sam's and Kim's public keys
        static Profile Lab230(string name, out MyPgpKey alex)
        {
            var p = PgpLab(name); Rings220(); alex = PgpStore.Add(alexRing); Pgp.Unlock(alex, Pass220);
            PgpPeers.Offer(p, "sam@example.org", Pub230(samRing), "import"); PgpPeers.Offer(p, "kim@example.net", Pub230(kimRing), "import");
            return p;
        }
        static Pgp.Signer Sam230()
        {
            var k = new MyPgpKey { Secret = Pgp.Armor(samRing.GetEncoded()), Fp = Pgp.Fp(samRing.GetPublicKey()), Email = "sam@example.org" };
            Pgp.Unlock(k, "sam's own passphrase"); return Pgp.SignerFor(k);
        }
        // a PGP/MIME email laid out the way Thunderbird / Proton send it, around a hand-written inner MIME part, encrypted to Alex
        static byte[] Sealed230(string inner, string outerSubject, bool signed)
        {
            var to = new List<PgpPublicKey> { Pgp.EncryptionKey(Pgp.PublicRing(alexRing)) };
            var data = Pgp.Seal(Encoding.UTF8.GetBytes(inner.Replace("\r\n", "\n").Replace("\n", "\r\n")), to, signed ? Sam230() : null);
            var s = "From: Sam Lee <sam@example.org>\r\nTo: Alex Rivera <alex@example.test>\r\nSubject: " + outerSubject + "\r\nDate: Sun, 20 Dec 2026 10:00:00 +0000\r\nMessage-ID: <fx-" + Guid.NewGuid().ToString("N") + "@example.org>\r\nMIME-Version: 1.0\r\n"
                + "Content-Type: multipart/encrypted; protocol=\"application/pgp-encrypted\"; boundary=\"------------outer230\"\r\n\r\nThis is an OpenPGP/MIME encrypted message (RFC 4880 and 3156)\r\n"
                + "--------------outer230\r\nContent-Type: application/pgp-encrypted\r\nContent-Description: PGP/MIME version identification\r\n\r\nVersion: 1\r\n\r\n"
                + "--------------outer230\r\nContent-Type: application/octet-stream; name=\"encrypted.asc\"\r\nContent-Description: OpenPGP encrypted message\r\nContent-Disposition: inline; filename=\"encrypted.asc\"\r\n\r\n"
                + Encoding.ASCII.GetString(data) + "\r\n--------------outer230--\r\n";
            return Encoding.ASCII.GetBytes(s);
        }
        static MailItem Item230(byte[] raw, uint uid)
        {
            MimeMessage m; using (var ms = new MemoryStream(raw)) m = MimeMessage.Load(ms);
            return Parse.Item("u1", new FolderInfo { Name = "INBOX", Role = "inbox", UidValidity = 1 }, new MailKit.UniqueId(1, uid), MailKit.MessageFlags.None, m.Headers, raw.Length, null);
        }

        // ---------------- sending: the real headers inside, "..." outside
        static void SendTests230()
        {
            MyPgpKey alex; var p = Lab230("send", out alex);
            PgpPeers.Offer(p, "hidden@example.test", Pub230(kimRing), "import");
            const string real = "Cabin keys \u2013 caf\u00e9 \u20ac3";
            var msg = Msg220("alex@example.test", "sam@example.org", real, new TextPart("plain") { Text = "Under the mat." });
            msg.Cc.Add(new MailboxAddress("Kim Park", "kim@example.net")); msg.Bcc.Add(new MailboxAddress("", "hidden@example.test")); msg.InReplyTo = "earlier-1@example.org"; msg.References.Add("earlier-1@example.org");
            var err = Pgp.Apply(p, Pgp.S, msg, true, true, false, null);
            Eq<string>(null, err, "2.3 send: encrypted and signed with protected headers");
            Eq("...", msg.Subject, "2.3 send: the outer subject is \"...\"");
            Eq(real, ProtectedHeaders.SubjectOf(msg), "2.3 send: ...the real one is remembered for the outbox and follow-ups");
            var raw = Raw220(msg); var text = Encoding.ASCII.GetString(raw);
            Ok(!text.Contains("Cabin") && !text.Contains("caf") && !text.ToLowerInvariant().Contains("protected-headers") && !text.Contains("Under the mat"), "2.3 send: the real subject is nowhere in the mail as it travels (nor the text)");
            Ok(text.Contains("\r\nSubject: ...\r\n") && text.Contains("multipart/encrypted"), "2.3 send: Subject: ... on the outside");
            // Alex's own copy opens with his key
            var v = Parse.Body(raw); var ph = v.Pgp == null ? null : v.Pgp.Protected;
            Ok(v.Pgp != null && v.Pgp.Decrypted && v.Pgp.Valid && ph != null && ph.Kind == "v1" && ph.Encrypted, "2.3 send: inside - protected-headers=\"v1\", in the encrypted part, signature good");
            Eq(real, ph == null ? null : ph.Subject, "2.3 send: ...the real subject inside (non-ASCII kept)");
            var root = v.Message.Body;
            Ok(ph != null && ph.From.Contains("alex@example.test") && ph.To.Contains("sam@example.org") && ph.Cc.Contains("kim@example.net") && ph.MessageId.Contains(msg.MessageId) && ph.Date != null, "2.3 send: ...From, To, Cc, Date and Message-ID too");
            Ok(root.Headers.Contains("In-Reply-To") && root.Headers.Contains("References"), "2.3 send: ...and In-Reply-To / References");
            Ok(!root.Headers.Contains("Bcc") && !root.Headers.Any(h => (h.Value ?? "").Contains("hidden@example.test")), "2.3 send: never Bcc inside (everyone who can decrypt would see it)");
            Ok(v.Text != null && v.Text.Contains("Under the mat."), "2.3 send: the text reads as before");
            Eq(real, ProtectedHeaders.TrustedSubject(v.Pgp), "2.3 read: the subject to show is the inner one");
            var cardLines = PgpUi.Lines(v.Pgp, "alex@example.test");
            Ok(cardLines.Any(l => l.Contains("The subject was encrypted too")), "2.3 reader: the card says the subject was encrypted too");
            // signed only: protected headers inside, the outer subject kept
            var m2 = Msg220("alex@example.test", "sam@example.org", "Club fee", new TextPart("plain") { Text = "Pay by Friday." });
            Eq<string>(null, Pgp.Apply(p, Pgp.S, m2, true, false, false, null), "2.3 send: signed only");
            Eq("Club fee", m2.Subject, "2.3 send: signed only keeps its subject");
            var raw2 = Raw220(m2); var t2 = Encoding.ASCII.GetString(raw2);
            Ok(t2.Contains("multipart/signed") && t2.Contains("protected-headers") && System.Text.RegularExpressions.Regex.Matches(t2, "\r\nSubject: Club fee\r\n").Count == 2, "2.3 send: ...with the protected headers in the signed part (Subject twice: outside and inside)");
            var v2 = Parse.Body(raw2);
            Ok(v2.Pgp.Signed && v2.Pgp.Valid && v2.Pgp.Protected != null && !v2.Pgp.Protected.Encrypted && ProtectedHeaders.TrustedSubject(v2.Pgp) == "Club fee", "2.3 send: ...the signature covers them and checks out");
            // the switch off: the subject stays outside, the copy inside is still there
            Pgp.S.PgpHideSubject = false;
            var m3 = Msg220("alex@example.test", "sam@example.org", "Visible subject", new TextPart("plain") { Text = "x" });
            Eq<string>(null, Pgp.Apply(p, Pgp.S, m3, false, true, false, null), "2.3 send: encrypted with \"Hide the subject\" off");
            Eq("Visible subject", m3.Subject, "2.3 send: ...the subject stays outside");
            Ok(Parse.Body(Raw220(m3)).Pgp.Protected.Subject == "Visible subject", "2.3 send: ...and inside");
            Pgp.S.PgpHideSubject = true;
            Ok(new MailSettings().PgpHideSubject && Json.Read<MailSettings>(Encoding.UTF8.GetBytes("{}")).PgpHideSubject, "2.3 settings: Hide the subject is on by default (new and older settings files)");
            // no PGP: untouched
            var m4 = Msg220("alex@example.test", "sam@example.org", "Plain", new TextPart("plain") { Text = "x" });
            Pgp.Apply(p, Pgp.S, m4, false, false, false, null);
            Ok(m4.Subject == "Plain" && !Encoding.ASCII.GetString(Raw220(m4)).Contains("protected-headers"), "2.3 send: mail without PGP is unchanged");
            // Undo send brings it back as written: decrypted, the real subject, Encrypt / Sign on, the key not doubled
            var m5 = Msg220("alex@example.test", "sam@example.org", "Trip plan", new TextPart("plain") { Text = "Leave at 8." });
            Eq<string>(null, Pgp.Apply(p, Pgp.S, m5, true, true, true, null), "2.3 send: encrypted, signed, my key attached");
            var q = new Queued { Id = "q230", Account = "u1", Mime = Convert.ToBase64String(Raw220(m5)), Subject = ProtectedHeaders.SubjectOf(m5) };
            var back = ComposeWindow.ReopenState(q, k => Pass220);
            Ok(back.Subject == "Trip plan" && back.PgpEncrypt && back.PgpSign && back.PgpAttach && (back.Text ?? "").Contains("Leave at 8.") && back.Files.Count == 0, "2.3 undo: reopened with its real subject, text, Encrypt / Sign / Attach my key on, no doubled key file");
            Pgp.Lock(alex); var asked = 0;
            back = ComposeWindow.ReopenState(q, k => { asked++; return Pass220; });
            Ok(asked == 1 && back.Subject == "Trip plan" && (back.Text ?? "").Contains("Leave at 8."), "2.3 undo: a locked key asks for the passphrase once, then opens it");
            Pgp.Lock(alex);
            back = ComposeWindow.ReopenState(q, k => null);
            Eq("Trip plan", back.Subject, "2.3 undo: cancelled - still the real subject (from the outbox), never \"...\"");
            Pgp.Unlock(alex, Pass220);
        }

        // ---------------- samples in the shapes other apps write
        const string Tb230 = "Content-Type: multipart/mixed; boundary=\"------------tb0Wx1\"; protected-headers=\"v1\"\nFrom: Sam Lee <sam@example.org>\nTo: Alex Rivera <alex@example.test>\nMessage-ID: <tb-cabin@example.org>\nSubject: Cabin keys\n\nThis is a multi-part message in MIME format.\n--------------tb0Wx1\nContent-Type: text/plain; charset=UTF-8; protected-headers=\"v1\"\nContent-Disposition: inline\n\nSubject: Cabin keys\n\n--------------tb0Wx1\nContent-Type: text/plain; charset=UTF-8; format=flowed\nContent-Transfer-Encoding: 7bit\n\nThe key is under the mat.\n\n--------------tb0Wx1--\n";
        const string Enig230 = "Content-Type: multipart/mixed; boundary=\"enig1\"; protected-headers=\"v1\"\nFrom: Sam Lee <sam@example.org>\nTo: Alex Rivera <alex@example.test>\nSubject: =?UTF-8?Q?Caf=C3=A9_plans?=\n\n--enig1\nContent-Type: text/rfc822-headers; protected-headers=\"v1\"\nContent-Disposition: inline\n\nFrom: Sam Lee <sam@example.org>\nTo: Alex Rivera <alex@example.test>\nSubject: =?UTF-8?Q?Caf=C3=A9_plans?=\n\n--enig1\nContent-Type: multipart/alternative; boundary=\"enig2\"\n\n--enig2\nContent-Type: text/plain; charset=utf-8\nContent-Transfer-Encoding: quoted-printable\n\nMeet at the caf=C3=A9 at 6.\n--enig2\nContent-Type: text/html; charset=utf-8\nContent-Transfer-Encoding: quoted-printable\n\n<p>Meet at the caf=C3=A9 at 6.</p>\n--enig2--\n\n--enig1--\n";
        const string Proton230 = "Content-Type: multipart/mixed;boundary=---------------------5b3a6c0e2f9d41e1a7c0b2d4e6f80911;protected-headers=\"v1\"\nSubject: Flat viewing on Thursday\nFrom: Sam Lee <sam@example.org>\nTo: Alex Rivera <alex@example.test>\nMessage-ID: <proton-1@example.org>\n\n-----------------------5b3a6c0e2f9d41e1a7c0b2d4e6f80911\nContent-Type: multipart/related;boundary=---------------------related230\n\n-----------------------related230\nContent-Type: text/html;charset=utf-8\nContent-Transfer-Encoding: base64\n\nPGRpdj5UaHVyc2RheSBhdCA2IHdvcmtzIGZvciBtZS48L2Rpdj4=\n-----------------------related230--\n-----------------------5b3a6c0e2f9d41e1a7c0b2d4e6f80911--\n";
        const string Rfc9788 = "Content-Type: text/plain; charset=\"us-ascii\"; hp=\"cipher\"; hp-legacy-display=\"1\"\nSubject: The FAX number\nFrom: Sam Lee <sam@example.org>\nTo: Alex Rivera <alex@example.test>\nDate: Sun, 20 Dec 2026 10:00:00 +0000\nMessage-ID: <rfc9788-1@example.org>\nHP-Outer: Date: Sun, 20 Dec 2026 10:00:00 +0000\nHP-Outer: From: Sam Lee <sam@example.org>\nHP-Outer: To: Alex Rivera <alex@example.test>\nHP-Outer: Subject: [...]\nContent-Transfer-Encoding: 7bit\n\nSubject: The FAX number\n\nIt's 555-1234.\n";
        static void InteropTests230()
        {
            MyPgpKey alex; var p = Lab230("interop", out alex);
            // Thunderbird: "..." outside, its legacy "Subject: ..." part inside, signed and encrypted
            var tb = Sealed230(Tb230, "...", true); var v = Parse.Body(tb);
            Ok(v.Pgp.Decrypted && v.Pgp.Valid && v.Pgp.Protected != null && v.Pgp.Protected.Kind == "v1", "2.3 interop: a Thunderbird-style email opens, signed by Sam, protected-headers=\"v1\"");
            Eq("Cabin keys", ProtectedHeaders.TrustedSubject(v.Pgp), "2.3 interop: ...its real subject");
            Ok(v.Text != null && v.Text.Contains("under the mat") && !v.Text.Contains("Subject:"), "2.3 interop: ...Thunderbird's legacy \"Subject: ...\" part isn't shown");
            var it = Item230(tb, 1); Eq("...", it.Subject, "2.3 interop: ...the list had \"...\" before it was opened");
            Worker.Fill(it, v); Ok(it.Subject == "Cabin keys" && it.OuterSubject == "...", "2.3 interop: ...and the real subject once decrypted (the outer one kept aside)");
            // Enigmail / older Thunderbird: a text/rfc822-headers legacy part, an encoded-word subject, HTML and text
            v = Parse.Body(Sealed230(Enig230, "...", false));
            Eq("Caf\u00e9 plans", ProtectedHeaders.TrustedSubject(v.Pgp), "2.3 interop: an Enigmail-style email - encoded subject decoded, encrypted only");
            Ok(v.Html != null && v.Html.Contains("caf\u00e9 at 6") && v.Attachments.Count == 0 && !(v.Text ?? "").Contains("Subject:"), "2.3 interop: ...its text/rfc822-headers part is neither shown nor an attachment");
            // Proton: protected headers on the root, no legacy part, HTML in multipart/related
            v = Parse.Body(Sealed230(Proton230, "...", true));
            Ok(ProtectedHeaders.TrustedSubject(v.Pgp) == "Flat viewing on Thursday" && v.Html != null && v.Html.Contains("Thursday at 6 works"), "2.3 interop: a Proton-style email - its subject and HTML");
            // Proton also sends the subject outside (unencrypted) as well: same subject, no extra line on the card
            v = Parse.Body(Sealed230(Proton230, "Flat viewing on Thursday", true));
            Ok(ProtectedHeaders.TrustedSubject(v.Pgp) == "Flat viewing on Thursday" && !PgpUi.Lines(v.Pgp, "sam@example.org").Any(l => l.Contains("outside said")) && PgpUi.Lines(v.Pgp, "sam@example.org").Any(l => l.Contains("wasn't hidden")), "2.3 interop: ...the same subject outside - no warning, and the card says it wasn't hidden");
            // RFC 9788: hp="cipher", "[...]" outside, the hp-legacy-display lines at the top of the text
            var r9 = Sealed230(Rfc9788, "[...]", false); v = Parse.Body(r9);
            Ok(v.Pgp.Protected != null && v.Pgp.Protected.Kind == "cipher" && ProtectedHeaders.TrustedSubject(v.Pgp) == "The FAX number", "2.3 interop: RFC 9788 (hp=\"cipher\") - its subject");
            Ok((v.Text ?? "").Trim() == "It's 555-1234.", "2.3 interop: ...its legacy display lines are taken off the text");
            Ok(ProtectedHeaders.IsPlaceholder("[...]") && ProtectedHeaders.IsPlaceholder("...") && ProtectedHeaders.IsPlaceholder("Re: ...") && ProtectedHeaders.IsPlaceholder("Encrypted Message") && !ProtectedHeaders.IsPlaceholder("Dinner...") && !ProtectedHeaders.IsPlaceholder(null), "2.3 interop: \"...\", \"[...]\", \"Re: ...\", \"Encrypted Message\" count as stand-in subjects; \"Dinner...\" doesn't");
            // without protected headers (older apps): the outer subject, and the card says so
            var plainInner = "Content-Type: text/plain; charset=utf-8\n\nNo protected headers here.\n";
            v = Parse.Body(Sealed230(plainInner, "Old app subject", false));
            Ok(v.Pgp.Decrypted && v.Pgp.Protected == null && ProtectedHeaders.TrustedSubject(v.Pgp) == null && PgpUi.Lines(v.Pgp, "sam@example.org").Any(l => l.Contains("wasn't hidden")), "2.3 interop: an older app's encrypted mail - no protected headers, the outer subject stays, the card says it wasn't hidden");
            // a hand-made text part that only looks like headers but isn't marked: kept
            var lookalike = "Content-Type: multipart/mixed; boundary=\"b\"; protected-headers=\"v1\"\nSubject: Notes\n\n--b\nContent-Type: text/plain\n\nTo: do: buy milk\n--b--\n";
            v = Parse.Body(Sealed230(lookalike, "...", false));
            Ok((v.Text ?? "").Contains("buy milk"), "2.3 interop: a text part that isn't marked as legacy display is shown, even if it looks like headers");
            // locked: "..." until it's unlocked
            Pgp.Lock(alex); v = Parse.Body(tb); var it2 = Item230(tb, 2);
            Ok(v.Pgp.Locked && v.Pgp.Protected == null && !ProtectedHeaders.Adopt(it2, v) && it2.Subject == "...", "2.3 interop: locked - still \"...\" in the list");
            Pgp.Unlock(alex, Pass220); v = Parse.Body(tb);
            Ok(ProtectedHeaders.Adopt(it2, v) && it2.Subject == "Cabin keys" && !ProtectedHeaders.Adopt(it2, v), "2.3 interop: unlocked - the real subject (once)");
        }

        // ---------------- signed only: the signed subject wins over a changed outer one; a broken signature proves nothing
        static void SignedTests230()
        {
            MyPgpKey alex; var p = Lab230("signed", out alex);
            var m = Msg220("sam@example.org", "alex@example.test", "Club fee", null);
            var body = new TextPart("plain") { Text = "Please pay the club fee to the usual account." };
            ProtectedHeaders.Add(body, m); m.Body = Pgp.Protect(body, Sam230(), null);
            m.Subject = "Club fee - URGENT: new bank details";   // changed on the way
            var raw = Raw220(m); var v = Parse.Body(raw);
            Ok(v.Pgp.Signed && v.Pgp.Valid && ProtectedHeaders.TrustedSubject(v.Pgp) == "Club fee", "2.3 signed: the outer subject was changed - the signed one is shown");
            Ok(PgpUi.Lines(v.Pgp, "sam@example.org").Any(l => l.Contains("The subject outside said \"Club fee - URGENT: new bank details\"")), "2.3 signed: ...and the card says what the outside said");
            var bent = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(raw).Replace("the usual account", "my NEW account"));
            v = Parse.Body(bent);
            Ok(v.Pgp.Signed && !v.Pgp.Valid && ProtectedHeaders.TrustedSubject(v.Pgp) == null, "2.3 signed: changed after signing - the inner subject isn't trusted either");
            var unknown = PgpLab("signed-unknown"); v = Parse.Body(raw);
            Ok(v.Pgp.Signed && !v.Pgp.Known && ProtectedHeaders.TrustedSubject(v.Pgp) == null, "2.3 signed: a signer you don't have - the outer subject stays");
        }

        // ---------------- the list, search, conversations, replies
        static void ListTests230()
        {
            EnsureApp200();
            MyPgpKey alex; var p = Lab230("list", out alex);
            var raw = Sealed230(Tb230, "...", true); var it = Item230(raw, 7); Worker.Fill(it, Parse.Body(raw));
            var store = new MailStore(Path.Combine(Out, "unused230")) { Memory = true }; store.Put(it);
            Ok(MailStore.Search(store.All(), "cabin", p).Contains(it) && MailStore.Search(store.All(), "subject:keys", p).Contains(it), "2.3 search: finds the encrypted email by its real subject");
            Ok(SearchIndex.Tokens(it).Contains("cabin"), "2.3 search: ...the word index has it too");
            // two encrypted emails with "..." outside don't become one conversation by subject
            var a = Item230(Sealed230(plainInner230, "...", false), 8); var b = Item230(Sealed230(plainInner230, "Re: ...", false), 9);
            b.References = new List<string> { "not-here@example.org" };
            Threads.Assign(new List<MailItem> { a, b }); Ok(a.Thread != b.Thread, "2.3 conversations: \"...\" and \"Re: ...\" from different people's mail aren't joined by subject");
            // replies and forwards use the real subject
            Profile up; MailStore us; var c = UiController200(out up, out us); it.Account = "u1";
            Eq("Re: Cabin keys", ComposeWindow.ReplyState(c, it, false, null).Subject, "2.3 reply: \"Re: Cabin keys\", not \"Re: ...\"");
            Eq("Fwd: Cabin keys", ComposeWindow.ForwardState(c, it, null).Subject, "2.3 forward: \"Fwd: Cabin keys\"");
            // the cache keeps both (an older version reading it just sees the subject)
            var back = Json.Read<MailItem>(Json.Bytes(it)); Ok(back.Subject == "Cabin keys" && back.OuterSubject == "...", "2.3 cache: the real subject and the outer one are kept");
        }
        const string plainInner230 = "Content-Type: text/plain; charset=utf-8\n\nhi\n";

        // ---------------- the "pgpkey" record (EMAIL-SYNC-CONTRACT.md 5.3), byte for byte, with RFC 9580's sample public key
        const string V230_Fp = "C959BDBAFA32A2F89A153B678CFDE12197965A9A";
        static void ContractTests230()
        {
            var p = PgpLab("contract230");
            var ring = Pgp.PublicRings(Encoding.ASCII.GetBytes(Rfc9580Key))[0];
            lock (p) { p.PgpPeers.Add(new PgpPeer { Email = "rfc9580@example.test", Fp = V230_Fp, Key = Rfc9580Key, Source = "import" }); p.PgpPeers.Add(new PgpPeer { Email = "Second@Example.test", Fp = V230_Fp, Key = Rfc9580Key, Source = "import" }); }
            var rec = SyncTypes.Find(PgpKeySync.Type).Extract(new SyncCtx { P = p }).Single();
            Eq(V230_Fp, rec.Key, "2.3 contract: the record's id is the fingerprint");
            Ok(rec.Value.Keys.SequenceEqual(PgpKeySync.Fields), "2.3 contract: fields emails, key, created, updated, dropped - in that order");
            var seed = H(V_Seed); var key = SyncFormat.Key(seed); var sid = SyncFormat.SyncId(seed);
            var list = rec.Value.Select((kv, i) => new SyncRecord { Type = PgpKeySync.Type, Id = rec.Key, Field = kv.Key, Value = SJson.Val(kv.Value), Hlc = Hlc.Format(1767225600000, i, "d0123456789") }).ToList();
            var plain = SyncFormat.RecordsJson(list); var env = SyncFormat.Seal(key, "changes", sid, 1, "d0123456789", 4, plain, H(V_Nonce));
            Console.WriteLine("vector230 plain " + plain); Console.WriteLine("vector230 envelope " + env);
            var armor = PgpKeySync.Canon(ring);
            var want = "{\"records\":[{\"type\":\"pgpkey\",\"id\":\"" + V230_Fp + "\",\"field\":\"emails\",\"value\":[\"rfc9580@example.test\",\"second@example.test\"],\"hlc\":\"1767225600000-0000-d0123456789\"},"
                + "{\"type\":\"pgpkey\",\"id\":\"" + V230_Fp + "\",\"field\":\"key\",\"value\":" + SJson.Str(armor) + ",\"hlc\":\"1767225600000-0001-d0123456789\"},"
                + "{\"type\":\"pgpkey\",\"id\":\"" + V230_Fp + "\",\"field\":\"created\",\"value\":\"2014-08-19T14:28:27Z\",\"hlc\":\"1767225600000-0002-d0123456789\"},"
                + "{\"type\":\"pgpkey\",\"id\":\"" + V230_Fp + "\",\"field\":\"updated\",\"value\":\"2014-08-19T14:28:27Z\",\"hlc\":\"1767225600000-0003-d0123456789\"},"
                + "{\"type\":\"pgpkey\",\"id\":\"" + V230_Fp + "\",\"field\":\"dropped\",\"value\":[],\"hlc\":\"1767225600000-0004-d0123456789\"}]}";
            Eq(want, plain, "2.3 contract: the pgpkey record JSON, byte for byte (addresses lower case and sorted, the RFC key's times)");
            Eq(V230_Envelope, env, "2.3 contract: the sealed change file (seq 4, fixed nonce), byte for byte");
            Ok(armor.StartsWith("-----BEGIN PGP PUBLIC KEY BLOCK-----") && !plain.Contains("PRIVATE KEY") && !plain.Contains("SECRET"), "2.3 contract: the key is an armored PUBLIC key block");
            var o = SyncFormat.Open(env, key, sid, 1); Ok(o.Error == null && o.Records.Count == 5 && o.Records.All(r => r.Type == "pgpkey" && r.Id == V230_Fp), "2.3 contract: the vector opens back into the five records");
        }
        const string V230_Envelope = "{\"format\":\"hallow-email-sync\",\"v\":1,\"kind\":\"changes\",\"sync\":\"01a6eed3ebd0ae0a\",\"epoch\":1,\"device\":\"d0123456789\",\"seq\":4,\"nonce\":\"oKGio6Slpqeoqaqr\",\"data\":\"5uKWC0s7QMU7aMkRwIm4T6UlYiY5QI0Mm5o8JMEGjR0qMHtgtQiHCrx/25R7SQwZa42vL4eE2fPy7l44lt+HlWiETLgnX95ujcXbjPaLS21v30L3xN4T68GAj8eZmkXNhsN3/V/w1NwBGLy46rrJsS5asT2uqn5gxZn/6cjAVXWSWvANugJwKUO5oPcm1cn4jH4HleIdq1yHYi4OmkYh7JHBmFNussUN5WPDzcO20BHgzZIK33D2yWx4rZOsDSKOubGUz5Mm3wXqOPKgBu26flqu3N5rtZlsCbv8iBo8p8Zm7km4VfGLtvr0OY7IJ4lb9oxlx97/VYxUCB1EgrrdLx/YDOq07fkg1OOVbvVQnVRpbOo1a/+kIZ0yFZfoYyhpPHwSX0qqfzpOuhtY9mLNqavcrQ64FhgtK9KAlV6oJ70bCl5vOTPIN329B4IGw2m9T+wmK74aS0HMoOg+Znb8gDTluibBSqnGkrnL8LcPtlJwkWu/LL13B21BGY5vZF9awlfjVSZ5VwFI5p8FUsZxD2vMCHyebLxtkuGkq8EJSFlUs+8DaOD7xkYaKteAVfXzL7EsKbRDSHqWawubx0O6+Rra55jDpv4v2sgT8nEw40DJtlK+fKI19Ws5v8SPY0ApsQ3z+15Pb+hWpH1rsCnxSTSTtOZGBTbQPCAlKQahxZlPyX8b73GjxqPhXuZgT/0kHM0PjyQCWzJ2DKgsz8t7hoSXvHhu5u1QpZN0VNOhLePZaehR+R3tTXyWFBj4dcEn3u10ugJezIhNckPEHW6el5USepPbyosDfz0rkyyql/duw2TtM8kN0ki6N1MuHXIgNFMqckCGfk/L4nzrUxaDPKeSbe0xs9wexL3J0h0U+C+0S6WyHZfet9QqJyXI8xsSE4aJV/diSrRhWhizpm2zZaBUtCW3RBQ7eQM+4fxbs1Q6S/SSUa+PiBDjbc6Kt7UbEYEKAZvry9DwO1LKEKCVBB0qZfpaIZA7ISkcgAZhgMNQkyb5vfua/rYr0sgJ84d7fY3yenNXngPTNiiyGlcbWbZv/mjRkGruaIdn8IXkZrnckQ22jzBhHENpCFgAQxFY9SzER/biZpDj2SxlTsGNSwsTtSozCWHQhm8IbRR62SO0xZlQy8+j5DRmKor7aolv9OR5h3n2LrGPlr43ZK8rRrvPdB+olW3+TjlLaxTMZ1uNCEj9lffZ27Hup1qbRrfzdcOTO/5ZdRy9ANNoK0g4j+56VP4SwRJmzsfca99WeT/cECyoXg==\"}";

        // ---------------- the record on its own: what it carries and refuses
        static void RecordTests230()
        {
            var t = SyncTypes.Find(PgpKeySync.Type);
            Ok(t != null && SyncTypes.All.IndexOf(t) > SyncTypes.All.IndexOf(SyncTypes.Find("masked")) && t.Removed != null, "2.3 sync: the \"pgpkey\" type is in the list (after \"masked\"), deleting only what's removed");
            var p = PgpLab("record230"); Rings220();
            // your own key is never in it, even if it's also listed as someone's
            var mine = PgpStore.Add(alexRing); lock (p) p.PgpPeers.Add(new PgpPeer { Email = "alex@example.test", Fp = mine.Fp, Key = Pub230(alexRing), Source = "import" });
            PgpPeers.Offer(p, "sam@example.org", Pub230(samRing), "import");
            var recs = t.Extract(new SyncCtx { P = p }).ToList();
            Ok(recs.Count == 1 && recs[0].Key == Pgp.Fp(samRing.GetPublicKey()), "2.3 sync: only other people's keys - never your own");
            var all = string.Join("|", recs.SelectMany(r => r.Value.Values.Select(SJson.Val)));
            Ok(!all.Contains("PRIVATE") && !all.Contains(Pass220) && !all.Contains("sam's own passphrase") && !all.Contains(mine.Secret.Substring(100, 40)), "2.3 sync: no secret key, no passphrase in what's shared");
            // what another device could send that isn't a public key, or isn't this one: ignored
            var b = PgpLab("record230-b"); var cb = new SyncCtx { P = b };
            Ok(t.Apply(cb, Pgp.Fp(kimRing.GetPublicKey()), new Dictionary<string, object> { { "emails", new object[] { "kim@example.net" } }, { "key", Pgp.Armor(kimRing.GetEncoded()) } }) && b.PgpPeers.Count == 0 && b.PgpSyncKeys.Count == 0, "2.3 sync: a SECRET key in a record is never taken (it doesn't read as a public key)");
            Ok(t.Apply(cb, "0000000000000000000000000000000000000000", new Dictionary<string, object> { { "emails", new object[] { "kim@example.net" } }, { "key", Pub230(kimRing) } }) && b.PgpPeers.Count == 0, "2.3 sync: a key under another key's fingerprint is ignored");
            Ok(t.Apply(cb, Pgp.Fp(kimRing.GetPublicKey()), new Dictionary<string, object> { { "emails", new object[] { "not an address", "kim@example.net" } }, { "key", Pub230(kimRing) } }) && b.PgpPeers.Count == 1 && b.PgpPeers[0].Email == "kim@example.net" && b.PgpPeers[0].Source == "sync", "2.3 sync: a good one is used for its address, marked as from Sync; a broken address is skipped");
            Ok(t.Apply(cb, Pgp.Fp(kimRing.GetPublicKey()), new Dictionary<string, object> { { "key", "-----BEGIN PGP PUBLIC KEY BLOCK-----\n\nbroken\n-----END PGP PUBLIC KEY BLOCK-----" } }) && b.PgpPeers.Count == 1 && b.PgpPeers[0].Key == Pub230(kimRing), "2.3 sync: a broken key changes nothing");
        }

        // ---------------- PCs sharing a folder: keys arrive, the newer copy wins, nothing echoes, a different key is held
        static PgpPublicKeyRing Renewed230(PgpSecretKeyRing sec, string pass, DateTime when)
        {
            var master = sec.GetPublicKey(); var priv = sec.GetSecretKey().ExtractPrivateKeyUtf8(pass.ToCharArray());
            string uid = null; foreach (var u in master.GetUserIds()) { uid = u as string; if (uid != null) break; }
            var g = new PgpSignatureGenerator(master.Algorithm, HashAlgorithmTag.Sha256); g.InitSign(PgpSignature.PositiveCertification, priv);
            var h = new PgpSignatureSubpacketGenerator(); h.SetSignatureCreationTime(false, when); h.SetKeyExpirationTime(false, (long)TimeSpan.FromDays(730).TotalSeconds); h.SetKeyFlags(false, PgpKeyFlags.CanCertify | PgpKeyFlags.CanSign);
            g.SetHashedSubpackets(h.Generate());
            var m2 = PgpPublicKey.AddCertification(master, uid, g.GenerateCertification(uid, master));
            return PgpPublicKeyRing.InsertPublicKey(Pgp.PublicRing(sec), m2);
        }
        static Dev Dev230(string folder, byte[] seed, string id, string name)
        {
            var d = NewDev(folder, seed, id, name); d.P.Accounts.Add(new Account { Id = "a1", Email = "alex@example.test", Name = "Alex", SendAs = new List<string>(), Off = true }); return d;
        }
        static int Quiet230(Dev d) { var e = d.E(); var r = e.Run(); return r == null ? e.Written : -1; }
        static void SyncTests230()
        {
            long clock = 1767225600000; Hlc.NowMs = () => clock += 1000;
            var p0 = PgpLab("sync230"); Rings220();   // the PCs share this process's (empty) key store: none of them has a secret key of these people
            var folder = Fresh("sync230-folder"); var seed = SyncEngine.NewSeed(); SyncEngine.Create(folder, seed, 1);
            var A = Dev230(folder, seed, "d2300000001", "Desk PC"); var B = Dev230(folder, seed, "d2300000002", "Laptop");
            var samFp = Pgp.Fp(samRing.GetPublicKey());
            PgpPeers.Offer(A.P, "sam@example.org", Pub230(samRing), "import");
            Eq<string>(null, A.Sync(), "2.3 sync: PC A shares Sam's public key"); Eq<string>(null, B.Sync(), "2.3 sync: PC B syncs");
            var bs = PgpPeers.Find(B.P, "sam@example.org");
            Ok(bs != null && bs.Fp == samFp && bs.Source == "sync" && Pgp.KeyFor(B.P, "sam@example.org") != null, "2.3 sync: PC B has Sam's key, from Sync, ready to encrypt to him");
            Ok(B.P.PgpSyncKeys.Any(k => k.Fp == samFp), "2.3 sync: ...and remembers what came from Sync");
            Ok(Quiet230(A) == 0 && Quiet230(B) == 0 && Quiet230(A) == 0, "2.3 sync: nothing echoes back and forth once both have it");
            // the files in the folder: public keys only
            var leaked = false;
            foreach (var f in Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories))
            {
                var o = SyncFormat.Open(File.ReadAllText(f), SyncFormat.Key(seed), SyncFormat.SyncId(seed), 1); if (o.Records == null) continue;
                foreach (var r in o.Records.Where(x => x.Type == "pgpkey")) if ((r.Value ?? "").Contains("PRIVATE KEY") || (r.Value ?? "").Contains("sam's own passphrase")) leaked = true;
            }
            Ok(!leaked, "2.3 sync: what's in the sync folder (decrypted) has no secret key and no passphrase");
            // a renewed copy (new expiry) on B goes to A; an older copy never wins back
            var renewed = Pgp.Armor(Renewed230(samRing, "sam's own passphrase", DateTime.UtcNow.AddMinutes(10)).GetEncoded());
            Ok(PgpKeySync.Newer(renewed, Pub230(samRing)) && !PgpKeySync.Newer(Pub230(samRing), renewed), "2.3 merge: the renewed copy is the newer one");
            Eq("same", PgpPeers.Offer(B.P, "sam@example.org", renewed, "autocrypt"), "2.3 merge: B gets the renewed copy (same key)");
            Eq<string>(null, B.Sync(), "2.3 merge: B syncs"); Eq<string>(null, A.Sync(), "2.3 merge: A syncs");
            Ok(PgpKeySync.Canon(PgpKeySync.Ring(PgpPeers.Find(A.P, "sam@example.org").Key)) == PgpKeySync.Canon(PgpKeySync.Ring(renewed)), "2.3 merge: A now has the renewed copy");
            Eq("same", PgpPeers.Offer(A.P, "sam@example.org", Pub230(samRing), "attached"), "2.3 merge: A sees the old copy again (an old email)");
            Ok(PgpKeySync.Canon(PgpKeySync.Ring(PgpPeers.Find(A.P, "sam@example.org").Key)) == PgpKeySync.Canon(PgpKeySync.Ring(renewed)), "2.3 merge: ...it keeps the renewed one");
            Ok(Quiet230(A) == 0 && Quiet230(B) == 0, "2.3 merge: and neither PC writes anything more");
            // a different key for the same address: held as a warning on the PC that has its own, never switched silently
            var jo1 = Pgp.Generate("Jo Banks", "jo@example.org", "jo one", false, 4096, DateTime.UtcNow.AddDays(-30)); var jo2 = Pgp.Generate("Jo Banks", "jo@example.org", "jo two", false, 4096, DateTime.UtcNow.AddDays(-1));
            PgpPeers.Offer(A.P, "jo@example.org", Pub230(jo1), "import"); PgpPeers.Offer(B.P, "jo@example.org", Pub230(jo2), "import");
            Eq<string>(null, A.Sync(), "2.3 conflict: A shares Jo's key"); Eq<string>(null, B.Sync(), "2.3 conflict: B shares a different key for Jo"); Eq<string>(null, A.Sync(), "2.3 conflict: A syncs again");
            var aj = PgpPeers.Find(A.P, "jo@example.org"); var bj = PgpPeers.Find(B.P, "jo@example.org");
            Ok(aj.Fp == Pgp.Fp(jo1.GetPublicKey()) && aj.NewFp == Pgp.Fp(jo2.GetPublicKey()) && aj.NewSource == "sync", "2.3 conflict: A keeps its key for Jo and shows B's as \"a different key arrived\"");
            Ok(bj.Fp == Pgp.Fp(jo2.GetPublicKey()) && bj.NewFp == Pgp.Fp(jo1.GetPublicKey()), "2.3 conflict: ...and B the other way round");
            PgpPeers.KeepOld(B.P, "jo@example.org"); Eq<string>(null, B.Sync(), "2.3 conflict: B keeps its own key"); Eq<string>(null, A.Sync(), "2.3 conflict: A syncs");
            Ok(PgpPeers.Find(A.P, "jo@example.org").Fp == Pgp.Fp(jo1.GetPublicKey()) && PgpPeers.Find(A.P, "jo@example.org").NewFp == Pgp.Fp(jo2.GetPublicKey()), "2.3 conflict: B keeping its own key deletes nothing on A");
            Ok(!B.St.Fields.Any(f => f.T == "pgpkey" && f.F == "_del") && !A.St.Fields.Any(f => f.T == "pgpkey" && f.F == "_del"), "2.3 conflict: no tombstones for keys that just aren't used");
            Eq<string>(null, B.Sync(), "2.3 conflict: B again"); Ok(PgpPeers.Find(B.P, "jo@example.org").NewFp == null, "2.3 conflict: ...and B isn't asked again about the key it declined");
            PgpPeers.UseNew(A.P, "jo@example.org"); Eq<string>(null, A.Sync(), "2.3 conflict: A switches to B's key for Jo"); Eq<string>(null, B.Sync(), "2.3 conflict: B syncs");
            Ok(B.St.Fields.Any(f => f.T == "pgpkey" && f.I == Pgp.Fp(jo1.GetPublicKey()) && f.F == "key") && !B.St.Fields.Any(f => f.T == "pgpkey" && f.F == "_del"), "2.3 conflict: A's old key for Jo stays in Sync (A only stopped using it)");
            // a new PC: both of Jo's keys came only from Sync - it uses the newer one (by creation)
            var C = Dev230(folder, seed, "d2300000003", "New PC"); Eq<string>(null, C.Sync(), "2.3 join: a third PC joins");
            var cj = PgpPeers.Find(C.P, "jo@example.org");
            Ok(cj != null && cj.Fp == Pgp.Fp(jo2.GetPublicKey()) && cj.NewFp == null && cj.Source == "sync", "2.3 join: it has Sam's and Jo's keys - for Jo the newer of the two, no warning (both came from your own PCs)");
            Ok(PgpPeers.Find(C.P, "sam@example.org") != null && PgpKeySync.NotUsedHere(C.P) == 1, "2.3 join: ...Jo's older key is known but not used there");
            Ok(Quiet230(C) == 0 && Quiet230(A) == 0 && Quiet230(B) == 0 && Quiet230(C) == 0, "2.3 join: all three settle - nothing more is written");
            // when a sync-only key for an address is replaced elsewhere by a newer key, this PC follows
            var lee1 = Pgp.Generate("Lee", "lee@example.org", "lee one", false, 4096, DateTime.UtcNow.AddDays(-20)); var lee2 = Pgp.Generate("Lee", "lee@example.org", "lee two", false, 4096, DateTime.UtcNow.AddDays(-2));
            PgpPeers.Offer(A.P, "lee@example.org", Pub230(lee1), "import"); A.Sync(); B.Sync();
            Ok(PgpPeers.Find(B.P, "lee@example.org").Source == "sync", "2.3 follow: B has Lee's key from Sync");
            PgpPeers.Offer(A.P, "lee@example.org", Pub230(lee2), "autocrypt"); PgpPeers.UseNew(A.P, "lee@example.org"); A.Sync(); B.Sync();
            Ok(PgpPeers.Find(B.P, "lee@example.org").Fp == Pgp.Fp(lee2.GetPublicKey()) && PgpPeers.Find(B.P, "lee@example.org").NewFp == null, "2.3 follow: A switched to Lee's newer key - B, whose key for Lee only came from Sync, follows");
        }

        // ---------------- Remove: on every PC (the address, or the whole key when nothing else uses it); added again comes back
        static void RemoveTests230()
        {
            long clock = 1767300000000; Hlc.NowMs = () => clock += 1000;
            PgpLab("remove230"); Rings220();
            var folder = Fresh("sync230-remove"); var seed = SyncEngine.NewSeed(); SyncEngine.Create(folder, seed, 1);
            var A = Dev230(folder, seed, "d2300000011", "Desk PC"); var B = Dev230(folder, seed, "d2300000012", "Laptop");
            var kimFp = Pgp.Fp(kimRing.GetPublicKey());
            PgpPeers.Offer(A.P, "kim@example.net", Pub230(kimRing), "import"); PgpPeers.Offer(A.P, "kim.park@work.example", Pub230(kimRing), "import");   // one key, two addresses (two user ids)
            PgpPeers.Offer(A.P, "sam@example.org", Pub230(samRing), "import");
            A.Sync(); B.Sync();
            Ok(PgpPeers.Find(B.P, "kim@example.net") != null && PgpPeers.Find(B.P, "kim.park@work.example") != null, "2.3 remove: B has Kim's key for both addresses");
            PgpPeers.Remove(A.P, "kim.park@work.example");
            Ok(A.P.PgpDropped.Contains(kimFp + "|kim.park@work.example") && !A.P.PgpRemoved.Contains(kimFp), "2.3 remove: one address off a key that still has another - only that address");
            A.Sync(); B.Sync();
            Ok(PgpPeers.Find(B.P, "kim.park@work.example") == null && PgpPeers.Find(B.P, "kim@example.net") != null, "2.3 remove: ...gone on B for that address, kept for the other");
            Ok(Quiet230(A) == 0 && Quiet230(B) == 0, "2.3 remove: ...and it settles");
            PgpPeers.Remove(B.P, "kim@example.net");
            Ok(B.P.PgpRemoved.Contains(kimFp), "2.3 remove: the last address - the whole key is removed");
            B.Sync(); Ok(B.St.Fields.Any(f => f.T == "pgpkey" && f.I == kimFp && f.F == "_del" && f.V == "true") && !B.P.PgpRemoved.Contains(kimFp), "2.3 remove: ...a tombstone goes out (then this PC forgets the note)");
            A.Sync();
            Ok(PgpPeers.Find(A.P, "kim@example.net") == null && !A.P.PgpSyncKeys.Any(k => k.Fp == kimFp) && PgpPeers.Find(A.P, "sam@example.org") != null, "2.3 remove: ...and it's removed on A too (Sam's key stays)");
            // added again on A: back everywhere
            PgpPeers.Offer(A.P, "kim@example.net", Pub230(kimRing), "attached"); A.Sync(); B.Sync();
            Ok(PgpPeers.Find(B.P, "kim@example.net") != null && B.St.Fields.Any(f => f.T == "pgpkey" && f.I == kimFp && f.F == "_del" && f.V == "false"), "2.3 remove: added again - it comes back on B");
            // a PC that lost a key without removing it (an older copy of its profile) doesn't delete it elsewhere
            lock (B.P) B.P.PgpPeers.RemoveAll(x => x.Email == "sam@example.org"); B.Sync(); A.Sync();
            Ok(PgpPeers.Find(A.P, "sam@example.org") != null && !A.St.Fields.Any(f => f.T == "pgpkey" && f.I == Pgp.Fp(samRing.GetPublicKey()) && f.F == "_del"), "2.3 remove: a key that's merely missing on B is never deleted on A");
        }

        // ---------------- a 2.2 PC (no pgpkey type) in the same sync, then updated to 2.3
        static void OldVersionTests230()
        {
            long clock = 1767400000000; Hlc.NowMs = () => clock += 1000;
            PgpLab("old230"); Rings220();
            var folder = Fresh("sync230-old"); var seed = SyncEngine.NewSeed(); SyncEngine.Create(folder, seed, 1);
            var dNew = Dev230(folder, seed, "d2300000021", "2.3 PC"); PgpPeers.Offer(dNew.P, "sam@example.org", Pub230(samRing), "import");
            Eq<string>(null, dNew.Sync(), "2.3 old: 2.3 shares Sam's key");
            var t = SyncTypes.Find(PgpKeySync.Type); var at = SyncTypes.All.IndexOf(t); SyncTypes.All.Remove(t); Dev dOld;
            try
            {
                dOld = Dev230(folder, seed, "d2200000022", "2.2 PC"); Eq<string>(null, dOld.Sync(), "2.3 old: a 2.2 PC syncs without a problem");
                Ok(dOld.St.Fields.Count(f => f.T == "pgpkey") == 5 && dOld.P.PgpPeers.Count == 0, "2.3 old: ...ignores the type but keeps its fields");
                Ok(dOld.E().Compact(true), "2.3 old: ...compacts");
            }
            finally { SyncTypes.All.Insert(at, t); }
            Eq<string>(null, dOld.Sync(), "2.3 old: the 2.2 PC, now 2.3, syncs");
            Ok(PgpPeers.Find(dOld.P, "sam@example.org") != null && !dOld.St.Fields.Any(f => f.T == "pgpkey" && f.F == "_del"), "2.3 old: ...learns Sam's key and writes no tombstone");
            Eq<string>(null, dNew.Sync(), "2.3 old: the first PC syncs"); Ok(PgpPeers.Find(dNew.P, "sam@example.org") != null, "2.3 old: ...and still has it");
        }

        // ---------------- on screen
        static void UiTests230()
        {
            EnsureApp200(); Snap.On = true;
            Profile p; MailStore store; var c = UiController200(out p, out store);
            MailSettings.OverrideDir = Fresh("pgp-ui230"); Directory.CreateDirectory(MailSettings.OverrideDir); PgpStore.Reset(); Pgp.Book = p; Rings220();
            PgpStore.Add(Pgp.Generate("Alex Rivera", "alex@example.test", Pass220, false));
            PgpPeers.Offer(p, "kim@example.net", Pub230(kimRing), "import");
            lock (p) p.PgpPeers.Add(new PgpPeer { Email = "sam@example.org", Fp = Pgp.Fp(samRing.GetPublicKey()), Key = Pub230(samRing), Source = "sync", Added = DateTime.Now.ToString("s") });
            var w = new MainWindow(c); c.Main = w; w.Show("settings"); var texts = TextsIn((DependencyObject)w.Content);
            Ok(texts.Any(x => x == "from your other PC (Hallow Email Sync)"), "2.3 ui: a key from Sync says \"from your other PC (Hallow Email Sync)\"");
            Ok(texts.Any(x => x != null && x.StartsWith("1 of these came from your other PC through Hallow Email Sync")), "2.3 ui: the keys page says which keys came from Sync");
            Ok(texts.Any(x => x != null && x.Contains("never your own secret keys or passphrases")), "2.3 ui: ...and that secret keys and passphrases never go");
            Ok(texts.Any(x => x != null && x.StartsWith("Hide the subject of encrypted mail")) && texts.Any(x => x != null && x.Contains("its subject (protected headers")), "2.3 ui: the Hide the subject switch, and what PGP protects now");
            var un = A11y.Unnamed(w.Content); Ok(un.Count == 0, "2.3 accessibility: Settings > Encryption - every control named" + (un.Count == 0 ? "" : ": " + string.Join(", ", un.Take(4))));
            Ok(PgpUi.SyncText(c, p.PgpPeers).Contains("With Hallow Email Sync on"), "2.3 ui: with Sync off it says what turning it on would do");
            c.S.WhatsNewSeen = "pending:" + Program.Version; w.Show("inbox"); w.Rebuild(); texts = TextsIn((DependencyObject)w.Content);
            Ok(texts.Contains("What's new in Hallow Email " + Program.Version) && Welcome.New[0][0] == "A new look" && Welcome.New[1][0] == "Encrypted subjects" && Welcome.New[2][0] == "PGP keys on all your PCs", "2.3 what's new: the card leads with 2.5's look, then encrypted subjects and keys in Sync");
            Ok(Welcome.History[0][0] == "2.5" && Welcome.History[1][0] == "2.4" && Welcome.History[2][0] == "2.3", "2.3 what's new: the version history has 2.5 on top");
            Welcome.Dismiss(c.S);
        }
        static void VersionTests230()
        {
            Eq("2.5", Program.Version, "2.3 version");
            var exe = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(Run).Assembly.Location), "..", "HallowEmail.exe"));
            Eq("2.5.0.0", FileVersionInfo.GetVersionInfo(exe).FileVersion, "2.3 version: HallowEmail.exe's FileVersion");
        }
    }
}
