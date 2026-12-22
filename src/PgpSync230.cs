// Hallow Email 2.3 - other people's PGP public keys in Hallow Email Sync: the record type "pgpkey" (EMAIL-SYNC-CONTRACT.md 5.3).
// Only PUBLIC keys go - the ones you added for your contacts (Add key, Import, WKD, Use the new key). Never your own secret keys, never a
// passphrase, never a key that's only waiting for you to choose (a changed key you haven't accepted yet).
//   id      = the key's v4 fingerprint (40 upper-case hex digits) - the same key from two PCs is one record
//   emails  = the addresses it's used for (sorted), key = the armored public key (re-armored the same way on every device),
//   created = the primary key's creation time, updated = its newest self-signature / subkey (UTC, "yyyy-MM-ddTHH:mm:ssZ"),
//   dropped = addresses that were explicitly taken off this key on some device (sorted)
// Merging: two copies of the same key - the newer one wins (updated, then the bigger copy, then the ordinal-larger armor), so a renewed
// expiry or a revocation spreads. A key from Sync for an address that has none here is used; for an address whose key here also came
// from Sync it replaces it only when it's a newer key (created); for an address with a key you added on this PC it's held as the
// "A different key arrived" warning, never switched silently.
// Deleting: unlike the other types, a key that just isn't used here is NOT a deletion (another PC may still have it). Only Remove is:
// it takes the address off the key everywhere (dropped), or - when nothing else uses the key - writes a tombstone, removing it on all
// your devices. Older versions ignore the type (and keep it in their state), so the format stays v1.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using Org.BouncyCastle.Bcpg.OpenPgp;

namespace HallowEmail
{
    // a public key that came through Sync (this PC's copy of the shared record)
    [DataContract] public class PgpSyncKey { [DataMember] public string Fp, Key; [DataMember] public List<string> Emails = new List<string>(); }

    public static class PgpKeySync
    {
        public const string Type = "pgpkey";
        public static readonly string[] Fields = { "emails", "key", "created", "updated", "dropped" };

        static string Norm(string e) { var a = (e ?? "").Trim().ToLowerInvariant(); return a.Contains("@") && !a.Contains(" ") && a.Length <= 254 ? a : null; }
        public static PgpPublicKeyRing Ring(string armored) { if (string.IsNullOrEmpty(armored)) return null; try { return Pgp.PublicRings(Encoding.ASCII.GetBytes(armored)).FirstOrDefault(); } catch { return null; } }
        public static string Canon(PgpPublicKeyRing r) { return Pgp.Armor(r.GetEncoded()); }
        public static DateTime Created(PgpPublicKeyRing r) { return r.GetPublicKey().CreationTime; }
        // the newest self-signature (or subkey) on the key: a renewed expiry, a new subkey or a revocation makes a copy newer
        public static DateTime Updated(PgpPublicKeyRing r)
        {
            var master = r.GetPublicKey(); var t = master.CreationTime;
            foreach (var o in r.GetPublicKeys())
            {
                var k = (PgpPublicKey)o; if (k.CreationTime > t) t = k.CreationTime;
                foreach (var so in k.GetSignatures()) { var s = (PgpSignature)so; if (s.KeyId == master.KeyId && s.CreationTime > t) t = s.CreationTime; }
            }
            return t;
        }
        public static string Iso(DateTime t) { return DateTime.SpecifyKind(t, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture); }
        // should copy a replace copy b (both armored, the same key)?
        public static bool Newer(string a, string b)
        {
            if (string.IsNullOrEmpty(b)) return !string.IsNullOrEmpty(a);
            var ra = Ring(a); if (ra == null) return false; var rb = Ring(b); if (rb == null) return true;
            var ua = Updated(ra); var ub = Updated(rb); if (ua != ub) return ua > ub;
            var ea = ra.GetEncoded(); var eb = rb.GetEncoded(); if (ea.Length != eb.Length) return ea.Length > eb.Length;
            return string.CompareOrdinal(Canon(ra), Canon(rb)) > 0;
        }
        static List<string> Dropped(Profile p, string fp) { var pre = fp + "|"; return p.PgpDropped.Where(x => x.StartsWith(pre, StringComparison.Ordinal)).Select(x => x.Substring(pre.Length)).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList(); }
        static PgpSyncKey Mirror(Profile p, string fp) { return p.PgpSyncKeys.FirstOrDefault(k => k.Fp == fp); }

        // ---- what Remove / Add key here mean for your other devices (called with the profile locked)
        public static void NoteRemoved(Profile p, string email, string fp)
        {
            if (string.IsNullOrEmpty(fp)) return; var e = Norm(email); var m = Mirror(p, fp); var dropped = Dropped(p, fp);
            var others = p.PgpPeers.Where(x => x.Fp == fp && x.Email != e).Select(x => x.Email).Concat(m == null ? new List<string>() : m.Emails).Select(Norm).Where(x => x != null && x != e && !dropped.Contains(x)).Distinct().ToList();
            if (others.Count > 0) { if (e != null && !p.PgpDropped.Contains(fp + "|" + e)) p.PgpDropped.Add(fp + "|" + e); }
            else { if (!p.PgpRemoved.Contains(fp)) p.PgpRemoved.Add(fp); p.PgpSyncKeys.RemoveAll(k => k.Fp == fp); p.PgpDropped.RemoveAll(x => x.StartsWith(fp + "|", StringComparison.Ordinal)); }
        }
        public static void Undrop(Profile p, string fp, string email)
        {
            if (string.IsNullOrEmpty(fp)) return; var e = Norm(email);
            p.PgpRemoved.Remove(fp); if (e != null) p.PgpDropped.Remove(fp + "|" + e);
        }

        // ---- for the keys page
        public static bool FromSync(PgpPeer x) { return x != null && x.Source == "sync"; }
        // keys from your other PCs that aren't used for any address here (you kept your own key for that address)
        public static int NotUsedHere(Profile p)
        {
            lock (p) return p.PgpSyncKeys.Count(k => !p.PgpPeers.Any(x => x.Fp == k.Fp || x.NewFp == k.Fp) && PgpStore.ByFp(k.Fp) == null);
        }

        public static SyncType SyncType()
        {
            Func<IDictionary<string, object>, string, object> G = (f, k) => { object v; return f != null && f.TryGetValue(k, out v) ? v : null; };
            return new SyncType
            {
                Name = Type,
                Extract = c =>
                {
                    var p = c.P; var mine = new HashSet<string>(PgpStore.All().Select(k => k.Fp));
                    var list = new List<KeyValuePair<string, Dictionary<string, object>>>();
                    var fps = p.PgpPeers.Where(x => !string.IsNullOrEmpty(x.Fp)).Select(x => x.Fp).Concat(p.PgpSyncKeys.Select(k => k.Fp)).Distinct()
                        .Where(f => !p.PgpRemoved.Contains(f) && !mine.Contains(f)).OrderBy(f => f, StringComparer.Ordinal).ToList();
                    foreach (var fp in fps)
                    {
                        var m = Mirror(p, fp); string best = null;
                        foreach (var k in p.PgpPeers.Where(x => x.Fp == fp).Select(x => x.Key).Concat(m == null ? new string[0] : new[] { m.Key })) if (best == null || Newer(k, best)) best = k;
                        var ring = Ring(best); if (ring == null || Pgp.Fp(ring.GetPublicKey()) != fp) continue;
                        var dropped = Dropped(p, fp);
                        var emails = p.PgpPeers.Where(x => x.Fp == fp).Select(x => x.Email).Concat(m == null ? new List<string>() : m.Emails).Select(Norm).Where(x => x != null && !dropped.Contains(x)).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
                        list.Add(new KeyValuePair<string, Dictionary<string, object>>(fp, new Dictionary<string, object> { { "emails", emails }, { "key", Canon(ring) }, { "created", Iso(Created(ring)) }, { "updated", Iso(Updated(ring)) }, { "dropped", dropped } }));
                    }
                    return list;
                },
                Apply = (c, id, f) =>
                {
                    var p = c.P;
                    if (p.PgpRemoved.Contains(id)) return true;   // removed here: the tombstone goes out next
                    var ring = Ring(SJson.S(G(f, "key")));
                    if (ring == null || Pgp.Fp(ring.GetPublicKey()) != id) return true;   // not a public key, or not this one: nothing to keep (a secret key never reads as one)
                    if (PgpStore.ByFp(id) != null) return true;   // your own key
                    var arm = Canon(ring); var now = DateTime.Now.ToString("s");
                    var dropped = SJson.L(G(f, "dropped")).Select(Norm).Where(x => x != null).Distinct().ToList();
                    var emails = SJson.L(G(f, "emails")).Select(Norm).Where(x => x != null && !dropped.Contains(x)).Distinct().ToList();
                    // this PC's copy of the record
                    var m = Mirror(p, id); if (m == null) p.PgpSyncKeys.Add(m = new PgpSyncKey { Fp = id });
                    if (Newer(arm, m.Key)) m.Key = arm; m.Emails = emails.OrderBy(x => x, StringComparer.Ordinal).ToList();
                    p.PgpDropped.RemoveAll(x => x.StartsWith(id + "|", StringComparison.Ordinal)); foreach (var d in dropped) p.PgpDropped.Add(id + "|" + d);
                    // taken off this key on another device
                    foreach (var d in dropped)
                    {
                        p.PgpPeers.RemoveAll(x => x.Email == d && x.Fp == id);   // (a waiting different key goes with it - never promoted silently)
                        foreach (var x in p.PgpPeers.Where(x => x.Email == d && x.NewFp == id)) { x.NewFp = null; x.NewKey = null; x.NewSource = null; x.NewAdded = null; }
                    }
                    bool usable = Pgp.EncryptionKey(ring) != null;
                    foreach (var e in emails)
                    {
                        var cur = p.PgpPeers.FirstOrDefault(x => x.Email == e);
                        if (cur == null) { if (usable && PgpStore.For(e) == null) p.PgpPeers.Add(new PgpPeer { Email = e, Fp = id, Key = arm, Source = "sync", Added = now }); continue; }
                        if (cur.Fp == id) { if (Newer(arm, cur.Key)) cur.Key = arm; continue; }   // the same key: the newer copy
                        if (cur.NewFp == id) { if (Newer(arm, cur.NewKey)) cur.NewKey = arm; continue; }
                        if (cur.KeptOld != null && cur.KeptOld.Contains(id)) continue;   // you chose your own key for them here
                        if (!usable) continue;
                        if (FromSync(cur))
                        {
                            var have = Ring(cur.Key);
                            if (have == null || Created(ring) > Created(have)) { cur.Fp = id; cur.Key = arm; cur.Added = now; }   // their newer key, from your other PC
                            continue;
                        }
                        cur.NewFp = id; cur.NewKey = arm; cur.NewSource = "sync"; cur.NewAdded = now;   // you added a different key here: you choose
                    }
                    return true;
                },
                Delete = (c, id) =>
                {
                    var p = c.P;
                    p.PgpPeers.RemoveAll(x => x.Fp == id);
                    foreach (var x in p.PgpPeers) { if (x.NewFp == id) { x.NewFp = null; x.NewKey = null; x.NewSource = null; x.NewAdded = null; } if (x.KeptOld != null) x.KeptOld.Remove(id); }
                    p.PgpSyncKeys.RemoveAll(k => k.Fp == id); p.PgpDropped.RemoveAll(x => x.StartsWith(id + "|", StringComparison.Ordinal)); p.PgpRemoved.Remove(id);
                },
                Removed = c => c.P.PgpRemoved.ToList(),
                Forget = (c, id) => c.P.PgpRemoved.Remove(id)
            };
        }
    }
}
