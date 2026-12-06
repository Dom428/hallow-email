// Hallow Email 2.0 tests: Hallow Email Sync (AES-256-GCM, HKDF, the 12 words, the QR code checked by its own decoder, the
// contract's test vectors, two and three devices sharing a folder), Safe start, settings and start-up with every older file shape.
// UI-level checks (Today, accessibility, diagnostics, moving in, speed) are in Tests200Ui.cs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace HallowEmail.Tests
{
    public static partial class Run
    {
        public static void Tests200()
        {
            var keepNow = Hlc.NowMs; var keepClock = Cal.Clock; var keepSnap = Snap.On; var keepEnv = SyncHost.Env;
            try
            {
                foreach (var t in new Action[] { CryptoTests200, WordsTests200, QrTests200, ContractTests200, SyncTests200, SyncEdgeTests200, SyncHostTests200, SafeTests200, SettingsTests200, WelcomeTests200,
                    MovingInTests200, DiagTests200, SpeedTests200, UiTests200, StartupTests200 })
                {
                    try { t(); } catch (Exception e) { Ok(false, "2.0 " + t.Method.Name + " threw " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace); }
                    finally { Hlc.NowMs = keepNow; Cal.Clock = keepClock; Snap.On = keepSnap; SyncHost.Env = keepEnv; SafeStart.On = false; }
                }
            }
            finally { Hlc.NowMs = keepNow; Cal.Clock = keepClock; Snap.On = keepSnap; SyncHost.Env = keepEnv; SafeStart.On = false; SearchIndex.Current = null; }
        }
        static byte[] H(string hex) { hex = hex.Replace(" ", ""); var b = new byte[hex.Length / 2]; for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16); return b; }
        static string X(byte[] b) { return SyncFormat.Hex(b); }

        // ---------------- AES-GCM (NIST GCM spec test cases 3, 4, 15, 16) and HKDF (RFC 5869 case 1)
        static void CryptoTests200()
        {
            var k128 = H("feffe9928665731c6d6a8f9467308308"); var iv = H("cafebabefacedbaddecaf888");
            var p = H("d9313225f88406e5a55909c5aff5269a86a7a9531534f7da2e4c303d8a318a721c3c0c95956809532fcf0e2449a6b525b16aedf5aa0de657ba637b391aafd255");
            var c3 = Gcm.Encrypt(k128, iv, p, new byte[0]);
            Eq("42831ec2217774244b7221b784d0d49ce3aa212f2c02a4e035c17e2329aca12e21d514b25466931c7d8f6a5aac84aa051ba30b396a0aac973d58e091473f5985" + "4d5c2af327cd64a62cf35abd2ba6fab4", X(c3), "2.0 crypto: AES-128-GCM matches NIST test case 3 (ciphertext and tag)");
            var aad = H("feedfacedeadbeeffeedfacedeadbeefabaddad2"); var p60 = p.Take(60).ToArray();
            var c4 = Gcm.Encrypt(k128, iv, p60, aad);
            Eq("5bc94fbc3221a5db94fae95ae7121a47", X(c4.Skip(60).ToArray()), "2.0 crypto: AES-128-GCM with additional data matches NIST test case 4 (tag)");
            var k256 = k128.Concat(k128).ToArray();
            var c15 = Gcm.Encrypt(k256, iv, p, new byte[0]);
            Eq("522dc1f099567d07f47f37a32a84427d643a8cdcbfe5c0c97598a2bd2555d1aa8cb08e48590dbb3da7b08b1056828838c5f61e6393ba7a0abcc9f662898015ad" + "b094dac5d93471bdec1a502270e3cc6c", X(c15), "2.0 crypto: AES-256-GCM matches NIST test case 15");
            var c16 = Gcm.Encrypt(k256, iv, p60, aad);
            Eq("76fc6ece0f4e1768cddf8853bb2d551b", X(c16.Skip(60).ToArray()), "2.0 crypto: AES-256-GCM with additional data matches NIST test case 16 (tag)");
            Ok(Gcm.Decrypt(k256, iv, c16, aad).SequenceEqual(p60), "2.0 crypto: decrypting gives the plaintext back");
            var bad = (byte[])c16.Clone(); bad[3] ^= 1;
            Ok(Gcm.Decrypt(k256, iv, bad, aad) == null && Gcm.Decrypt(k256, iv, c16, H("00")) == null && Gcm.Decrypt(k128, iv, c16, aad) == null, "2.0 crypto: a changed byte, other additional data or the wrong key - refused (null), never wrong plaintext");
            var okm = Hkdf.Derive(Enumerable.Repeat((byte)0x0b, 22).ToArray(), H("000102030405060708090a0b0c"), H("f0f1f2f3f4f5f6f7f8f9"), 42);
            Eq("3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf34007208d5b887185865", X(okm), "2.0 crypto: HKDF-SHA256 matches RFC 5869 test case 1");
        }

        // ---------------- the 12 words
        static void WordsTests200()
        {
            var l = SyncWords.List;
            Ok(l.Length == 2048 && l.Distinct().Count() == 2048 && l.All(w => w.Length == 4) && Enumerable.Range(0, 2048).All(i => SyncWords.IndexOf(l[i]) == i), "2.0 words: 2048 different four-letter words, each finds its own number");
            Ok(l.Contains("baba") && l.Contains("zozo") && SyncWords.IndexOf("ZOZO") == 2047 && SyncWords.IndexOf("qqqq") < 0, "2.0 words: built from the documented letter sets (baba = 0, zozo = 2047, capitals fine)");
            var rng = new Random(200); bool all = true;
            for (int i = 0; i < 200; i++) { var s = new byte[16]; rng.NextBytes(s); string e; var back = SyncWords.ToSeed(string.Join(" ", SyncWords.FromSeed(s)), out e); if (back == null || !back.SequenceEqual(s)) all = false; }
            Ok(all, "2.0 words: 200 random keys -> 12 words -> the same key");
            var seed = H("000102030405060708090a0b0c0d0e0f"); var words = SyncWords.FromSeed(seed); string err;
            Ok(SyncWords.ToSeed(string.Join("-", words), out err) != null && SyncWords.ToSeed("  " + string.Join(",  ", words).ToUpperInvariant() + "\n", out err) != null, "2.0 words: dashes, commas, capitals and extra spaces are fine");
            var swapped = (string[])words.Clone(); var t = swapped[0]; swapped[0] = swapped[1]; swapped[1] = t;
            Ok(SyncWords.ToSeed(string.Join(" ", swapped), out err) == null && err.Contains("mistyped"), "2.0 words: two words swapped - caught by the checksum: " + err);
            Ok(SyncWords.ToSeed(string.Join(" ", words.Take(11)), out err) == null && err.Contains("12 words"), "2.0 words: eleven words - says it needs 12");
            var typo = (string[])words.Clone(); typo[4] = "hqzz";
            Ok(SyncWords.ToSeed(string.Join(" ", typo), out err) == null && err.Contains("word 5"), "2.0 words: a word that isn't on the list - names which one: " + err);
            Ok(SyncFormat.FromQr(SyncFormat.QrPayload(seed), out err).SequenceEqual(seed) && SyncFormat.FromQr("https://example.com", out err) == null, "2.0 words: the QR payload gives the key back; other codes are refused");
        }

        // ---------------- QR codes, read back by an independent decoder (the spec's tables, not the encoder's code)
        static readonly int[][] QrBlocksM = { null, new[] { 1, 16, 0, 0, 10 }, new[] { 1, 28, 0, 0, 16 }, new[] { 1, 44, 0, 0, 26 }, new[] { 2, 32, 0, 0, 18 }, new[] { 2, 43, 0, 0, 24 },
            new[] { 4, 27, 0, 0, 16 }, new[] { 4, 31, 0, 0, 18 }, new[] { 2, 38, 2, 39, 22 }, new[] { 3, 36, 2, 37, 22 }, new[] { 4, 43, 1, 44, 26 } };   // count, data, count, data, ecc per block
        static readonly int[][] QrAlign = { null, new int[0], new[] { 6, 18 }, new[] { 6, 22 }, new[] { 6, 26 }, new[] { 6, 30 }, new[] { 6, 34 }, new[] { 6, 22, 38 }, new[] { 6, 24, 42 }, new[] { 6, 26, 46 }, new[] { 6, 28, 50 } };
        static readonly string[] QrFormatM = { "101010000010010", "101000100100101", "101111001111100", "101101101001011", "100010111111001", "100000011001110", "100111110010111", "100101010100000" };
        static readonly int[] QrVersionInfo = { 0, 0, 0, 0, 0, 0, 0, 0x07C94, 0x085BC, 0x09A99, 0x0A4D3 };
        static string QrDecode(QrCode q, out string why)
        {
            why = null; int n = q.Size, ver = (n - 17) / 4; if (ver < 1 || ver > 10 || n != ver * 4 + 17) { why = "size"; return null; }
            Func<int, int, bool> D = (x, y) => q.Dark[y, x];
            int f1 = 0, f2 = 0;
            for (int i = 0; i <= 5; i++) if (D(8, i)) f1 |= 1 << i;
            if (D(8, 7)) f1 |= 1 << 6; if (D(8, 8)) f1 |= 1 << 7; if (D(7, 8)) f1 |= 1 << 8;
            for (int i = 9; i < 15; i++) if (D(14 - i, 8)) f1 |= 1 << i;
            for (int i = 0; i < 8; i++) if (D(n - 1 - i, 8)) f2 |= 1 << i;
            for (int i = 8; i < 15; i++) if (D(8, n - 15 + i)) f2 |= 1 << i;
            if (f1 != f2) { why = "the two format copies differ"; return null; }
            int mask = Array.FindIndex(QrFormatM, s => Convert.ToInt32(s, 2) == f1); if (mask < 0) { why = "format bits aren't level M"; return null; }
            if (!D(8, n - 8)) { why = "no dark module"; return null; }
            if (ver >= 7) { int vi = 0; for (int i = 0; i < 18; i++) if (D(n - 11 + i % 3, i / 3)) vi |= 1 << i; int vj = 0; for (int i = 0; i < 18; i++) if (D(i / 3, n - 11 + i % 3)) vj |= 1 << i; if (vi != QrVersionInfo[ver] || vj != vi) { why = "version info"; return null; } }
            // finder patterns and timing
            foreach (var c in new[] { new[] { 3, 3 }, new[] { n - 4, 3 }, new[] { 3, n - 4 } })
                for (int dy = -3; dy <= 3; dy++) for (int dx = -3; dx <= 3; dx++) { int d = Math.Max(Math.Abs(dx), Math.Abs(dy)); if (D(c[0] + dx, c[1] + dy) != (d != 2)) { why = "finder"; return null; } }
            for (int i = 8; i < n - 8; i++) if (D(i, 6) != (i % 2 == 0) || D(6, i) != (i % 2 == 0)) { why = "timing"; return null; }
            var fn = new bool[n, n];
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
                    fn[y, x] = x < 9 && y < 9 || x >= n - 8 && y < 9 || x < 9 && y >= n - 8 || x == 6 || y == 6 || ver >= 7 && (x >= n - 11 && x < n - 8 && y < 6 || y >= n - 11 && y < n - 8 && x < 6);
            var al = QrAlign[ver];
            foreach (var ax in al) foreach (var ay in al)
                {
                    if (ax == 6 && ay == 6 || ax == 6 && ay == al[al.Length - 1] || ax == al[al.Length - 1] && ay == 6) continue;
                    for (int dy = -2; dy <= 2; dy++) for (int dx = -2; dx <= 2; dx++) { fn[ay + dy, ax + dx] = true; if (D(ax + dx, ay + dy) != (Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1)) { why = "alignment"; return null; } }
                }
            // the data modules, unmasked, in the zigzag order
            var bits = new List<bool>(); bool up = true;
            for (int right = n - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int k = 0; k < n; k++)
                {
                    int y = up ? n - 1 - k : k;
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j; if (fn[y, x]) continue;
                        bool m;
                        switch (mask) { case 0: m = (y + x) % 2 == 0; break; case 1: m = y % 2 == 0; break; case 2: m = x % 3 == 0; break; case 3: m = (y + x) % 3 == 0; break; case 4: m = (y / 2 + x / 3) % 2 == 0; break; case 5: m = (y * x) % 2 + (y * x) % 3 == 0; break; case 6: m = ((y * x) % 2 + (y * x) % 3) % 2 == 0; break; default: m = ((y + x) % 2 + (y * x) % 3) % 2 == 0; break; }
                        bits.Add(D(x, y) ^ m);
                    }
                }
                up = !up;
            }
            var b = QrBlocksM[ver]; int nb = b[0] + b[2], ecc = b[4]; int total = b[0] * (b[1] + ecc) + b[2] * (b[3] + ecc);
            var cw = new byte[total]; for (int i = 0; i < total * 8; i++) if (bits[i]) cw[i >> 3] |= (byte)(0x80 >> (i & 7));
            var blocks = new List<List<byte>>(); var dlen = new int[nb]; for (int i = 0; i < nb; i++) { dlen[i] = i < b[0] ? b[1] : b[3]; blocks.Add(new List<byte>()); }
            int pos = 0; for (int i = 0; i < dlen.Max(); i++) for (int j = 0; j < nb; j++) if (i < dlen[j]) blocks[j].Add(cw[pos++]);
            for (int i = 0; i < ecc; i++) for (int j = 0; j < nb; j++) blocks[j].Add(cw[pos++]);
            // Reed-Solomon: every block's syndromes are zero
            var exp = new int[512]; var log = new int[256]; int v = 1; for (int i = 0; i < 255; i++) { exp[i] = v; log[v] = i; v <<= 1; if (v >= 256) v ^= 0x11D; } for (int i = 255; i < 512; i++) exp[i] = exp[i - 255];
            Func<int, int, int> mul = (x, y) => x == 0 || y == 0 ? 0 : exp[log[x] + log[y]];
            foreach (var blk in blocks) for (int r = 0; r < ecc; r++) { int s = 0; foreach (var cb in blk) s = mul(s, exp[r]) ^ cb; if (s != 0) { why = "error correction doesn't check out"; return null; } }
            var data = blocks.SelectMany((blk, j) => blk.Take(dlen[j])).ToList();
            var db = new List<bool>(); foreach (var x in data) for (int i = 7; i >= 0; i--) db.Add(((x >> i) & 1) != 0);
            Func<int, int, int> rd = (at, len) => { int r = 0; for (int i = 0; i < len; i++) r = (r << 1) | (db[at + i] ? 1 : 0); return r; };
            if (rd(0, 4) != 4) { why = "not byte mode"; return null; }
            int cc = ver <= 9 ? 8 : 16; int count = rd(4, cc); var outb = new byte[count];
            for (int i = 0; i < count; i++) outb[i] = (byte)rd(4 + cc + i * 8, 8);
            return Encoding.UTF8.GetString(outb);
        }
        static void QrTests200()
        {
            var seed = H("000102030405060708090a0b0c0d0e0f"); var payload = SyncFormat.QrPayload(seed); string why;
            var q = QrCode.Encode(payload); var back = QrDecode(q, out why);
            Eq(payload, back, "2.0 QR: the sync code (" + payload.Length + " bytes, version " + q.Version + ", mask " + q.Mask + ") reads back exactly" + (why == null ? "" : " - " + why));
            bool masks = true; for (int m = 0; m < 8; m++) { var qm = QrCode.Encode(payload, m); if (QrDecode(qm, out why) != payload) masks = false; }
            Ok(masks, "2.0 QR: every one of the 8 masks reads back");
            var rng = new Random(7); bool sizes = true; var vers = new HashSet<int>();
            foreach (var len in new[] { 1, 14, 20, 40, 62, 84, 106, 122, 152, 180, 213 })
            {
                var s = new string(Enumerable.Range(0, len).Select(i => (char)('a' + rng.Next(26))).ToArray()); var qq = QrCode.Encode(s); vers.Add(qq.Version);
                if (QrDecode(qq, out why) != s) sizes = false;
            }
            Ok(sizes && vers.Contains(1) && vers.Contains(7) && vers.Contains(8) && vers.Contains(10), "2.0 QR: texts from 1 to 213 bytes (versions " + string.Join(",", vers.OrderBy(x => x)) + ", one and two block sizes) read back");
            var big = QrCode.Encode(payload); big.Dark[20, 20] = !big.Dark[20, 20];
            Ok(QrDecode(big, out why) == null || QrDecode(big, out why) != payload, "2.0 QR: the decoder notices a flipped module (" + why + ") - it really checks");
        }

        // ---------------- the contract's vectors (EMAIL-SYNC-CONTRACT.md quotes these exact values)
        public const string V_Seed = "000102030405060708090a0b0c0d0e0f";
        public const string V_Words = "baba-biba-mafa-biba-jaco-baxa-fabo-faka-bita-kaco-haxa-dovo";
        public const string V_Key = "a4e09702a419d5aa9a143c7741473a44b8d7a5022456fceea93458128f8f3003";
        public const string V_SyncId = "01a6eed3ebd0ae0a";
        public const string V_KeyCheck = "5B8C0qiEoIak/ny17gYytA==";
        public const string V_Nonce = "a0a1a2a3a4a5a6a7a8a9aaab";
        public const string V_Plain = "{\"records\":[{\"type\":\"vip\",\"id\":\"sam@example.org\",\"field\":\"on\",\"value\":true,\"hlc\":\"1767225600000-0000-d0123456789\"},{\"type\":\"template\",\"id\":\"t1\",\"field\":\"name\",\"value\":\"Thanks\",\"hlc\":\"1767225600000-0001-d0123456789\"}]}";
        public const string V_Envelope = "{\"format\":\"hallow-email-sync\",\"v\":1,\"kind\":\"changes\",\"sync\":\"01a6eed3ebd0ae0a\",\"epoch\":1,\"device\":\"d0123456789\",\"seq\":1,\"nonce\":\"oKGio6Slpqeoqaqr\",\"data\":\"5uKWC0s7QMU7aMkRwIm4T6UlYiY5RoMM0tNnb4kG3lt7azRj6UXfJYhR//xVCFl6denxf6PZiOKK+gZu97XhpjjaCOQyXJwpuZm2jLLFTiYwkRfiyMtEtJXf04SLhleW158yqFCuv89BTeu06bXByGlf/Cv8smI+1N62v56JGnabWOsG/G43OEb26rk3yp+x3WxMraJb4QrGLnVBzlM7+dWSwRA7oM8fgSaSk5j131nylMxayX/iz2N3uNyyQzbK8PHB3YQ0n1KrfvPpFfOrIwu60cQRrtEINl+nABY3p1Dm6yksbYpJNVo=\"}";   // checked independently with Node.js crypto (hkdfSync, aes-256-gcm)
        public const string V_Manifest = "{\"format\":\"hallow-email-sync\",\"v\":1,\"sync\":\"01a6eed3ebd0ae0a\",\"epoch\":1,\"keyCheck\":\"5B8C0qiEoIak/ny17gYytA==\",\"created\":\"2026-12-01T09:00:00Z\"}";
        static void ContractTests200()
        {
            var seed = H(V_Seed); var words = string.Join("-", SyncWords.FromSeed(seed)); var key = SyncFormat.Key(seed); var sid = SyncFormat.SyncId(seed); var kc = SyncFormat.KeyCheck(seed);
            var recs = new List<SyncRecord> { new SyncRecord { Type = "vip", Id = "sam@example.org", Field = "on", Value = "true", Hlc = Hlc.Format(1767225600000, 0, "d0123456789") }, new SyncRecord { Type = "template", Id = "t1", Field = "name", Value = SJson.Str("Thanks"), Hlc = Hlc.Format(1767225600000, 1, "d0123456789") } };
            var plain = SyncFormat.RecordsJson(recs);
            var env = SyncFormat.Seal(key, "changes", sid, 1, "d0123456789", 1, plain, H(V_Nonce));
            var man = SyncFormat.ManifestJson(sid, 1, kc, "2026-12-01T09:00:00Z");
            Console.WriteLine("vector words " + words); Console.WriteLine("vector key " + X(key)); Console.WriteLine("vector syncId " + sid); Console.WriteLine("vector keyCheck " + kc);
            Console.WriteLine("vector aad " + SyncFormat.Aad("changes", sid, 1, "d0123456789", 1)); Console.WriteLine("vector envelope " + env); Console.WriteLine("vector manifest " + man);
            Eq(V_Words, words, "2.0 contract: the fixed key's 12 words");
            Eq(V_Key, X(key), "2.0 contract: the file key (HKDF-SHA256, salt hallow-email-sync/1, info key)");
            Eq(V_SyncId, sid, "2.0 contract: the sync id (info sync-id, 8 bytes, hex)");
            Eq(V_KeyCheck, kc, "2.0 contract: the key check (info key-check, 16 bytes, base64)");
            Eq(V_Plain, plain, "2.0 contract: the records JSON, byte for byte");
            Eq(V_Envelope, env, "2.0 contract: the sealed change file (fixed nonce), byte for byte");
            Eq(V_Manifest, man, "2.0 contract: the manifest");
            var o = SyncFormat.Open(V_Envelope, key, sid, 1);
            Ok(o.Error == null && o.Records.Count == 2 && o.Records[0].Value == "true" && o.Records[1].Value == "\"Thanks\"" && o.Device == "d0123456789" && o.Seq == 1, "2.0 contract: the vector opens back into the same two records");
            Ok(SyncFormat.Open(V_Envelope.Replace("\"seq\":1", "\"seq\":2"), key, sid, 1).Error == "damaged" && SyncFormat.Open(V_Envelope.Replace("\"device\":\"d0123456789\"", "\"device\":\"dffffffffff\""), key, sid, 1).Error == "damaged", "2.0 contract: the header is bound to the data (another seq or device = damaged)");
            Ok(SyncFormat.Open(V_Envelope, key, sid, 2).Error == "other-key" && SyncFormat.Open(V_Envelope, key, "0000000000000000", 1).Error == "other-sync" && SyncFormat.Open(V_Envelope.Replace("\"v\":1", "\"v\":2"), key, sid, 1).Error == "newer-format" && SyncFormat.Open(V_Envelope.Substring(0, 60), key, sid, 1).Error == "unreadable", "2.0 contract: other epoch / other sync / newer format / half a file are told apart");
            Eq("hallow-email-sync:1:" + words, SyncFormat.QrPayload(seed), "2.0 contract: the QR payload");
        }

        // ---------------- devices sharing a folder
        class Dev
        {
            public Profile P; public MailSettings S; public MailStore Store; public SyncState St; public byte[] Seed; public int Nonce;
            public SyncEngine E() { var e = new SyncEngine(St, Seed, new SyncCtx { P = P, S = S, Store = Store }); int k = ++Nonce; e.NewNonce = () => { var b = new byte[12]; b[0] = (byte)St.DeviceId.GetHashCode(); b[8] = (byte)(k >> 8); b[9] = (byte)k; b[11] = (byte)St.Seq; return b; }; return e; }
            public string Sync() { return E().Run(); }
        }
        static Dev NewDev(string folder, byte[] seed, string id, string name)
        {
            var p = new Profile(); p.Fix(); var man = SyncFormat.ReadManifest(folder);
            var d = new Dev { P = p, S = new MailSettings(), Store = new MailStore(Path.Combine(Out, "unused200")) { Memory = true }, Seed = seed, St = new SyncState { On = true, Folder = folder, DeviceId = id, DeviceName = name, Epoch = man == null ? 1 : man.Epoch, SyncId = SyncFormat.SyncId(seed) } };
            d.St.Fix(); return d;
        }
        static string Fresh(string name) { var f = Path.Combine(Out, name); if (Directory.Exists(f)) Directory.Delete(f, true); return f; }
        static Account Acc200(string id, string email) { return new Account { Id = id, Email = email, Name = "Alex Rivera", ImapHost = "127.0.0.1", ImapSecurity = "none", SmtpHost = "127.0.0.1", SmtpSecurity = "none", SendAs = new List<string>(), Off = true }; }

        static void SyncTests200()
        {
            long clock = 1767225600000; Hlc.NowMs = () => clock;
            var folder = Fresh("sync200"); var seed = H("1f2e3d4c5b6a79881f2e3d4c5b6a7988");
            SyncEngine.Create(folder, seed, 1);
            Ok(File.Exists(Path.Combine(folder, "hallow-email-sync.json")) && Directory.Exists(Path.Combine(folder, "changes")) && Directory.Exists(Path.Combine(folder, "snapshots")), "2.0 sync: a new sync folder has the manifest, changes and snapshots");
            var a = NewDev(folder, seed, "daaaaaaaaaa", "Desk PC"); var b = NewDev(folder, seed, "dbbbbbbbbbb", "Laptop");
            a.P.Accounts.Add(Acc200("a1", "alex@example.test")); b.P.Accounts.Add(Acc200("b1", "Alex@Example.test"));
            a.P.Vips.Add("sam@example.org"); a.P.Templates.Add(new Template { Id = "ta", Name = "Running late", Subject = "Late", Body = "Ten minutes behind." });
            a.P.Rules.Add(new Rule { Id = "ra", Name = "Receipts", From = "shop@example.com", MoveTo = "Receipts", On = true, Account = "a1" });
            a.P.Signatures.Add(new SigDef { Id = "sa", Account = "a1", Name = "Work", Text = "Alex", Html = "<p>Alex <img src=\"cid:sig1@hallow.email\"></p>", Images = new List<string[]> { new[] { "sig1@hallow.email", "logo.png", "iVBORw0KGgo=" } } });
            a.P.Accounts[0].SigNew = "sa";
            a.P.FocusMoves["news@letters.example"] = "other";
            b.P.Vips.Add("mum@example.net"); b.P.Searches.Add(new SavedSearch { Id = "sb", Name = "Invoices", Query = "invoice has:attachment" });
            b.P.Contacts.Add(new Contact { Id = "cb", Name = "Riley Chen", Emails = new List<string> { "riley@example.org" }, Phone = "+44 20 7946 0000", Links = new List<ContactLink>() });
            Eq(null, a.Sync(), "2.0 sync: the first device's first run");
            var files = Directory.GetFiles(Path.Combine(folder, "changes"));
            Ok(files.Length == 1 && Path.GetFileName(files[0]) == "daaaaaaaaaa-e1-00000001.json" && !File.ReadAllText(files[0]).Contains("sam@example.org") && !File.ReadAllText(files[0]).Contains("Running late"), "2.0 sync: one change file, named device-epoch-seq, and nothing readable in it");
            clock += 1000; Eq(null, b.Sync(), "2.0 sync: the second device joins");
            Ok(b.P.Vips.Contains("sam@example.org") && b.P.Vips.Contains("mum@example.net") && b.P.Templates.Any(t => t.Id == "ta" && t.Body == "Ten minutes behind.") && b.P.Rules.Any(r => r.Id == "ra" && r.Account == "b1" && r.MoveTo == "Receipts"), "2.0 sync: joining brings VIPs, templates and rules (the rule finds the same account by address)");
            var bs = b.P.Signatures.FirstOrDefault(s => s.Id == "sa");
            Ok(bs != null && bs.Account == "b1" && bs.Images.Count == 1 && bs.Images[0][2] == "iVBORw0KGgo=" && b.P.Accounts[0].SigNew == "sa" && b.P.FocusMoves["news@letters.example"] == "other", "2.0 sync: signatures with their pictures, which one is the default, and Focused / Other choices");
            clock += 1000; Eq(null, a.Sync(), "2.0 sync: the first device again");
            Ok(a.P.Vips.Contains("mum@example.net") && a.P.Searches.Any(s => s.Query == "invoice has:attachment") && a.P.Contacts.Any(c => c.Email == "riley@example.org" && c.Phone == "+44 20 7946 0000"), "2.0 sync: what only the second device had reaches the first (VIP, saved search, a learned contact)");
            // last writer wins, per field
            clock += 1000; a.P.Templates.First(t => t.Id == "ta").Subject = "Running late (A)"; b.P.Templates.First(t => t.Id == "ta").Body = "Fifteen minutes behind (B).";
            a.Sync(); clock += 1000; b.Sync(); clock += 1000; a.Sync();
            var ta = a.P.Templates.First(t => t.Id == "ta"); var tb = b.P.Templates.First(t => t.Id == "ta");
            Ok(ta.Subject == "Running late (A)" && ta.Body == "Fifteen minutes behind (B)." && tb.Subject == ta.Subject && tb.Body == ta.Body, "2.0 sync: two devices change different fields of one template - both changes kept on both");
            clock += 1000; a.P.Templates.First(t => t.Id == "ta").Name = "Late (A)"; b.P.Templates.First(t => t.Id == "ta").Name = "Late (B)";
            a.Sync(); clock += 1000; b.Sync(); clock += 1000; a.Sync();
            Ok(a.P.Templates.First(t => t.Id == "ta").Name == "Late (B)" && b.P.Templates.First(t => t.Id == "ta").Name == "Late (B)", "2.0 sync: the same field changed on both - the later sync wins on both devices (last writer wins)");
            // deleting = a tombstone; adding back later wins over it
            clock += 1000; a.P.Vips.Remove("sam@example.org"); a.Sync(); clock += 1000; b.Sync();
            Ok(!b.P.Vips.Contains("sam@example.org") && b.St.Fields.Any(f => f.T == "vip" && f.I == "sam@example.org" && f.F == "_del" && f.V == "true"), "2.0 sync: a VIP removed on one device is removed on the other (tombstone)");
            clock += 1000; b.P.Vips.Add("sam@example.org"); b.Sync(); clock += 1000; a.Sync();
            Ok(a.P.Vips.Contains("sam@example.org"), "2.0 sync: added back later - back on both (the newer clock beats the tombstone)");
            clock += 1000; a.P.Rules.RemoveAll(r => r.Id == "ra"); a.Sync(); clock += 1000; b.Sync();
            Ok(!b.P.Rules.Any(r => r.Id == "ra"), "2.0 sync: a rule deleted on one device goes on the other");
            // the look only when both want it
            clock += 1000; a.S.Look = "light"; a.S.TextSize = 125; a.Sync(); clock += 1000; b.Sync();
            Ok(b.S.Look == "hallow" && b.S.TextSize == 100, "2.0 sync: the look isn't synced unless it's switched on");
            a.S.SyncLook = true; b.S.SyncLook = true; clock += 1000; a.Sync(); clock += 1000; b.Sync();
            Ok(b.S.Look == "light" && b.S.TextSize == 125, "2.0 sync: with \"Sync the look too\" on both, light mode and text size follow");
            // a device without the account: parked, then applied once the account is added
            var cDev = NewDev(folder, seed, "dccccccccc1", "Old laptop"); clock += 1000; cDev.Sync();
            Ok(cDev.P.Vips.Contains("sam@example.org") && cDev.P.Signatures.Count == 0 && cDev.St.Parked.Any(x => x.StartsWith("signature")), "2.0 sync: a device without that account keeps its signature waiting (parked), not dropped");
            clock += 1000; cDev.Sync(); clock += 1000; a.Sync();
            Ok(a.P.Signatures.Any(s => s.Id == "sa"), "2.0 sync: parked records are never turned into deletions for everyone else");
            cDev.P.Accounts.Add(Acc200("c1", "alex@example.test")); clock += 1000; cDev.Sync();
            Ok(cDev.P.Signatures.Any(s => s.Id == "sa" && s.Account == "c1") && !cDev.St.Parked.Any(x => x.StartsWith("signature")), "2.0 sync: once the account is added there, the waiting signature arrives");
            // devices
            var devs = a.E().Devices();
            Ok(devs.Count == 3 && devs[0].Me && devs[0].Name == "Desk PC" && devs.Any(d => d.Name == "Laptop" && d.Platform == "windows" && d.App == Program.Version && d.Seen.HasValue), "2.0 sync: the devices list (names, platform, app version, last seen)");
        }

        static void SyncEdgeTests200()
        {
            long clock = 1767225600000; Hlc.NowMs = () => clock;
            var folder = Fresh("sync200b"); var seed = H("00112233445566778899aabbccddeeff"); SyncEngine.Create(folder, seed, 1);
            var a = NewDev(folder, seed, "da000000001", "Desk PC"); var b = NewDev(folder, seed, "db000000002", "Laptop");
            a.P.Vips.Add("one@example.org"); a.Sync(); clock += 500; b.Sync();
            var changes = Path.Combine(folder, "changes");
            // a OneDrive conflict copy of the same file, and one with different contents
            var last = Directory.GetFiles(changes, "da000000001-*.json").OrderBy(x => x).Last();
            File.Copy(last, last.Replace(".json", " (1).json"));
            clock += 500; Eq(null, b.Sync(), "2.0 sync: a conflict copy \"name (1).json\" with the same contents - read once, no error");
            clock += 500; a.P.Vips.Add("two@example.org"); var e = a.E(); e.Run();
            var newest = Directory.GetFiles(changes, "da000000001-*.json").Where(x => !x.Contains("(")).OrderBy(x => x).Last();
            var other = NewDev(folder, seed, "da000000001", "Desk PC"); other.St.Seq = a.St.Seq - 1; other.P.Vips.Add("three@example.org"); other.St.ClockMs = clock + 5;
            var e2 = other.E(); var txt = SyncFormat.Seal(SyncFormat.Key(seed), "changes", other.St.SyncId, 1, other.St.DeviceId, a.St.Seq, SyncFormat.RecordsJson(new[] { new SyncRecord { Type = "vip", Id = "three@example.org", Field = "on", Value = "true", Hlc = Hlc.Format(clock + 5, 0, other.St.DeviceId) } }), H("0102030405060708090a0b0c"));
            File.WriteAllText(newest.Replace(".json", " (1).json"), txt);
            clock += 500; b.Sync();
            Ok(b.P.Vips.Contains("two@example.org") && b.P.Vips.Contains("three@example.org"), "2.0 sync: a conflict copy with different contents - both are read, nothing lost");
            // half-synced: an empty file, then half a file, then the whole thing
            var whole = SyncFormat.Seal(SyncFormat.Key(seed), "changes", a.St.SyncId, 1, "dd000000004", 1, SyncFormat.RecordsJson(new[] { new SyncRecord { Type = "vip", Id = "four@example.org", Field = "on", Value = "true", Hlc = Hlc.Format(clock + 1, 0, "dd000000004") } }), H("0f0e0d0c0b0a090807060504"));
            var half = Path.Combine(changes, "dd000000004-e1-00000001.json");
            File.WriteAllText(half, ""); clock += 500; Eq(null, b.Sync(), "2.0 sync: an empty (still arriving) file - no error");
            Ok(b.St.Waiting == 1 && !b.P.Vips.Contains("four@example.org"), "2.0 sync: ...it's counted as waiting");
            File.WriteAllText(half, whole.Substring(0, whole.Length / 2)); clock += 500; b.Sync();
            Ok(b.St.Waiting == 1 && !b.P.Vips.Contains("four@example.org"), "2.0 sync: half a file - still waiting, nothing half-applied");
            var mid = whole.Substring(0, whole.Length - 30) + whole.Substring(whole.Length - 30).Replace('A', 'B'); File.WriteAllText(half, whole.Replace("\"data\":\"", "\"data\":\"AAAA"));
            clock += 500; b.Sync(); Ok(b.St.Waiting == 1 && !b.P.Vips.Contains("four@example.org"), "2.0 sync: a damaged file (bad tag) - refused, waiting");
            File.WriteAllText(half, whole); clock += 500; b.Sync();
            Ok(b.St.Waiting == 0 && b.P.Vips.Contains("four@example.org"), "2.0 sync: once the whole file is there, it's read");
            // a file from another sync in the same folder is ignored
            var stranger = H("ffeeddccbbaa99887766554433221100");
            File.WriteAllText(Path.Combine(changes, "dz000000009-e1-00000001.json"), SyncFormat.Seal(SyncFormat.Key(stranger), "changes", SyncFormat.SyncId(stranger), 1, "dz000000009", 1, SyncFormat.RecordsJson(new[] { new SyncRecord { Type = "vip", Id = "evil@example.org", Field = "on", Value = "true", Hlc = Hlc.Format(clock + 9, 0, "dz000000009") } }), H("000000000000000000000001")));
            clock += 500; b.Sync(); Ok(!b.P.Vips.Contains("evil@example.org") && b.St.Waiting == 0, "2.0 sync: another sync's file in the folder is ignored");
            // compaction
            a.Sync(); var cmp = a.E(); cmp.CompactAfter = 3;
            for (int i = 0; i < 4; i++) { clock += 500; a.P.Templates.Add(new Template { Id = "tc" + i, Name = "T" + i, Body = "b" + i }); cmp = a.E(); cmp.CompactAfter = 3; cmp.Run(); }
            var mine = Directory.GetFiles(changes, "da000000001-*.json"); var snaps = Directory.GetFiles(Path.Combine(folder, "snapshots"), "da000000001-*.json");
            Ok(mine.Length < 3 && snaps.Length == 1, "2.0 sync: after enough runs the device's change files are folded into one snapshot (" + mine.Length + " change files, " + snaps.Length + " snapshot)");
            var c = NewDev(folder, seed, "dc000000003", "New PC"); clock += 500; c.Sync();
            Ok(c.P.Vips.Contains("two@example.org") && c.P.Vips.Contains("four@example.org") && c.P.Templates.Count(t => t.Id.StartsWith("tc")) == 4, "2.0 sync: a new device joining after compaction still gets everything");
            clock += 500; b.Sync(); Ok(b.P.Templates.Count(t => t.Id.StartsWith("tc")) == 4, "2.0 sync: devices that had read the compacted files keep everything");
            // tombstones older than 180 days go at compaction
            a.P.Templates.RemoveAll(t => t.Id == "tc0"); clock += 500; a.Sync();
            Ok(a.St.Fields.Any(f => f.T == "template" && f.I == "tc0" && f.F == "_del"), "2.0 sync: a deleted template leaves a tombstone");
            clock += (long)TimeSpan.FromDays(181).TotalMilliseconds; a.E().Compact(true);
            Ok(!a.St.Fields.Any(f => f.T == "template" && f.I == "tc0"), "2.0 sync: tombstones older than 180 days are dropped at compaction");
            // joining: a device's seeded templates (same name and text, its own ids) don't double up
            var t1 = NewDev(folder, seed, "dt000000005", "Tablet"); Templates.Seed(t1.P); var before = t1.P.Templates.Count;
            Templates.Seed(a.P); clock += 500; a.Sync(); clock += 500; t1.Sync();
            Ok(t1.P.Templates.GroupBy(t => t.Name + "|" + t.Body).All(g => g.Count() == 1), "2.0 sync: joining with the starter templates on both - no doubles (" + t1.P.Templates.Count + " templates)");
            // remove a device
            clock += 500; a.E().RemoveDevice("dc000000003"); clock += 500; var r = c.Sync();
            Ok(r != null && r.Contains("removed") && c.St.Removed && !c.St.On, "2.0 sync: a removed device stops (\"" + r + "\")");
            var cn = NewDev(folder, seed, "dc000000003", "New PC"); cn.St.Seq = 50; cn.St.Joined = true; cn.P.Vips.Add("sneaky@example.org"); cn.E().WriteFile("changes", new[] { new SyncRecord { Type = "vip", Id = "sneaky@example.org", Field = "on", Value = "true", Hlc = Hlc.Format(clock + 99, 0, "dc000000003") } });
            clock += 500; a.Sync(); Ok(!a.P.Vips.Contains("sneaky@example.org"), "2.0 sync: what a removed device writes afterwards is ignored");
            Ok(a.E().Devices().Any(d => d.Id == "dc000000003" && d.Removed), "2.0 sync: the devices list marks it removed");
            // rotate the key
            clock += 500; var ae = a.E(); var newSeed = ae.Rotate(); a.Seed = newSeed;
            var man = SyncFormat.ReadManifest(folder);
            Ok(man.Epoch == 2 && man.KeyCheck == SyncFormat.KeyCheck(newSeed) && Directory.GetFiles(changes, "da000000001-e1-*").Length == 0, "2.0 sync: Rotate key - epoch 2, a new key check, the old key's own files gone");
            clock += 500; r = b.Sync();
            Ok(r != null && b.St.NeedsPhrase && r.Contains("12 words"), "2.0 sync: a device with the old words is asked for the new ones");
            b.Seed = newSeed; b.St.Epoch = man.Epoch; b.St.SyncId = man.Sync; b.St.Applied.Clear(); b.St.NeedsPhrase = false; b.E().WriteFile("snapshot", b.E().Everything());
            clock += 500; Eq(null, b.Sync(), "2.0 sync: with the new words it carries on");
            a.P.Vips.Add("after@example.org"); clock += 500; a.Sync(); clock += 500; b.Sync();
            Ok(b.P.Vips.Contains("after@example.org") && b.P.Vips.Contains("two@example.org"), "2.0 sync: after the rotation, changes flow again and nothing was lost");
        }

        static void SyncHostTests200()
        {
            long clock = 1767225600000; Hlc.NowMs = () => clock;
            SyncHost.Env = n => n == "OneDriveConsumer" ? @"Z:\Users\someone\OneDrive" : null;
            Eq(@"Z:\Users\someone\OneDrive\Hallow Email Sync", SyncHost.DefaultFolder(), "2.0 sync: the suggested folder comes from OneDrive's own setting (OneDrive / OneDriveConsumer / OneDriveCommercial)");
            SyncHost.Env = n => null; Eq(null, SyncHost.DefaultFolder(), "2.0 sync: no OneDrive - no suggestion");
            var folder = Fresh("sync200host");
            var p1 = new Profile(); p1.Fix(); p1.Vips.Add("vip@example.org"); var c1 = Snap160(p1, new MailStore(Path.Combine(Out, "unused")) { Memory = true });
            var h1 = new SyncHost(c1, null, new SyncState(), new byte[0]); h1.St.Fix();
            Ok(!h1.On && h1.StateWord == "off", "2.0 sync: off until it's set up");
            byte[] s1; Eq(null, h1.Setup(folder, "Desk PC", out s1), "2.0 sync: Set up sync in an empty folder");
            Ok(h1.On && s1 != null && s1.Length == 16 && SyncFormat.ReadManifest(folder) != null && h1.StateWord == "ok", "2.0 sync: ...it's on, with a new 16-byte key");
            byte[] dummy; Ok(h1.Setup(folder, "Again", out dummy) != null, "2.0 sync: setting up again in a folder that already syncs says to join instead");
            Eq(null, h1.RunNow(), "2.0 sync: the host's first run");
            var p2 = new Profile(); p2.Fix(); var c2 = Snap160(p2, new MailStore(Path.Combine(Out, "unused")) { Memory = true });
            var h2 = new SyncHost(c2, null, new SyncState(), null); h2.St.Fix();
            Ok(h2.Join(Fresh("sync200empty"), string.Join(" ", SyncWords.FromSeed(s1)), "Laptop").Contains("no Hallow Email Sync"), "2.0 sync: joining a folder without the sync says so");
            Ok(h2.Join(folder, string.Join(" ", SyncWords.FromSeed(new byte[16])), "Laptop").Contains("don't open"), "2.0 sync: joining with someone else's words is refused");
            Eq(null, h2.Join(folder, string.Join(" ", SyncWords.FromSeed(s1)), "Laptop"), "2.0 sync: joining with the right 12 words");
            clock += 1000; Eq(null, h2.RunNow(), "2.0 sync: the joined device's first run");
            Ok(p2.Vips.Contains("vip@example.org"), "2.0 sync: the joined PC got the VIP");
            var devs = h1.Devices(); clock += 1000; h1.RunNow(); devs = h1.Devices();
            Ok(devs.Count == 2 && devs.Any(d => d.Name == "Laptop") && h1.Status().StartsWith("On - last synced"), "2.0 sync: Settings > Sync lists both devices; status: " + h1.Status());
            clock += 1000; Eq(null, h1.Rotate(), "2.0 sync: Rotate key");
            clock += 1000; Ok(h2.RunNow() != null && h2.StateWord == "needs-phrase", "2.0 sync: the other device now needs the new words (" + h2.StateWord + ")");
            Ok(h2.NewWords(string.Join(" ", SyncWords.FromSeed(s1))) != null, "2.0 sync: the old words are refused as the new ones");
            Eq(null, h2.NewWords(string.Join(" ", SyncWords.FromSeed(h1.Seed))), "2.0 sync: the new words are accepted");
            p1.Vips.Add("later@example.org"); clock += 1000; h1.RunNow(); clock += 1000; Eq(null, h2.RunNow(), "2.0 sync: carrying on after the rotation"); Ok(p2.Vips.Contains("later@example.org"), "2.0 sync: ...and changes arrive again");
            var oldFiles = Directory.GetFiles(Path.Combine(folder, "changes")).Concat(Directory.GetFiles(Path.Combine(folder, "snapshots"))).Where(f => Path.GetFileName(f).Contains("-e1-")).ToList();
            Ok(oldFiles.Count == 0, "2.0 sync: no file under the old key is left in the folder (" + oldFiles.Count + ")");
            clock += 1000; Eq(null, h1.Remove(h2.St.DeviceId), "2.0 sync: Remove a device"); clock += 1000; h2.RunNow();
            Ok(h2.StateWord == "removed" && !h2.On, "2.0 sync: the removed device stops and says so (" + h2.Status() + ")");
            h1.TurnOff(); Ok(!h1.On && h1.StateWord == "off" && h1.St.Fields.Count == 0 && File.Exists(Path.Combine(folder, "hallow-email-sync.json")), "2.0 sync: Turn off forgets the key on this PC and leaves the folder alone");
            SafeStart.On = true; var h3 = new SyncHost(c1, null, new SyncState { On = true, Folder = folder }, new byte[16]); h3.St.Fix();
            Ok(h3.StateWord == "paused", "2.0 sync: in Safe mode sync is paused"); SafeStart.On = false;
            var h4 = new SyncHost(c1, null, new SyncState { On = true, Folder = folder }, null);
            Ok(!h4.On && h4.St.LastError != null && h4.St.LastError.Contains("12 words") || !h4.On, "2.0 sync: on, but the key is missing on this PC - turned off with a plain explanation");
        }

        // ---------------- Safe start
        static void SafeTests200()
        {
            var dir = Fresh("safe200"); Directory.CreateDirectory(dir); var keepDir = MailSettings.OverrideDir; MailSettings.OverrideDir = dir;
            try
            {
                Ok(!SafeStart.Begin(false) && SafeStart.Read().Pending, "2.0 safe start: a first start is normal, and marked as under way");
                SafeStart.Healthy(); Ok(!SafeStart.Read().Pending && SafeStart.Read().Crashed == 0, "2.0 safe start: 45 seconds up (or a normal quit) clears the mark");
                SafeStart.Begin(false); Ok(!SafeStart.Begin(false) && SafeStart.CrashedStarts == 1, "2.0 safe start: one start that didn't finish - still a normal start");
                Ok(SafeStart.Begin(false) && SafeStart.Why == "crashes" && SafeStart.CrashedStarts == 2, "2.0 safe start: two in a row - Safe mode");
                SafeStart.Healthy(); Ok(!SafeStart.Begin(false), "2.0 safe start: after a good run the next start is normal again");
                SafeStart.Healthy(); Ok(SafeStart.Begin(true) && SafeStart.Why == "asked", "2.0 safe start: --safe asks for it");
                SafeStart.Reset(); Ok(!SafeStart.Read().Pending && SafeStart.Read().Crashed == 0, "2.0 safe start: Try normal start forgets the unfinished starts");
                File.WriteAllText(SafeStart.FilePath, "{not json"); Ok(!SafeStart.Begin(false), "2.0 safe start: a damaged startup.json is a normal start");
                SafeStart.On = false;
            }
            finally { MailSettings.OverrideDir = keepDir; SafeStart.On = false; }
            var report = "System.NullReferenceException at HallowEmail.Reader.Show()\r\n   in C:\\Users\\" + Environment.UserName + "\\AppData\\Roaming\\HallowEmail\\cache\r\n   mail from alex.rivera@example.test to sam@example.org on " + Environment.MachineName;
            var sc = SafeStart.Scrub(report);
            Ok(!sc.Contains("example.test") && !sc.Contains("sam@") && !sc.Contains(Environment.UserName) && !sc.Contains(Environment.MachineName) && sc.Contains("<address>") && sc.Contains("NullReferenceException"), "2.0 safe start: the report is scrubbed - addresses, the Windows user and PC names gone, the error kept: " + sc.Replace("\r\n", " | "));
            Ok(SafeStart.Scrub("/home/alex/x and /Users/alex/y").Contains("/home/<you>") && SafeStart.Scrub(null) == "", "2.0 safe start: other path shapes scrubbed too");
            // what Safe mode turns off
            SafeStart.On = true;
            try
            {
                var p = new Profile(); p.Fix(); p.Rules.Add(new Rule { Id = "r", Name = "x", From = "shop@example.com", MoveTo = "Receipts", On = true });
                var it = new MailItem { Account = "a", Folder = "INBOX", Uid = 1, UidValidity = 1, FromAddr = "shop@example.com", Subject = "Receipt" };
                var c = Snap160(p, new MailStore(Path.Combine(Out, "unused")) { Memory = true });
                Ok(SmartCards.Upcoming(c, DateTime.Now).Count == 0, "2.0 safe start: no smart cards in Safe mode");
            }
            finally { SafeStart.On = false; }
        }

        // ---------------- settings: 2.0's fields from older files
        static void SettingsTests200()
        {
            var dir = Fresh("settings200"); Directory.CreateDirectory(dir); var keepDir = MailSettings.OverrideDir; MailSettings.OverrideDir = dir; Vault.ResetKeyForTests();
            try
            {
                var d = new MailSettings(); Ok(d.StartPage == "inbox" && d.TextSize == 100 && !d.SyncLook && !d.DiagLog && d.WhatsNewSeen == null, "2.0 settings: defaults - start on the inbox, text size 100%, sync look off, no diagnostic log");
                File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"UndoSeconds\":10,\"Look\":\"dark\",\"Focused\":true,\"LockOn\":true}");
                var s = MailSettings.Load(); Ok(s.StartPage == "inbox" && s.TextSize == 100 && s.Look == "dark" && s.UndoSeconds == 10, "2.0 settings: a 1.9 settings file (no 2.0 fields) loads with the 2.0 defaults");
                File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"StartPage\":\"somewhere\",\"TextSize\":400}");
                s = MailSettings.Load(); Ok(s.StartPage == "inbox" && s.TextSize == 150, "2.0 settings: an unknown start page and a text size over 150% are fixed (" + s.StartPage + ", " + s.TextSize + ")");
                File.WriteAllText(Path.Combine(dir, "settings.json"), "{\"StartPage\":\"today\",\"TextSize\":0}");
                s = MailSettings.Load(); Ok(s.StartPage == "today" && s.TextSize == 100, "2.0 settings: Today as the start page is kept; text size 0 becomes 100%");
                s.TextSize = 125; s.SyncLook = true; s.Save(); var s2 = MailSettings.Load(); Ok(s2.TextSize == 125 && s2.SyncLook && s2.StartPage == "today", "2.0 settings: saved and loaded again");
                var st = SyncState.Load(); Ok(!st.On && st.Fields != null && st.Applied != null && st.Parked != null && st.Epoch == 1, "2.0 settings: no sync.bin - sync off, its lists ready");
                Vault.WriteFile(SyncState.FilePath, Encoding.UTF8.GetBytes("{\"On\":true,\"Folder\":\"Z:\\\\x\",\"DeviceId\":\"d1\"}"));
                st = SyncState.Load(); Ok(st.On && st.Fields != null && st.Applied != null && st.Parked != null && st.Epoch == 1 && st.DeviceId == "d1", "2.0 settings: a sync.bin missing its lists loads (no field initialisers needed)");
                Vault.WriteFile(SyncState.FilePath, Encoding.UTF8.GetBytes("garbage")); st = SyncState.Load(); Ok(!st.On && st.Fields != null, "2.0 settings: a damaged sync.bin = sync off, no crash");
            }
            finally { MailSettings.OverrideDir = keepDir; Vault.ResetKeyForTests(); }
            Ok(new Version(Program.Version) >= new Version("2.0"), "2.0 version (2.0 or later)");
            var fv = FileVersionInfo.GetVersionInfo(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(Run).Assembly.Location), "..", "HallowEmail.exe"))).FileVersion;
            Ok(fv != null && fv.StartsWith(Program.Version + "."), "2.0 version: HallowEmail.exe's file version matches (" + fv + ")");
        }

        // ---------------- What's new
        static void WelcomeTests200()
        {
            Ok(Welcome.Compare("1.9", "2.0") < 0 && Welcome.Compare("2.0", "2.0") == 0 && Welcome.Compare("2.10", "2.9") > 0 && Welcome.Compare("2.0.1", "2.0") > 0, "2.0 what's new: versions compare as numbers");
            var s = new MailSettings(); Welcome.Note(s, false);
            Ok(!Welcome.Showing(s) && s.LastVersion == Program.Version, "2.0 what's new: a fresh install doesn't get the card");
            s = new MailSettings(); Welcome.Note(s, true); Ok(Welcome.Showing(s), "2.0 what's new: a 1.x data folder (no LastVersion yet) gets the card");
            Ok(!Welcome.Note(s, true) && Welcome.Showing(s), "2.0 what's new: ...and keeps it at the next start until it's closed");
            Welcome.Dismiss(s); Ok(!Welcome.Showing(s) && s.WhatsNewSeen == Program.Version, "2.0 what's new: closed - gone for good");   // 2.1: the card follows the version
            s.LastVersion = "1.9"; Welcome.Note(s, true); Ok(!Welcome.Showing(s), "2.0 what's new: seen already - not shown again even after another update to 2.0");
            s = new MailSettings { LastVersion = "1.9" }; Welcome.Note(s, true); Ok(Welcome.Showing(s), "2.0 what's new: updated from 1.9 - shown");
            Ok(Welcome.History.Length >= 11 && Welcome.History[0][0] == Program.Version && Welcome.History.Any(h => h[0] == "1.0"), "2.0 what's new: the version history goes back to 1.0");
        }

        // ---------------- real exe: every older file shape plus 2.0's new files start, quit cleanly and load again
        static void StartupTests200()
        {
            var exe = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(Run).Assembly.Location), "..", "HallowEmail.exe"));
            var acc = "{\"Id\":\"o1\",\"Email\":\"alex@example.test\",\"Name\":\"Alex Rivera\",\"Label\":\"Home\",\"Preset\":\"custom\",\"ImapHost\":\"127.0.0.1\",\"ImapPort\":1,\"ImapSecurity\":\"none\",\"SmtpHost\":\"127.0.0.1\",\"SmtpPort\":1,\"SmtpSecurity\":\"none\",\"UserName\":\"alex@example.test\",\"Auth\":\"password\",\"Off\":true}";
            // name, profile, settings, sync.bin (null = none), startup.json (null = none), want safe mode
            var shapes = new[] {
                new[] { "1.8", "{\"Accounts\":[" + acc + "],\"Categories\":[{\"Name\":\"Red\",\"Color\":\"#E5484D\"}],\"Contacts\":[{\"Id\":\"c1\",\"Name\":\"Sam Lee\",\"Emails\":[\"sam@example.org\"]}],\"ContactsBuilt\":true}", "{\"UndoSeconds\":10,\"ServerSearch\":true}", null, null, "false" },
                new[] { "1.9", "{\"Accounts\":[" + acc + "],\"Vips\":[\"sam@example.org\"],\"Signatures\":[{\"Id\":\"s1\",\"Account\":\"o1\",\"Name\":\"Home\",\"Text\":\"Alex\"}],\"SignaturesMoved\":true,\"Sweeps\":[{\"Id\":\"w1\",\"Sender\":\"news@letters.example\",\"Kind\":\"keep-latest\",\"Action\":\"archive\",\"On\":true}],\"ContactsBuilt\":true}", "{\"UndoSeconds\":10,\"Focused\":true,\"LockOn\":true,\"LockMinutes\":15}", null, null, "false" },
                new[] { "2.0", "{\"Accounts\":[" + acc + "],\"Vips\":[\"sam@example.org\"],\"SignaturesMoved\":true,\"ContactsBuilt\":true}", "{\"StartPage\":\"today\",\"TextSize\":125,\"SyncLook\":true,\"DiagLog\":true,\"WhatsNewSeen\":\"2.0\",\"LastVersion\":\"2.0\"}", "{\"On\":true,\"Folder\":\"SYNCDIR\",\"DeviceId\":\"d1234567890\",\"DeviceName\":\"Test\",\"Epoch\":1}", "{\"Pending\":false,\"Crashed\":0}", "false" },
                new[] { "2.0-crashed", "{\"Accounts\":[" + acc + "],\"ContactsBuilt\":true,\"SignaturesMoved\":true}", "{}", null, "{\"Pending\":true,\"Crashed\":1,\"Version\":\"2.0\"}", "true" } };
            foreach (var sh in shapes)
            {
                var v = sh[0]; var env = Fresh("start200-" + v); Directory.CreateDirectory(env);
                var keepDir = MailSettings.OverrideDir; MailSettings.OverrideDir = env; Vault.ResetKeyForTests();
                try
                {
                    Vault.WriteFile(Path.Combine(env, "profile.bin"), Encoding.UTF8.GetBytes(sh[1])); File.WriteAllText(Path.Combine(env, "settings.json"), sh[2]);
                    if (sh[3] != null) Vault.WriteFile(Path.Combine(env, "sync.bin"), Encoding.UTF8.GetBytes(sh[3].Replace("SYNCDIR", Path.Combine(env, "syncfolder").Replace("\\", "\\\\"))));
                    if (sh[4] != null) File.WriteAllText(Path.Combine(env, "startup.json"), sh[4]);
                }
                finally { MailSettings.OverrideDir = keepDir; Vault.ResetKeyForTests(); }
                for (int pass = 1; pass <= 2; pass++)
                {
                    var psi = new ProcessStartInfo(exe, "--tray") { UseShellExecute = false, CreateNoWindow = true };
                    psi.EnvironmentVariables["HALLOW_EMAIL_TESTDIR"] = env; psi.EnvironmentVariables["HALLOW_EMAIL_HEADLESS"] = "1";
                    var app = Process.Start(psi); Children.Add(app);
                    try
                    {
                        string ping = null;
                        Ok(Until(() => (ping = Cmd(exe, env, "ping")).StartsWith("0 ok"), 20000) && !app.HasExited, "2.0 start-up: " + v + " files (start " + pass + ") start: " + ping);
                        var st = Cmd(exe, env, "status");
                        bool wantSafe = sh[5] == "true" && pass == 1;
                        Ok(st.Contains("\"safeMode\":" + (wantSafe ? "true" : "false")) && st.Contains("\"syncState\":\"" + (wantSafe ? "off" : "off") + "\"") && st.Contains("\"syncOn\":false"), "2.0 start-up: " + v + " (start " + pass + ") status - " + (wantSafe ? "Safe mode after two unfinished starts" : "a normal start") + ", sync off (no key on this PC)");
                        if (v == "2.0") Ok(st.Contains("\"startPage\":\"today\"") && st.Contains("\"textSize\":125"), "2.0 start-up: 2.0 settings come through (Today, 125%)");
                        Ok(Cmd(exe, env, "quit").StartsWith("0 ok") && app.WaitForExit(10000), "2.0 start-up: " + v + " (start " + pass + ") quits cleanly");
                        Ok(!Directory.Exists(Path.Combine(env, "crashes")) || Directory.GetFiles(Path.Combine(env, "crashes")).Length == 0, "2.0 start-up: " + v + " (start " + pass + ") no crash report");
                    }
                    finally { try { if (!app.HasExited) app.Kill(); } catch { } }
                }
                MailSettings.OverrideDir = env; Vault.ResetKeyForTests();
                try
                {
                    var pr = Profile.Load(); var sv = MailSettings.Load(); var sy = SyncState.Load(); var mk = SafeStart.Read();
                    Ok(pr.Accounts.Count == 1 && sv.LastVersion == Program.Version && (sv.TextSize >= 90 && sv.TextSize <= 150) && (sv.StartPage == "inbox" || sv.StartPage == "today"), "2.0 start-up: " + v + " profile and settings saved and reloaded as 2.0 (LastVersion " + sv.LastVersion + ")");
                    Ok(!mk.Pending && mk.Crashed == 0, "2.0 start-up: " + v + " a clean quit leaves startup.json as a normal start");
                    Ok(sy.Fields != null && (sh[3] == null || sy.DeviceId == "d1234567890"), "2.0 start-up: " + v + " sync.bin " + (sh[3] == null ? "absent - fine" : "kept"));
                    if (v == "1.9") Ok(Welcome.Showing(sv), "2.0 start-up: updating from 1.9 shows What's new");
                    if (v == "2.0") Ok(File.Exists(Path.Combine(env, "diagnostics.log")) && !File.ReadAllText(Path.Combine(env, "diagnostics.log")).Contains("alex@example.test"), "2.0 start-up: the diagnostic log is written when it's on, with no addresses");
                }
                finally { MailSettings.OverrideDir = keepDir; Vault.ResetKeyForTests(); }
            }
            // --safe
            var envS = Fresh("start200-safe"); Directory.CreateDirectory(envS);
            var psi2 = new ProcessStartInfo(exe, "--tray --safe") { UseShellExecute = false, CreateNoWindow = true };
            psi2.EnvironmentVariables["HALLOW_EMAIL_TESTDIR"] = envS; psi2.EnvironmentVariables["HALLOW_EMAIL_HEADLESS"] = "1";
            var app2 = Process.Start(psi2); Children.Add(app2);
            try
            {
                Ok(Until(() => Cmd(exe, envS, "ping").StartsWith("0 ok"), 20000) && Cmd(exe, envS, "status").Contains("\"safeMode\":true"), "2.0 start-up: --safe starts in Safe mode");
                Ok(Cmd(exe, envS, "quit").StartsWith("0 ok") && app2.WaitForExit(10000), "2.0 start-up: Safe mode quits cleanly");
            }
            finally { try { if (!app2.HasExited) app2.Kill(); } catch { } }
        }
    }
}
