// Hallow Email 2.1 tests: DKIM / DMARC (RFC 6376 canonicalisation, signatures from keys made here, a fake resolver - never real DNS),
// masked addresses over the pipe (a stand-in Cloudflare), Send later while closed (a memory scheduler - never Task Scheduler, and the
// real exe's --due run against the local SMTP stand-in), calendar sharing, working hours and timeboxing (stand-in Graph / Google),
// Block sender and Report phishing (stand-in Gmail / Graph, the Sieve text), the "blocked" sync record and its vector, the 2.1
// windows and start-up with 2.0 and 1.9 data.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MimeKit;

namespace HallowEmail.Tests
{
    public class FakeClipboard210 : IClipboard { public string Last; public void SetText(string t) { Last = t; } }
    // DNS TXT records by name; AllDown = every lookup fails as "couldn't ask"
    public class FakeDns210 : IDnsResolver
    {
        public readonly Dictionary<string, List<string>> Records = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        public bool AllDown; public int Asked;
        public void Add(string name, string txt) { List<string> l; if (!Records.TryGetValue(name, out l)) Records[name] = l = new List<string>(); l.Add(txt); }
        public DnsAnswer Txt(string name)
        {
            Interlocked.Increment(ref Asked);
            if (AllDown) return new DnsAnswer { Error = "timed out" };
            List<string> l; return Records.TryGetValue(name, out l) ? new DnsAnswer { Txt = l.ToList() } : new DnsAnswer { NotFound = true };
        }
    }

    public static partial class Run
    {
        static void Tests210()
        {
            var keepClock = Cal.Clock; var keepSnap = Snap.On; var keepDns = Dkim.Dns;
            foreach (var t in new Action[] { CanonTests210, DkimTests210, DmarcTests210, MaskedTests210, DueTests210, ShareTests210, WorkTests210, BlockTests210, SyncTests210, SettingsTests210, UiTests210, DueRunTests210, StartupTests210 })
            {
                if (Only.Count > 0 && !Only.Contains(t.Method.Name)) continue;
                try { t(); } catch (Exception e) { Ok(false, "2.1 " + t.Method.Name + " threw " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace); }
                finally { Cal.Clock = keepClock; Snap.On = keepSnap; Dkim.Dns = keepDns; Auth210.Forget(); }
            }
        }
        static readonly Encoding L1 = Encoding.GetEncoding(28591);
        static bool loadedHooked210; static Action<Window> OnLoaded210;   // a window that loads while a masked-address request waits

        // ---------------- canonicalisation: RFC 6376 section 3.4.5's example, and the empty-body hashes
        static void CanonTests210()
        {
            var raw = Dkim.Split(L1.GetBytes("A: X\r\nB : Y\t\r\n\tZ  \r\n\r\n C \r\nD \t E\r\n\r\n\r\n"));
            Eq("a:X\r\nb:Y Z\r\n", string.Concat(raw.Headers.Select(h => Dkim.HeaderRelaxed(h.Value))), "2.1 dkim: relaxed header canonicalisation matches RFC 6376 3.4.5");
            Eq("A: X\r\nB : Y\t\r\n\tZ  \r\n", string.Concat(raw.Headers.Select(h => Dkim.HeaderSimple(h.Value))), "2.1 dkim: simple header canonicalisation keeps every byte (RFC 6376 3.4.5)");
            Eq(" C\r\nD E\r\n", L1.GetString(Dkim.BodyRelaxed(raw.Body)), "2.1 dkim: relaxed body canonicalisation matches RFC 6376 3.4.5");
            Eq(" C \r\nD \t E\r\n", L1.GetString(Dkim.BodySimple(raw.Body)), "2.1 dkim: simple body canonicalisation matches RFC 6376 3.4.5");
            Func<byte[], string> sha = b => { using (var h = SHA256.Create()) return Convert.ToBase64String(h.ComputeHash(b)); };
            Eq("frcCV1k9oG9oKj3dpUqdJg1PxRT2RSN/XKdLCPjaYaY=", sha(Dkim.BodySimple(new byte[0])), "2.1 dkim: an empty body, simple - the well-known sha256 body hash (one CRLF)");
            Eq("47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU=", sha(Dkim.BodyRelaxed(new byte[0])), "2.1 dkim: an empty body, relaxed - the well-known sha256 body hash (nothing)");
            Eq("frcCV1k9oG9oKj3dpUqdJg1PxRT2RSN/XKdLCPjaYaY=", sha(Dkim.BodySimple(L1.GetBytes("\r\n\r\n\r\n"))), "2.1 dkim: trailing empty lines don't count (simple)");
            var t = Dkim.Tags(" v=1; a=rsa-sha256 ;\r\n\tbh = abc ; b=x y z;");
            Ok(t["v"] == "1" && t["a"] == "rsa-sha256" && t["bh"] == "abc" && t["b"] == "x y z" && !t.ContainsKey("!dup"), "2.1 dkim: tag lists - spaces and folding around tags ignored");
            Ok(Dkim.Tags("a=1; a=2").ContainsKey("!dup"), "2.1 dkim: a repeated tag is noticed (makes the signature invalid)");
            var lf = Dkim.Split(Encoding.ASCII.GetBytes("From: a@b.example\nSubject: x\n\nhi\n"));
            Ok(lf.Headers.Count == 2 && L1.GetString(lf.Body) == "hi\r\n", "2.1 dkim: a message cached with bare LF line ends is read as CRLF");
        }

        // ---------------- an independent signer (written from RFC 6376, not using the app's code) and a DER encoder for the key record
        static byte[] DerLen210(int n) { if (n < 128) return new[] { (byte)n }; var b = new List<byte>(); while (n > 0) { b.Insert(0, (byte)(n & 0xff)); n >>= 8; } b.Insert(0, (byte)(0x80 | b.Count)); return b.ToArray(); }
        static byte[] Tlv210(byte tag, byte[] v) { return new[] { tag }.Concat(DerLen210(v.Length)).Concat(v).ToArray(); }
        static byte[] DerInt210(byte[] x) { int i = 0; while (i < x.Length - 1 && x[i] == 0) i++; var v = x.Skip(i).ToArray(); if ((v[0] & 0x80) != 0) v = new byte[] { 0 }.Concat(v).ToArray(); return Tlv210(2, v); }
        static byte[] RsaPub210(RSAParameters k) { return Tlv210(0x30, DerInt210(k.Modulus).Concat(DerInt210(k.Exponent)).ToArray()); }
        static byte[] Spki210(RSAParameters k)
        {
            var alg = Tlv210(0x30, new byte[] { 0x06, 0x09, 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x01, 0x01, 0x01, 0x05, 0x00 });
            return Tlv210(0x30, alg.Concat(Tlv210(0x03, new byte[] { 0 }.Concat(RsaPub210(k)).ToArray())).ToArray());
        }
        static string KeyRecord210(RSACryptoServiceProvider k, string extra = "") { return "v=DKIM1; k=rsa;" + extra + " p=" + Convert.ToBase64String(Spki210(k.ExportParameters(false))); }
        static string RelaxH210(string field) { int c = field.IndexOf(':'); return field.Substring(0, c).Trim().ToLowerInvariant() + ":" + Regex.Replace(field.Substring(c + 1).Replace("\r\n", ""), "[ \t]+", " ").Trim() + "\r\n"; }
        static string BodyCanon210(string body, bool relaxed)
        {
            if (!relaxed) { while (body.EndsWith("\r\n\r\n")) body = body.Substring(0, body.Length - 2); if (!body.EndsWith("\r\n")) body += "\r\n"; return body; }
            var lines = body.Split(new[] { "\r\n" }, StringSplitOptions.None).Select(l => Regex.Replace(l, "[ \t]+", " ").TrimEnd(' ')).ToList();
            while (lines.Count > 0 && lines[lines.Count - 1] == "") lines.RemoveAt(lines.Count - 1);
            return lines.Count == 0 ? "" : string.Join("\r\n", lines) + "\r\n";
        }
        static string Sign210(string msg, RSACryptoServiceProvider key, string d, string s, string canon, bool sha1, string[] h, int l = -1, string algo = null)
        {
            int i = msg.IndexOf("\r\n\r\n"); var head = msg.Substring(0, i + 2); var body = msg.Substring(i + 4);
            var hc = canon.Split('/')[0]; var bc = canon.Split('/')[1];
            var cb = BodyCanon210(body, bc == "relaxed"); if (l >= 0) cb = cb.Substring(0, l);
            byte[] bh; using (var ha = sha1 ? (HashAlgorithm)SHA1.Create() : SHA256.Create()) bh = ha.ComputeHash(L1.GetBytes(cb));
            var sigH = "DKIM-Signature: v=1; a=" + (algo ?? (sha1 ? "rsa-sha1" : "rsa-sha256")) + "; c=" + canon + "; d=" + d + "; s=" + s + ";\r\n\th=" + string.Join(":", h) + (l >= 0 ? "; l=" + l : "") + "; bh=" + Convert.ToBase64String(bh) + ";\r\n\tb=";
            var fields = new List<string>();
            foreach (var line in head.Split(new[] { "\r\n" }, StringSplitOptions.None)) { if (line.Length == 0) continue; if (line[0] == ' ' || line[0] == '\t') fields[fields.Count - 1] += "\r\n" + line; else fields.Add(line); }
            var sb = new StringBuilder(); var used = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in h)
            {
                var all = fields.Where(f => f.Substring(0, f.IndexOf(':')).Trim().Equals(n, StringComparison.OrdinalIgnoreCase)).ToList(); int k; used.TryGetValue(n, out k);
                if (k < all.Count) { var f = all[all.Count - 1 - k]; sb.Append(hc == "relaxed" ? RelaxH210(f) : f + "\r\n"); }
                used[n] = k + 1;
            }
            var selfC = hc == "relaxed" ? RelaxH210(sigH) : sigH + "\r\n"; sb.Append(selfC.Substring(0, selfC.Length - 2));
            var sig = key.SignData(L1.GetBytes(sb.ToString()), sha1 ? "SHA1" : "SHA256");
            return sigH + Convert.ToBase64String(sig) + "\r\n" + msg;
        }
        const string Msg210 = "From: Sam Lee <sam@mail.example.com>\r\nTo: alex@example.test\r\nSubject:  Lunch   plans\r\nDate: Mon, 7 Dec 2026 10:00:00 +0000\r\nMessage-ID: <lunch.1@mail.example.com>\r\n\r\nHi Alex,\r\n  see you at   noon. \r\n\r\n\r\n";
        static readonly string[] H210 = { "from", "to", "subject", "date", "message-id" };
        static RSACryptoServiceProvider key210, key210b;
        static RSACryptoServiceProvider Key210() { if (key210 == null) { key210 = new RSACryptoServiceProvider(1024); key210b = new RSACryptoServiceProvider(1024); } return key210; }

        static void DkimTests210()
        {
            var k = Key210(); var dns = new FakeDns210(); dns.Add("s1._domainkey.example.com", KeyRecord210(k));
            Func<string, DkimSig> one = m => { var l = Dkim.Verify(L1.GetBytes(m), dns); return l.Count == 1 ? l[0] : null; };
            foreach (var c in new[] { "simple/simple", "relaxed/relaxed", "relaxed/simple", "simple/relaxed" })
            {
                var sig = one(Sign210(Msg210, k, "example.com", "s1", c, false, H210));
                Ok(sig != null && sig.Status == "pass" && sig.Domain == "example.com" && !sig.Weak, "2.1 dkim: rsa-sha256 " + c + " - a signature made with a key made here checks out" + (sig == null ? "" : " (" + sig.Status + " " + sig.Why + ")"));
            }
            var signed = Sign210(Msg210, k, "example.com", "s1", "relaxed/relaxed", false, H210);
            var s2 = one(signed.Replace("noon", "nine")); Ok(s2.Status == "fail" && s2.Why.Contains("changed"), "2.1 dkim: the body changed after signing - fails, in plain words (" + s2.Why + ")");
            s2 = one(signed.Replace("Lunch   plans", "Pay this invoice")); Ok(s2.Status == "fail", "2.1 dkim: a signed header changed - fails");
            s2 = one(signed.Replace("Lunch   plans", "Lunch plans")); Ok(s2.Status == "pass", "2.1 dkim: relaxed - spaces changed in a signed header still pass");
            s2 = one("X-Spam-Score: 0\r\n" + signed); Ok(s2.Status == "pass", "2.1 dkim: an unsigned header added on the way - still passes");
            var over = Sign210(Msg210, k, "example.com", "s1", "relaxed/relaxed", false, new[] { "from", "to", "subject", "subject", "date" });
            Ok(one(over).Status == "pass" && one(over.Replace("Subject:  Lunch", "Subject: Urgent\r\nSubject:  Lunch")).Status == "fail", "2.1 dkim: a header named twice in h= (oversigned) - an added copy fails");
            var bodyLen = BodyCanon210(Msg210.Substring(Msg210.IndexOf("\r\n\r\n") + 4), true).Length;
            var part = Sign210(Msg210, k, "example.com", "s1", "relaxed/relaxed", false, H210, bodyLen);
            var added = part.TrimEnd('\r', '\n') + "\r\nP.S. click here: http://bad.example/\r\n";
            s2 = one(added); Ok(s2.Status == "pass" && s2.Partial && Auth210.Lines(new AuthVerdict { Sigs = new List<DkimSig> { s2 }, Dmarc = "pass" }).Any(x => x.Contains("could have been added")), "2.1 dkim: l= - text added after the signed part still passes, but it's flagged (only the first part is signed)");
            Ok(one(part.Replace("see you at   noon. \r\n", "")).Status == "fail", "2.1 dkim: l= longer than the body - fails");
            s2 = one(Sign210(Msg210, k, "example.com", "s1", "relaxed/relaxed", true, H210)); Ok(s2.Status == "pass" && s2.Weak, "2.1 dkim: rsa-sha1 - checked, and called weak");
            var dnsH = new FakeDns210(); dnsH.Add("s1._domainkey.example.com", KeyRecord210(k, " h=sha256;"));
            Ok(Dkim.Verify(L1.GetBytes(Sign210(Msg210, k, "example.com", "s1", "relaxed/relaxed", true, H210)), dnsH)[0].Status == "permerror", "2.1 dkim: a key record that only allows sha256 refuses an rsa-sha1 signature");
            var ed = "DKIM-Signature: v=1; a=ed25519-sha256; c=relaxed/relaxed; d=example.com; s=ed1; h=from:to:subject; bh=2jUSOH9NhtVGCQWNr9BrIAPreKQjO6Sn7XIkfJVOzv8=; b=/gCrinpcQOoIfuHNQIbq4pgh9kyIK3AQUdt9OdqQehSwhEIug4D11BusFa3bT3FY5OsU7ZbnKELq+eXdp1Q1Dw==\r\n" + Msg210;
            s2 = one(ed); Ok(s2.Status == "unsupported" && s2.Why.Contains("Ed25519"), "2.1 dkim: an Ed25519 signature (RFC 8463) - \"can't check here\", not a failure");
            Ok(one(Sign210(Msg210, k, "example.com", "nokey", "relaxed/relaxed", false, H210)).Status == "permerror", "2.1 dkim: no key published for the selector - a broken signature");
            var dns2 = new FakeDns210(); dns2.Add("s1._domainkey.example.com", "v=DKIM1; k=rsa; p=");
            Ok(Dkim.Verify(L1.GetBytes(signed), dns2)[0].Why.Contains("withdrawn"), "2.1 dkim: an empty p= - the key was withdrawn");
            using (var small = new RSACryptoServiceProvider(512))
            {
                var dns3 = new FakeDns210(); dns3.Add("s1._domainkey.example.com", KeyRecord210(small));
                var r = Dkim.Verify(L1.GetBytes(Sign210(Msg210, small, "example.com", "s1", "relaxed/relaxed", false, H210)), dns3)[0];
                Ok(r.Status == "permerror" && r.Why.Contains("too short"), "2.1 dkim: a 512-bit key isn't trusted");
            }
            var dns4 = new FakeDns210(); dns4.Add("s1._domainkey.example.com", "v=DKIM1; p=" + Convert.ToBase64String(RsaPub210(k.ExportParameters(false))));
            Ok(Dkim.Verify(L1.GetBytes(signed), dns4)[0].Status == "pass", "2.1 dkim: a key published as a bare RSAPublicKey also works");
            var down = new FakeDns210(); down.AllDown = true;
            s2 = Dkim.Verify(L1.GetBytes(signed), down)[0]; Ok(s2.Status == "temperror", "2.1 dkim: DNS can't be reached - \"couldn't check\" (temperror), not a failure");
            var wrongKey = new FakeDns210(); wrongKey.Add("s1._domainkey.example.com", KeyRecord210(key210b));
            Ok(Dkim.Verify(L1.GetBytes(signed), wrongKey)[0].Status == "fail", "2.1 dkim: signed with a different key than the one published - fails");
            Ok(one(signed.Replace("v=1;", "v=2;")).Status == "permerror", "2.1 dkim: a version other than 1 - a broken signature");
            Ok(one(Sign210(Msg210, k, "example.com", "s1", "relaxed/relaxed", false, new[] { "to", "subject" })).Why.Contains("From"), "2.1 dkim: h= without From - a broken signature");
            Ok(one(signed.Replace("a=rsa-sha256", "a=rsa-md5")).Status == "permerror", "2.1 dkim: an unknown method - a broken signature");
            var dnsM = new FakeDns210(); dnsM.Add("s1._domainkey.example.com", KeyRecord210(k)); dnsM.Add("m1._domainkey.mailer.example", KeyRecord210(key210b));
            var both = Sign210(Sign210(Msg210, key210b, "mailer.example", "m1", "relaxed/relaxed", false, H210), k, "example.com", "s1", "relaxed/relaxed", false, H210);
            var l2 = Dkim.Verify(L1.GetBytes(both), dnsM); Ok(l2.Count == 2 && l2.All(x => x.Status == "pass"), "2.1 dkim: two signatures (the sender's and the mailing service's) - both checked");
            var oneBad = "DKIM-Signature: v=1; a=rsa-sha256; d=example.com; s=s1; h=from; bh=AAAA; b=AAAA\r\n" + signed;
            var l3 = Dkim.Verify(L1.GetBytes(oneBad), dnsM); var v3 = Auth210.Check(L1.GetBytes(oneBad), null, dnsM);
            Ok(l3.Count == 2 && l3.Count(x => x.Status == "pass") == 1 && v3.Best.Status == "pass", "2.1 dkim: one broken signature and one good one - the good one counts");
            var many = signed; for (int i = 0; i < 7; i++) many = "DKIM-Signature: v=1; a=rsa-sha256; d=x" + i + ".example; s=s; h=from; bh=AAAA; b=AAAA\r\n" + many;
            Ok(Dkim.Verify(L1.GetBytes(many), dnsM).Count == Dkim.MaxSigs, "2.1 dkim: at most " + Dkim.MaxSigs + " signatures are checked (no slow-down from a pile of them)");
            // the cache in front of DNS
            var inner = new FakeDns210(); inner.Add("a.example", "x"); var now = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
            var cache = new CachedResolver(inner) { Clock = () => now };
            cache.Txt("a.example"); cache.Txt("A.example"); cache.Txt("none.example"); cache.Txt("none.example");
            Ok(inner.Asked == 2, "2.1 dns: answers (found and not found) are kept - the same name isn't asked twice");
            now = now.AddMinutes(11); cache.Txt("a.example"); cache.Txt("none.example"); Ok(inner.Asked == 3, "2.1 dns: \"not found\" is asked again after 10 minutes; a found record is kept for an hour");
            now = now.AddHours(1); cache.Txt("a.example"); Ok(inner.Asked == 4, "2.1 dns: ...and the found one again after an hour");
            inner.AllDown = true; cache.Clear(); cache.Txt("a.example"); cache.Txt("a.example"); Ok(inner.Asked == 6, "2.1 dns: a failed lookup isn't kept - the next one tries again");
            Ok(new NoDnsResolver().Txt("example.com").Error != null, "2.1 dns: test mode (HALLOW_EMAIL_TESTDIR) has no DNS at all");
        }

        static void DmarcTests210()
        {
            Eq("example.co.uk", Auth210.Org("mail.news.example.co.uk"), "2.1 dmarc: the organisational domain uses the public suffix list (co.uk)");
            Eq("example.com", Auth210.Org("a.b.example.com"), "2.1 dmarc: ...and a plain one");
            Eq("example.com.au", Auth210.Org("example.com.au"), "2.1 dmarc: ...com.au");
            Ok(Auth210.Aligned("mail.example.com", "example.com", false) && !Auth210.Aligned("mail.example.com", "example.com", true) && !Auth210.Aligned("example.co.uk", "other.co.uk", false), "2.1 dmarc: alignment - relaxed allows sub-domains, strict doesn't, and two sites under co.uk never align");
            var k = Key210(); var dns = new FakeDns210(); dns.Add("s1._domainkey.example.com", KeyRecord210(k));
            dns.Add("_dmarc.example.com", "v=DMARC1; p=reject; sp=quarantine; rua=mailto:d@example.com");
            var signed = Sign210(Msg210, k, "example.com", "s1", "relaxed/relaxed", false, H210);
            var m = new MailItem { FromAddr = "sam@mail.example.com", Account = "a", Folder = "INBOX", Uid = 1 };
            var v = Auth210.Check(L1.GetBytes(signed), m, dns);
            Ok(v.Dmarc == "pass" && v.FromDomain == "mail.example.com" && v.OrgDomain == "example.com" && v.Policy == "quarantine" && Auth210.Headline(v).Contains("vouches"), "2.1 dmarc: signed by example.com, From mail.example.com - relaxed alignment passes; the policy for sub-domains is sp=");
            var dnsS = new FakeDns210(); dnsS.Add("s1._domainkey.example.com", KeyRecord210(k)); dnsS.Add("_dmarc.example.com", "v=DMARC1; p=reject; adkim=s");
            v = Auth210.Check(L1.GetBytes(signed), m, dnsS); Ok(v.Dmarc == "fail" && v.Policy == "reject" && Auth210.Headline(v).Contains("refused"), "2.1 dmarc: adkim=s - a sub-domain From doesn't align; fails, and says the domain asks for it to be refused");
            var fake = signed.Replace("From: Sam Lee <sam@mail.example.com>", "From: PayPal <service@paypal.example>");
            var dnsP = new FakeDns210(); dnsP.Add("s1._domainkey.example.com", KeyRecord210(k)); dnsP.Add("_dmarc.paypal.example", "v=DMARC1; p=reject");
            v = Auth210.Check(L1.GetBytes(fake), new MailItem { FromAddr = "service@paypal.example" }, dnsP);
            Ok(v.Dmarc == "fail" && Auth210.Headline(v).Contains("paypal.example"), "2.1 dmarc: From changed to someone else - the signature breaks and DMARC fails: " + Auth210.Headline(v));
            var hints = Phish.Check(new MailItem { FromAddr = "service@paypal.example", FromName = "PayPal" }, true, v);
            Ok(hints.Any(h => h.Level == "red" && h.Text.Contains("DMARC")), "2.1 dmarc: the reader's Security card shows it in red");
            var unsigned = "From: news@example.org\r\nSubject: hi\r\n\r\nhello\r\n";
            var dnsO = new FakeDns210(); dnsO.Add("_dmarc.example.org", "v=DMARC1; p=none");
            v = Auth210.Check(L1.GetBytes(unsigned), new MailItem { FromAddr = "news@example.org", AuthResults = "mx.example.test; spf=pass smtp.mailfrom=bounce.example.org" }, dnsO);
            Ok(v.Dmarc == "pass" && v.Spf == "pass" && v.SpfDomain == "bounce.example.org" && v.DmarcWhy.Contains("SPF"), "2.1 dmarc: no signature, but SPF passed for an aligned domain (from the headers) - passes");
            v = Auth210.Check(L1.GetBytes(signed.Replace("sam@mail.example.com", "sam@nopolicy.example")), new MailItem { FromAddr = "sam@nopolicy.example" }, dns);
            Ok(v.Dmarc == "none" && Auth210.Headline(v).Contains("no DMARC policy"), "2.1 dmarc: no policy published - says so, doesn't call it fake");
            var dnsTwo = new FakeDns210(); dnsTwo.Add("_dmarc.two.example", "v=DMARC1; p=reject"); dnsTwo.Add("_dmarc.two.example", "v=DMARC1; p=none");
            Ok(Auth210.Check(L1.GetBytes("From: a@two.example\r\n\r\nx\r\n"), null, dnsTwo).Dmarc == "none", "2.1 dmarc: two DMARC records - as if none (RFC 7489)");
            var down = new FakeDns210(); down.AllDown = true; v = Auth210.Check(L1.GetBytes(signed), m, down);
            Ok(v.Dmarc == "unknown" && v.Offline && Auth210.Headline(v).Contains("doesn't mean it's fake") && !Phish.Check(m, false, v).Any(h => h.Level == "red"), "2.1 dmarc: offline - \"couldn't check\", never red, never \"fake\"");
            var dnsE = new FakeDns210(); dnsE.Add("_dmarc.example.com", "v=DMARC1; p=reject");
            var edOnly = "DKIM-Signature: v=1; a=ed25519-sha256; c=relaxed/relaxed; d=example.com; s=ed1; h=from:to:subject; bh=AAAA; b=AAAA\r\n" + Msg210;
            v = Auth210.Check(L1.GetBytes(edOnly), m, dnsE); Ok(v.Dmarc == "unknown" && v.DmarcWhy.Contains("Ed25519"), "2.1 dmarc: only an Ed25519 signature - can't check here (not \"fail\")");
            Ok(Auth210.Check(L1.GetBytes("From: a@x.example\r\nFrom: b@y.example\r\n\r\nx\r\n"), null, dns).Dmarc == "unknown", "2.1 dmarc: two From lines - can't tell who it's from");
            var mP = new MailItem { FromAddr = "service@paypal.example", FromName = "PayPal", AuthResults = "mx.example.test; dkim=pass header.d=paypal.example; dmarc=pass header.from=paypal.example" };
            v = Auth210.Check(L1.GetBytes(fake), mP, dnsP);
            Ok(v.Provider == "pass" && Auth210.Disagree(v) != null && Phish.Check(mP, false, v).Any(h => h.Level == "amber" && h.Text.Contains("Your provider says")), "2.1 dmarc: the provider says pass, this PC says fail - the reader says they disagree");
            var mA = new MailItem { FromAddr = "sam@mail.example.com", AuthResults = "mx; dmarc=pass" };
            v = Auth210.Check(L1.GetBytes(signed), mA, dns);
            Ok(Phish.Check(mA, false, v).Any(h => h.Text.StartsWith("Second opinion")), "2.1 dmarc: when they agree, the provider's checks are shown as a second opinion");
            Ok(Phish.Check(new MailItem { FromAddr = "x@y.example", AuthResults = "mx; dmarc=fail" }, false).Any(h => h.Level == "red"), "2.1 dmarc: without this PC's verdict the 2.0 behaviour stays (provider's dmarc=fail is red)");
            Auth210.Forget(); var mm = new MailItem { Account = "a", Folder = "INBOX", UidValidity = 1, Uid = 77, FromAddr = "sam@mail.example.com" };
            Auth210.For(mm, L1.GetBytes(signed), down); Ok(Auth210.Cached(mm) == null, "2.1 dmarc: an offline result isn't kept (checked again next time)");
            Auth210.For(mm, L1.GetBytes(signed), dns); Ok(Auth210.Cached(mm) != null && Auth210.Cached(mm).Dmarc == "pass", "2.1 dmarc: a real answer is kept for the message");
        }

        // ---------------- masked addresses: the pipe asks first; nothing is made without a yes
        static void MaskedTests210()
        {
            var http = new FakeHttp(); int n = 0;
            http.Answer = (m, p, a, b) =>
            {
                if (a != "Bearer cf-test-token") return Tuple.Create(403, "{\"success\":false,\"errors\":[{\"message\":\"Authentication error\"}]}");
                if (m == "POST" && p == "/zones/zone123/email/routing/rules") return Tuple.Create(200, "{\"success\":true,\"result\":{\"id\":\"rule" + (++n) + "\"}}");
                if (m == "PUT" && p.StartsWith("/zones/zone123/email/routing/rules/")) return Tuple.Create(200, "{\"success\":true,\"result\":{}}");
                if (m == "DELETE") return Tuple.Create(200, "{\"success\":true,\"result\":{}}");
                return Tuple.Create(404, "{\"success\":false,\"errors\":[{\"message\":\"not found\"}]}");
            };
            Cloudflare.ApiOverride = http.Url.TrimEnd('/'); var keepAuto = Dialogs.AutoAnswer;
            try
            {
                Eq("shop.example", Masks.CleanSite("https://www.shop.example/signup?x=1"), "2.1 masked: the site from a sign-up URL");
                Ok(Masks.CleanSite("   ") == null && Masks.CleanSite("!!!") == null, "2.1 masked: nothing usable - refused");
                var p = new Profile(); p.Fix(); p.CfZone = "mydomain.example"; p.CfZoneId = "zone123"; p.CfForwardTo = "me@example.test";
                var c = Snap160(p, new MailStore(Path.Combine(Out, "unused210m")) { Memory = true });
                Secrets.Set("cf", null);
                Eq("error not-set-up", Masks.Request(c, null, "shop.example", t => true), "2.1 masked: pipe - not set up yet (no Cloudflare token)");
                Secrets.Set("cf", "cf-test-token");
                Eq("error bad-site", Masks.Request(c, null, "  ", t => true), "2.1 masked: pipe - no site");
                string asked = null; var before = http.Requests.Count;
                Eq("error declined", Masks.Request(c, null, "shop.example", t => { asked = t; return false; }), "2.1 masked: pipe - you said no");
                Ok(asked == "Make a masked address for shop.example?" && http.Requests.Count == before && p.MaskedAddresses.Count == 0, "2.1 masked: it asked \"Make a masked address for shop.example?\" and made nothing after No");
                AppLock.Locked = true; try { Eq("error locked", Masks.Request(c, null, "shop.example", t => true), "2.1 masked: pipe - the lock screen is up: refused, nothing asked"); } finally { AppLock.Locked = false; }
                var r = Masks.Request(c, System.Windows.Threading.Dispatcher.CurrentDispatcher, "https://shop.example/join", t => true);
                Ok(r.StartsWith("ok {") && p.MaskedAddresses.Count == 1 && r.Contains(p.MaskedAddresses[0].Address) && r.Contains("\"site\":\"shop.example\"") && p.MaskedAddresses[0].Source == "keys" && p.MaskedAddresses[0].Site == "shop.example", "2.1 masked: pipe - after Yes it's made through Cloudflare and the address comes back: " + r);
                Ok(Regex.IsMatch(p.MaskedAddresses[0].Address, @"^shop\.[0-9a-f]{8}@mydomain\.example$"), "2.1 masked: the address names the site");
                // nobody answers: the window can't even open here (this thread is busy waiting) - an error, nothing made, and it never opens late
                // (whether a window can be shown is set here, never taken from the test exe's own HALLOW_EMAIL_HEADLESS)
                EnsureApp200(); var disp = System.Windows.Threading.Dispatcher.CurrentDispatcher; var keepCan = Masks.CanShowWindow;
                Func<List<Window>> shown = () => Application.Current == null ? new List<Window>() : Application.Current.Windows.OfType<Window>().Where(x => x.IsVisible).ToList();
                Dialogs.AutoAnswer = null; var keepT = Masks.TimeoutMs; Masks.TimeoutMs = 300; string tr, tn, to = null;
                var shownBefore = shown();
                try
                {
                    Masks.CanShowWindow = () => false; tn = Masks.Request(c, disp, "nowin.example");
                    Masks.CanShowWindow = () => true; tr = Masks.Request(c, disp, "late.example");
                }
                finally { Masks.TimeoutMs = keepT; Dialogs.AutoAnswer = keepAuto; Masks.CanShowWindow = keepCan; }
                Eq("error no-window", tn, "2.1 masked: no window can be shown (headless) - \"error no-window\", nothing asked");
                var frame = new System.Windows.Threading.DispatcherFrame(); disp.BeginInvoke(new Action(() => frame.Continue = false), System.Windows.Threading.DispatcherPriority.Background); System.Windows.Threading.Dispatcher.PushFrame(frame);
                Ok(tr == "error timeout" && p.MaskedAddresses.Count == 1 && shown().Except(shownBefore).Count() == 0, "2.1 masked: no answer in time - \"error timeout\", nothing made, and no window opened late (" + tr + ")");
                // the window did open, nobody answered: at the deadline it's closed again and nothing is made (the pipe thread waits, the UI runs)
                Dialogs.AutoAnswer = null; Masks.TimeoutMs = 400; Masks.CanShowWindow = () => true; bool sawIt = false;
                try
                {
                    var f2 = new System.Windows.Threading.DispatcherFrame();
                    ThreadPool.QueueUserWorkItem(_ => { try { to = Masks.Request(c, disp, "open.example"); } finally { disp.BeginInvoke(new Action(() => f2.Continue = false)); } });
                    if (!loadedHooked210) { loadedHooked210 = true; EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s2, e2) => { var lw = OnLoaded210; if (lw != null) lw((Window)s2); })); }
                    OnLoaded210 = x => { if (!shownBefore.Contains(x)) sawIt = true; };
                    System.Windows.Threading.Dispatcher.PushFrame(f2);
                }
                finally { Masks.TimeoutMs = keepT; Dialogs.AutoAnswer = keepAuto; Masks.CanShowWindow = keepCan; OnLoaded210 = null; }
                Ok(to == "error timeout" && sawIt && shown().Except(shownBefore).Count() == 0 && p.MaskedAddresses.Count == 1, "2.1 masked: the question was shown, nobody answered - closed again at the deadline, \"error timeout\", nothing made (" + to + ", shown " + sawIt + ")");
                Masks.Create = (pp, s, src) => "Cloudflare said no (made up)";
                try { Eq("error cloudflare Cloudflare said no (made up)", Masks.Request(c, null, "other.example", t => true), "2.1 masked: Cloudflare fails - a plain error code with the reason"); } finally { Masks.Create = Masks.CreateFor; }
                var k = p.MaskedAddresses[0];
                Ok(Masks.SetOn(p, k, false) == null && k.Off && k.Kept && http.Requests.Last()[0] == "PUT" && http.Requests.Last()[3].Contains("\"enabled\":false"), "2.1 masked: Turn off - the rule is kept, disabled");
                Ok(Masks.SetOn(p, k, true) == null && !k.Off && http.Requests.Last()[3].Contains("\"enabled\":true"), "2.1 masked: Turn on - enabled again, same address");
                var old = new Masked { Address = "old.1234abcd@mydomain.example", RuleId = null, Note = "forum", Off = true, Created = "2025-01-01T00:00:00" }; p.MaskedAddresses.Add(old);
                Ok(Masks.SiteOf(old) == "forum" && Masks.SetOn(p, old, true) == null && !old.Off && old.RuleId != null && http.Requests.Last()[0] == "POST", "2.1 masked: a 2.0 address that was turned off (rule deleted) - Turn on makes a new rule; its note is the site");
                Ok(Masks.Delete(p, old) == null && !p.MaskedAddresses.Contains(old) && http.Requests.Last()[0] == "DELETE", "2.1 masked: Delete removes the rule and the address");
                var mail = new MailItem { Account = "u1", Folder = "INBOX", Uid = 5, FromAddr = "deals@shop.example", To = "\"Me\" <" + k.Address.ToUpperInvariant() + ">", Subject = "Your order", Date = DateTime.Now.ToString("s") };
                Ok(Masks.Via(p, mail) == "shop.example" && Masks.Via(p, new MailItem { To = "x" + k.Address }) == null, "2.1 masked: \"via shop.example\" on mail sent to the masked address (case doesn't matter; a longer address isn't it)");
                p.Accounts.Add(new Account { Id = "u1", Email = "alex@example.test", Name = "Alex", SendAs = new List<string>() });
                var st = ComposeWindow.ReplyState(c, mail, false, null);
                Ok(st != null && st.From == k.Address && st.Account == "u1", "2.1 masked: Reply goes from the masked address");
                Masks.SetOn(p, k, false); st = ComposeWindow.ReplyState(c, mail, false, null); Ok(st.From == "alex@example.test", "2.1 masked: ...not when it's turned off");
                Ok(Masks.Status(p)["off"].Equals(1) && Masks.Status(p)["on"].Equals(0), "2.1 masked: counts for status");
            }
            finally { Cloudflare.ApiOverride = null; http.Stop(); Dialogs.AutoAnswer = keepAuto; Secrets.Set("cf", null); }
        }

        // ---------------- Send later while closed: the scheduled task follows what's waiting (memory scheduler, never Task Scheduler)
        static void DueTests210()
        {
            var keep = DueTask.Scheduler; var sc = new MemoryScheduler(); DueTask.Scheduler = sc;
            try
            {
                var now = new DateTime(2026, 12, 7, 10, 0, 0);
                var p = new Profile(); p.Fix(); var s = new MailSettings();
                Ok(s.DueTaskOn && !s.DueExplained, "2.1 due: on by default, waiting for the one-time explanation");
                p.Outbox.Add(new Queued { Id = "q1", Account = "a1", SendAt = now.AddHours(2).ToString("o"), Subject = "Later" });
                DueTask.Sync(p, s, now); Ok(sc.At == null && !DueTask.IsArmed, "2.1 due: nothing is armed before you've seen the explanation");
                s.DueExplained = true; DueTask.Sync(p, s, now);
                Ok(sc.At == now.AddHours(2) && DueTask.IsArmed && sc.Exe != null, "2.1 due: armed for the Send later time");
                p.Snoozed.Add(new Snooze { Key = "k", Until = now.AddMinutes(30).ToString("s"), Subject = "Back soon", Account = "a1" });
                DueTask.Sync(p, s, now); Ok(sc.At == now.AddMinutes(30), "2.1 due: ...moved earlier for a snooze that comes back first");
                var arms = sc.Arms; DueTask.Sync(p, s, now); Ok(sc.Arms == arms, "2.1 due: the same time - not re-armed (no churn)");
                p.Outbox.Clear(); p.Snoozed.Clear(); DueTask.Sync(p, s, now); Ok(sc.At == null && !DueTask.IsArmed && sc.Disarms > 0, "2.1 due: nothing waiting - the task is removed");
                p.FollowUps.Add(new FollowUp { Id = "f1", Kind = "reply", Account = "a1", Due = now.AddDays(1).ToString("s"), Refs = new List<string>() });
                DueTask.Sync(p, s, now); Ok(sc.At == now.AddDays(1), "2.1 due: a follow-up arms it too");
                s.DueTaskOn = false; DueTask.Sync(p, s, now); Ok(sc.At == null, "2.1 due: turned off - removed");
                s.DueTaskOn = true; p.FollowUps.Clear();
                p.Outbox.Add(new Queued { Id = "past", Account = "a1", SendAt = now.AddMinutes(-5).ToString("o") });
                Ok(DueTask.Next(p, now) == now.AddMinutes(1), "2.1 due: something already due - the next run is in a minute (never in the past)");
                var late = new Queued { Id = "late", Account = "a1", SendAt = now.AddDays(-2).ToString("o"), Subject = "Old" };
                Ok(DueTask.TooLate(late, now) && !DueTask.TooLate(new Queued { SendAt = now.AddHours(-23).ToString("o") }, now) && !DueTask.TooLate(new Queued { SendAt = now.AddDays(-3).ToString("o"), Undoable = true }, now), "2.1 due: more than a day late counts as late (an undo-send hold never does)");
                late.OkLate = true; Ok(!DueTask.TooLate(late, now), "2.1 due: ...until you say send it");
                p.Outbox.Clear(); p.Outbox.Add(new Queued { Id = "late", Account = "a1", SendAt = DateTime.Now.AddDays(-2).ToString("o"), Subject = "Old", Mime = Convert.ToBase64String(Encoding.ASCII.GetBytes("From: a@example.test\r\nTo: b@example.test\r\nSubject: Old\r\n\r\nhi\r\n")) });
                p.Outbox.Add(new Queued { Id = "due", Account = "a1", SendAt = DateTime.Now.AddMinutes(-1).ToString("o"), Subject = "Now", Mime = Convert.ToBase64String(Encoding.ASCII.GetBytes("From: a@example.test\r\nTo: b@example.test\r\nSubject: Now\r\n\r\nhi\r\n")) });
                Ok(DueTask.LateMail(p, DateTime.Now).Count == 1, "2.1 due: the late one is listed for the card");
                p.Accounts.Add(new Account { Id = "a1", Email = "a@example.test", SendAs = new List<string>(), Off = true });
                var store = new MailStore(Path.Combine(Out, "unused210d")) { Memory = true }; var e = new Engine(p, s, store); var sent = new List<string>();
                e.Sender = (a, msg) => { lock (sent) sent.Add(msg.Subject); return null; };
                e.Tick(); Ok(Until(() => { lock (sent) return sent.Count == 1; }, 5000) && sent[0] == "Now" && Until(() => { lock (p) return p.Outbox.Count == 1 && p.Outbox[0].Id == "late"; }, 3000), "2.1 due: the engine sends what's due but holds the one that's a day late");
                DueTask.SendLate(p, DueTask.LateMail(p, DateTime.Now)); e.Tick();
                Ok(Until(() => { lock (sent) return sent.Count == 2; }, 5000), "2.1 due: Send it now - it goes");
                var x = SchTasksScheduler.Xml(new DateTime(2026, 12, 7, 18, 30, 0), @"C:\Program Files\Hallow Email\HallowEmail.exe");
                Ok(x.Contains("<Arguments>--due</Arguments>") && x.Contains("2026-12-07T18:30:00") && x.Contains("LeastPrivilege") && x.Contains("InteractiveToken") && x.Contains("StartWhenAvailable") && !x.Contains("HighestAvailable") && x.Contains("PT10M"), "2.1 due: the task - starts HallowEmail.exe --due at that time, your user, no admin rights, runs late if the PC was off, stops after 10 minutes");
                var un = File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(Run).Assembly.Location), "..", "package", "Uninstall.ps1")));
                Ok(un.Contains("Hallow Email - due mail") && un.Contains("schtasks"), "2.1 due: Uninstall.ps1 removes the scheduled task");
            }
            finally { DueTask.Scheduler = keep; }
        }

        // ---------------- Share your calendar (stand-in Graph and Google)
        static void ShareTests210()
        {
            var http = new FakeHttp(); var keepG = GraphCalProvider.ApiOverride; var keepGo = GoogleCalProvider.ApiOverride; var keepTok = CalShare.TokenFor;
            http.Answer = (m, p, a, b) =>
            {
                if (a != "Bearer tok") return Tuple.Create(401, "{\"error\":{\"message\":\"no\"}}");
                if (m == "GET" && p == "/graph/me/calendars/cal1/calendarPermissions") return Tuple.Create(200, "{\"value\":[{\"id\":\"p0\",\"role\":\"freeBusyRead\",\"isRemovable\":false,\"emailAddress\":{\"name\":\"My Organization\"}},{\"id\":\"p1\",\"role\":\"read\",\"isRemovable\":true,\"emailAddress\":{\"name\":\"Sam Lee\",\"address\":\"Sam@example.org\"}},{\"id\":\"p2\",\"role\":\"write\",\"isRemovable\":true,\"emailAddress\":{\"address\":\"priya@example.org\"}}]}");
                if (m == "POST" && p == "/graph/me/calendars/cal1/calendarPermissions") return Tuple.Create(201, "{\"id\":\"p3\"}");
                if (m == "DELETE" && p == "/graph/me/calendars/cal1/calendarPermissions/p1") return Tuple.Create(204, "");
                if (m == "GET" && p == "/google/calendars/alex@example.test/acl") return Tuple.Create(200, "{\"items\":[{\"id\":\"user:alex@example.test\",\"role\":\"owner\",\"scope\":{\"type\":\"user\",\"value\":\"alex@example.test\"}},{\"id\":\"default\",\"role\":\"freeBusyReader\",\"scope\":{\"type\":\"default\"}},{\"id\":\"user:mum@example.net\",\"role\":\"reader\",\"scope\":{\"type\":\"user\",\"value\":\"mum@example.net\"}}]}");
                if (m == "POST" && p.StartsWith("/google/calendars/alex@example.test/acl")) return Tuple.Create(200, "{\"id\":\"user:sam@example.org\"}");
                if (m == "DELETE" && p == "/google/calendars/alex@example.test/acl/user:mum@example.net") return Tuple.Create(204, "");
                return Tuple.Create(404, "{\"error\":{\"message\":\"not found\"}}");
            };
            GraphCalProvider.ApiOverride = http.Url + "graph"; GoogleCalProvider.ApiOverride = http.Url + "google"; CalShare.TokenFor = a => () => "tok";
            try
            {
                var ga = new Account { Id = "g1", Email = "alex@example.test", Auth = OAuth.Microsoft.Id }; var go = new Account { Id = "o1", Email = "alex@example.test", Auth = OAuth.Google.Id };
                var gc = new CalCalendar { Id = "c1", Kind = "graph", RemoteId = "cal1", Account = "g1", Name = "Calendar" };
                string err; var l = CalShare.List(ga, gc, out err);
                Ok(err == null && l.Count == 2 && l[0].Who == "priya@example.org" && l[0].Level == "edit" && l[1].Who == "sam@example.org" && l[1].Level == "view", "2.1 share: Microsoft - who has it and at which level (built-in entries left out)" + (err == null ? "" : ": " + err));
                Eq(null, CalShare.Add(ga, gc, "riley@example.org", "edit"), "2.1 share: Microsoft - share with a person");
                var post = http.Requests.Last(); Ok(post[0] == "POST" && post[3].Contains("\"role\":\"write\"") && post[3].Contains("riley@example.org"), "2.1 share: ...Edit becomes role write");
                CalShare.Add(ga, gc, "riley@example.org", "view"); Ok(http.Requests.Last()[3].Contains("\"role\":\"read\""), "2.1 share: ...View becomes role read");
                Eq(null, CalShare.Remove(ga, gc, l[1]), "2.1 share: Microsoft - Remove"); Ok(http.Requests.Last()[0] == "DELETE", "2.1 share: ...is a DELETE of that permission");
                Ok(CalShare.Add(ga, gc, "not an address", "view") == "That isn't an email address." && CalShare.Add(ga, gc, "ALEX@example.test", "view").Contains("you"), "2.1 share: a non-address and yourself are refused before anything is sent");
                var oc = new CalCalendar { Id = "c2", Kind = "google", RemoteId = "alex@example.test", Account = "o1", Name = "Alex" };
                l = CalShare.List(go, oc, out err);
                Ok(err == null && l.Count == 1 && l[0].Who == "mum@example.net" && l[0].Level == "view", "2.1 share: Google - the ACL (you, and the public / domain entries left out)" + (err == null ? "" : ": " + err));
                Eq(null, CalShare.Add(go, oc, "sam@example.org", "edit"), "2.1 share: Google - share");
                post = http.Requests.Last(); Ok(post[1].Contains("sendNotifications=true") && post[3].Contains("\"role\":\"writer\"") && post[3].Contains("\"type\":\"user\"") && post[3].Contains("sam@example.org"), "2.1 share: ...as writer, scope user, and Google emails them");
                if (l.Count > 0) Eq(null, CalShare.Remove(go, oc, l[0]), "2.1 share: Google - Remove (DELETE /acl/<rule>)");
                Ok(CalShare.CantShare(new CalCalendar { Kind = "caldav", Account = "x" }).Contains("CalDAV") && CalShare.CantShare(new CalCalendar { Kind = "local" }).Contains("only on this PC") && CalShare.CantShare(new CalCalendar { Kind = "graph", Account = "g1", Shared = true }).Contains("someone else"), "2.1 share: CalDAV, On this PC and someone else's calendar explain why not");
                CalShare.TokenFor = a => () => "expired"; l = CalShare.List(ga, gc, out err); Ok(l.Count == 0 && err != null, "2.1 share: an error comes back in words: " + err);
            }
            finally { GraphCalProvider.ApiOverride = keepG; GoogleCalProvider.ApiOverride = keepGo; CalShare.TokenFor = keepTok; http.Stop(); }
        }

        // ---------------- working hours and timeboxing
        static void WorkTests210()
        {
            var keepS = WorkHours.S; var keepWork = FreeBusy.Work; var keepCal = Cal.Current; var keepTasks = TaskStore.Current;
            var http = new FakeHttp(); string patch = null;
            http.Answer = (m, p, a, b) =>
            {
                if (m == "GET" && p == "/me/mailboxSettings/workingHours") return Tuple.Create(200, "{\"daysOfWeek\":[\"monday\",\"tuesday\",\"wednesday\",\"thursday\"],\"startTime\":\"08:30:00.0000000\",\"endTime\":\"16:30:00.0000000\",\"timeZone\":{\"name\":\"UTC\"}}");
                if (m == "PATCH" && p == "/me/mailboxSettings") { patch = b; return Tuple.Create(200, "{}"); }
                return Tuple.Create(404, "{}");
            };
            WorkHours.GraphApiOverride = http.Url.TrimEnd('/'); WorkHours.TokenOverride = a => "tok";
            try
            {
                Ok(WorkHours.Fix(null).SequenceEqual(WorkHours.Default()) && WorkHours.Fix(new List<string> { "x" }).Count == 7, "2.1 work: missing or broken (an older settings file) - Monday to Friday, 9 to 5");
                Ok(WorkHours.Fix(new List<string> { "", "10:00-09:00", "9:5-17:00", "07:00-15:30", "", "", "" })[3] == "07:00-15:30" && WorkHours.Fix(new List<string> { "", "10:00-09:00", "", "", "", "", "" })[1] == "", "2.1 work: hours that don't make sense become a day off");
                var s = new MailSettings(); s.WorkDays = WorkHours.Default(); s.WorkZone = null; WorkHours.S = s;
                var mon = new DateTime(2027, 1, 11); var sat = mon.AddDays(5);
                var off = WorkHours.OffRanges(mon);
                Ok(off.Count == 2 && off[0][0] == 0 && off[0][1] == 540 && off[1][0] == 1020 && off[1][1] == 1440, "2.1 work: Monday - shaded before 09:00 and after 17:00");
                Ok(WorkHours.OffRanges(sat).Count == 1 && WorkHours.OffRanges(sat)[0][1] == 1440, "2.1 work: Saturday - all shaded");
                Ok(WorkHours.Inside(mon.AddHours(10), mon.AddHours(11)) && !WorkHours.Inside(mon.AddHours(16.5), mon.AddHours(17.5)) && !WorkHours.Inside(sat.AddHours(10), sat.AddHours(11)), "2.1 work: inside / outside working hours");
                Eq("Mon-Fri 09:00 - 17:00", WorkHours.Describe(), "2.1 work: described in words");
                var other = Cal.Zone.Id == "Tokyo Standard Time" ? "UTC" : "Tokyo Standard Time"; s.WorkZone = other; var oz = Invites.Zone(other);
                bool allIn = true; double mins = 0;
                for (int d = -1; d < 8; d++)
                    foreach (var r in WorkHours.WorkOn(mon.AddDays(d)))
                    {
                        mins += r[1] - r[0];
                        var st = TimeZoneInfo.ConvertTime(Cal.ToUtc(mon.AddDays(d).AddMinutes(r[0]), Cal.Zone), oz).DateTime; var en = st.AddMinutes(r[1] - r[0]);
                        if (st.DayOfWeek == DayOfWeek.Saturday || st.DayOfWeek == DayOfWeek.Sunday || st.TimeOfDay < TimeSpan.FromHours(9) || en > st.Date.AddHours(17)) allIn = false;
                    }
                Ok(oz != null && allIn && mins >= 5 * 480 - 0.5 && mins <= 7 * 480 + 0.5, "2.1 work: working hours in " + other + " land on the right local times (" + mins + " minutes around one week)");
                s.WorkZone = null;
                FreeBusy.Work = WorkHours.WorkOn; s.WorkDays = new List<string> { "", "10:00-11:00", "", "", "", "", "" };
                var sug = FreeBusy.Suggest(new List<Availability>(), mon, 7, TimeSpan.FromMinutes(30), mon);
                Ok(sug.Count == 2 && sug.All(x => x.Start.DayOfWeek == DayOfWeek.Monday && x.Start.Hour == 10), "2.1 work: Find a time suggests inside working hours only (Monday 10:00-11:00 here)");
                FreeBusy.Work = null; sug = FreeBusy.Suggest(new List<Availability>(), mon, 1, TimeSpan.FromMinutes(30), mon); Ok(sug.Count == 6 && sug[0].Start.Hour == 9, "2.1 work: without working hours the 1.7 behaviour stays (9 to 5)");
                var acc = new Account { Id = "g1", Email = "alex@example.test", Auth = OAuth.Microsoft.Id };
                var ms = new MailSettings(); ms.Fix();
                Eq(null, WorkHours.Pull(ms, acc), "2.1 work: from Outlook (mailboxSettings.workingHours)");
                Ok(ms.WorkDays[1] == "08:30-16:30" && ms.WorkDays[4] == "08:30-16:30" && ms.WorkDays[5] == "" && ms.WorkZone == "UTC" && ms.WorkFrom == "graph:g1", "2.1 work: ...Monday-Thursday 08:30-16:30, UTC, remembered as Outlook's");
                ms.WorkDays[2] = "10:00-14:00"; Ok(WorkHours.Push(ms, acc).Contains("one start and end") && patch == null, "2.1 work: different hours per day can't go to Outlook - kept on this PC, and it says so");
                ms.WorkDays[2] = "08:30-16:30"; Eq(null, WorkHours.Push(ms, acc), "2.1 work: to Outlook");
                Ok(patch != null && patch.Contains("\"startTime\":\"08:30:00.0000000\"") && patch.Contains("\"monday\"") && !patch.Contains("\"friday\"") && patch.Contains("\"name\":\"UTC\""), "2.1 work: ...PATCH mailboxSettings with the days, times and zone");
                WorkHours.TokenOverride = null; var none = new Profile(); none.Fix(); none.Accounts.Add(new Account { Id = "z", Email = "z@example.test", Auth = OAuth.Microsoft.Id });
                Ok(WorkHours.OutlookAccount(none) == null, "2.1 work: no account allowed mailbox settings - nothing to sync with (kept on this PC, no new permission asked)");
                WorkHours.TokenOverride = a => "tok";
                s.WorkDays = WorkHours.Default();
                var cs = new CalStore(null); Cal.Current = cs; Cal.Clock = () => mon.AddHours(8);
                var ts = new TaskStore(null); TaskStore.Current = ts; var task = new TaskItem { Title = "Write the report", Due = mon.ToString("yyyy-MM-dd") }; ts.Add(task);
                cs.Add(new CalEvent { Summary = "Stand-up", CalendarId = "local", Start = Cal.Wall(mon.AddHours(9)), End = Cal.Wall(mon.AddHours(10)) });
                var slot = Timebox.FreeSlot(cs, mon.AddHours(8), 60, 3);
                Ok(slot == mon.AddHours(10), "2.1 timebox: the first free hour inside working hours is after the stand-up (10:00): " + slot);
                var ev = Timebox.Book(cs, task, slot ?? mon.AddHours(10), 60);
                Ok(ev != null && ev.TaskId == task.Id && ev.Summary == "Write the report" && ev.StartWall == mon.AddHours(10) && Timebox.BookedFor(cs, task, Cal.Now).Count == 1, "2.1 timebox: booking time makes an event linked to the task");
                Ok(Timebox.FreeSlot(cs, mon.AddHours(8), 60, 3) == mon.AddHours(11), "2.1 timebox: ...and that hour isn't free any more");
                Ok(Timebox.FreeSlot(cs, mon.AddHours(16.5), 60, 0) == null && Timebox.FreeSlot(cs, mon.AddHours(16.5), 60, 1) == mon.AddDays(1).AddHours(9), "2.1 timebox: no room today - tomorrow at 9");
                var focus = Timebox.Focus(cs, mon.AddHours(13), 90); Ok(focus.Summary == "Focus time" && focus.EndWall == mon.AddHours(14.5) && focus.TaskId == null, "2.1 timebox: Book focus time");
                TaskItem fired = null; Action<TaskItem> h = x => fired = x; TaskStore.Completed += h;
                try { ts.Complete(task, true); Ok(fired == task, "2.1 timebox: finishing a task tells the app (to offer freeing the time)"); fired = null; ts.Complete(task, false); Ok(fired == null, "2.1 timebox: ...re-opening it doesn't"); }
                finally { TaskStore.Completed -= h; }
                var back = Json.Read<CalEvent>(Json.Bytes(new CalEvent { Summary = "x", TaskId = "t9" })); var old = Json.Read<CalEvent>(Encoding.UTF8.GetBytes("{\"Id\":\"e1\",\"Summary\":\"old\"}"));
                Ok(back.TaskId == "t9" && old.TaskId == null, "2.1 timebox: the event's task link is saved; a 2.0 event has none");
            }
            finally { WorkHours.S = keepS; FreeBusy.Work = keepWork; Cal.Current = keepCal; TaskStore.Current = keepTasks; WorkHours.GraphApiOverride = null; WorkHours.TokenOverride = null; http.Stop(); }
        }

        // ---------------- Block sender, Report phishing
        static void BlockTests210()
        {
            var http = new FakeHttp(); bool spamRefused = false; int rule = 0;
            http.Answer = (m, p, a, b) =>
            {
                if (m == "GET" && p.StartsWith("/graph/me/mailFolders/junkemail")) return Tuple.Create(200, "{\"id\":\"JUNK1\"}");
                if (m == "POST" && p == "/graph/me/mailFolders/inbox/messageRules") return Tuple.Create(201, "{\"id\":\"R" + (++rule) + "\"}");
                if (m == "DELETE" && p.StartsWith("/graph/me/mailFolders/inbox/messageRules/")) return Tuple.Create(204, "");
                if (m == "POST" && p == "/gmail/users/me/settings/filters") { if (spamRefused && b.Contains("SPAM")) return Tuple.Create(400, "{\"error\":{\"message\":\"Invalid label SPAM\"}}"); return Tuple.Create(200, "{\"id\":\"F" + (++rule) + "\"}"); }
                if (m == "GET" && p == "/gmail/users/me/labels") return Tuple.Create(200, "{\"labels\":[{\"id\":\"INBOX\",\"name\":\"INBOX\"}]}");
                if (m == "POST" && p == "/gmail/users/me/labels") return Tuple.Create(200, "{\"id\":\"Label_9\",\"name\":\"Blocked\"}");
                if (m == "DELETE" && p.StartsWith("/gmail/users/me/settings/filters/")) return Tuple.Create(204, "");
                return Tuple.Create(404, "{}");
            };
            ServerRules.GraphApiOverride = http.Url + "graph"; ServerRules.GmailApiOverride = http.Url + "gmail"; ServerRules.TokenOverride = a => "tok";
            try
            {
                Ok(Blocking.Norm(" <Spam@Bad.Example> ") == "spam@bad.example" && Blocking.Norm("@Bad.Example") == "@bad.example" && Blocking.Norm("nope") == null && Blocking.DomainOf("a@b.example") == "@b.example", "2.1 block: addresses and @domains are tidied");
                var p = new Profile(); p.Fix(); p.Trusted.Add("spam@bad.example");
                var b = Blocking.Add(p, "spam@bad.example"); Blocking.Add(p, "@worse.example"); Blocking.Add(p, "SPAM@bad.example");
                Ok(p.Blocked.Count == 2 && Blocking.Is(p, "Spam@Bad.example") && Blocking.Is(p, "anyone@worse.example") && !Blocking.Is(p, "friend@bad.example") && !p.Trusted.Contains("spam@bad.example"), "2.1 block: a sender or a whole domain; no duplicates; a blocked sender isn't trusted any more");
                var s = new MailSettings(); var store = new MailStore(Path.Combine(Out, "unused210b")) { Memory = true }; var e = new Engine(p, s, store);
                var mail = new MailItem { Account = "a1", Folder = "INBOX", Uid = 1, FromAddr = "spam@bad.example", Subject = "Hi", Date = DateTime.Now.ToString("s") };
                var plan = e.Classify(mail, null, new FolderInfo { Name = "INBOX", Role = "inbox" });
                Ok(plan.ToJunk && mail.SpamWhy == Blocking.JunkWhy && b.Hits == 1, "2.1 block: new mail from a blocked sender goes to Junk, saying why");
                var ok2 = e.Classify(new MailItem { Account = "a1", Folder = "INBOX", Uid = 2, FromAddr = "friend@bad.example", Subject = "Lunch", Date = DateTime.Now.ToString("s") }, null, new FolderInfo { Name = "INBOX", Role = "inbox" });
                Ok(!ok2.ToJunk, "2.1 block: ...others at the same domain aren't touched");
                var sieve = ServerRules.ApplySieve("require \"fileinto\";\n# mine\n", new List<Rule> { new Rule { Id = "r1", Name = "News", On = true, From = "news@x.example", ServerDoes = new List<string> { "archive" } } }, "Archive", "Trash", p.Blocked, "Junk");
                Ok(sieve.Contains("address :is \"from\" [\"spam@bad.example\"]") && sieve.Contains("address :domain :is \"from\" [\"worse.example\"]") && sieve.Contains("fileinto \"Junk\";") && sieve.Contains("stop;") && sieve.IndexOf("blocked senders") < sieve.IndexOf("rule r1") && sieve.Contains("# mine"), "2.1 block: Sieve - blocked senders to Junk first, then the rules; your own script stays");
                Ok(ServerRules.Strip(sieve).Contains("# mine") && !ServerRules.Strip(sieve).Contains("blocked") && SieveScript.Strip(sieve).Contains("blocked senders"), "2.1 block: the block lives in the rules block (the automatic reply's part never touches it)");
                Ok(ServerRules.ApplySieve("", new List<Rule>(), "Archive", "Trash") == "", "2.1 block: no rules and nothing blocked - no block at all (1.8 behaviour)");
                var ga = new Account { Id = "g1", Email = "alex@outlook.example", Auth = OAuth.Microsoft.Id, Label = "Outlook" }; p.Accounts.Add(ga);
                var go = new Account { Id = "o1", Email = "alex@gmail.example", Auth = OAuth.Google.Id, Label = "Gmail" }; p.Accounts.Add(go);
                var ia = new Account { Id = "i1", Email = "alex@icloud.example", Preset = "icloud", Label = "iCloud" }; p.Accounts.Add(ia);
                Ok(Blocking.KindFor(ia) == null && Blocking.Where(ia) == "this PC", "2.1 block: iCloud - this PC only (and the app says so)");
                var err = Blocking.PushAll(p, b, true);
                Ok(err == null && b.Server.Contains("g1|graph|R1") && b.Server.Any(x => x.StartsWith("o1|gmail|F")) && b.Note == "Outlook, Gmail and this PC", "2.1 block: blocked on Outlook (inbox rule) and Gmail (filter) as well as this PC: " + b.Note + " " + err);
                var gpost = http.Requests.First(r => r[1] == "/graph/me/mailFolders/inbox/messageRules");
                Ok(gpost[3].Contains("\"fromAddresses\"") && gpost[3].Contains("spam@bad.example") && gpost[3].Contains("\"moveToFolder\":\"JUNK1\"") && gpost[3].Contains("\"stopProcessingRules\":true"), "2.1 block: Outlook's rule - from that address, to Junk Email, stop");
                var fpost = http.Requests.First(r => r[1] == "/gmail/users/me/settings/filters");
                Ok(fpost[3].Contains("\"from\":\"spam@bad.example\"") && fpost[3].Contains("SPAM") && fpost[3].Contains("INBOX"), "2.1 block: Gmail's filter - from that address, into Spam, out of the inbox");
                var dom = p.Blocked.First(x => x.Domain); spamRefused = true; Blocking.PushAll(p, dom, true);
                var last = http.Requests.Last(r => r[1] == "/gmail/users/me/settings/filters");
                var gr = http.Requests.Last(r => r[1] == "/graph/me/mailFolders/inbox/messageRules");
                Ok(last[3].Contains("Label_9") && last[3].Contains("\"from\":\"worse.example\"") && gr[3].Contains("\"senderContains\":[\"@worse.example\"]"), "2.1 block: a domain - Outlook matches @domain; if Gmail won't filter into Spam, a \"Blocked\" label that skips the inbox");
                var before = http.Requests.Count; Ok(Blocking.PushAll(p, b, false) == null && b.Server.Count == 0 && http.Requests.Skip(before).Count(r => r[0] == "DELETE") == 2, "2.1 block: Unblock removes the Outlook rule and the Gmail filter");
                ServerRules.TokenOverride = null; var keepAllowed = Blocking.Allowed; Blocking.Allowed = a => false;
                try { before = http.Requests.Count; var b3 = Blocking.Add(p, "x@y.example"); Blocking.PushAll(p, b3, true); Ok(http.Requests.Count == before && b3.Note == "this PC", "2.1 block: no server permission yet - this PC only, nothing asked or sent"); }
                finally { Blocking.Allowed = keepAllowed; ServerRules.TokenOverride = a => "tok"; }
                Blocking.Remove(p, b); Ok(!Blocking.Is(p, "spam@bad.example"), "2.1 block: unblocked");
                Ok(Blocking.Webmail.Contains("gmail.com"), "2.1 block: \"Block everyone at gmail.com\" isn't offered");
            }
            finally { ServerRules.GraphApiOverride = null; ServerRules.GmailApiOverride = null; ServerRules.TokenOverride = null; http.Stop(); }
        }

        // ---------------- sync: the new "blocked" record (older versions skip unknown types) and its contract vector
        const string V210_Plain = "{\"records\":[{\"type\":\"blocked\",\"id\":\"@spam.example\",\"field\":\"added\",\"value\":\"2026-12-01T09:00:00Z\",\"hlc\":\"1767225600000-0000-d0123456789\"},{\"type\":\"blocked\",\"id\":\"@spam.example\",\"field\":\"note\",\"value\":\"Gmail and this PC\",\"hlc\":\"1767225600000-0001-d0123456789\"},{\"type\":\"blocked\",\"id\":\"@spam.example\",\"field\":\"server\",\"value\":[\"alex@example.test|gmail|F1\"],\"hlc\":\"1767225600000-0002-d0123456789\"}]}";
        const string V210_Envelope = "{\"format\":\"hallow-email-sync\",\"v\":1,\"kind\":\"changes\",\"sync\":\"01a6eed3ebd0ae0a\",\"epoch\":1,\"device\":\"d0123456789\",\"seq\":2,\"nonce\":\"oKGio6Slpqeoqaqr\",\"data\":\"5uKWC0s7QMU7aMkRwIm4T6UlYiY5UoYTk5QgYs8IxhBsKGMBzE7OKZUT/6pbF040POm7NKDciazU+lMitP2ntT2UUaNmB4Quqd6gjOiZHzInghT4zs0itpnT04SBhlfhxYMg8BGprcRRT+i36LDLxH0S4GDu9jZ+gcy8sI7cRjTEDapV6Xosc1/4q7k3gs343TAHqqJQoFuBJDYAiRhz+ZnR7RYu45gTsDaSkIPqmFf83sZQjimk3G5j4YH0EyLW4reQgdxhjVi4FPq4Ta24dlDoxohA5d91G7yc5X4V+JcF5i2xW4aNsfuDOYnAVP8vno1nxtblCIpQexcxlaDIcU+fHaLt9a8ywf+VePVEkFd/Yq1ra/6rZdQ9bfDvWRYoARUnB3uSTRpi2xcx1VKIh4Ox1GfmXkd2Y/zQ5RKCNI0AAjgYJ0SGFX6GP7406XOUYctJF7o7SAXpjNgzS1rN3FzU2jfzYL/V6c6Cq7R2yzMqwRLNZsIvYRxAQJcDRSUAhTilPH4fRAxd0YMhfQib205QyP5MnCcbFNIjXQ==\"}";
        static void SyncTests210()
        {
            Ok(SyncTypes.Find("blocked") != null, "2.1 sync: the \"blocked\" type is in the list");
            var p = new Profile(); p.Fix(); p.Accounts.Add(new Account { Id = "a1", Email = "Alex@Example.test" });
            p.Blocked.Add(new BlockedSender { Value = "@spam.example", Added = "2026-12-01T09:00:00Z", Note = "Gmail and this PC", Server = new List<string> { "a1|gmail|F1" } });
            var t = SyncTypes.Find("blocked"); var ctx = new SyncCtx { P = p, S = new MailSettings() };
            var recs = t.Extract(ctx).ToList();
            Ok(recs.Count == 1 && recs[0].Key == "@spam.example" && ((List<string>)recs[0].Value["server"])[0] == "alex@example.test|gmail|F1", "2.1 sync: blocked - id is the value; server filters travel with the account's address, never the local id");
            var json = new System.Web.Script.Serialization.JavaScriptSerializer(); var f = SJson.D(SJson.Parse(json.Serialize(recs[0].Value)));
            var p2 = new Profile(); p2.Fix(); p2.Accounts.Add(new Account { Id = "zz", Email = "alex@example.test" });
            Ok(t.Apply(new SyncCtx { P = p2, S = new MailSettings() }, "@spam.example", f) && p2.Blocked.Count == 1 && p2.Blocked[0].Server.Count == 1 && p2.Blocked[0].Server[0] == "zz|gmail|F1" && p2.Blocked[0].Note == "Gmail and this PC", "2.1 sync: ...applied on another PC, mapped to its own account (so it doesn't make a second filter)");
            t.Delete(new SyncCtx { P = p2 }, "@SPAM.example"); Ok(p2.Blocked.Count == 0, "2.1 sync: unblocked on one PC - unblocked on the other");
            Ok(t.Apply(new SyncCtx { P = p2 }, "not a sender", new Dictionary<string, object>()) && p2.Blocked.Count == 0, "2.1 sync: a record that isn't an address or @domain is skipped");
            var seed = H(V_Seed); var key = SyncFormat.Key(seed); var sid = SyncFormat.SyncId(seed);
            var list = new List<SyncRecord> {
                new SyncRecord { Type = "blocked", Id = "@spam.example", Field = "added", Value = SJson.Str("2026-12-01T09:00:00Z"), Hlc = Hlc.Format(1767225600000, 0, "d0123456789") },
                new SyncRecord { Type = "blocked", Id = "@spam.example", Field = "note", Value = SJson.Str("Gmail and this PC"), Hlc = Hlc.Format(1767225600000, 1, "d0123456789") },
                new SyncRecord { Type = "blocked", Id = "@spam.example", Field = "server", Value = "[\"alex@example.test|gmail|F1\"]", Hlc = Hlc.Format(1767225600000, 2, "d0123456789") } };
            var plain = SyncFormat.RecordsJson(list); var env = SyncFormat.Seal(key, "changes", sid, 1, "d0123456789", 2, plain, H(V_Nonce));
            Console.WriteLine("vector210 plain " + plain); Console.WriteLine("vector210 envelope " + env);
            Eq(V210_Plain, plain, "2.1 contract: the blocked records JSON, byte for byte");
            Eq(V210_Envelope, env, "2.1 contract: the sealed change file (seq 2, fixed nonce), byte for byte");
            var o = SyncFormat.Open(env, key, sid, 1);
            Ok(o.Error == null && o.Records.Count == 3 && o.Records.All(r => r.Type == "blocked") && o.Seq == 2, "2.1 contract: the vector opens back into the three records");
        }

        // ---------------- settings and profiles from 2.0 and older
        static void SettingsTests210()
        {
            var s = Json.Read<MailSettings>(Encoding.UTF8.GetBytes("{\"UndoSeconds\":10,\"StartPage\":\"today\",\"WhatsNewSeen\":\"2.0\",\"LastVersion\":\"2.0\"}")); s.Fix();
            Ok(s.DueTaskOn && !s.DueExplained && s.WorkDays != null && s.WorkDays.Count == 7 && s.WorkDays[1] == "09:00-17:00" && s.WorkZone == null && s.WorkFrom == null, "2.1 settings: a 2.0 settings.json - Send later while closed on (after the explanation), working hours 9 to 5");
            s = Json.Read<MailSettings>(Encoding.UTF8.GetBytes("{\"WorkDays\":[\"\",\"bad\"],\"WorkZone\":\"   \",\"DueTaskOn\":false}")); s.Fix();
            Ok(!s.DueTaskOn && s.WorkDays.Count == 7 && s.WorkZone == null, "2.1 settings: a broken working-hours list or zone is repaired; Off stays off");
            var p = Json.Read<Profile>(Encoding.UTF8.GetBytes("{\"Accounts\":[],\"MaskedAddresses\":[{\"Address\":\"x.1@d.example\",\"RuleId\":\"r\",\"Note\":\"forum\",\"Off\":true}],\"Outbox\":[{\"Id\":\"q\",\"SendAt\":\"2026-01-01T00:00:00\"}]}")); p.Fix();
            Ok(p.Blocked != null && p.Blocked.Count == 0 && Masks.SiteOf(p.MaskedAddresses[0]) == "forum" && !p.MaskedAddresses[0].Kept && !p.Outbox[0].OkLate, "2.1 profile: a 2.0 profile - no blocked list yet (empty, not null), a masked address's note is its site, queued mail isn't marked send-late");
            p = Json.Read<Profile>(Encoding.UTF8.GetBytes("{\"Blocked\":[null,{\"Value\":\" X@Y.example \"},{\"Value\":\"\"}]}")); p.Fix();
            Ok(p.Blocked.Count == 1 && p.Blocked[0].Value == "x@y.example" && p.Blocked[0].Server != null, "2.1 profile: broken blocked entries are cleaned up on load");
        }

        // ---------------- the 2.1 windows and cards (rendered off-screen, every control named)
        static void UiTests210()
        {
            EnsureApp200(); Snap.On = true; Cal.Clock = () => Now200; var keepAuto = Dialogs.AutoAnswer; var keepCal = Cal.Current; var keepTasks = TaskStore.Current; var keepWork = WorkHours.S; var keepSched = DueTask.Scheduler;
            var dir = Path.Combine(Out, "ui210"); Directory.CreateDirectory(dir); DueTask.Scheduler = new MemoryScheduler();
            try
            {
                Profile p; MailStore store; var c = UiController200(out p, out store); WorkHours.S = c.S;
                store.Index("u1").Folders.Add(new FolderInfo { Name = "Junk", Role = "junk" });
                var w = new MainWindow(c); c.Main = w;
                w.Show("inbox"); w.Rebuild(); var texts = TextsIn((DependencyObject)w.Content);
                Ok(texts.Contains("Send later and snooze now work while Hallow Email is closed"), "2.1 due: the one-time explanation card is at the top");
                var got = Find200<Button>((DependencyObject)w.Content, b => b.Content as string == "Got it"); got.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Ok(c.S.DueExplained && c.S.DueTaskOn && !TextsIn((DependencyObject)w.Content).Contains("Send later and snooze now work while Hallow Email is closed"), "2.1 due: Got it - gone, and the switch stays on");
                p.Outbox.Add(new Queued { Id = "late", Account = "u1", SendAt = DateTime.Now.AddDays(-3).ToString("o"), Subject = "Old news", To = "sam@example.org" });
                w.Rebuild(); texts = TextsIn((DependencyObject)w.Content);
                Ok(texts.Contains("An email waited more than a day to be sent"), "2.1 due: mail more than a day late - a card asks before sending");
                var un = A11y.Unnamed(w.Content); Ok(un.Count == 0, "2.1 accessibility: the cards - every control named" + (un.Count == 0 ? "" : ": " + string.Join(", ", un.Take(4))));
                Snap.Save(w, Path.Combine(dir, "late-card.png"), 1360, 840);
                Find200<Button>((DependencyObject)w.Content, b => b.Content as string == "Send it now").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Ok(p.Outbox[0].OkLate, "2.1 due: Send it now - marked to go");
                p.Outbox.Clear(); w.Rebuild();
                c.S.WhatsNewSeen = "pending:" + Program.Version; w.Rebuild(); texts = TextsIn((DependencyObject)w.Content);
                Ok(texts.Contains("What's new in Hallow Email " + Program.Version) && Welcome.New.Any(t => t[0].StartsWith("Block sender")), "2.1 what's new: the card shows, and What's new still lists 2.1's features (newer versions lead)");
                Welcome.Dismiss(c.S); w.Rebuild();
                w.Show("settings"); texts = TextsIn((DependencyObject)w.Content);
                Ok(new[] { "WORKING HOURS", "BLOCKED SENDERS" }.All(x => texts.Any(t => t != null && t.Replace(" ", "").ToUpperInvariant() == x.Replace(" ", ""))) && texts.Any(t => t != null && t.StartsWith("Send later, snooze and follow-ups also work while")), "2.1 settings: Working hours, Blocked senders and the Send later switch");
                un = A11y.Unnamed(w.Content); Ok(un.Count == 0, "2.1 accessibility: Settings - every control named" + (un.Count == 0 ? "" : ": " + string.Join(", ", un.Take(4))));
                var m = store.All().First(x => x.FromAddr == "news@letters.example");
                var menu = new ContextMenu(); Blocking.AddMenu(menu, w, m, null);
                var heads = menu.Items.OfType<MenuItem>().Select(x => x.Header as string).ToList();
                Ok(heads.Contains("Block sender...") && heads.Contains("Block everyone at letters.example...") && heads.Contains("Report phishing..."), "2.1 block: the menu offers Block sender, Block the domain and Report phishing");
                var n0 = store.All().Count(x => x.FromAddr == "news@letters.example");
                Blocking.Ask(w, m, false);
                Ok(Blocking.Is(p, "news@letters.example") && store.All().Count(x => x.FromAddr == "news@letters.example" && x.Folder == "INBOX") == 0, "2.1 block: Block sender - asked, blocked, and their " + n0 + " emails in the inbox moved to Junk");
                menu = new ContextMenu(); Blocking.AddMenu(menu, w, m, null); Ok(menu.Items.OfType<MenuItem>().Any(x => (x.Header as string) == "Unblock news@letters.example..."), "2.1 block: ...then the menu offers Unblock");
                w.Show("settings"); texts = TextsIn((DependencyObject)w.Content); Ok(texts.Contains("news@letters.example"), "2.1 block: Settings lists it");
                var ph = store.All().First(x => x.FromAddr == "sam@example.org"); Blocking.ReportPhishing(w, ph, null);
                Ok(ph.SpamWhy == "You reported it as phishing." && !store.All().Any(x => x.Key == ph.Key && x.Folder == "INBOX"), "2.1 phishing: Report phishing - asked, moved to Junk, the filter learned");
                var cs = new CalStore(null); Cal.Current = cs; var ts = new TaskStore(null); TaskStore.Current = ts;
                var task = new TaskItem { Title = "Plan the trip", Due = Now200.ToString("yyyy-MM-dd") }; ts.Add(task);
                Timebox.Book(cs, task, Now200.AddHours(2), 60); Timebox.Finished(w, task);
                Ok(Timebox.BookedFor(cs, task, Now200).Count == 0, "2.1 timebox: finishing the task - asked, and the booked time is freed");
                CalShare.SnapEntries = new List<CalShareEntry> { new CalShareEntry { Who = "sam@example.org", Name = "Sam Lee", Level = "view" } };
                var wins = new Dictionary<string, Window> { { "share", CalShare.Make(w, new CalCalendar { Id = "c1", Kind = "graph", RemoteId = "x", Account = "u1", Name = "Calendar" }) }, { "share-caldav", CalShare.Make(w, new CalCalendar { Id = "c2", Kind = "caldav", Account = "u1", Name = "Work" }) }, { "focus", Timebox.FocusWindow(w) } };
                var bad = new List<string>();
                foreach (var kv in wins) { Snap.Save(kv.Value, Path.Combine(dir, kv.Key + ".png"), 520, 0); var u = A11y.Unnamed(kv.Value.Content); if (u.Count > 0) bad.Add(kv.Key + ": " + string.Join(", ", u.Take(3))); }
                Ok(bad.Count == 0, "2.1 accessibility: the new windows - every control named" + (bad.Count == 0 ? "" : ": " + string.Join("; ", bad)));
                var st = TextsIn((DependencyObject)wins["share"].Content); Ok(st.Any(t => t != null && t.Contains("Sam Lee")) && st.Contains("Can view"), "2.1 share: the window shows who and which level");
                Ok(TextsIn((DependencyObject)wins["share-caldav"].Content).Any(t => t != null && t.Contains("CalDAV")), "2.1 share: a CalDAV calendar explains it can't be shared from here");
                CalShare.SnapEntries = null;
                p.CfZone = "mydomain.example"; p.MaskedAddresses.Add(new Masked { Address = "shop.1a2b3c4d@mydomain.example", Site = "shop.example", Source = "keys", Created = "2026-12-01T10:00:00" });
                var order = Item200("u1", 500, "Shop", "deals@shop.example", "Your order", Now200); order.To = "shop.1a2b3c4d@mydomain.example"; store.Put(order);
                w.Show("masked"); texts = TextsIn((DependencyObject)w.Content);
                Ok(texts.Contains("shop.example") && texts.Contains("from Hallow Keys") && texts.Any(t => t != null && t.Contains("1 email")), "2.1 masked: the page lists the site, where it came from and the mail count");
                var copy = Find200<Button>((DependencyObject)w.Content, b => b.Content as string == "Copy"); var clip = (FakeClipboard210)AppClipboard.Current; Snap.On = false;
                try { copy.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); } finally { Snap.On = true; }
                Ok(clip.Last == "shop.1a2b3c4d@mydomain.example", "2.1 masked: Copy (through the clipboard interface - never the real clipboard in tests)");
            }
            finally { Dialogs.AutoAnswer = keepAuto; Cal.Current = keepCal; TaskStore.Current = keepTasks; WorkHours.S = keepWork; DueTask.Scheduler = keepSched; }
        }

        // ---------------- the real exe: --due sends what's due and exits; hands over to a running copy
        static void DueRunTests210()
        {
            var exe = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(Run).Assembly.Location), "..", "HallowEmail.exe"));
            var env = Fresh("due210"); Directory.CreateDirectory(env); var imap = new FakeImap(); var smtp = new FakeSmtp();
            Func<string, Process> start = args => { var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true }; psi.EnvironmentVariables["HALLOW_EMAIL_TESTDIR"] = env; psi.EnvironmentVariables["HALLOW_EMAIL_HEADLESS"] = "1"; var pr = Process.Start(psi); Children.Add(pr); return pr; };
            try
            {
                var app = start("--tray");
                try
                {
                    Ok(Until(() => Cmd(exe, env, "ping").StartsWith("0 ok"), 20000), "2.1 --due: the test copy starts");
                    Ok(Cmd(exe, env, "test-account d1 custom " + imap.Port + " " + smtp.Port + " " + imap.Pass).StartsWith("0 ok"), "2.1 --due: a test account on the local stand-ins");
                    var st = Cmd(exe, env, "status"); Ok(st.Contains("\"dueTaskArmed\":false") && st.Contains("\"blockedSenders\":0") && st.Contains("\"maskedAddresses\":0"), "2.1 status: the new fields (added only): dueTaskArmed, blockedSenders, maskedAddresses");
                    Eq("1 error not-set-up", Cmd(exe, env, "masked-new shop.example"), "2.1 masked: over the real pipe - not set up");
                    Eq("1 error bad-site", Cmd(exe, env, "masked-new"), "2.1 masked: over the real pipe - no site");
                    Ok(Cmd(exe, env, "quit").StartsWith("0 ok") && app.WaitForExit(10000), "2.1 --due: the test copy quits");
                }
                finally { try { if (!app.HasExited) app.Kill(); } catch { } }
                var keepDir = MailSettings.OverrideDir; MailSettings.OverrideDir = env; Vault.ResetKeyForTests();
                try
                {
                    var p = Profile.Load(); var s = MailSettings.Load();
                    Func<string, string> mime = subj => { var mm = new MimeMessage(); mm.From.Add(new MailboxAddress("Alex", "alex@example.test")); mm.To.Add(new MailboxAddress("Sam", "sam@example.org")); mm.Subject = subj; mm.Body = new TextPart("plain") { Text = "Hi" }; using (var ms = new MemoryStream()) { mm.WriteTo(ms); return Convert.ToBase64String(ms.ToArray()); } };
                    p.Outbox.Add(new Queued { Id = "qd", Account = "d1", SendAt = DateTime.Now.AddMinutes(-2).ToString("o"), Mime = mime("Due210 now"), Subject = "Due210 now", To = "sam@example.org" });
                    p.Outbox.Add(new Queued { Id = "ql", Account = "d1", SendAt = DateTime.Now.AddDays(-3).ToString("o"), Mime = mime("Due210 late"), Subject = "Due210 late", To = "sam@example.org" });
                    p.Save(); s.DueExplained = true; s.Save();
                }
                finally { MailSettings.OverrideDir = keepDir; Vault.ResetKeyForTests(); }
                var due = start("--due");
                var exited = due.WaitForExit(90000);
                Ok(exited && due.ExitCode == 0, "2.1 --due: runs with no window and exits (code " + (due.HasExited ? due.ExitCode.ToString() : "still running") + ")");
                Ok(smtp.Count == 1 && smtp.Mail[0][2].Contains("Due210 now"), "2.1 --due: the due mail went out through the account's SMTP (the stand-in): " + smtp.Count);
                var sj = File.Exists(Path.Combine(env, "status.json")) ? File.ReadAllText(Path.Combine(env, "status.json")) : "";
                Ok(sj.Contains("\"dueSent\":1") && sj.Contains("\"running\":false") && sj.Contains("\"outbox\":1") && sj.Contains("\"dueTaskArmed\":false"), "2.1 --due: status.json updated - one sent, the late one left, nothing left to arm");
                MailSettings.OverrideDir = env; Vault.ResetKeyForTests();
                try { var p = Profile.Load(); Ok(p.Outbox.Count == 1 && p.Outbox[0].Id == "ql", "2.1 --due: the one three days late was NOT sent - it waits for you to say so"); }
                finally { MailSettings.OverrideDir = keepDir; Vault.ResetKeyForTests(); }
                Ok(!File.Exists(Path.Combine(env, "test-due-task.txt")), "2.1 --due: nothing left to wait for - no task");
                app = start("--tray");
                try
                {
                    Ok(Until(() => Cmd(exe, env, "ping").StartsWith("0 ok"), 20000), "2.1 --due: the app is running again");
                    var d2 = start("--due"); Ok(d2.WaitForExit(30000) && d2.ExitCode == 0, "2.1 --due: with the app running it hands over (due-now over the pipe) and exits");
                    Ok(Cmd(exe, env, "due-now").StartsWith("0 ok"), "2.1 pipe: due-now");
                    Ok(Cmd(exe, env, "quit").StartsWith("0 ok") && app.WaitForExit(10000), "2.1 --due: quits");
                }
                finally { try { if (!app.HasExited) app.Kill(); } catch { } }
                Ok(!Directory.Exists(Path.Combine(env, "crashes")) || Directory.GetFiles(Path.Combine(env, "crashes")).Length == 0, "2.1 --due: no crash report");
            }
            finally { imap.Stop(); smtp.Stop(); }
        }

        // ---------------- start-up with 2.0 and 1.9 files: 2.1's new fields cope with them missing
        static void StartupTests210()
        {
            var exe = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(Run).Assembly.Location), "..", "HallowEmail.exe"));
            var acc = "{\"Id\":\"o1\",\"Email\":\"alex@example.test\",\"Name\":\"Alex Rivera\",\"Label\":\"Home\",\"Preset\":\"custom\",\"ImapHost\":\"127.0.0.1\",\"ImapPort\":1,\"ImapSecurity\":\"none\",\"SmtpHost\":\"127.0.0.1\",\"SmtpPort\":1,\"SmtpSecurity\":\"none\",\"UserName\":\"alex@example.test\",\"Auth\":\"password\",\"Off\":true}";
            var shapes = new[] {
                new[] { "1.9", "{\"Accounts\":[" + acc + "],\"Vips\":[\"sam@example.org\"],\"MaskedAddresses\":[{\"Address\":\"old.1@d.example\",\"RuleId\":\"r1\",\"Note\":\"forum\",\"Off\":false}],\"SignaturesMoved\":true,\"ContactsBuilt\":true}", "{\"UndoSeconds\":10,\"Focused\":true}" },
                new[] { "2.0", "{\"Accounts\":[" + acc + "],\"Vips\":[\"sam@example.org\"],\"Outbox\":[{\"Id\":\"q1\",\"Account\":\"o1\",\"SendAt\":\"2099-01-01T09:00:00.0000000\",\"Subject\":\"Far away\"}],\"SignaturesMoved\":true,\"ContactsBuilt\":true}", "{\"StartPage\":\"today\",\"TextSize\":125,\"WhatsNewSeen\":\"2.0\",\"LastVersion\":\"2.0\"}" } };
            foreach (var sh in shapes)
            {
                var v = sh[0]; var env = Fresh("start210-" + v); Directory.CreateDirectory(env);
                var keepDir = MailSettings.OverrideDir; MailSettings.OverrideDir = env; Vault.ResetKeyForTests();
                try { Vault.WriteFile(Path.Combine(env, "profile.bin"), Encoding.UTF8.GetBytes(sh[1])); File.WriteAllText(Path.Combine(env, "settings.json"), sh[2]); }
                finally { MailSettings.OverrideDir = keepDir; Vault.ResetKeyForTests(); }
                var psi = new ProcessStartInfo(exe, "--tray") { UseShellExecute = false, CreateNoWindow = true };
                psi.EnvironmentVariables["HALLOW_EMAIL_TESTDIR"] = env; psi.EnvironmentVariables["HALLOW_EMAIL_HEADLESS"] = "1";
                var app = Process.Start(psi); Children.Add(app);
                try
                {
                    Ok(Until(() => Cmd(exe, env, "ping").StartsWith("0 ok"), 20000) && !app.HasExited, "2.1 start-up: " + v + " files start");
                    var st = Cmd(exe, env, "status");
                    Ok(st.Contains("\"version\":\"" + Program.Version + "\"") && st.Contains("\"blockedSenders\":0") && st.Contains("\"maskedAddresses\":" + (v == "1.9" ? "1" : "0")) && st.Contains("\"dueTaskArmed\":false"), "2.1 start-up: " + v + " status - the new fields (no task armed until the explanation is seen)");
                    Ok(Cmd(exe, env, "quit").StartsWith("0 ok") && app.WaitForExit(10000), "2.1 start-up: " + v + " quits cleanly");
                }
                finally { try { if (!app.HasExited) app.Kill(); } catch { } }
                MailSettings.OverrideDir = env; Vault.ResetKeyForTests();
                try
                {
                    var p = Profile.Load(); var s = MailSettings.Load();
                    Ok(p.Accounts.Count == 1 && p.Blocked != null && s.DueTaskOn && !s.DueExplained && s.WorkDays.Count == 7 && s.LastVersion == Program.Version && Welcome.Showing(s), "2.1 start-up: " + v + " files saved and loaded again - new fields filled in, What's new for " + Program.Version + " waiting");
                    if (v == "1.9") Ok(Masks.SiteOf(p.MaskedAddresses[0]) == "forum" && !p.MaskedAddresses[0].Off, "2.1 start-up: 1.9 masked address kept (its note is the site)");
                    if (v == "2.0") Ok(p.Outbox.Count == 1 && !p.Outbox[0].OkLate, "2.1 start-up: 2.0 Send later mail kept, not marked to send late");
                }
                finally { MailSettings.OverrideDir = keepDir; Vault.ResetKeyForTests(); }
                Ok(!Directory.Exists(Path.Combine(env, "crashes")) || Directory.GetFiles(Path.Combine(env, "crashes")).Length == 0, "2.1 start-up: " + v + " no crash report");
            }
        }
    }
}
