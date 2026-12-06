// Hallow Email 2.0 - the building blocks of Hallow Email Sync (Sync200.cs), written here because .NET Framework 4.8 has no AES-GCM:
//  - Gcm: AES-256-GCM (NIST SP 800-38D) on top of the framework's AES block cipher - 96-bit nonce, 128-bit tag; checked in the tests
//    against the published GCM test vectors.
//  - Hkdf: HKDF-SHA256 (RFC 5869) - the sync key, the sync id and the key check all come from the 16-byte seed through it.
//  - SyncWords: the 12-word phrase. 128 bits of seed + 4 checksum bits (the first 4 bits of SHA-256(seed)) = 132 bits = 12 words of
//    11 bits, like BIP39 - but with Hallow's own 2048-word list: every word is consonant-vowel-consonant-vowel, made by a rule
//    (EMAIL-SYNC-CONTRACT.md), so the phone app builds the same list without shipping a file.
//  - QrCode: a QR code encoder (byte mode, error correction M, versions 1-10, the 8 masks with the standard penalty rules).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace HallowEmail
{
    public static class Gcm
    {
        public const int NonceBytes = 12, TagBytes = 16;
        static ICryptoTransform Block(byte[] key)
        {
            var aes = Aes.Create(); aes.Mode = CipherMode.ECB; aes.Padding = PaddingMode.None; aes.Key = key;
            return aes.CreateEncryptor();
        }
        static void Mul(ref ulong xh, ref ulong xl, ulong hh, ulong hl)
        {
            ulong zh = 0, zl = 0, vh = hh, vl = hl;
            for (int i = 0; i < 128; i++)
            {
                ulong bit = i < 64 ? (xh >> (63 - i)) & 1 : (xl >> (127 - i)) & 1;
                if (bit != 0) { zh ^= vh; zl ^= vl; }
                bool lsb = (vl & 1) != 0;
                vl = (vl >> 1) | (vh << 63); vh >>= 1;
                if (lsb) vh ^= 0xE100000000000000UL;
            }
            xh = zh; xl = zl;
        }
        static ulong U64(byte[] b, int o) { ulong v = 0; for (int i = 0; i < 8; i++) v = (v << 8) | (o + i < b.Length ? b[o + i] : (byte)0); return v; }
        static void Ghash(ref ulong yh, ref ulong yl, ulong hh, ulong hl, byte[] data)
        {
            for (int o = 0; o < data.Length; o += 16)
            {
                var blk = new byte[16]; Buffer.BlockCopy(data, o, blk, 0, Math.Min(16, data.Length - o));
                yh ^= U64(blk, 0); yl ^= U64(blk, 8); Mul(ref yh, ref yl, hh, hl);
            }
        }
        static byte[] Ctr(ICryptoTransform e, byte[] j0, byte[] input)
        {
            var output = new byte[input.Length]; var ctr = (byte[])j0.Clone(); var ks = new byte[16];
            for (int o = 0; o < input.Length; o += 16)
            {
                for (int i = 15; i >= 12; i--) { if (++ctr[i] != 0) break; }   // inc32
                e.TransformBlock(ctr, 0, 16, ks, 0);
                for (int i = 0; i < 16 && o + i < input.Length; i++) output[o + i] = (byte)(input[o + i] ^ ks[i]);
            }
            return output;
        }
        static byte[] Tag(ICryptoTransform e, byte[] j0, byte[] aad, byte[] ct)
        {
            var h = new byte[16]; e.TransformBlock(new byte[16], 0, 16, h, 0);
            ulong hh = U64(h, 0), hl = U64(h, 8), yh = 0, yl = 0;
            Ghash(ref yh, ref yl, hh, hl, aad ?? new byte[0]); Ghash(ref yh, ref yl, hh, hl, ct);
            yh ^= (ulong)(aad ?? new byte[0]).Length * 8; yl ^= (ulong)ct.Length * 8; Mul(ref yh, ref yl, hh, hl);
            var s = new byte[16]; e.TransformBlock(j0, 0, 16, s, 0);
            var t = new byte[16]; for (int i = 0; i < 8; i++) { t[i] = (byte)(s[i] ^ (byte)(yh >> (56 - 8 * i))); t[8 + i] = (byte)(s[8 + i] ^ (byte)(yl >> (56 - 8 * i))); }
            return t;
        }
        static byte[] J0(byte[] nonce) { if (nonce == null || nonce.Length != NonceBytes) throw new ArgumentException("GCM needs a 12-byte nonce"); var j = new byte[16]; Buffer.BlockCopy(nonce, 0, j, 0, 12); j[15] = 1; return j; }
        // ciphertext followed by the 16-byte tag
        public static byte[] Encrypt(byte[] key, byte[] nonce, byte[] plain, byte[] aad)
        {
            using (var e = Block(key))
            {
                var j0 = J0(nonce); var ct = Ctr(e, j0, plain ?? new byte[0]); var tag = Tag(e, j0, aad, ct);
                var r = new byte[ct.Length + TagBytes]; Buffer.BlockCopy(ct, 0, r, 0, ct.Length); Buffer.BlockCopy(tag, 0, r, ct.Length, TagBytes); return r;
            }
        }
        // null when the tag doesn't match (a changed, truncated or wrong-key file)
        public static byte[] Decrypt(byte[] key, byte[] nonce, byte[] sealedData, byte[] aad)
        {
            if (sealedData == null || sealedData.Length < TagBytes) return null;
            using (var e = Block(key))
            {
                var j0 = J0(nonce); var ct = new byte[sealedData.Length - TagBytes]; Buffer.BlockCopy(sealedData, 0, ct, 0, ct.Length);
                var tag = Tag(e, j0, aad, ct); int diff = 0; for (int i = 0; i < TagBytes; i++) diff |= tag[i] ^ sealedData[ct.Length + i];
                return diff != 0 ? null : Ctr(e, j0, ct);
            }
        }
    }

    public static class Hkdf
    {
        public static byte[] Derive(byte[] ikm, byte[] salt, byte[] info, int length)
        {
            byte[] prk; using (var h = new HMACSHA256(salt == null || salt.Length == 0 ? new byte[32] : salt)) prk = h.ComputeHash(ikm);
            var okm = new byte[length]; var t = new byte[0]; int done = 0;
            using (var h = new HMACSHA256(prk))
                for (byte i = 1; done < length; i++)
                {
                    var input = new byte[t.Length + (info ?? new byte[0]).Length + 1];
                    Buffer.BlockCopy(t, 0, input, 0, t.Length); if (info != null) Buffer.BlockCopy(info, 0, input, t.Length, info.Length); input[input.Length - 1] = i;
                    t = h.ComputeHash(input); var n = Math.Min(t.Length, length - done); Buffer.BlockCopy(t, 0, okm, done, n); done += n;
                }
            return okm;
        }
    }

    public static class SyncWords
    {
        public const string First = "bdfghjklmnprstvz", Vowels = "aeio", Second = "bcdfgklmnprstvxz", Endings = "ao";
        static string[] list;
        // word i (0..2047) = First[i >> 7] + Vowels[(i >> 5) & 3] + Second[(i >> 1) & 15] + Endings[i & 1]
        public static string Word(int i) { return new string(new[] { First[i >> 7], Vowels[(i >> 5) & 3], Second[(i >> 1) & 15], Endings[i & 1] }); }
        public static string[] List { get { if (list == null) list = Enumerable.Range(0, 2048).Select(Word).ToArray(); return list; } }
        public static int IndexOf(string w)
        {
            w = (w ?? "").Trim().ToLowerInvariant(); if (w.Length != 4) return -1;
            int a = First.IndexOf(w[0]), b = Vowels.IndexOf(w[1]), c = Second.IndexOf(w[2]), d = Endings.IndexOf(w[3]);
            return a < 0 || b < 0 || c < 0 || d < 0 ? -1 : (a << 7) | (b << 5) | (c << 1) | d;
        }
        public static string[] FromSeed(byte[] seed)
        {
            if (seed == null || seed.Length != 16) throw new ArgumentException("the seed is 16 bytes");
            byte cs; using (var sha = SHA256.Create()) cs = sha.ComputeHash(seed)[0];
            var bits = new bool[132];
            for (int i = 0; i < 128; i++) bits[i] = ((seed[i / 8] >> (7 - i % 8)) & 1) != 0;
            for (int i = 0; i < 4; i++) bits[128 + i] = ((cs >> (7 - i)) & 1) != 0;
            var words = new string[12];
            for (int w = 0; w < 12; w++) { int v = 0; for (int b = 0; b < 11; b++) v = (v << 1) | (bits[w * 11 + b] ? 1 : 0); words[w] = Word(v); }
            return words;
        }
        // the seed back from the 12 words (spaces, dashes or commas between them), or null with why
        public static byte[] ToSeed(string phrase, out string error)
        {
            error = null;
            var words = (phrase ?? "").ToLowerInvariant().Split(new[] { ' ', '-', ',', '\t', '\r', '\n', '.' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length != 12) { error = "The sync phrase is 12 words - this has " + words.Length + "."; return null; }
            var bits = new bool[132];
            for (int w = 0; w < 12; w++)
            {
                int v = IndexOf(words[w]); if (v < 0) { error = "\"" + words[w] + "\" isn't one of the sync words - check word " + (w + 1) + "."; return null; }
                for (int b = 0; b < 11; b++) bits[w * 11 + b] = ((v >> (10 - b)) & 1) != 0;
            }
            var seed = new byte[16]; for (int i = 0; i < 128; i++) if (bits[i]) seed[i / 8] |= (byte)(1 << (7 - i % 8));
            byte cs; using (var sha = SHA256.Create()) cs = sha.ComputeHash(seed)[0];
            for (int i = 0; i < 4; i++) if (bits[128 + i] != (((cs >> (7 - i)) & 1) != 0)) { error = "Those words don't add up - one of them is probably mistyped."; return null; }
            return seed;
        }
    }

    // ---------------- QR codes (ISO/IEC 18004): byte mode, error correction level M, versions 1 - 10
    public class QrCode
    {
        public readonly int Version, Size, Mask; public readonly bool[,] Dark;   // [y, x]
        readonly bool[,] fn;
        static readonly int[] EccPerBlock = { 0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };
        static readonly int[] Blocks = { 0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5 };
        public static int RawModules(int ver)
        {
            int r = (16 * ver + 128) * ver + 64;
            if (ver >= 2) { int na = ver / 7 + 2; r -= (25 * na - 10) * na - 55; if (ver >= 7) r -= 36; }
            return r;
        }
        public static int DataCodewords(int ver) { return RawModules(ver) / 8 - EccPerBlock[ver] * Blocks[ver]; }
        public static int[] AlignPositions(int ver)
        {
            if (ver == 1) return new int[0];
            int na = ver / 7 + 2, size = ver * 4 + 17, step = (ver * 4 + na * 2 + 1) / (na * 2 - 2) * 2;
            var r = new int[na]; r[0] = 6; for (int i = na - 1, pos = size - 7; i >= 1; i--, pos -= step) r[i] = pos;
            return r;
        }
        public static QrCode Encode(string text, int forceMask = -1)
        {
            var data = Encoding.UTF8.GetBytes(text ?? "");
            int ver = 1; for (; ver <= 10; ver++) { int cc = ver <= 9 ? 8 : 16; if (4 + cc + data.Length * 8 <= DataCodewords(ver) * 8) break; }
            if (ver > 10) throw new ArgumentException("too long for a version 10 QR code");
            var bits = new List<bool>();
            Action<int, int> put = (v, n) => { for (int i = n - 1; i >= 0; i--) bits.Add(((v >> i) & 1) != 0); };
            put(4, 4); put(data.Length, ver <= 9 ? 8 : 16); foreach (var b in data) put(b, 8);
            int cap = DataCodewords(ver) * 8;
            put(0, Math.Min(4, cap - bits.Count)); while (bits.Count % 8 != 0) bits.Add(false);
            for (int pad = 0xEC; bits.Count < cap; pad ^= 0xEC ^ 0x11) put(pad, 8);
            var cw = new byte[bits.Count / 8]; for (int i = 0; i < bits.Count; i++) if (bits[i]) cw[i >> 3] |= (byte)(0x80 >> (i & 7));
            return new QrCode(ver, Interleave(ver, cw), forceMask);
        }
        static byte GfMul(int x, int y) { int z = 0; for (int i = 7; i >= 0; i--) { z = (z << 1) ^ ((z >> 7) * 0x11D); z ^= ((y >> i) & 1) * x; } return (byte)z; }
        public static byte[] RsDivisor(int degree)
        {
            var r = new byte[degree]; r[degree - 1] = 1; int root = 1;
            for (int i = 0; i < degree; i++) { for (int j = 0; j < degree; j++) { r[j] = GfMul(r[j], root); if (j + 1 < degree) r[j] ^= r[j + 1]; } root = GfMul(root, 2); }
            return r;
        }
        public static byte[] RsRemainder(byte[] data, byte[] div)
        {
            var r = new byte[div.Length];
            foreach (var b in data) { int f = b ^ r[0]; Array.Copy(r, 1, r, 0, r.Length - 1); r[r.Length - 1] = 0; for (int i = 0; i < r.Length; i++) r[i] ^= GfMul(div[i], f); }
            return r;
        }
        static byte[] Interleave(int ver, byte[] data)
        {
            int nb = Blocks[ver], ecc = EccPerBlock[ver], raw = RawModules(ver) / 8, nShort = nb - raw % nb, shortLen = raw / nb;
            var blocks = new List<byte[]>(); var div = RsDivisor(ecc);
            for (int i = 0, k = 0; i < nb; i++)
            {
                int len = shortLen - ecc + (i < nShort ? 0 : 1); var dat = new byte[len]; Array.Copy(data, k, dat, 0, len); k += len;
                var e = RsRemainder(dat, div); var blk = new byte[shortLen + 1];
                Array.Copy(dat, blk, len); Array.Copy(e, 0, blk, shortLen + 1 - ecc, ecc); blocks.Add(blk);
            }
            var r = new List<byte>();
            for (int i = 0; i < shortLen + 1; i++) for (int j = 0; j < nb; j++) if (i != shortLen - ecc || j >= nShort) r.Add(blocks[j][i]);
            return r.ToArray();
        }
        QrCode(int ver, byte[] codewords, int forceMask)
        {
            Version = ver; Size = ver * 4 + 17; Dark = new bool[Size, Size]; fn = new bool[Size, Size];
            DrawFunction(); DrawCodewords(codewords);
            int best = forceMask; if (best < 0) { long min = long.MaxValue; for (int m = 0; m < 8; m++) { ApplyMask(m); DrawFormat(m); long p = Penalty(); if (p < min) { min = p; best = m; } ApplyMask(m); } }
            Mask = best; ApplyMask(best); DrawFormat(best);
        }
        void Set(int x, int y, bool dark) { Dark[y, x] = dark; fn[y, x] = true; }
        void DrawFunction()
        {
            for (int i = 0; i < Size; i++) { Set(6, i, i % 2 == 0); Set(i, 6, i % 2 == 0); }
            foreach (var p in new[] { new[] { 3, 3 }, new[] { Size - 4, 3 }, new[] { 3, Size - 4 } })
                for (int dy = -4; dy <= 4; dy++) for (int dx = -4; dx <= 4; dx++)
                    { int xx = p[0] + dx, yy = p[1] + dy, d = Math.Max(Math.Abs(dx), Math.Abs(dy)); if (xx >= 0 && xx < Size && yy >= 0 && yy < Size) Set(xx, yy, d != 2 && d != 4); }
            var al = AlignPositions(Version); int n = al.Length;
            for (int i = 0; i < n; i++) for (int j = 0; j < n; j++)
                {
                    if (i == 0 && j == 0 || i == 0 && j == n - 1 || i == n - 1 && j == 0) continue;
                    for (int dy = -2; dy <= 2; dy++) for (int dx = -2; dx <= 2; dx++) Set(al[i] + dx, al[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
                }
            DrawFormat(0);
            if (Version >= 7)
            {
                int rem = Version; for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
                int bits = Version << 12 | rem;
                for (int i = 0; i < 18; i++) { bool b = ((bits >> i) & 1) != 0; int a = Size - 11 + i % 3, c = i / 3; Set(a, c, b); Set(c, a, b); }
            }
        }
        public static int FormatBits(int mask) { int data = 0 << 3 | mask; int rem = data; for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537); return (data << 10 | rem) ^ 0x5412; }   // level M = 00
        void DrawFormat(int mask)
        {
            int bits = FormatBits(mask); Func<int, bool> g = i => ((bits >> i) & 1) != 0;
            for (int i = 0; i <= 5; i++) Set(8, i, g(i));
            Set(8, 7, g(6)); Set(8, 8, g(7)); Set(7, 8, g(8));
            for (int i = 9; i < 15; i++) Set(14 - i, 8, g(i));
            for (int i = 0; i < 8; i++) Set(Size - 1 - i, 8, g(i));
            for (int i = 8; i < 15; i++) Set(8, Size - 15 + i, g(i));
            Set(8, Size - 8, true);
        }
        void DrawCodewords(byte[] data)
        {
            int i = 0;
            for (int right = Size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int vert = 0; vert < Size; vert++)
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j; bool up = ((right + 1) & 2) == 0; int y = up ? Size - 1 - vert : vert;
                        if (!fn[y, x] && i < data.Length * 8) { Dark[y, x] = ((data[i >> 3] >> (7 - (i & 7))) & 1) != 0; i++; }
                    }
            }
        }
        public static bool MaskBit(int m, int x, int y)
        {
            switch (m)
            {
                case 0: return (x + y) % 2 == 0; case 1: return y % 2 == 0; case 2: return x % 3 == 0; case 3: return (x + y) % 3 == 0;
                case 4: return (x / 3 + y / 2) % 2 == 0; case 5: return x * y % 2 + x * y % 3 == 0; case 6: return (x * y % 2 + x * y % 3) % 2 == 0;
                default: return ((x + y) % 2 + x * y % 3) % 2 == 0;
            }
        }
        void ApplyMask(int m) { for (int y = 0; y < Size; y++) for (int x = 0; x < Size; x++) if (!fn[y, x] && MaskBit(m, x, y)) Dark[y, x] = !Dark[y, x]; }
        long Penalty()
        {
            long p = 0;
            for (int pass = 0; pass < 2; pass++)
                for (int a = 0; a < Size; a++)
                {
                    int run = 0; bool last = false; var line = new bool[Size];
                    for (int b = 0; b < Size; b++)
                    {
                        bool d = pass == 0 ? Dark[a, b] : Dark[b, a]; line[b] = d;
                        if (b > 0 && d == last) { run++; if (run == 5) p += 3; else if (run > 5) p++; } else run = 1;
                        last = d;
                    }
                    for (int b = 0; b + 6 < Size; b++)   // finder-like 1:1:3:1:1 with light space on one side
                        if (line[b] && !line[b + 1] && line[b + 2] && line[b + 3] && line[b + 4] && !line[b + 5] && line[b + 6])
                        {
                            bool before = b >= 4 && !line[b - 1] && !line[b - 2] && !line[b - 3] && !line[b - 4];
                            bool after = b + 10 < Size && !line[b + 7] && !line[b + 8] && !line[b + 9] && !line[b + 10];
                            if (before || after) p += 40;
                        }
                }
            for (int y = 0; y < Size - 1; y++) for (int x = 0; x < Size - 1; x++) { bool c = Dark[y, x]; if (c == Dark[y, x + 1] && c == Dark[y + 1, x] && c == Dark[y + 1, x + 1]) p += 3; }
            int dark = 0; foreach (var d in Dark) if (d) dark++;
            int total = Size * Size; int k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1; p += Math.Max(0, k) * 10;
            return p;
        }
        // dark modules on white with a 4-module quiet zone (always light, even in dark mode - phone cameras need that)
        public FrameworkElement Image(double pixels)
        {
            var g = new GeometryGroup { FillRule = FillRule.Nonzero }; int q = 4, n = Size + 2 * q;
            for (int y = 0; y < Size; y++) for (int x = 0; x < Size; x++) if (Dark[y, x]) g.Children.Add(new RectangleGeometry(new Rect(x + q, y + q, 1, 1)));
            var dg = new DrawingGroup();
            dg.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, n, n))));
            dg.Children.Add(new GeometryDrawing(Brushes.Black, null, g)); dg.Freeze();
            var img = new System.Windows.Controls.Image { Source = new DrawingImage(dg), Width = pixels, Height = pixels, SnapsToDevicePixels = true };
            RenderOptions.SetEdgeMode(img, EdgeMode.Aliased);
            return img;
        }
    }
}
