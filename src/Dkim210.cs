// Hallow Email 2.1 - DKIM and DMARC checked by the app itself, on this PC. DKIM-Signature headers are verified as RFC 6376 says:
// rsa-sha256, and rsa-sha1 (marked weak); simple and relaxed canonicalisation for header and body; l= (only part of the body signed);
// every signature is checked (up to 5) and one good, aligned one is enough. ed25519-sha256 (RFC 8463) is reported as "can't check here".
// The public keys and the DMARC policy come from DNS TXT records, looked up through Windows' own resolver (dnsapi.dll DnsQuery_W)
// behind IDnsResolver, with a cache. DMARC alignment is relaxed or strict as the domain asks; the organisational domain comes from a
// small built-in public-suffix list (falling back to the last two labels). SPF isn't evaluated here - its result comes from the headers
// (Authentication-Results / Received-SPF), as before. No answer from DNS (offline, timeouts) is always "couldn't check", never "fake".
// Your provider's own Authentication-Results verdict stays as a second opinion, and the reader says so when the two disagree.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace HallowEmail
{
    // ---------------- DNS TXT lookups
    public class DnsAnswer
    {
        public List<string> Txt = new List<string>();   // each record's strings joined together
        public bool NotFound;                           // the name or the record doesn't exist (a real answer)
        public string Error;                            // couldn't ask: offline, timed out, the server failed - "couldn't check"
    }
    public interface IDnsResolver { DnsAnswer Txt(string name); }
    // test mode (HALLOW_EMAIL_TESTDIR): no DNS at all - every check says "couldn't check"
    public class NoDnsResolver : IDnsResolver { public DnsAnswer Txt(string name) { return new DnsAnswer { Error = "DNS isn't used in test mode" }; } }

    // Windows' own resolver: DnsQuery_W for DNS_TYPE_TEXT. Never called by the tests (they use a fake).
    public class DnsApiResolver : IDnsResolver
    {
        [DllImport("dnsapi.dll", CharSet = CharSet.Unicode, EntryPoint = "DnsQuery_W")] static extern int DnsQuery(string name, ushort type, uint options, IntPtr extra, out IntPtr results, IntPtr reserved);
        [DllImport("dnsapi.dll")] static extern void DnsRecordListFree(IntPtr list, int freeType);
        const ushort TypeText = 16; const uint Standard = 0; const int FreeRecordList = 1;
        public DnsAnswer Txt(string name)
        {
            var a = new DnsAnswer(); IntPtr res = IntPtr.Zero;
            try
            {
                int rc = DnsQuery(name, TypeText, Standard, IntPtr.Zero, out res, IntPtr.Zero);
                if (rc == 9003 || rc == 9501) { a.NotFound = true; return a; }   // DNS_ERROR_RCODE_NAME_ERROR, DNS_INFO_NO_RECORDS
                if (rc != 0) { a.Error = rc == 1460 ? "timed out" : "the lookup failed (" + rc + ")"; return a; }
                int ptr = IntPtr.Size, dataOff = 2 * ptr + 16, arrOff = dataOff + ptr;   // DNS_RECORDW: pNext, pName, wType, wDataLength, Flags, dwTtl, dwReserved, Data
                for (var r = res; r != IntPtr.Zero; r = Marshal.ReadIntPtr(r))
                {
                    if ((ushort)Marshal.ReadInt16(r, 2 * ptr) != TypeText) continue;
                    int n = Marshal.ReadInt32(r, dataOff); var sb = new StringBuilder();
                    for (int i = 0; i < n && i < 64; i++) { var s = Marshal.ReadIntPtr(r, arrOff + i * ptr); if (s != IntPtr.Zero) sb.Append(Marshal.PtrToStringUni(s)); }
                    a.Txt.Add(sb.ToString());
                }
                if (a.Txt.Count == 0) a.NotFound = true;
            }
            catch (Exception e) { a.Error = "the lookup failed (" + e.GetType().Name + ")"; }
            finally { if (res != IntPtr.Zero) try { DnsRecordListFree(res, FreeRecordList); } catch { } }
            return a;
        }
    }

    // answers are kept for an hour (missing records for 10 minutes); failures aren't kept, so the next look tries again
    public class CachedResolver : IDnsResolver
    {
        readonly IDnsResolver inner; readonly Dictionary<string, Tuple<DateTime, DnsAnswer>> cache = new Dictionary<string, Tuple<DateTime, DnsAnswer>>(StringComparer.OrdinalIgnoreCase);
        public Func<DateTime> Clock = () => DateTime.UtcNow;
        public int Asked;   // tests: how many lookups reached the inner resolver
        public CachedResolver(IDnsResolver inner) { this.inner = inner; }
        public DnsAnswer Txt(string name)
        {
            var now = Clock(); Tuple<DateTime, DnsAnswer> hit;
            lock (cache) if (cache.TryGetValue(name, out hit) && hit.Item1 > now) return hit.Item2;
            Asked++; var a = inner.Txt(name);
            if (a.Error == null) lock (cache) { cache[name] = Tuple.Create(now.AddMinutes(a.NotFound ? 10 : 60), a); if (cache.Count > 2000) cache.Clear(); }
            return a;
        }
        public void Clear() { lock (cache) cache.Clear(); }
    }

    // ---------------- results
    public class DkimSig
    {
        public string Domain, Selector, Algo, Identity;
        public string Status;      // pass, fail, permerror, temperror, unsupported
        public string Why;         // plain words for fail / errors
        public bool Weak, Partial, Testing;   // rsa-sha1; l= (part of the body); t=y in the key
    }
    public class AuthVerdict
    {
        public List<DkimSig> Sigs = new List<DkimSig>();
        public string FromDomain, OrgDomain;
        public string Dmarc;        // pass, fail, none (no policy published), unknown (couldn't check / can't check here)
        public string Policy;       // none, quarantine, reject (when a record was found)
        public string DmarcWhy;     // plain words
        public string Spf, SpfDomain;   // from the headers: pass / fail / softfail / neutral / none... and the MAIL FROM domain
        public string Provider;     // the provider's own DMARC verdict (Authentication-Results), or null
        public bool Offline;        // a DNS lookup couldn't be made
        public DkimSig Best { get { return Sigs.FirstOrDefault(s => s.Status == "pass" && Auth210.Aligned(s.Domain, FromDomain, false)) ?? Sigs.FirstOrDefault(s => s.Status == "pass") ?? Sigs.FirstOrDefault(); } }
    }

    public static class Dkim
    {
        public static IDnsResolver Dns = new CachedResolver(new DnsApiResolver());
        public const int MaxSigs = 5;

        // ---- the message: headers (raw, with their folding) and body, CRLF line ends
        public class Raw { public List<KeyValuePair<string, string>> Headers = new List<KeyValuePair<string, string>>(); public byte[] Body = new byte[0]; }
        public static Raw Split(byte[] msg)
        {
            var r = new Raw(); if (msg == null) return r;
            var text = Encoding.GetEncoding(28591).GetString(msg);   // bytes 1:1 (Latin-1), so the body hashes as sent
            text = Regex.Replace(text, "(?<!\r)\n", "\r\n");         // bare LF (some caches) -> CRLF
            int end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            string head, body;
            if (text.StartsWith("\r\n", StringComparison.Ordinal)) { head = ""; body = text.Substring(2); }
            else if (end < 0) { head = text; body = ""; }
            else { head = text.Substring(0, end + 2); body = text.Substring(end + 4); }
            var lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None); string cur = null;
            foreach (var l in lines)
            {
                if (l.Length > 0 && (l[0] == ' ' || l[0] == '\t')) { if (cur != null) cur += "\r\n" + l; continue; }
                if (cur != null) Add(r, cur); cur = l.Length > 0 ? l : null;
            }
            if (cur != null) Add(r, cur);
            r.Body = Encoding.GetEncoding(28591).GetBytes(body);
            return r;
        }
        static void Add(Raw r, string field) { int c = field.IndexOf(':'); if (c <= 0) return; r.Headers.Add(new KeyValuePair<string, string>(field.Substring(0, c), field)); }

        // ---- canonicalisation (RFC 6376 3.4)
        public static string HeaderSimple(string field) { return field + "\r\n"; }
        public static string HeaderRelaxed(string field)
        {
            int c = field.IndexOf(':'); var name = field.Substring(0, c).Trim().ToLowerInvariant(); var val = field.Substring(c + 1);
            val = val.Replace("\r\n", ""); val = Regex.Replace(val, "[ \t]+", " "); val = val.Trim(' ');
            return name + ":" + val + "\r\n";
        }
        public static byte[] BodySimple(byte[] body)
        {
            var s = Encoding.GetEncoding(28591).GetString(body ?? new byte[0]);
            while (s.EndsWith("\r\n\r\n", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 2);
            if (s.Length == 0 || !s.EndsWith("\r\n", StringComparison.Ordinal)) s += "\r\n";   // an empty body is one CRLF
            return Encoding.GetEncoding(28591).GetBytes(s);
        }
        public static byte[] BodyRelaxed(byte[] body)
        {
            var s = Encoding.GetEncoding(28591).GetString(body ?? new byte[0]);
            var lines = s.Split(new[] { "\r\n" }, StringSplitOptions.None).ToList();
            bool endsCrlf = s.EndsWith("\r\n", StringComparison.Ordinal); if (endsCrlf) lines.RemoveAt(lines.Count - 1);
            for (int i = 0; i < lines.Count; i++) { var l = Regex.Replace(lines[i], "[ \t]+", " "); lines[i] = l.TrimEnd(' '); }
            while (lines.Count > 0 && lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1);
            var outS = lines.Count == 0 ? "" : string.Join("\r\n", lines) + "\r\n";   // an empty body stays empty
            return Encoding.GetEncoding(28591).GetBytes(outS);
        }

        // ---- tag=value lists (DKIM-Signature, the key record)
        public static Dictionary<string, string> Tags(string list)
        {
            var d = new Dictionary<string, string>();
            foreach (var part in (list ?? "").Split(';'))
            {
                var p = part.Trim(' ', '\t', '\r', '\n'); if (p.Length == 0) continue; int e = p.IndexOf('='); if (e <= 0) { d["!bad"] = p; continue; }
                var k = p.Substring(0, e).Trim(' ', '\t', '\r', '\n'); var v = p.Substring(e + 1).Trim(' ', '\t', '\r', '\n');
                if (d.ContainsKey(k)) d["!dup"] = k; else d[k] = v;
            }
            return d;
        }
        static string NoWs(string s) { return Regex.Replace(s ?? "", @"\s+", ""); }

        // ---- verify every DKIM-Signature (up to 5), newest (topmost) first
        public static List<DkimSig> Verify(byte[] msg, IDnsResolver dns = null)
        {
            dns = dns ?? Dns; var raw = Split(msg); var l = new List<DkimSig>();
            foreach (var h in raw.Headers.Where(x => x.Key.Trim().Equals("DKIM-Signature", StringComparison.OrdinalIgnoreCase)).Take(MaxSigs))
            {
                DkimSig s; try { s = One(raw, h.Value, dns); } catch (Exception e) { s = new DkimSig { Status = "permerror", Why = "the signature couldn't be read (" + e.GetType().Name + ")" }; }
                l.Add(s);
            }
            return l;
        }
        static DkimSig One(Raw raw, string field, IDnsResolver dns)
        {
            var value = field.Substring(field.IndexOf(':') + 1); var t = Tags(value);
            var s = new DkimSig { Domain = G(t, "d"), Selector = G(t, "s"), Algo = (G(t, "a") ?? "").ToLowerInvariant(), Identity = G(t, "i") };
            if (s.Domain != null) s.Domain = s.Domain.ToLowerInvariant().TrimEnd('.');
            Func<string, DkimSig> perm = why => { s.Status = "permerror"; s.Why = why; return s; };
            if (t.ContainsKey("!dup")) return perm("the signature repeats a tag");
            if (G(t, "v") != "1") return perm("it isn't a version 1 signature");
            foreach (var need in new[] { "a", "b", "bh", "d", "h", "s" }) if (string.IsNullOrEmpty(G(t, need))) return perm("the signature is missing its " + need + "= part");
            if (s.Algo == "ed25519-sha256") { s.Status = "unsupported"; s.Why = "it's signed with Ed25519, which this PC can't check here"; return s; }
            if (s.Algo != "rsa-sha256" && s.Algo != "rsa-sha1") return perm("it uses an unknown method (" + s.Algo + ")");
            s.Weak = s.Algo == "rsa-sha1";
            var signed = G(t, "h").Split(':').Select(x => x.Trim(' ', '\t', '\r', '\n')).Where(x => x.Length > 0).ToList();
            if (!signed.Any(x => x.Equals("from", StringComparison.OrdinalIgnoreCase))) return perm("it doesn't cover the From line");
            if (s.Identity != null) { var idom = Domains.Of(s.Identity.Contains("@") ? s.Identity : "@" + s.Identity); if (idom != s.Domain && !idom.EndsWith("." + s.Domain)) return perm("its i= isn't in its own domain"); }
            long xp; if (G(t, "x") != null && long.TryParse(G(t, "x"), out xp) && DateTimeOffset.UtcNow.ToUnixTimeSeconds() > xp) { s.Status = "fail"; s.Why = "the signature has expired"; return s; }
            var canon = (G(t, "c") ?? "simple/simple").ToLowerInvariant().Split('/'); var hc = canon[0]; var bc = canon.Length > 1 ? canon[1] : "simple";
            if ((hc != "simple" && hc != "relaxed") || (bc != "simple" && bc != "relaxed")) return perm("it uses an unknown canonicalisation (" + G(t, "c") + ")");
            // the key, from DNS
            var q = dns.Txt(s.Selector + "._domainkey." + s.Domain);
            if (q.Error != null) { s.Status = "temperror"; s.Why = "couldn't look up the sender's key (" + q.Error + ")"; return s; }
            var keyRec = q.Txt.Select(Tags).FirstOrDefault(k => !k.ContainsKey("v") || k["v"] == "DKIM1");
            if (q.NotFound || keyRec == null) return perm(s.Domain + " doesn't publish this key");
            if (G(keyRec, "k") != null && G(keyRec, "k").ToLowerInvariant() != "rsa") return perm("the published key isn't an RSA key");
            var p = NoWs(G(keyRec, "p")); if (p.Length == 0) return perm(s.Domain + " has withdrawn this key");
            if (G(keyRec, "h") != null && !G(keyRec, "h").ToLowerInvariant().Split(':').Select(x => x.Trim()).Contains(s.Weak ? "sha1" : "sha256")) return perm("the key doesn't allow this hash");
            s.Testing = (G(keyRec, "t") ?? "").Split(':').Any(x => x.Trim() == "y");
            if (G(keyRec, "t") != null && (G(keyRec, "t") ?? "").Split(':').Any(x => x.Trim() == "s") && s.Identity != null && Domains.Of(s.Identity.Contains("@") ? s.Identity : "@" + s.Identity) != s.Domain) return perm("the key is only for the exact domain");
            RSAParameters key; try { key = Der.RsaPublic(Convert.FromBase64String(p)); } catch { return perm("the published key can't be read"); }
            if (key.Modulus.Length * 8 < 1024) return perm("the published key is too short to trust (" + key.Modulus.Length * 8 + " bits)");
            // the body
            var body = bc == "relaxed" ? BodyRelaxed(raw.Body) : BodySimple(raw.Body);
            if (G(t, "l") != null)
            {
                long len; if (!long.TryParse(G(t, "l"), out len) || len < 0) return perm("its l= isn't a number");
                if (len > body.Length) { s.Status = "fail"; s.Why = "the email is shorter than the signature says"; return s; }
                if (len < body.Length) s.Partial = true;
                body = body.Take((int)len).ToArray();
            }
            using (HashAlgorithm ha = s.Weak ? (HashAlgorithm)SHA1.Create() : SHA256.Create())
            {
                var bh = Convert.ToBase64String(ha.ComputeHash(body));
                if (bh != NoWs(G(t, "bh"))) { s.Status = "fail"; s.Why = "the text of the email was changed after it was signed"; return s; }
            }
            // the headers: each name in h= takes the next instance from the bottom; missing ones add nothing
            var sb = new StringBuilder(); var used = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in signed)
            {
                var all = raw.Headers.Where(x => x.Key.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)).ToList(); int k; used.TryGetValue(name, out k);
                if (k < all.Count) { var f = all[all.Count - 1 - k].Value; sb.Append(hc == "relaxed" ? HeaderRelaxed(f) : HeaderSimple(f)); }
                used[name] = k + 1;
            }
            var self = Regex.Replace(field, @"(?<=(^|[;:])[ \t\r\n]*b[ \t\r\n]*=)[^;]*", "", RegexOptions.None);   // the signature's own header, b= emptied
            if (!Regex.IsMatch(field, @"(^|[;:])\s*b\s*=")) return perm("the signature has no b= part");
            var selfC = hc == "relaxed" ? HeaderRelaxed(self) : HeaderSimple(self); sb.Append(selfC.Substring(0, selfC.Length - 2));
            byte[] sig; try { sig = Convert.FromBase64String(NoWs(G(t, "b"))); } catch { return perm("the signature itself can't be read"); }
            bool ok;
            using (var rsa = new RSACryptoServiceProvider())
            {
                rsa.ImportParameters(key);
                var data = Encoding.GetEncoding(28591).GetBytes(sb.ToString());
                using (HashAlgorithm ha = s.Weak ? (HashAlgorithm)SHA1.Create() : SHA256.Create())
                    try { ok = rsa.VerifyHash(ha.ComputeHash(data), CryptoConfig.MapNameToOID(s.Weak ? "SHA1" : "SHA256"), sig); } catch { ok = false; }
            }
            s.Status = ok ? "pass" : "fail"; if (!ok) s.Why = "the signature doesn't match - the email may have been changed, or someone else signed it";
            return s;
        }
        static string G(Dictionary<string, string> t, string k) { string v; return t.TryGetValue(k, out v) ? v : null; }
    }

    // ---------------- a tiny DER reader: SubjectPublicKeyInfo (or a bare RSAPublicKey) -> RSA parameters
    public static class Der
    {
        public static RSAParameters RsaPublic(byte[] der)
        {
            int i = 0; var top = Read(der, ref i, 0x30); int j = 0;
            var first = Peek(top, j);
            if (first == 0x30)   // SubjectPublicKeyInfo: SEQUENCE { AlgorithmIdentifier, BIT STRING }
            {
                var alg = Read(top, ref j, 0x30); int a = 0; var oid = Read(alg, ref a, 0x06);
                if (Convert.ToBase64String(oid) != Convert.ToBase64String(new byte[] { 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x01, 0x01, 0x01 })) throw new FormatException("not rsaEncryption");
                var bits = Read(top, ref j, 0x03); if (bits.Length < 1 || bits[0] != 0) throw new FormatException("bit string");
                var inner = bits.Skip(1).ToArray(); int k = 0; top = Read(inner, ref k, 0x30); j = 0;
            }
            var n = Read(top, ref j, 0x02); var e = Read(top, ref j, 0x02);
            return new RSAParameters { Modulus = Trim(n), Exponent = Trim(e) };
        }
        static byte[] Trim(byte[] b) { int z = 0; while (z < b.Length - 1 && b[z] == 0) z++; return b.Skip(z).ToArray(); }
        static int Peek(byte[] b, int i) { return i < b.Length ? b[i] : -1; }
        static byte[] Read(byte[] b, ref int i, int tag)
        {
            if (i >= b.Length || b[i] != tag) throw new FormatException("tag"); i++;
            int len = b[i++]; if (len > 0x80) { int n = len & 0x7f; if (n > 4) throw new FormatException("length"); len = 0; for (int k = 0; k < n; k++) len = (len << 8) | b[i++]; } else if (len == 0x80) throw new FormatException("indefinite");
            if (len < 0 || i + len > b.Length) throw new FormatException("short");
            var r = new byte[len]; Buffer.BlockCopy(b, i, r, 0, len); i += len; return r;
        }
    }

    // ---------------- DMARC (RFC 7489) on top of the DKIM results, SPF from the headers
    public static class Auth210
    {
        // public suffixes with more than one label (a small built-in subset of the Public Suffix List); everything else: the last label
        static readonly HashSet<string> Suffixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "co.uk", "org.uk", "ac.uk", "gov.uk", "me.uk", "ltd.uk", "plc.uk", "net.uk", "sch.uk", "nhs.uk", "police.uk", "mod.uk",
            "com.au", "net.au", "org.au", "edu.au", "gov.au", "asn.au", "id.au", "co.nz", "org.nz", "net.nz", "govt.nz", "ac.nz", "school.nz",
            "co.jp", "ne.jp", "or.jp", "ac.jp", "go.jp", "co.kr", "or.kr", "ne.kr", "go.kr", "co.za", "org.za", "gov.za", "co.in", "net.in", "org.in", "gov.in", "ac.in",
            "com.br", "net.br", "org.br", "gov.br", "com.mx", "org.mx", "gob.mx", "com.ar", "gob.ar", "com.cn", "net.cn", "org.cn", "gov.cn", "com.tw", "org.tw", "com.hk", "org.hk",
            "com.sg", "org.sg", "edu.sg", "com.my", "com.tr", "org.tr", "gov.tr", "co.il", "org.il", "ac.il", "co.id", "or.id", "com.ph", "com.vn", "com.pk", "com.ng", "com.eg", "com.sa",
            "co.th", "in.th", "com.ua", "com.pl", "com.es", "com.pt", "co.at", "or.at", "com.co", "com.pe", "com.ve", "com.uy", "co.ke", "co.tz", "co.ug" };
        public static string Org(string domain)
        {
            var d = (domain ?? "").ToLowerInvariant().Trim().TrimEnd('.'); var p = d.Split('.'); if (p.Length <= 2) return d;
            if (Suffixes.Contains(string.Join(".", p.Skip(p.Length - 2)))) return string.Join(".", p.Skip(p.Length - 3));   // a two-label suffix (co.uk) plus one label
            return string.Join(".", p.Skip(p.Length - 2));
        }
        public static bool Aligned(string a, string b, bool strict)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false; a = a.ToLowerInvariant().TrimEnd('.'); b = b.ToLowerInvariant().TrimEnd('.');
            return strict ? a == b : Org(a) == Org(b);
        }
        // SPF as the provider reported it: Authentication-Results spf=... smtp.mailfrom=..., else Received-SPF
        public static void SpfFrom(IList<KeyValuePair<string, string>> headers, string authResults, out string result, out string domain)
        {
            result = null; domain = null;
            var m = Regex.Match(authResults ?? "", @"\bspf\s*=\s*([a-z]+)([^;]*)", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                result = m.Groups[1].Value.ToLowerInvariant();
                var mf = Regex.Match(m.Groups[2].Value, @"smtp\.mailfrom\s*=\s*""?([^\s;""]+)", RegexOptions.IgnoreCase); if (mf.Success) domain = mf.Groups[1].Value.Contains("@") ? Domains.Of(mf.Groups[1].Value) : mf.Groups[1].Value.ToLowerInvariant();
                return;
            }
            var rs = headers == null ? null : headers.FirstOrDefault(h => h.Key.Trim().Equals("Received-SPF", StringComparison.OrdinalIgnoreCase)).Value;
            if (rs != null)
            {
                var v = rs.Substring(rs.IndexOf(':') + 1).Trim(); var w = Regex.Match(v, @"^([A-Za-z]+)"); if (w.Success) result = w.Groups[1].Value.ToLowerInvariant();
                var ef = Regex.Match(v, @"envelope-from\s*=\s*""?([^\s;""]+)", RegexOptions.IgnoreCase); if (ef.Success) domain = ef.Groups[1].Value.Contains("@") ? Domains.Of(ef.Groups[1].Value) : ef.Groups[1].Value.ToLowerInvariant();
            }
        }
        public class DmarcRecord { public string P = "none", Sp, Adkim = "r", Aspf = "r"; public bool FromOrg; }
        // null + error = couldn't ask; null + no error = none published
        public static DmarcRecord Lookup(string fromDomain, IDnsResolver dns, out string error)
        {
            error = null;
            foreach (var d in new[] { fromDomain, Org(fromDomain) }.Distinct())
            {
                var a = dns.Txt("_dmarc." + d);
                if (a.Error != null) { error = a.Error; return null; }
                var recs = a.Txt.Where(x => Regex.IsMatch(x, @"^\s*v\s*=\s*DMARC1\s*(;|$)", RegexOptions.IgnoreCase)).ToList();
                if (recs.Count > 1) return null;   // more than one record: as if none (RFC 7489 6.6.3)
                if (recs.Count == 1)
                {
                    var t = Dkim.Tags(recs[0]); string v; var r = new DmarcRecord { FromOrg = d != fromDomain };
                    if (t.TryGetValue("p", out v)) { v = v.ToLowerInvariant(); r.P = v == "reject" || v == "quarantine" ? v : "none"; }
                    if (t.TryGetValue("sp", out v)) { v = v.ToLowerInvariant(); r.Sp = v == "reject" || v == "quarantine" ? v : "none"; }
                    if (t.TryGetValue("adkim", out v) && v.ToLowerInvariant() == "s") r.Adkim = "s";
                    if (t.TryGetValue("aspf", out v) && v.ToLowerInvariant() == "s") r.Aspf = "s";
                    return r;
                }
            }
            return null;
        }

        // the whole check for one message (raw bytes as received; m gives the From address and the provider's headers)
        public static AuthVerdict Check(byte[] raw, MailItem m, IDnsResolver dns = null)
        {
            dns = dns ?? Dkim.Dns; var v = new AuthVerdict();
            var r = Dkim.Split(raw);
            var froms = r.Headers.Where(h => h.Key.Trim().Equals("From", StringComparison.OrdinalIgnoreCase)).ToList();
            string fromAddr = m != null ? m.FromAddr : null;
            if (froms.Count == 1) { MimeKit.InternetAddressList l; if (MimeKit.InternetAddressList.TryParse(froms[0].Value.Substring(froms[0].Value.IndexOf(':') + 1), out l) && l.Mailboxes.Count() == 1) fromAddr = l.Mailboxes.First().Address; else fromAddr = null; }
            else if (froms.Count > 1) fromAddr = null;
            v.FromDomain = Domains.Of(fromAddr); v.OrgDomain = v.FromDomain.Length > 0 ? Org(v.FromDomain) : null;
            v.Sigs = Dkim.Verify(raw, dns);
            string spf, spfDom; SpfFrom(r.Headers, m == null ? null : m.AuthResults, out spf, out spfDom); v.Spf = spf; v.SpfDomain = spfDom;
            var prov = Phish.Auth(m == null ? null : m.AuthResults); string pv; v.Provider = prov.TryGetValue("dmarc", out pv) ? pv : null;
            v.Offline = v.Sigs.Any(s => s.Status == "temperror");
            if (v.FromDomain.Length == 0) { v.Dmarc = "unknown"; v.DmarcWhy = froms.Count > 1 ? "the email has more than one From line" : "the email has no clear sender address"; return v; }
            string err; var rec = Lookup(v.FromDomain, dns, out err);
            if (err != null) { v.Offline = true; v.Dmarc = "unknown"; v.DmarcWhy = "couldn't look up " + v.FromDomain + "'s policy (" + err + ")"; return v; }
            bool strictD = rec != null && rec.Adkim == "s", strictS = rec != null && rec.Aspf == "s";
            bool dkimOk = v.Sigs.Any(s => s.Status == "pass" && Aligned(s.Domain, v.FromDomain, strictD));
            bool spfOk = spf == "pass" && Aligned(spfDom, v.FromDomain, strictS);
            if (rec == null) { v.Dmarc = "none"; v.DmarcWhy = v.FromDomain + " doesn't publish a DMARC policy"; return v; }
            v.Policy = rec.FromOrg && rec.Sp != null ? rec.Sp : rec.P;
            if (dkimOk || spfOk) { v.Dmarc = "pass"; v.DmarcWhy = dkimOk ? "signed by " + v.Sigs.First(s => s.Status == "pass" && Aligned(s.Domain, v.FromDomain, strictD)).Domain : "sent from a server " + spfDom + " allows (SPF, from the headers)"; return v; }
            // nothing aligned passed: a key we couldn't fetch, or a signature we can't check here, means we can't say "fail"
            var aligned = v.Sigs.Where(s => Aligned(s.Domain, v.FromDomain, strictD)).ToList();
            if (aligned.Any(s => s.Status == "temperror")) { v.Dmarc = "unknown"; v.DmarcWhy = "couldn't fetch " + v.FromDomain + "'s signing key"; return v; }
            if (aligned.Any(s => s.Status == "unsupported")) { v.Dmarc = "unknown"; v.DmarcWhy = v.FromDomain + " signs with Ed25519, which this PC can't check here"; return v; }
            v.Dmarc = "fail"; v.DmarcWhy = v.Sigs.Count == 0 ? "it isn't signed by " + v.FromDomain + (spf == null ? "" : " and SPF didn't vouch for it") : "no signature from " + v.FromDomain + " checks out" + (v.Sigs.Any(s => s.Status == "pass") ? " (it's signed by " + v.Sigs.First(s => s.Status == "pass").Domain + " instead)" : "");
            return v;
        }

        // ---- plain words for the reader and the phishing hints
        public static string Headline(AuthVerdict v)
        {
            if (v == null) return null;
            switch (v.Dmarc)
            {
                case "pass": return "Checked on this PC: " + v.FromDomain + " vouches for this email (DMARC pass" + (v.Best != null && v.Best.Status == "pass" ? ", DKIM signed by " + v.Best.Domain : "") + ").";
                case "fail": return "Checked on this PC: this email says it's from " + v.FromDomain + ", but " + v.FromDomain + "'s own check fails (DMARC) - " + (v.DmarcWhy ?? "").TrimEnd('.') + "." + (v.Policy == "reject" ? " " + v.FromDomain + " asks for mail like this to be refused." : v.Policy == "quarantine" ? " " + v.FromDomain + " asks for mail like this to go to junk." : "");
                case "none":
                    var p = v.Sigs.FirstOrDefault(s => s.Status == "pass");
                    return "Checked on this PC: " + v.FromDomain + " publishes no DMARC policy, so nothing can vouch for the sender" + (p != null ? " - the email is signed by " + p.Domain + " (DKIM)" : "") + ".";
                default: return v.Offline ? "Couldn't check the sender on this PC - " + v.DmarcWhy + ". That doesn't mean it's fake." : "Couldn't check the sender on this PC - " + (v.DmarcWhy ?? "").TrimEnd('.') + ".";
            }
        }
        public static List<string> Lines(AuthVerdict v)
        {
            var l = new List<string>();
            if (v.Sigs.Count == 0) l.Add("DKIM: not signed.");
            foreach (var s in v.Sigs)
            {
                var who = s.Domain ?? "?";
                switch (s.Status)
                {
                    case "pass": l.Add("DKIM: signed by " + who + " - checks out" + (s.Weak ? " (an old, weak method: rsa-sha1)" : "") + (s.Partial ? "; only the first part of the email is signed (l=), anything after it could have been added" : "") + (s.Testing ? "; the domain says this key is still being tested" : "") + "."); break;
                    case "fail": l.Add("DKIM: signed by " + who + " - doesn't check out: " + s.Why + "."); break;
                    case "unsupported": l.Add("DKIM: signed by " + who + " with Ed25519 - can't check here."); break;
                    case "temperror": l.Add("DKIM: signed by " + who + " - couldn't check: " + s.Why + "."); break;
                    default: l.Add("DKIM: signed by " + who + " - broken signature: " + s.Why + "."); break;
                }
            }
            l.Add("DMARC: " + (v.Dmarc == "pass" ? "pass - " + v.DmarcWhy : v.Dmarc == "fail" ? "fail - " + v.DmarcWhy + (v.Policy != null ? " (policy: " + v.Policy + ")" : "") : v.Dmarc == "none" ? "no policy published" : "couldn't check - " + v.DmarcWhy) + ".");
            l.Add("SPF (from the headers): " + (v.Spf ?? "not reported") + (v.SpfDomain != null ? " for " + v.SpfDomain : "") + ".");
            return l;
        }
        // the provider's verdict vs this PC's, when both have one and they differ
        public static string Disagree(AuthVerdict v)
        {
            if (v == null || v.Provider == null || (v.Dmarc != "pass" && v.Dmarc != "fail")) return null;
            if (v.Provider == "pass" && v.Dmarc == "fail") return "Your provider says this email passed DMARC, but the check on this PC failed. That happens when an email is changed after it arrives (some forwarding does this) - or when it's faked. Be careful with links and attachments.";
            if (v.Provider == "fail" && v.Dmarc == "pass") return "Your provider says this email failed DMARC, but the check on this PC passed. Providers also look at the sending server, which this PC can't see - so take your provider's warning seriously.";
            return null;
        }

        // ---- cached per message (the reader asks often); the slow part (DNS) runs off the UI thread
        static readonly Dictionary<string, AuthVerdict> done = new Dictionary<string, AuthVerdict>();
        public static AuthVerdict Cached(MailItem m) { if (m == null) return null; lock (done) { AuthVerdict v; return done.TryGetValue(m.Key, out v) ? v : null; } }
        public static AuthVerdict For(MailItem m, byte[] raw, IDnsResolver dns = null)
        {
            var v = Check(raw, m, dns);
            if (!v.Offline) lock (done) { if (done.Count > 500) done.Clear(); done[m.Key] = v; }   // couldn't check: try again next time
            return v;
        }
        public static void Forget() { lock (done) done.Clear(); }
        public static void Remember(MailItem m, AuthVerdict v) { if (m != null && v != null) lock (done) done[m.Key] = v; }   // --snap: made-up results
    }
}
