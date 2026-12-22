// Hallow Email 2.2 - PGP (OpenPGP, RFC 4880 / RFC 9580 version 4 keys) with BouncyCastle.Cryptography 2.7.0 (MIT, lib\), next to S/MIME
// (Smime170.cs). Made to work with Proton Mail, GnuPG and Thunderbird:
//   - your keys: Curve25519 (Ed25519 signing + X25519 encryption, the same kind Proton and GnuPG make) or RSA 4096, made here or imported
//     (.asc). They stay ONLY on this PC in pgp-keys.dat - DPAPI (this Windows user, like secrets.dat) around the key ring, which is itself
//     still protected by your passphrase (AES-256, iterated and salted S2K). Never in Hallow Email Sync, never in a backup. An unlocked
//     key is kept in memory only, for MailSettings.PgpRememberMinutes (default 15), never written anywhere.
//   - other people's keys (Profile.PgpPeers, in the encrypted profile, this PC only): from mail (an Autocrypt header or an attached
//     public key - offered with "Add key", never trusted by themselves), imported by hand, or found by WKD (Wkd below) on the
//     recipient's own mail domain. A different key for an address you already have is held as a warning until you choose.
//   - sending: PGP/MIME (RFC 3156) - multipart/signed (detached, SHA-256) and multipart/encrypted (signed and encrypted in one OpenPGP
//     message, AES-256, with the integrity check), the whole MIME body inside (attachments too). Your public key in an Autocrypt header.
//   - reading: PGP/MIME, inline PGP (-----BEGIN PGP MESSAGE-----) and cleartext-signed mail. The decrypted text is handled exactly
//     like S/MIME's: the reader shows it, and the text kept for search goes into the encrypted cache (Vault.cs); the raw mail stays
//     encrypted as it came.
// What PGP does NOT hide: who it's from and to, and when. Since 2.3 the subject is protected (PgpHeaders230.cs), and other people's
// public keys go through Hallow Email Sync (PgpSync230.cs) - never your secret keys or passphrases.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MimeKit;
using MimeKit.IO;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using BcSig = Org.BouncyCastle.Bcpg.Sig;
using BcBig = Org.BouncyCastle.Math.BigInteger;
using BcRandom = Org.BouncyCastle.Security.SecureRandom;

namespace HallowEmail
{
    // someone else's public key (in the encrypted profile). New* = a different key that came for the same address, waiting for you.
    [DataContract] public class PgpPeer
    {
        [DataMember] public string Email, Fp, Key, Source, Added;   // Key = the armored public key; Source: autocrypt, attached, wkd, import
        [DataMember] public string NewFp, NewKey, NewSource, NewAdded;
        [DataMember] public List<string> KeptOld = new List<string>();   // 2.3: keys from your other PCs you chose not to use for this address (not asked again)
    }
    // one of your own keys (pgp-keys.dat, DPAPI). Secret = the armored secret key ring, still passphrase-protected inside.
    [DataContract] public class MyPgpKey
    {
        [DataMember] public string Email, Name, Fp, Algo, Created, Secret;
        [DataMember] public List<string> Emails;   // every address in its user ids
    }
    [DataContract] public class MyPgpBag { [DataMember] public List<MyPgpKey> Keys = new List<MyPgpKey>(); }

    public class PgpSig { public bool Valid, Known; public string Name, Email, Fp, Error; public long KeyId; }
    // a key that came with an email: an Autocrypt header or an attached public key
    public class PgpOffer { public string Email, Name, Fp, Armored, Source; public bool Changed; }
    // what the reader shows (null = no PGP in this email)
    public class PgpInfo
    {
        public bool Encrypted, Decrypted, Signed, Valid, Known, Locked, Inline, NoKey, Damaged;
        public string SignerName, SignerEmail, SignerFp, LockedFp, LockedEmail, Error;
        public long SignerKeyId;
        public InnerHeaders Protected;   // 2.3: protected headers inside it (PgpHeaders230.cs), null = none
    }

    // ---------------- your own keys: only on this PC, DPAPI around a passphrase-protected key ring
    public static class PgpStore
    {
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("HallowEmail.pgp.v1");
        public static string FilePath { get { return Path.Combine(MailSettings.Dir, "pgp-keys.dat"); } }
        static List<MyPgpKey> keys; static string loadedFrom; static readonly object l = new object();
        public static void Reset() { lock (l) { keys = null; loadedFrom = null; } Pgp.Forget(); }
        static void Ensure()
        {
            if (keys != null && loadedFrom == FilePath) return;
            keys = new List<MyPgpKey>(); loadedFrom = FilePath;
            try
            {
                if (File.Exists(FilePath))
                {
                    var b = Json.Read<MyPgpBag>(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser));
                    if (b != null && b.Keys != null) keys = b.Keys.Where(k => k != null && !string.IsNullOrEmpty(k.Secret)).ToList();
                }
            }
            catch { }
            foreach (var k in keys) if (k.Emails == null) k.Emails = new List<string> { k.Email };
        }
        static void Save()
        {
            if (MailSettings.Frozen) return;
            Files.WriteAtomic(FilePath, ProtectedData.Protect(Json.Bytes(new MyPgpBag { Keys = keys }), Entropy, DataProtectionScope.CurrentUser));
        }
        public static List<MyPgpKey> All() { lock (l) { Ensure(); return keys.ToList(); } }
        public static MyPgpKey For(string email)
        {
            var e = (email ?? "").Trim().ToLowerInvariant(); if (e.Length == 0) return null;
            lock (l) { Ensure(); return keys.FirstOrDefault(k => k.Email == e) ?? keys.FirstOrDefault(k => k.Emails != null && k.Emails.Contains(e)); }
        }
        public static MyPgpKey ByFp(string fp) { lock (l) { Ensure(); return keys.FirstOrDefault(k => k.Fp == fp); } }
        // keeps a secret key ring (made here or imported); the newest key for an address comes first
        public static MyPgpKey Add(PgpSecretKeyRing ring)
        {
            var pub = ring.GetPublicKey(); var emails = Pgp.Emails(pub);
            var k = new MyPgpKey { Fp = Pgp.Fp(pub), Name = Pgp.NameOf(pub), Email = emails.FirstOrDefault() ?? "", Emails = emails, Algo = Pgp.Algo(pub), Created = pub.CreationTime.ToString("s"), Secret = Pgp.Armor(ring.GetEncoded()) };
            lock (l) { Ensure(); keys.RemoveAll(x => x.Fp == k.Fp); keys.Insert(0, k); Save(); }
            return k;
        }
        public static void Remove(string fp) { lock (l) { Ensure(); keys.RemoveAll(x => x.Fp == fp); Save(); } Pgp.Forget(); }
    }

    // ---------------- other people's keys (the encrypted profile; this PC only - see README "PGP")
    public static class PgpPeers
    {
        public static PgpPeer Find(Profile p, string email) { var e = (email ?? "").Trim().ToLowerInvariant(); lock (p) return p.PgpPeers.FirstOrDefault(x => x.Email == e); }
        // a key for an address: "added" (it had none), "same", "changed" (held as a warning - the old one stays in use), or an error
        public static string Offer(Profile p, string email, string armored, string source)
        {
            var e = (email ?? "").Trim().ToLowerInvariant(); if (!e.Contains("@")) return "That isn't an email address.";
            PgpPublicKeyRing ring; try { ring = Pgp.PublicRings(Encoding.ASCII.GetBytes(armored ?? "")).FirstOrDefault(); } catch { ring = null; }
            if (ring == null) return "That isn't a PGP public key.";
            if (Pgp.EncryptionKey(ring) == null) return "That key can't be used to encrypt (it may be expired or revoked).";
            var fp = Pgp.Fp(ring.GetPublicKey()); var arm = Pgp.Armor(ring.GetEncoded()); var now = DateTime.Now.ToString("s");
            string r;
            lock (p)
            {
                var cur = p.PgpPeers.FirstOrDefault(x => x.Email == e);
                if (cur == null) { p.PgpPeers.Add(new PgpPeer { Email = e, Fp = fp, Key = arm, Source = source, Added = now }); r = "added"; }
                else if (cur.Fp == fp) { if (PgpKeySync.Newer(arm, cur.Key)) cur.Key = arm; if (cur.Source == "sync" && source != "sync") cur.Source = source; if (cur.NewFp == fp) { cur.NewFp = null; cur.NewKey = null; cur.NewSource = null; cur.NewAdded = null; } r = "same"; }   // a refreshed copy (new expiry) of the same key; 2.3: only a newer copy replaces it
                else { cur.NewFp = fp; cur.NewKey = arm; cur.NewSource = source; cur.NewAdded = now; r = "changed"; }
                if (r != "changed") PgpKeySync.Undrop(p, fp, e);   // 2.3: added again here - not removed on your other PCs any more
            }
            p.Save(); return r;
        }
        public static void UseNew(Profile p, string email)
        {
            var x = Find(p, email); if (x == null || x.NewKey == null) return;
            // 2.3: the old key isn't removed from your other PCs - it just isn't used for this address here any more
            lock (p) { if (x.KeptOld != null) x.KeptOld.Remove(x.NewFp); PgpKeySync.Undrop(p, x.NewFp, x.Email); x.Fp = x.NewFp; x.Key = x.NewKey; x.Source = x.NewSource; x.Added = x.NewAdded; x.NewFp = null; x.NewKey = null; x.NewSource = null; x.NewAdded = null; }
            p.Save();
        }
        public static void KeepOld(Profile p, string email)
        {
            var x = Find(p, email); if (x == null) return;
            lock (p) { if (x.NewFp != null) { if (x.KeptOld == null) x.KeptOld = new List<string>(); if (!x.KeptOld.Contains(x.NewFp)) x.KeptOld.Add(x.NewFp); } x.NewFp = null; x.NewKey = null; x.NewSource = null; x.NewAdded = null; }   // 2.3: a key from Sync isn't offered again
            p.Save();
        }
        // you removed it: 2.3 - removed on your other PCs too (Hallow Email Sync), for this address or, if nothing else uses the key, entirely
        public static void Remove(Profile p, string email)
        {
            var e = (email ?? "").ToLowerInvariant();
            lock (p) { foreach (var x in p.PgpPeers.Where(x => x.Email == e).ToList()) PgpKeySync.NoteRemoved(p, e, x.Fp); p.PgpPeers.RemoveAll(x => x.Email == e); }
            p.Save();
        }
        public static PgpPublicKeyRing Ring(Profile p, string email)
        {
            var x = Find(p, email); if (x == null) return null;
            try { return Pgp.PublicRings(Encoding.ASCII.GetBytes(x.Key)).FirstOrDefault(); } catch { return null; }
        }
    }

    public static class Pgp
    {
        public static Profile Book;          // other people's keys (set by the app)
        public static MailSettings S;        // how long an unlocked key is remembered (set by the app)
        public static Func<DateTime> Clock = () => DateTime.UtcNow;
        static readonly Dictionary<long, Tuple<PgpPrivateKey, DateTime>> unlocked = new Dictionary<long, Tuple<PgpPrivateKey, DateTime>>();

        // ---- names, fingerprints
        public static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", ""); }
        public static string Fp(PgpPublicKey k) { return Hex(k.GetFingerprint()); }
        public static string Pretty(string fp)
        {
            if (string.IsNullOrEmpty(fp)) return ""; var sb = new StringBuilder();
            for (int i = 0; i < fp.Length; i += 4) { if (i > 0) sb.Append(i == fp.Length / 2 ? "  " : " "); sb.Append(fp.Substring(i, Math.Min(4, fp.Length - i))); }
            return sb.ToString();
        }
        public static string Short(string fp) { return string.IsNullOrEmpty(fp) || fp.Length < 16 ? fp ?? "" : Pretty(fp.Substring(fp.Length - 16)); }
        public static string KeyIdHex(long id) { return id.ToString("X16"); }
        public static List<string> Emails(PgpPublicKey master)
        {
            var l = new List<string>();
            foreach (var u in master.GetUserIds()) { var s = u as string; if (s == null) continue; var m = Regex.Match(s, @"<([^<>\s]+@[^<>\s]+)>"); var e = m.Success ? m.Groups[1].Value : s.Contains("@") && !s.Contains(" ") ? s : null; if (e != null && !l.Contains(e.ToLowerInvariant())) l.Add(e.ToLowerInvariant()); }
            return l;
        }
        public static string NameOf(PgpPublicKey master)
        {
            foreach (var u in master.GetUserIds()) { var s = u as string; if (s == null) continue; var n = Regex.Replace(s, @"\s*<[^>]*>\s*", " ").Trim(); n = Regex.Replace(n, @"\s*\([^)]*\)\s*", " ").Trim(); if (n.Length > 0) return n; }
            return null;
        }
        public static string Algo(PgpPublicKey k)
        {
            switch (k.Algorithm)
            {
                case PublicKeyAlgorithmTag.EdDsa_Legacy: case PublicKeyAlgorithmTag.Ed25519: return "Curve25519";
                case PublicKeyAlgorithmTag.RsaGeneral: case PublicKeyAlgorithmTag.RsaSign: return "RSA " + k.BitStrength;
                case PublicKeyAlgorithmTag.ECDsa: return "ECDSA " + k.BitStrength;
                case PublicKeyAlgorithmTag.Dsa: return "DSA " + k.BitStrength;
                default: return k.Algorithm.ToString();
            }
        }

        // ---- armor
        public static string Armor(byte[] data)
        {
            var ms = new MemoryStream();
            using (var ao = new ArmoredOutputStream(ms, false)) ao.Write(data, 0, data.Length);
            return Encoding.ASCII.GetString(ms.ToArray());
        }
        static byte[] ReadAll(Stream s) { var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray(); }
        // every armored block in a text (a file with a public and a secret block, or several keys) - or the bytes as they are (binary)
        static List<byte[]> Blocks(byte[] data)
        {
            var l = new List<byte[]>(); var text = Encoding.ASCII.GetString(data);
            int at = text.IndexOf("-----BEGIN PGP ", StringComparison.Ordinal);
            if (at < 0) { l.Add(data); return l; }
            while (at >= 0)
            {
                int end = text.IndexOf("-----END PGP ", at, StringComparison.Ordinal); if (end < 0) break;
                int eol = text.IndexOf('\n', end); if (eol < 0) eol = text.Length - 1;
                l.Add(Encoding.ASCII.GetBytes(text.Substring(at, eol - at + 1)));
                at = text.IndexOf("-----BEGIN PGP ", eol, StringComparison.Ordinal);
            }
            return l;
        }
        public static void ReadKeys(byte[] data, List<PgpSecretKeyRing> secrets, List<PgpPublicKeyRing> publics)
        {
            foreach (var b in Blocks(data))
            try
            {
                using (var ds = PgpUtilities.GetDecoderStream(new MemoryStream(b)))
                {
                    var f = new PgpObjectFactory(ds);
                    while (true)
                    {
                        object o; try { o = f.NextPgpObject(); } catch (IOException) { break; } catch (PgpException) { break; }
                        if (o == null) break;
                        if (o is PgpSecretKeyRing) { if (secrets != null) secrets.Add((PgpSecretKeyRing)o); }
                        else if (o is PgpPublicKeyRing) { if (publics != null) publics.Add((PgpPublicKeyRing)o); }
                    }
                }
            }
            catch (IOException) { }   // not OpenPGP data (or a broken armor): no keys in it
            catch (PgpException) { }
        }
        public static List<PgpPublicKeyRing> PublicRings(byte[] data) { var l = new List<PgpPublicKeyRing>(); ReadKeys(data, null, l); return l; }
        public static PgpSecretKeyRing SecretRing(MyPgpKey k) { var l = new List<PgpSecretKeyRing>(); ReadKeys(Encoding.ASCII.GetBytes(k.Secret), l, null); return l.FirstOrDefault(); }
        public static PgpPublicKeyRing PublicRing(PgpSecretKeyRing s)
        {
            var ms = new MemoryStream();
            int i = 0;
            foreach (var o in s.GetPublicKeys())
            {
                var k = (PgpPublicKey)o; var b = k.GetEncoded();
                // a subkey taken from a secret ring encodes as a primary key packet (tag 6) - it has to be a public subkey packet (tag 14).
                // The first key is the primary one (BouncyCastle's IsMasterKey guesses from the algorithm for keys out of a secret ring)
                if (i++ > 0 && b.Length > 0) { if ((b[0] & 0x40) == 0) { if (((b[0] >> 2) & 0x0F) == 6) b[0] = (byte)(0x80 | (14 << 2) | (b[0] & 0x03)); } else if ((b[0] & 0x3F) == 6) b[0] = (byte)(0xC0 | 14); }
                ms.Write(b, 0, b.Length);
            }
            return new PgpPublicKeyRing(ms.ToArray());
        }
        public static string PublicArmor(MyPgpKey k) { return Armor(PublicRing(SecretRing(k)).GetEncoded()); }

        // ---- making a key: Curve25519 (Ed25519 primary for signing, X25519 subkey for encryption) or RSA (4096 by default)
        public static PgpSecretKeyRing Generate(string name, string email, string pass, bool rsa, int rsaBits = 4096, DateTime? at = null)   // 2.3: at = its creation time (tests)
        {
            var rnd = new BcRandom(); var now = at ?? DateTime.UtcNow;
            PgpKeyPair master, sub;
            if (rsa)
            {
                var g = new RsaKeyPairGenerator(); g.Init(new RsaKeyGenerationParameters(BcBig.ValueOf(0x10001), rnd, rsaBits, 80));
                master = new PgpKeyPair(PublicKeyAlgorithmTag.RsaGeneral, g.GenerateKeyPair(), now);
                sub = new PgpKeyPair(PublicKeyAlgorithmTag.RsaGeneral, g.GenerateKeyPair(), now);
            }
            else
            {
                var e = new Ed25519KeyPairGenerator(); e.Init(new Ed25519KeyGenerationParameters(rnd));
                master = new PgpKeyPair(PublicKeyAlgorithmTag.EdDsa_Legacy, e.GenerateKeyPair(), now);
                var x = new X25519KeyPairGenerator(); x.Init(new X25519KeyGenerationParameters(rnd));
                sub = new PgpKeyPair(PublicKeyAlgorithmTag.ECDH, x.GenerateKeyPair(), now);
            }
            var h = new PgpSignatureSubpacketGenerator();
            h.SetKeyFlags(false, PgpKeyFlags.CanCertify | PgpKeyFlags.CanSign);
            h.SetPreferredSymmetricAlgorithms(false, new[] { (int)SymmetricKeyAlgorithmTag.Aes256, (int)SymmetricKeyAlgorithmTag.Aes128 });
            h.SetPreferredHashAlgorithms(false, new[] { (int)HashAlgorithmTag.Sha512, (int)HashAlgorithmTag.Sha256 });
            h.SetPreferredCompressionAlgorithms(false, new[] { (int)CompressionAlgorithmTag.Zip, (int)CompressionAlgorithmTag.Uncompressed });
            h.SetFeature(false, BcSig.Features.FEATURE_MODIFICATION_DETECTION);
            h.SetPrimaryUserId(false, true);
            var uid = string.IsNullOrWhiteSpace(name) ? "<" + email.Trim() + ">" : name.Trim() + " <" + email.Trim() + ">";
            var gen = new PgpKeyRingGenerator(PgpSignature.PositiveCertification, master, uid, SymmetricKeyAlgorithmTag.Aes256, HashAlgorithmTag.Sha256, true, (pass ?? "").ToCharArray(), true, h.Generate(), null, rnd);
            var sh = new PgpSignatureSubpacketGenerator(); sh.SetKeyFlags(false, PgpKeyFlags.CanEncryptCommunications | PgpKeyFlags.CanEncryptStorage);
            gen.AddSubKey(sub, sh.Generate(), null);
            return gen.GenerateSecretKeyRing();
        }

        // ---- which key does what
        static int Flags(PgpPublicKey k, PgpPublicKey master)
        {
            int f = 0;
            foreach (var o in k.GetSignatures())
            {
                var s = (PgpSignature)o; if (s.KeyId != master.KeyId) continue;
                if (k.KeyId == master.KeyId ? !s.IsCertification() : s.SignatureType != PgpSignature.SubkeyBinding) continue;
                var h = s.GetHashedSubPackets(); if (h != null) f |= h.GetKeyFlags();
            }
            return f;
        }
        static bool Alive(PgpPublicKey k)
        {
            if (k.IsRevoked()) return false;
            var v = k.GetValidSeconds(); return v <= 0 || k.CreationTime.AddSeconds(v) > DateTime.UtcNow;
        }
        public static PgpPublicKey EncryptionKey(PgpPublicKeyRing ring)
        {
            var master = ring.GetPublicKey(); if (!Alive(master)) return null;
            PgpPublicKey best = null;
            foreach (var o in ring.GetPublicKeys())
            {
                var k = (PgpPublicKey)o; if (!k.IsEncryptionKey || !Alive(k)) continue;
                var f = Flags(k, master); if (f != 0 && (f & (PgpKeyFlags.CanEncryptCommunications | PgpKeyFlags.CanEncryptStorage)) == 0) continue;
                if (k.KeyId != master.KeyId) { if (best == null || best.KeyId == master.KeyId || k.CreationTime > best.CreationTime) best = k; }
                else if (best == null) best = k;
            }
            return best;
        }
        static PgpSecretKey SigningKey(PgpSecretKeyRing ring)
        {
            var master = ring.GetPublicKey(); PgpSecretKey best = null;
            foreach (var o in ring.GetSecretKeys())
            {
                var sk = (PgpSecretKey)o; if (sk.IsPrivateKeyEmpty || !sk.IsSigningKey || !Alive(sk.PublicKey)) continue;
                var f = Flags(sk.PublicKey, master); if (f != 0 && (f & PgpKeyFlags.CanSign) == 0) continue;
                if (best == null || (best.KeyId == master.KeyId && sk.KeyId != master.KeyId && f != 0)) best = sk;
            }
            return best;
        }

        // ---- unlocking (memory only)
        public static int RememberMinutes { get { return S == null ? 15 : S.PgpRememberMinutes; } }
        public static void Forget() { lock (unlocked) unlocked.Clear(); }
        public static bool IsUnlocked(MyPgpKey k)
        {
            var r = SecretRing(k); if (r == null) return false;
            foreach (var o in r.GetSecretKeys()) { var sk = (PgpSecretKey)o; if (!sk.IsPrivateKeyEmpty && Unlocked(sk.KeyId) == null) return false; }
            return true;
        }
        static PgpPrivateKey Unlocked(long id)
        {
            lock (unlocked)
            {
                Tuple<PgpPrivateKey, DateTime> t; if (!unlocked.TryGetValue(id, out t)) return null;
                if (t.Item2 < Clock()) { unlocked.Remove(id); return null; }
                return t.Item1;
            }
        }
        // the passphrase opens every part of the key; false = wrong passphrase. Kept for RememberMinutes (0 = only for the next minute)
        public static bool Unlock(MyPgpKey k, string pass)
        {
            var ring = SecretRing(k); if (ring == null) return false;
            var got = new List<PgpSecretKey>(); var priv = new List<PgpPrivateKey>();
            try
            {
                foreach (var o in ring.GetSecretKeys())
                {
                    var sk = (PgpSecretKey)o; if (sk.IsPrivateKeyEmpty) continue;
                    var pk = sk.ExtractPrivateKeyUtf8((pass ?? "").ToCharArray()); if (pk == null) return false;
                    got.Add(sk); priv.Add(pk);
                }
            }
            catch (PgpException) { return false; }
            catch (ArgumentException) { return false; }
            var until = Clock().AddMinutes(Math.Max(1, RememberMinutes));
            lock (unlocked) for (int i = 0; i < got.Count; i++) unlocked[got[i].KeyId] = Tuple.Create(priv[i], until);
            return got.Count > 0;
        }
        public static void Lock(MyPgpKey k)
        {
            var ring = SecretRing(k); if (ring == null) return;
            lock (unlocked) foreach (var o in ring.GetSecretKeys()) unlocked.Remove(((PgpSecretKey)o).KeyId);
        }
        // a secret key of yours with this key id (and whose it is)
        static PgpSecretKey Mine(long id, out MyPgpKey owner)
        {
            owner = null;
            foreach (var k in PgpStore.All())
            {
                PgpSecretKeyRing r; try { r = SecretRing(k); } catch { continue; } if (r == null) continue;
                var sk = r.GetSecretKey(id); if (sk != null) { owner = k; return sk; }
            }
            return null;
        }
        // a public key with this id: yours, or someone's you've added (fills in who it belongs to)
        static PgpPublicKey FindPublic(long id, PgpSig s)
        {
            if (id == 0) return null;
            foreach (var k in PgpStore.All())
            {
                PgpSecretKeyRing r; try { r = SecretRing(k); } catch { continue; } if (r == null) continue;
                var pk = r.GetPublicKey(id); if (pk != null) { Who(r.GetPublicKey(), s); return pk; }
            }
            var p = Book; if (p == null) return null;
            List<PgpPeer> peers; lock (p) peers = p.PgpPeers.ToList();
            foreach (var x in peers)
            {
                PgpPublicKeyRing r; try { r = PublicRings(Encoding.ASCII.GetBytes(x.Key)).FirstOrDefault(); } catch { continue; } if (r == null) continue;
                var pk = r.GetPublicKey(id); if (pk != null) { Who(r.GetPublicKey(), s); if (s.Email == null) s.Email = x.Email; return pk; }
            }
            return null;
        }
        static void Who(PgpPublicKey master, PgpSig s) { s.Known = true; s.Name = NameOf(master); s.Email = Emails(master).FirstOrDefault(); s.Fp = Fp(master); }
        static long SigKeyId(PgpSignature sig)
        {
            if (sig.KeyId != 0) return sig.KeyId;
            foreach (var v in new[] { sig.GetHashedSubPackets(), sig.GetUnhashedSubPackets() })
            {
                if (v == null) continue; var f = v.GetIssuerFingerprint(); if (f == null) continue;
                var b = f.GetFingerprint(); if (b == null || b.Length < 8) continue;
                long id = 0; for (int i = b.Length - 8; i < b.Length; i++) id = (id << 8) | b[i]; return id;
            }
            return 0;
        }

        // ---- writing
        static PgpSignatureGenerator SigGen(PgpPrivateKey k, PgpPublicKey pub, int type, string uid)
        {
            var g = new PgpSignatureGenerator(pub.Algorithm, HashAlgorithmTag.Sha256); g.InitSign(type, k);
            var h = new PgpSignatureSubpacketGenerator(); h.SetSignatureCreationTime(false, DateTime.UtcNow); h.SetIssuerFingerprint(false, pub);
            if (uid != null) h.AddSignerUserId(false, uid);
            g.SetHashedSubpackets(h.Generate());
            var u = new PgpSignatureSubpacketGenerator(); u.SetIssuerKeyID(false, pub.KeyId); g.SetUnhashedSubpackets(u.Generate());
            return g;
        }
        public class Signer { public PgpPrivateKey Key; public PgpPublicKey Pub; public string Uid; }
        // your signing key, unlocked (null = locked or none)
        public static Signer SignerFor(MyPgpKey k)
        {
            var r = SecretRing(k); if (r == null) return null; var sk = SigningKey(r); if (sk == null) return null;
            var pk = Unlocked(sk.KeyId); if (pk == null) return null;
            string uid = null; foreach (var u in r.GetPublicKey().GetUserIds()) { uid = u as string; if (uid != null) break; }
            return new Signer { Key = pk, Pub = sk.PublicKey, Uid = uid };
        }
        // an OpenPGP message (armored): encrypted to every key in "to" (AES-256 with the integrity check), signed inside when signer is set
        public static byte[] Seal(byte[] data, List<PgpPublicKey> to, Signer signer)
        {
            var ms = new MemoryStream();
            using (var ao = new ArmoredOutputStream(ms, false))
            {
                var enc = new PgpEncryptedDataGenerator(SymmetricKeyAlgorithmTag.Aes256, true, new BcRandom());
                foreach (var k in to.GroupBy(x => x.KeyId).Select(g => g.First())) enc.AddMethod(k);
                using (var eo = enc.Open(ao, new byte[1 << 16]))
                {
                    var comp = new PgpCompressedDataGenerator(CompressionAlgorithmTag.Zip);
                    using (var co = comp.Open(eo)) Literal(co, data, signer);
                }
            }
            return ms.ToArray();
        }
        // signed only (no encryption) - an armored OpenPGP message
        public static byte[] SignedMessage(byte[] data, Signer signer)
        {
            var ms = new MemoryStream();
            using (var ao = new ArmoredOutputStream(ms, false)) Literal(ao, data, signer);
            return ms.ToArray();
        }
        static void Literal(Stream o, byte[] data, Signer signer)
        {
            PgpSignatureGenerator sg = null;
            if (signer != null) { sg = SigGen(signer.Key, signer.Pub, PgpSignature.BinaryDocument, signer.Uid); sg.GenerateOnePassVersion(false).Encode(o); }
            var lit = new PgpLiteralDataGenerator();
            using (var lo = lit.Open(o, PgpLiteralData.Binary, "", data.Length, DateTime.UtcNow)) lo.Write(data, 0, data.Length);
            if (sg != null) { sg.Update(data); sg.Generate().Encode(o); }
        }
        public static byte[] SignDetached(byte[] data, Signer signer)
        {
            var g = SigGen(signer.Key, signer.Pub, PgpSignature.BinaryDocument, signer.Uid); g.Update(data);
            var ms = new MemoryStream();
            using (var ao = new ArmoredOutputStream(ms, false)) g.Generate().Encode(ao);
            return ms.ToArray();
        }
        // a cleartext-signed text (-----BEGIN PGP SIGNED MESSAGE-----), the way GnuPG's --clearsign writes it
        public static string ClearSign(string text, Signer signer)
        {
            var lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
            var canon = string.Join("\r\n", lines.Select(x => x.TrimEnd(' ', '\t')));
            var g = SigGen(signer.Key, signer.Pub, PgpSignature.CanonicalTextDocument, signer.Uid); var b = Encoding.UTF8.GetBytes(canon); g.Update(b);
            var ms = new MemoryStream();
            using (var ao = new ArmoredOutputStream(ms, false)) g.Generate().Encode(ao);
            return "-----BEGIN PGP SIGNED MESSAGE-----\r\nHash: SHA256\r\n\r\n" + string.Join("\r\n", lines.Select(x => x.StartsWith("-") || x.StartsWith("From ") ? "- " + x : x)) + "\r\n" + Encoding.ASCII.GetString(ms.ToArray()).Replace("\r\n", "\n").Replace("\n", "\r\n");
        }

        // ---- reading
        public class Opened { public byte[] Data; public bool Encrypted, Locked, NoKey, Damaged; public string LockedFp, Error; public PgpSig Sig; }
        public static Opened OpenMessage(byte[] data)
        {
            var r = new Opened();
            try
            {
                using (var ds = PgpUtilities.GetDecoderStream(new MemoryStream(data)))
                {
                    var f = new PgpObjectFactory(ds); var o = f.NextPgpObject();
                    while (o is PgpMarker) o = f.NextPgpObject();
                    var list = o as PgpEncryptedDataList;
                    if (list == null) { Inner(o, f, r); return r; }
                    r.Encrypted = true;
                    PgpPublicKeyEncryptedData pick = null; PgpPrivateKey key = null;
                    foreach (var ed in list.GetEncryptedDataObjects())
                    {
                        var pk = ed as PgpPublicKeyEncryptedData; if (pk == null) continue;
                        MyPgpKey owner; var sk = Mine(pk.KeyId, out owner); if (sk == null) continue;
                        var priv = Unlocked(pk.KeyId); if (priv != null) { pick = pk; key = priv; break; }
                        if (r.LockedFp == null) r.LockedFp = owner.Fp;
                    }
                    if (pick == null) { if (r.LockedFp != null) r.Locked = true; else r.NoKey = true; return r; }
                    using (var clear = pick.GetDataStream(key)) { var f2 = new PgpObjectFactory(clear); Inner(f2.NextPgpObject(), f2, r); }
                    if (!pick.IsIntegrityProtected()) { r.Damaged = true; r.Error = "It has no integrity check (an old way of encrypting), so Hallow Email can't tell whether it was changed on the way - it isn't shown."; r.Data = null; }
                    else if (!pick.Verify()) { r.Damaged = true; r.Error = "The encrypted email was changed or damaged on the way, so it isn't shown."; r.Data = null; }
                }
            }
            catch (Exception e) { r.Damaged = true; r.Error = "The PGP message couldn't be opened (" + e.Message.Trim().TrimEnd('.') + ")."; r.Data = null; }
            return r;
        }
        static void Inner(object o, PgpObjectFactory f, Opened r)
        {
            if (o is PgpCompressedData) { var cf = new PgpObjectFactory(((PgpCompressedData)o).GetDataStream()); Inner(cf.NextPgpObject(), cf, r); return; }
            PgpOnePassSignature ops = null; PgpSignatureList before = null;
            if (o is PgpOnePassSignatureList) { var l = (PgpOnePassSignatureList)o; if (l.Count > 0) ops = l[0]; o = f.NextPgpObject(); }
            else if (o is PgpSignatureList) { before = (PgpSignatureList)o; o = f.NextPgpObject(); }
            var lit = o as PgpLiteralData; if (lit == null) throw new PgpException("there's no message inside");
            r.Data = ReadAll(lit.GetInputStream());
            if (ops != null)
            {
                var s = new PgpSig { KeyId = ops.KeyId }; var pub = FindPublic(ops.KeyId, s);
                PgpSignatureList after = null; try { after = f.NextPgpObject() as PgpSignatureList; } catch { }
                if (after != null && after.Count > 0 && s.KeyId == 0) s.KeyId = SigKeyId(after[0]);
                if (pub != null && after != null && after.Count > 0) { try { ops.InitVerify(pub); ops.Update(r.Data); s.Valid = ops.Verify(after[0]); } catch (Exception e) { s.Error = e.Message; } }
                r.Sig = s;
            }
            else if (before != null && before.Count > 0) r.Sig = Check(before[0], r.Data);
        }
        static PgpSig Check(PgpSignature sig, byte[] data)
        {
            var s = new PgpSig { KeyId = SigKeyId(sig) }; var pub = FindPublic(s.KeyId, s); if (pub == null) return s;
            try { sig.InitVerify(pub); sig.Update(data); s.Valid = sig.Verify(); } catch (Exception e) { s.Valid = false; s.Error = e.Message; }
            return s;
        }
        public static PgpSig VerifyDetached(byte[] data, byte[] sigData)
        {
            try
            {
                using (var ds = PgpUtilities.GetDecoderStream(new MemoryStream(sigData)))
                {
                    var f = new PgpObjectFactory(ds); var o = f.NextPgpObject();
                    if (o is PgpCompressedData) { f = new PgpObjectFactory(((PgpCompressedData)o).GetDataStream()); o = f.NextPgpObject(); }
                    var l = o as PgpSignatureList; if (l == null || l.Count == 0) return new PgpSig { Error = "The signature couldn't be read." };
                    return Check(l[0], data);
                }
            }
            catch (Exception e) { return new PgpSig { Error = "The signature couldn't be read (" + e.Message.Trim().TrimEnd('.') + ")." }; }
        }
        // a cleartext-signed text: what it says (dash-escapes undone) and whether the signature matches
        public static PgpSig VerifyClear(string all, out string text, out string before, out string after)
        {
            text = null; before = null; after = null;
            var t = (all ?? "").Replace("\r\n", "\n");
            int a = t.IndexOf("-----BEGIN PGP SIGNED MESSAGE-----", StringComparison.Ordinal); if (a < 0) return null;
            int s = t.IndexOf("\n-----BEGIN PGP SIGNATURE-----", a, StringComparison.Ordinal); if (s < 0) return null;
            int e = t.IndexOf("-----END PGP SIGNATURE-----", s, StringComparison.Ordinal); if (e < 0) return null;
            int eEnd = e + "-----END PGP SIGNATURE-----".Length;
            before = t.Substring(0, a); after = t.Substring(eEnd);
            var head = t.Substring(a, s - a).Split('\n').ToList(); int i = 1;
            while (i < head.Count && head[i].Trim().Length > 0) i++;   // Hash: headers
            var lines = head.Skip(i + 1).Select(x => x.StartsWith("- ") ? x.Substring(2) : x).ToList();
            text = string.Join("\n", lines);
            var canon = string.Join("\r\n", lines.Select(x => x.TrimEnd(' ', '\t')));
            return VerifyDetached(Encoding.UTF8.GetBytes(canon), Encoding.ASCII.GetBytes(t.Substring(s + 1, eEnd - s - 1)));
        }

        // ---------------- PGP/MIME (RFC 3156)
        static FormatOptions Dos() { var f = FormatOptions.Default.Clone(); f.NewLineFormat = NewLineFormat.Dos; return f; }
        static byte[] Bytes(MimeEntity e) { using (var ms = new MemoryStream()) { e.WriteTo(Dos(), ms); return ms.ToArray(); } }
        static byte[] Decoded(MimePart p) { using (var ms = new MemoryStream()) { p.Content.DecodeTo(ms); return ms.ToArray(); } }
        static bool IsType(ContentType t, string type, string sub) { return t.MediaType.Equals(type, StringComparison.OrdinalIgnoreCase) && t.MediaSubtype.Equals(sub, StringComparison.OrdinalIgnoreCase); }
        static string Param(ContentType t, string n) { return (t.Parameters[n] ?? "").Trim().ToLowerInvariant(); }

        public static MimeEntity Protect(MimeEntity body, Signer signer, List<PgpPublicKey> to)
        {
            body.Prepare(EncodingConstraint.SevenBit, 76);
            var bytes = Bytes(body);
            if (to != null && to.Count > 0)
            {
                var ver = new MimePart("application", "pgp-encrypted") { Content = new MimeContent(new MemoryStream(Encoding.ASCII.GetBytes("Version: 1\r\n"))), ContentTransferEncoding = ContentEncoding.SevenBit };
                ver.ContentDescription = "PGP/MIME version identification";
                var data = new MimePart("application", "octet-stream") { Content = new MimeContent(new MemoryStream(Seal(bytes, to, signer))), ContentTransferEncoding = ContentEncoding.SevenBit, ContentDisposition = new ContentDisposition(ContentDisposition.Inline), FileName = "encrypted.asc" };
                data.ContentDescription = "OpenPGP encrypted message";
                var mp = new Multipart("encrypted"); mp.ContentType.Parameters["protocol"] = "application/pgp-encrypted"; mp.Add(ver); mp.Add(data);
                return mp;
            }
            if (signer != null)
            {
                MimeEntity parsed; using (var ms = new MemoryStream(bytes)) parsed = MimeEntity.Load(ms);
                var sig = new MimePart("application", "pgp-signature") { Content = new MimeContent(new MemoryStream(SignDetached(bytes, signer))), ContentTransferEncoding = ContentEncoding.SevenBit, ContentDisposition = new ContentDisposition(ContentDisposition.Attachment), FileName = "OpenPGP_signature.asc" };
                sig.ContentDescription = "OpenPGP digital signature";
                var mp = new Multipart("signed"); mp.ContentType.Parameters["protocol"] = "application/pgp-signature"; mp.ContentType.Parameters["micalg"] = "pgp-sha256";
                mp.Add(parsed); mp.Add(sig); return mp;
            }
            return body;
        }

        // reading: unwraps PGP/MIME (up to three layers) and inline PGP, leaving the readable part as the body. null = no PGP here.
        public static PgpInfo Open(MimeMessage m)
        {
            PgpInfo info = null;
            for (int depth = 0; depth < 3 && m.Body != null; depth++)
            {
                var mp = m.Body as Multipart;
                if (mp != null && mp.ContentType.MediaSubtype.Equals("encrypted", StringComparison.OrdinalIgnoreCase) && Param(mp.ContentType, "protocol") == "application/pgp-encrypted" && mp.Count == 2 && mp[1] is MimePart)
                {
                    if (info == null) info = new PgpInfo(); info.Encrypted = true;
                    var r = OpenMessage(Decoded((MimePart)mp[1]));
                    if (!Took(info, r)) { m.Body = Placeholder(info); return info; }
                    try { using (var ms = new MemoryStream(r.Data)) m.Body = MimeEntity.Load(ms); } catch { m.Body = new TextPart("plain") { Text = Encoding.UTF8.GetString(r.Data) }; }
                    Inner(info, m);   // 2.3: protected headers
                    continue;
                }
                if (mp != null && mp.ContentType.MediaSubtype.Equals("signed", StringComparison.OrdinalIgnoreCase) && Param(mp.ContentType, "protocol") == "application/pgp-signature" && mp.Count == 2 && mp[1] is MimePart)
                {
                    if (info == null) info = new PgpInfo();
                    var content = mp[0];
                    Signed(info, VerifyDetached(Bytes(content), Decoded((MimePart)mp[1])));
                    m.Body = content;
                    Inner(info, m);   // 2.3: protected headers under the signature
                    continue;
                }
                break;
            }
            if (info != null && info.Protected != null) ProtectedHeaders.StripLegacy(m.Body);   // 2.3: the "Subject: ..." part meant for older apps
            // inline PGP: the plain-text part (on its own, or the first part of multipart/mixed)
            TextPart tp = m.Body as TextPart; var mixed = m.Body as Multipart;
            if (tp == null && mixed != null && mixed.Count > 0) tp = mixed[0] as TextPart;
            if (tp != null && tp.IsPlain)
            {
                string text; try { text = tp.Text ?? ""; } catch { text = ""; }
                int a = text.IndexOf("-----BEGIN PGP MESSAGE-----", StringComparison.Ordinal), b = a < 0 ? -1 : text.IndexOf("-----END PGP MESSAGE-----", a, StringComparison.Ordinal);
                if (a >= 0 && b > a)
                {
                    if (info == null) info = new PgpInfo(); info.Encrypted = true; info.Inline = true;
                    var end = b + "-----END PGP MESSAGE-----".Length;
                    var r = OpenMessage(Encoding.ASCII.GetBytes(text.Substring(a, end - a)));
                    if (!Took(info, r)) { tp.Text = text.Substring(0, a) + Placeholder(info).Text + text.Substring(end); return info; }
                    tp.Text = text.Substring(0, a) + Encoding.UTF8.GetString(r.Data) + text.Substring(end);
                }
                else if (text.Contains("-----BEGIN PGP SIGNED MESSAGE-----"))
                {
                    string inner, before, after; var s = VerifyClear(text, out inner, out before, out after);
                    if (s != null) { if (info == null) info = new PgpInfo(); info.Inline = true; Signed(info, s); tp.Text = before + inner + after; }
                }
            }
            return info;
        }
        // 2.3: the innermost protected headers win (encrypted, then signed inside: the signed part's); Encrypted = inside an encrypted layer
        static void Inner(PgpInfo info, MimeMessage m)
        {
            var ph = ProtectedHeaders.Read(m.Body, m.Subject); if (ph == null) return;
            ph.Encrypted = info.Encrypted && info.Decrypted; info.Protected = ph;
        }
        static bool Took(PgpInfo info, Opened r)
        {
            if (r.Locked) { info.Locked = true; info.LockedFp = r.LockedFp; var k = PgpStore.ByFp(r.LockedFp); info.LockedEmail = k == null ? null : k.Email; info.Error = "Unlock your key to read this."; return false; }
            if (r.NoKey) { info.NoKey = true; info.Error = "It's encrypted with PGP for a key that isn't on this PC, so it can't be opened here."; return false; }
            if (r.Data == null) { info.Damaged = true; info.Error = r.Error ?? "The PGP message couldn't be opened."; return false; }
            info.Decrypted = true; if (r.Sig != null) Signed(info, r.Sig);
            return true;
        }
        static void Signed(PgpInfo info, PgpSig s)
        {
            info.Signed = true; info.Known = s.Known; info.Valid = s.Known && s.Valid; info.SignerKeyId = s.KeyId;
            info.SignerName = s.Name; info.SignerEmail = s.Email; info.SignerFp = s.Fp;
            if (s.Error != null && !s.Known) info.Error = s.Error;
        }
        static TextPart Placeholder(PgpInfo info) { return new TextPart("plain") { Text = info.Locked ? "This email is encrypted with PGP. Unlock your key to read it." : "This email is encrypted with PGP and can't be opened here." }; }

        // keys that came with an email - its Autocrypt header (only for the From address) and attached public keys
        public static List<PgpOffer> Offers(MimeMessage m, List<AttachPart> attachments)
        {
            var l = new List<PgpOffer>(); var from = m.From.Mailboxes.Select(x => (x.Address ?? "").ToLowerInvariant()).FirstOrDefault() ?? "";
            Action<PgpPublicKeyRing, string, string> add = (ring, email, src) =>
            {
                if (ring == null || email == null || EncryptionKey(ring) == null) return;
                var fp = Fp(ring.GetPublicKey()); if (l.Any(x => x.Fp == fp && x.Email == email) || PgpStore.ByFp(fp) != null) return;
                var cur = Book == null ? null : PgpPeers.Find(Book, email); if (cur != null && (cur.Fp == fp)) return;
                l.Add(new PgpOffer { Email = email, Name = NameOf(ring.GetPublicKey()), Fp = fp, Armored = Armor(ring.GetEncoded()), Source = src, Changed = cur != null });
            };
            foreach (var h in m.Headers.Where(x => x.Field.Equals("Autocrypt", StringComparison.OrdinalIgnoreCase)))
            {
                var ac = Autocrypt.Parse(h.Value); if (ac == null || ac.Item1 != from) continue;
                try { add(new PgpPublicKeyRing(ac.Item2), from, "autocrypt"); } catch { }
            }
            foreach (var a in attachments ?? new List<AttachPart>())
            {
                if (a.Data == null || a.Data.Length > 512 * 1024) continue;
                var isKey = (a.Type ?? "").Equals("application/pgp-keys", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(a.Name ?? "", @"\.(asc|pub|key|gpg|pgp)$", RegexOptions.IgnoreCase);
                if (!isKey) continue;
                List<PgpPublicKeyRing> rings; try { rings = PublicRings(a.Data); } catch { continue; }
                foreach (var ring in rings) { var es = Emails(ring.GetPublicKey()); add(ring, es.Contains(from) ? from : es.FirstOrDefault(), "attached"); }
            }
            return l;
        }

        // ---------------- sending: what Send does with Encrypt (PGP) / Sign (PGP) / Attach my key. Error text, or null (msg changed in place).
        // Also adds the Autocrypt header with your public key (Settings > Encryption, on by default) when you have a key for the From address.
        public static string Apply(Profile p, MailSettings s, MimeMessage msg, bool sign, bool encrypt, bool attachKey, Func<MyPgpKey, string> askPass)
        {
            var from = msg.From.Mailboxes.Select(x => (x.Address ?? "").ToLowerInvariant()).FirstOrDefault() ?? "";
            var my = PgpStore.For(from);
            if (my != null && (s == null || s.PgpAutocrypt))
            {
                msg.Headers.RemoveAll("Autocrypt");
                try { msg.Headers.Add(Autocrypt.Header(from, PublicRing(SecretRing(my)))); } catch { }
            }
            if (!sign && !encrypt && !attachKey) return null;
            if (my == null) return "Make or import a PGP key for " + from + " first (Settings > Encryption).";
            var recips = msg.To.Mailboxes.Concat(msg.Cc.Mailboxes).Concat(msg.Bcc.Mailboxes).Select(x => (x.Address ?? "").ToLowerInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            List<PgpPublicKey> to = null;
            if (encrypt)
            {
                var miss = Missing(p, recips);
                if (miss.Count > 0) return "Can't encrypt to " + string.Join(", ", miss.Take(3)) + (miss.Count > 3 ? " and " + (miss.Count - 3) + " more" : "") + " yet - Hallow Email needs their PGP key first (add it in Settings > Encryption, or from an email of theirs), or turn Encrypt (PGP) off.";
                var changed = recips.Where(x => { var pr = PgpPeers.Find(p, x); return pr != null && pr.NewKey != null; }).ToList();
                if (changed.Count > 0) return "The PGP key for " + string.Join(", ", changed.Take(3)) + " changed. Check it and choose which key to use in Settings > Encryption, then send again.";
                to = recips.Select(x => KeyFor(p, x)).ToList();
                var mine = EncryptionKey(PublicRing(SecretRing(my))); if (mine == null) return "Your PGP key can't encrypt (it may be expired).";
                to.Add(mine);   // and you, so your Sent copy opens
            }
            Signer signer = null;
            if (sign)
            {
                signer = SignerFor(my);
                while (signer == null)
                {
                    var pass = askPass == null ? null : askPass(my); if (pass == null) return "Unlock your PGP key to sign this email (or turn Sign (PGP) off).";
                    if (Unlock(my, pass)) signer = SignerFor(my);
                    if (signer == null && askPass == null) break;
                }
                if (signer == null) return "Your PGP key can't sign.";
            }
            var body = msg.Body;
            if (attachKey)
            {
                var mixed = new Multipart("mixed"); mixed.Add(body);
                var k = new MimePart("application", "pgp-keys") { Content = new MimeContent(new MemoryStream(Encoding.ASCII.GetBytes(PublicArmor(my)))), ContentTransferEncoding = ContentEncoding.SevenBit, ContentDisposition = new ContentDisposition(ContentDisposition.Attachment), FileName = "OpenPGP_0x" + my.Fp.Substring(my.Fp.Length - 16) + ".asc" };
                k.ContentDescription = "OpenPGP public key"; mixed.Add(k); body = mixed;
            }
            if (sign || encrypt) ProtectedHeaders.Add(body, msg);   // 2.3: the real headers inside what's signed / encrypted
            try { msg.Body = Protect(body, signer, to); }
            catch (Exception e) { return "PGP didn't work: " + e.Message.Trim(); }
            if (encrypt && (s == null || s.PgpHideSubject)) ProtectedHeaders.Hide(msg);   // 2.3: "..." outside; signed-only mail keeps its subject
            return null;
        }
        public static PgpPublicKey KeyFor(Profile p, string email)
        {
            var mine = PgpStore.For(email); if (mine != null) { try { return EncryptionKey(PublicRing(SecretRing(mine))); } catch { return null; } }
            var r = PgpPeers.Ring(p, email); return r == null ? null : EncryptionKey(r);
        }
        public static List<string> Missing(Profile p, IEnumerable<string> recips) { return recips.Select(x => x.ToLowerInvariant()).Distinct().Where(x => KeyFor(p, x) == null).ToList(); }
    }

    // ---------------- Autocrypt (autocrypt.org level 1): your public key in a header, so other apps can encrypt to you
    public static class Autocrypt
    {
        public static Header Header(string addr, PgpPublicKeyRing ring)
        {
            var b64 = Convert.ToBase64String(ring.GetEncoded()); var sb = new StringBuilder(" addr=" + addr + "; keydata=");
            for (int i = 0; i < b64.Length; i += 72) sb.Append("\r\n ").Append(b64.Substring(i, Math.Min(72, b64.Length - i)));
            sb.Append("\r\n");
            var h = new Header("Autocrypt", "x"); h.SetRawValue(Encoding.ASCII.GetBytes(sb.ToString())); return h;
        }
        public static string Value(string addr, PgpPublicKeyRing ring) { return "addr=" + addr + "; keydata=" + Convert.ToBase64String(ring.GetEncoded()); }
        // (addr, key bytes), or null when it isn't a valid Autocrypt header (unknown non-underscore attributes make it invalid)
        public static Tuple<string, byte[]> Parse(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            string addr = null, key = null;
            foreach (var part in value.Split(';'))
            {
                var i = part.IndexOf('='); if (i < 0) continue;
                var k = part.Substring(0, i).Trim().ToLowerInvariant(); var v = part.Substring(i + 1);
                if (k == "addr") addr = v.Trim().ToLowerInvariant();
                else if (k == "keydata") key = Regex.Replace(v, @"\s+", "");
                else if (k == "prefer-encrypt" || k.StartsWith("_")) continue;
                else return null;
            }
            if (addr == null || key == null) return null;
            try { return Tuple.Create(addr, Convert.FromBase64String(key)); } catch { return null; }
        }
    }

    // ---------------- WKD - Web Key Directory (draft-koch-openpgp-webkey-service), how Proton (and many providers) publish keys.
    // Asks only the recipient's own mail domain (the advanced address openpgpkey.<domain> first, then the direct one); never a keyserver.
    // What it tells that domain: that someone at your IP address looked up that address's key (not who you are, nothing about the email).
    public static class Wkd
    {
        public static Func<string, byte[]> Http = Get;   // tests swap in a stand-in
        const string ZAlphabet = "ybndrfg8ejkmcpqxot1uwisza345h769";
        public static string ZBase32(byte[] data)
        {
            var sb = new StringBuilder(); int buf = 0, bits = 0;
            foreach (var b in data) { buf = (buf << 8) | b; bits += 8; while (bits >= 5) { sb.Append(ZAlphabet[(buf >> (bits - 5)) & 31]); bits -= 5; } }
            if (bits > 0) sb.Append(ZAlphabet[(buf << (5 - bits)) & 31]);
            return sb.ToString();
        }
        public static string Hash(string local) { using (var sha = SHA1.Create()) return ZBase32(sha.ComputeHash(Encoding.UTF8.GetBytes(local.ToLowerInvariant()))); }
        // [advanced, direct]
        public static string[] Urls(string email)
        {
            var at = (email ?? "").LastIndexOf('@'); if (at <= 0 || at == email.Length - 1) return new string[0];
            var local = email.Substring(0, at); var domain = email.Substring(at + 1).Trim().ToLowerInvariant();
            var h = Hash(local); var l = Uri.EscapeDataString(local);
            return new[] { "https://openpgpkey." + domain + "/.well-known/openpgpkey/" + domain + "/hu/" + h + "?l=" + l, "https://" + domain + "/.well-known/openpgpkey/hu/" + h + "?l=" + l };
        }
        // the key published for that address (only a key whose user id has that address), or null
        public static PgpPublicKeyRing Lookup(string email)
        {
            var e = (email ?? "").Trim().ToLowerInvariant();
            foreach (var u in Urls(e))
            {
                byte[] data; try { data = Http(u); } catch { data = null; }
                if (data == null || data.Length == 0) continue;
                var ring = Pick(data, e); if (ring != null) return ring;
            }
            return null;
        }
        public static PgpPublicKeyRing Pick(byte[] data, string email)
        {
            List<PgpPublicKeyRing> rings; try { rings = Pgp.PublicRings(data); } catch { return null; }
            return rings.FirstOrDefault(r => Pgp.Emails(r.GetPublicKey()).Contains(email) && Pgp.EncryptionKey(r) != null);
        }
        static byte[] Get(string url)
        {
            if (Snap.On || MailSettings.OverrideDir != null || MailSettings.TestDir != null) return null;   // never from tests or --snap
            try
            {
                System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
                var rq = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
                rq.Timeout = 8000; rq.ReadWriteTimeout = 8000; rq.AllowAutoRedirect = false; rq.UserAgent = "HallowEmail"; rq.Accept = "application/octet-stream";
                using (var rs = (System.Net.HttpWebResponse)rq.GetResponse())
                {
                    if ((int)rs.StatusCode != 200) return null;
                    using (var s = rs.GetResponseStream()) { var ms = new MemoryStream(); var buf = new byte[8192]; int n; while ((n = s.Read(buf, 0, buf.Length)) > 0) { ms.Write(buf, 0, n); if (ms.Length > 256 * 1024) return null; } return ms.ToArray(); }
                }
            }
            catch { return null; }
        }
    }
}
