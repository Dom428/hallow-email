// Hallow Email 2.0 - Hallow Email Sync: the app's own data that mail servers don't keep (VIPs, Focused / Other teaching, colour
// categories, rules and sweeps, Quick Steps, saved searches, signatures, templates and quick replies, learned contacts and groups,
// snoozes, follow-ups, ignored conversations, smart-card dismissals, image permissions and trusted senders, and - if you want - the
// look) goes between your PCs and the phone app through a folder you pick (OneDrive's "Hallow Email Sync" is suggested).
// Never passwords or tokens, never mail, never folders On this PC.
// Everything in the folder is end-to-end encrypted (AES-256-GCM, SyncCrypto200.cs) with a key made from a 16-byte seed that only your
// devices know (shown as 12 words and a QR code). Each device writes its own append-only change files; every field of every record
// carries a hybrid logical clock and the newest write wins, deletions are tombstones, and each device compacts its own files into a
// snapshot now and then. OneDrive's conflict copies ("file (1).json") and half-downloaded files are handled: a file is known by what's
// inside it, not its name, and one that can't be read yet is simply tried again next time. The format is a contract for the Android
// app: EMAIL-SYNC-CONTRACT.md (kept beside the build), with test vectors checked by the tests.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace HallowEmail
{
    // ---------------- local state (sync.bin, encrypted like profile.bin; the seed itself is in secrets.dat)
    [DataContract] public class SyncField { [DataMember] public string T, I, F, V, H; }   // type, id, field, value (JSON), clock
    [DataContract]
    public class SyncState
    {
        [DataMember] public bool On; [DataMember] public string Folder; [DataMember] public string DeviceId; [DataMember] public string DeviceName;
        [DataMember] public int Epoch; [DataMember] public string SyncId; [DataMember] public long Seq; [DataMember] public long ClockMs; [DataMember] public int ClockCtr;
        [DataMember] public string LastSync; [DataMember] public string LastError; [DataMember] public int Waiting; [DataMember] public bool Removed; [DataMember] public bool NeedsPhrase;
        [DataMember] public bool Joined;   // false until the first run has merged what the folder already had
        [DataMember] public List<SyncField> Fields; [DataMember] public List<string> Applied; [DataMember] public List<string> Parked;
        [DataMember] public int Sent, Received;   // records written / taken in (status)
        [DataMember] public List<string> TypesOn;   // the types that synced at the last run (null = not known yet): one switched on since then joins like a new device
        public void Fix()
        {
            if (Fields == null) Fields = new List<SyncField>(); if (Applied == null) Applied = new List<string>(); if (Parked == null) Parked = new List<string>();
            if (Epoch < 1) Epoch = 1;
        }
        public static string FilePath { get { return Path.Combine(MailSettings.Dir, "sync.bin"); } }
        public static SyncState Load()
        {
            try { var b = Vault.ReadFile(FilePath); var s = b == null ? null : Json.Read<SyncState>(b); if (s != null) { s.Fix(); return s; } } catch { }
            var d = new SyncState(); d.Fix(); return d;
        }
        public void Save() { if (MailSettings.Frozen) return; byte[] b; lock (this) b = Json.Bytes(this); Vault.WriteFile(FilePath, b); }
    }

    // ---------------- JSON written the same way every time (the contract's test vectors depend on it)
    public static class SJson
    {
        public static string Str(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder("\"");
            foreach (var ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break; case '\\': sb.Append("\\\\"); break; case '\n': sb.Append("\\n"); break; case '\r': sb.Append("\\r"); break; case '\t': sb.Append("\\t"); break;
                    default: if (ch < 0x20) sb.Append("\\u" + ((int)ch).ToString("x4")); else sb.Append(ch); break;
                }
            }
            return sb.Append('"').ToString();
        }
        public static string Val(object v)
        {
            if (v == null) return "null";
            if (v is string) return Str((string)v);
            if (v is bool) return (bool)v ? "true" : "false";
            if (v is int || v is long) return Convert.ToInt64(v).ToString(CultureInfo.InvariantCulture);
            var d = v as IDictionary<string, object>; if (d != null) return "{" + string.Join(",", d.Select(kv => Str(kv.Key) + ":" + Val(kv.Value))) + "}";
            var e = v as System.Collections.IEnumerable; if (e != null) return "[" + string.Join(",", e.Cast<object>().Select(Val)) + "]";
            return Str(Convert.ToString(v, CultureInfo.InvariantCulture));
        }
        public static object Parse(string json) { return string.IsNullOrEmpty(json) ? null : new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json); }
        public static string S(object o) { return o == null ? null : o as string ?? Convert.ToString(o, CultureInfo.InvariantCulture); }
        public static bool B(object o) { return o is bool && (bool)o; }
        public static bool? NB(object o) { return o is bool ? (bool?)(bool)o : null; }
        public static int I(object o) { try { return o == null ? 0 : Convert.ToInt32(o, CultureInfo.InvariantCulture); } catch { return 0; } }
        public static List<string> L(object o) { var a = o as object[]; return a == null ? new List<string>() : a.Select(S).Where(x => x != null).ToList(); }
        public static List<string[]> LL(object o) { var a = o as object[]; return a == null ? new List<string[]>() : a.OfType<object[]>().Select(x => x.Select(S).ToArray()).ToList(); }
        public static IDictionary<string, object> D(object o) { return o as IDictionary<string, object>; }
    }

    // ---------------- the hybrid logical clock: "<13-digit ms>-<4 hex counter>-<device id>", ordered as plain (ordinal) strings
    public static class Hlc
    {
        public static Func<long> NowMs = () => (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        public static string Next(SyncState st)
        {
            long now = NowMs();
            if (now > st.ClockMs) { st.ClockMs = now; st.ClockCtr = 0; } else st.ClockCtr++;
            return Format(st.ClockMs, st.ClockCtr, st.DeviceId);
        }
        public static string Format(long ms, int ctr, string dev) { return ms.ToString("D13", CultureInfo.InvariantCulture) + "-" + (ctr & 0xFFFF).ToString("x4") + "-" + dev; }
        public static void Seen(SyncState st, string h)
        {
            long ms; int ctr; if (!Split(h, out ms, out ctr)) return;
            if (ms > st.ClockMs) { st.ClockMs = ms; st.ClockCtr = ctr; } else if (ms == st.ClockMs && ctr > st.ClockCtr) st.ClockCtr = ctr;
        }
        public static bool Split(string h, out long ms, out int ctr)
        {
            ms = 0; ctr = 0; if (h == null || h.Length < 19 || h[13] != '-' || h[18] != '-') return false;
            return long.TryParse(h.Substring(0, 13), NumberStyles.None, CultureInfo.InvariantCulture, out ms) && int.TryParse(h.Substring(14, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ctr);
        }
        public static int Compare(string a, string b) { return string.CompareOrdinal(a ?? "", b ?? ""); }
    }

    public class SyncRecord { public string Type, Id, Field, Value, Hlc; }

    // ---------------- keys and files
    public static class SyncFormat
    {
        public const string Name = "hallow-email-sync", Manifest = "hallow-email-sync.json", Salt = "hallow-email-sync/1";
        public const int Version = 1;
        public static byte[] Key(byte[] seed) { return Hkdf.Derive(seed, Encoding.UTF8.GetBytes(Salt), Encoding.UTF8.GetBytes("key"), 32); }
        public static string SyncId(byte[] seed) { return Hex(Hkdf.Derive(seed, Encoding.UTF8.GetBytes(Salt), Encoding.UTF8.GetBytes("sync-id"), 8)); }
        public static string KeyCheck(byte[] seed) { return Convert.ToBase64String(Hkdf.Derive(seed, Encoding.UTF8.GetBytes(Salt), Encoding.UTF8.GetBytes("key-check"), 16)); }
        public static string QrPayload(byte[] seed) { return "hallow-email-sync:1:" + string.Join("-", SyncWords.FromSeed(seed)); }
        public static byte[] FromQr(string payload, out string error)
        {
            error = null; const string p = "hallow-email-sync:1:";
            if (payload == null || !payload.StartsWith(p, StringComparison.Ordinal)) { error = "That isn't a Hallow Email Sync code."; return null; }
            return SyncWords.ToSeed(payload.Substring(p.Length), out error);
        }
        public static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }
        public static string Aad(string kind, string sync, int epoch, string device, long seq) { return Salt + "|" + kind + "|" + sync + "|" + epoch.ToString(CultureInfo.InvariantCulture) + "|" + device + "|" + seq.ToString(CultureInfo.InvariantCulture); }
        public static string RecordsJson(IEnumerable<SyncRecord> records)
        {
            return "{\"records\":[" + string.Join(",", records.Select(r => "{\"type\":" + SJson.Str(r.Type) + ",\"id\":" + SJson.Str(r.Id) + ",\"field\":" + SJson.Str(r.Field) + ",\"value\":" + (r.Value ?? "null") + ",\"hlc\":" + SJson.Str(r.Hlc) + "}")) + "]}";
        }
        public static string Envelope(string kind, string sync, int epoch, string device, long seq, byte[] nonce, byte[] sealedData)
        {
            return "{\"format\":\"" + Name + "\",\"v\":" + Version + ",\"kind\":" + SJson.Str(kind) + ",\"sync\":" + SJson.Str(sync) + ",\"epoch\":" + epoch + ",\"device\":" + SJson.Str(device) + ",\"seq\":" + seq.ToString(CultureInfo.InvariantCulture)
                + ",\"nonce\":" + SJson.Str(Convert.ToBase64String(nonce)) + ",\"data\":" + SJson.Str(Convert.ToBase64String(sealedData)) + "}";
        }
        public static string Seal(byte[] key, string kind, string sync, int epoch, string device, long seq, string plainJson, byte[] nonce)
        {
            var sealedData = Gcm.Encrypt(key, nonce, Encoding.UTF8.GetBytes(plainJson), Encoding.UTF8.GetBytes(Aad(kind, sync, epoch, device, seq)));
            return Envelope(kind, sync, epoch, device, seq, nonce, sealedData);
        }
        public class Opened { public string Kind, Sync, Device; public int Epoch; public long Seq; public List<SyncRecord> Records; public string Error; }
        // an envelope's contents, or Error: "unreadable" (not JSON yet - still downloading?), "other-sync", "other-key", "damaged"
        public static Opened Open(string text, byte[] key, string syncId, int epoch)
        {
            var o = new Opened();
            IDictionary<string, object> d; try { d = SJson.D(SJson.Parse(text)); } catch { d = null; }
            if (d == null || SJson.S(d.ContainsKey("format") ? d["format"] : null) != Name) { o.Error = "unreadable"; return o; }
            o.Kind = SJson.S(d.ContainsKey("kind") ? d["kind"] : null); o.Sync = SJson.S(d.ContainsKey("sync") ? d["sync"] : null); o.Device = SJson.S(d.ContainsKey("device") ? d["device"] : null);
            o.Epoch = SJson.I(d.ContainsKey("epoch") ? d["epoch"] : null); o.Seq = d.ContainsKey("seq") ? Convert.ToInt64(d["seq"], CultureInfo.InvariantCulture) : 0;
            if (SJson.I(d.ContainsKey("v") ? d["v"] : null) != Version) { o.Error = "newer-format"; return o; }
            if (o.Epoch != epoch) { o.Error = "other-key"; return o; }
            if (o.Sync != syncId) { o.Error = "other-sync"; return o; }
            byte[] nonce, data; try { nonce = Convert.FromBase64String(SJson.S(d["nonce"])); data = Convert.FromBase64String(SJson.S(d["data"])); } catch { o.Error = "unreadable"; return o; }
            var plain = nonce.Length == Gcm.NonceBytes ? Gcm.Decrypt(key, nonce, data, Encoding.UTF8.GetBytes(Aad(o.Kind, o.Sync, o.Epoch, o.Device, o.Seq))) : null;
            if (plain == null) { o.Error = "damaged"; return o; }
            try
            {
                var p = SJson.D(SJson.Parse(Encoding.UTF8.GetString(plain))); var recs = p == null ? null : p["records"] as object[];
                var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                o.Records = (recs ?? new object[0]).OfType<IDictionary<string, object>>().Select(r => new SyncRecord { Type = SJson.S(r["type"]), Id = SJson.S(r["id"]), Field = SJson.S(r["field"]), Value = SJson.Val(r.ContainsKey("value") ? r["value"] : null), Hlc = SJson.S(r["hlc"]) })
                    .Where(r => r.Type != null && r.Id != null && r.Field != null && r.Hlc != null).ToList();
            }
            catch { o.Error = "damaged"; }
            return o;
        }
        public static string ManifestJson(string sync, int epoch, string keyCheck, string created)
        {
            return "{\"format\":\"" + Name + "\",\"v\":" + Version + ",\"sync\":" + SJson.Str(sync) + ",\"epoch\":" + epoch + ",\"keyCheck\":" + SJson.Str(keyCheck) + ",\"created\":" + SJson.Str(created) + "}";
        }
        public class Man { public string Sync, KeyCheck, File; public int Epoch; }
        // the folder's manifest: the highest epoch wins (then the larger key check) - conflict copies like "hallow-email-sync (1).json" count too
        public static Man ReadManifest(string folder)
        {
            Man best = null;
            try
            {
                foreach (var f in Directory.GetFiles(folder, "hallow-email-sync*.json"))
                {
                    try
                    {
                        var d = SJson.D(SJson.Parse(File.ReadAllText(f))); if (d == null || SJson.S(d["format"]) != Name) continue;
                        var m = new Man { Sync = SJson.S(d["sync"]), Epoch = SJson.I(d["epoch"]), KeyCheck = SJson.S(d["keyCheck"]), File = f };
                        if (best == null || m.Epoch > best.Epoch || m.Epoch == best.Epoch && string.CompareOrdinal(m.KeyCheck, best.KeyCheck) > 0) best = m;
                    }
                    catch { }
                }
            }
            catch { }
            return best;
        }
    }

    // ---------------- what syncs: each type's records <-> the profile / settings
    public class SyncCtx
    {
        public Profile P; public MailSettings S; public MailStore Store;
        public Action<string> Log;   // 2.1.1: the app's log (masked-address requests carried out or refused)
        public string Email(string accId) { if (accId == null) return null; var a = P.Find(accId); return a == null || string.IsNullOrEmpty(a.Email) ? null : a.Email.ToLowerInvariant(); }
        public string AccountId(string email, out bool missing) { missing = false; if (email == null) return null; var a = P.Accounts.FirstOrDefault(x => string.Equals(x.Email, email, StringComparison.OrdinalIgnoreCase)); if (a == null) missing = true; return a == null ? null : a.Id; }
    }
    public class SyncType
    {
        public string Name;
        public Func<SyncCtx, bool> Enabled = c => true;
        public Func<SyncCtx, IEnumerable<KeyValuePair<string, Dictionary<string, object>>>> Extract;
        public Func<SyncCtx, string, IDictionary<string, object>, bool> Apply;   // false = can't be applied on this device yet (parked)
        public Action<SyncCtx, string> Delete;
        public Func<SyncCtx, string, IDictionary<string, object>, HashSet<string>, string> Twin;   // a local, not yet synced copy of the same thing (seeded templates...): its id
        public Action<SyncCtx, string, string> Rename;   // local id -> synced id
        // 2.3: set = only these ids are deletions (something missing here is not - another device may still have it); Forget = done with one
        public Func<SyncCtx, ICollection<string>> Removed; public Action<SyncCtx, string> Forget;
    }

    public static class SyncTypes
    {
        static Dictionary<string, object> F(params object[] kv) { var d = new Dictionary<string, object>(); for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1]; return d; }
        static KeyValuePair<string, Dictionary<string, object>> R(string id, Dictionary<string, object> f) { return new KeyValuePair<string, Dictionary<string, object>>(id, f); }
        static object G(IDictionary<string, object> f, string k) { object v; return f != null && f.TryGetValue(k, out v) ? v : null; }
        static SyncType Set(string name, Func<Profile, List<string>> list)
        {
            return new SyncType
            {
                Name = name,
                Extract = c => list(c.P).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim().ToLowerInvariant()).Distinct().Select(x => R(x, F("on", true))),
                Apply = (c, id, f) => { var l = list(c.P); if (!l.Any(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase))) l.Add(id); return true; },
                Delete = (c, id) => list(c.P).RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase))
            };
        }
        static string Norm(string s) { return (s ?? "").Trim().ToLowerInvariant(); }
        public static readonly List<SyncType> All = new List<SyncType>
        {
            Set("vip", p => p.Vips), Set("trusted", p => p.Trusted), Set("imagesender", p => p.ImageSenders), Set("carddismissed", p => p.CardsDismissed), Set("contacthidden", p => p.ContactsHidden),
            new SyncType { Name = "focus",
                Extract = c => c.P.FocusMoves.Select(kv => R(Norm(kv.Key), F("to", kv.Value))),
                Apply = (c, id, f) => { c.P.FocusMoves[id] = SJson.S(G(f, "to")) == "other" ? "other" : "focused"; return true; },
                Delete = (c, id) => c.P.FocusMoves.Remove(id) },
            new SyncType { Name = "category",
                Extract = c => c.P.Categories.Where(x => !string.IsNullOrWhiteSpace(x.Name)).GroupBy(x => Norm(x.Name)).Select(g => R(g.Key, F("name", g.First().Name, "color", g.First().Color, "shortcut", g.First().Shortcut))),
                Apply = (c, id, f) => { var x = c.P.Categories.FirstOrDefault(k => Norm(k.Name) == id); if (x == null) c.P.Categories.Add(x = new CategoryDef()); x.Name = SJson.S(G(f, "name")) ?? id; x.Color = SJson.S(G(f, "color")); x.Shortcut = SJson.S(G(f, "shortcut")); return true; },
                Delete = (c, id) => c.P.Categories.RemoveAll(k => Norm(k.Name) == id) },
            new SyncType { Name = "rule",
                Extract = c => c.P.Rules.Where(r => r.Id != null).Select(r => R(r.Id, F("name", r.Name, "on", r.On, "account", c.Email(r.Account), "from", r.From, "subject", r.Subject, "to", r.To, "listId", r.ListId, "hasAttachment", r.HasAttachment,
                    "moveTo", r.MoveTo, "label", r.Label, "markRead", r.MarkRead, "star", r.Star, "skipInbox", r.SkipInbox, "notify", r.Notify, "delete", r.Delete, "category", r.Category, "runsOn", r.RunsOn, "serverId", r.ServerId, "serverDoes", r.ServerDoes ?? new List<string>(), "serverNote", r.ServerNote))),
                Apply = (c, id, f) =>
                {
                    bool missing; var acc = c.AccountId(SJson.S(G(f, "account")), out missing); if (missing) return false;
                    var r = c.P.Rules.FirstOrDefault(x => x.Id == id); if (r == null) c.P.Rules.Add(r = new Rule { Id = id });
                    r.Name = SJson.S(G(f, "name")); r.On = SJson.B(G(f, "on")); r.Account = acc; r.From = SJson.S(G(f, "from")); r.Subject = SJson.S(G(f, "subject")); r.To = SJson.S(G(f, "to")); r.ListId = SJson.S(G(f, "listId")); r.HasAttachment = SJson.NB(G(f, "hasAttachment"));
                    r.MoveTo = SJson.S(G(f, "moveTo")); r.Label = SJson.S(G(f, "label")); r.MarkRead = SJson.B(G(f, "markRead")); r.Star = SJson.B(G(f, "star")); r.SkipInbox = SJson.B(G(f, "skipInbox")); r.Notify = SJson.B(G(f, "notify")); r.Delete = SJson.B(G(f, "delete"));
                    r.Category = SJson.S(G(f, "category")); r.RunsOn = SJson.S(G(f, "runsOn")); r.ServerId = SJson.S(G(f, "serverId")); r.ServerDoes = SJson.L(G(f, "serverDoes")); r.ServerNote = SJson.S(G(f, "serverNote"));
                    return true;
                },
                Delete = (c, id) => c.P.Rules.RemoveAll(x => x.Id == id),
                Twin = (c, id, f, known) => { var r = c.P.Rules.FirstOrDefault(x => !known.Contains(x.Id) && x.Name == SJson.S(G(f, "name")) && x.From == SJson.S(G(f, "from")) && x.Subject == SJson.S(G(f, "subject")) && x.MoveTo == SJson.S(G(f, "moveTo"))); return r == null ? null : r.Id; },
                Rename = (c, from, to) => { foreach (var r in c.P.Rules.Where(x => x.Id == from)) r.Id = to; } },
            new SyncType { Name = "sweep",
                Extract = c => c.P.Sweeps.Where(s => s.Id != null).Select(s => R(s.Id, F("sender", s.Sender, "name", s.Name, "account", c.Email(s.Account), "kind", s.Kind, "action", s.Action, "folder", s.Folder, "days", s.Days, "on", s.On, "created", s.Created))),
                Apply = (c, id, f) =>
                {
                    bool missing; var acc = c.AccountId(SJson.S(G(f, "account")), out missing); if (missing) return false;
                    var s = c.P.Sweeps.FirstOrDefault(x => x.Id == id); if (s == null) c.P.Sweeps.Add(s = new Sweep { Id = id });
                    s.Sender = SJson.S(G(f, "sender")); s.Name = SJson.S(G(f, "name")); s.Account = acc; s.Kind = SJson.S(G(f, "kind")); s.Action = SJson.S(G(f, "action")); s.Folder = SJson.S(G(f, "folder")); s.Days = SJson.I(G(f, "days")); s.On = SJson.B(G(f, "on")); s.Created = SJson.S(G(f, "created"));
                    return true;
                },
                Delete = (c, id) => c.P.Sweeps.RemoveAll(x => x.Id == id),
                Twin = (c, id, f, known) => { var s = c.P.Sweeps.FirstOrDefault(x => !known.Contains(x.Id) && Norm(x.Sender) == Norm(SJson.S(G(f, "sender"))) && x.Kind == SJson.S(G(f, "kind")) && x.Action == SJson.S(G(f, "action"))); return s == null ? null : s.Id; },
                Rename = (c, from, to) => { foreach (var s in c.P.Sweeps.Where(x => x.Id == from)) s.Id = to; } },
            new SyncType { Name = "quickstep",
                Extract = c => c.P.QuickSteps.Where(q => q.Id != null).Select(q => R(q.Id, F("name", q.Name, "off", q.Off, "actions", (q.Actions ?? new List<QuickAction>()).Select(a => (object)F("kind", a.Kind, "arg", a.Arg)).ToList()))),
                Apply = (c, id, f) =>
                {
                    var q = c.P.QuickSteps.FirstOrDefault(x => x.Id == id); if (q == null) c.P.QuickSteps.Add(q = new QuickStep { Id = id });
                    q.Name = SJson.S(G(f, "name")); q.Off = SJson.B(G(f, "off"));
                    q.Actions = ((G(f, "actions") as object[]) ?? new object[0]).OfType<IDictionary<string, object>>().Select(a => new QuickAction { Kind = SJson.S(G(a, "kind")), Arg = SJson.S(G(a, "arg")) }).ToList();
                    return true;
                },
                Delete = (c, id) => c.P.QuickSteps.RemoveAll(x => x.Id == id),
                Twin = (c, id, f, known) => { var q = c.P.QuickSteps.FirstOrDefault(x => !known.Contains(x.Id) && x.Name == SJson.S(G(f, "name"))); return q == null ? null : q.Id; },
                Rename = (c, from, to) => { foreach (var q in c.P.QuickSteps.Where(x => x.Id == from)) q.Id = to; } },
            new SyncType { Name = "search",
                Extract = c => c.P.Searches.Where(s => s.Id != null).Select(s => R(s.Id, F("name", s.Name, "query", s.Query))),
                Apply = (c, id, f) => { var s = c.P.Searches.FirstOrDefault(x => x.Id == id); if (s == null) c.P.Searches.Add(s = new SavedSearch { Id = id }); s.Name = SJson.S(G(f, "name")); s.Query = SJson.S(G(f, "query")); return true; },
                Delete = (c, id) => c.P.Searches.RemoveAll(x => x.Id == id),
                Twin = (c, id, f, known) => { var s = c.P.Searches.FirstOrDefault(x => !known.Contains(x.Id) && x.Query == SJson.S(G(f, "query"))); return s == null ? null : s.Id; },
                Rename = (c, from, to) => { foreach (var s in c.P.Searches.Where(x => x.Id == from)) s.Id = to; } },
            new SyncType { Name = "signature",
                Extract = c => c.P.Signatures.Where(s => s.Id != null && c.Email(s.Account) != null).Select(s => R(s.Id, F("account", c.Email(s.Account), "name", s.Name, "text", s.Text, "html", s.Html, "images", (s.Images ?? new List<string[]>()).Select(i => (object)i.ToList()).ToList()))),
                Apply = (c, id, f) =>
                {
                    bool missing; var acc = c.AccountId(SJson.S(G(f, "account")), out missing); if (missing || acc == null) return false;
                    var s = c.P.Signatures.FirstOrDefault(x => x.Id == id); if (s == null) c.P.Signatures.Add(s = new SigDef { Id = id });
                    s.Account = acc; s.Name = SJson.S(G(f, "name")); s.Text = SJson.S(G(f, "text")); s.Html = SJson.S(G(f, "html")); s.Images = SJson.LL(G(f, "images"));
                    return true;
                },
                Delete = (c, id) => { c.P.Signatures.RemoveAll(x => x.Id == id); foreach (var a in c.P.Accounts) { if (a.SigNew == id) a.SigNew = null; if (a.SigReply == id) a.SigReply = null; } },
                Twin = (c, id, f, known) => { bool m; var acc = c.AccountId(SJson.S(G(f, "account")), out m); var s = c.P.Signatures.FirstOrDefault(x => !known.Contains(x.Id) && x.Account == acc && x.Name == SJson.S(G(f, "name")) && (x.Text ?? "") == (SJson.S(G(f, "text")) ?? "")); return s == null ? null : s.Id; },
                Rename = (c, from, to) => { foreach (var s in c.P.Signatures.Where(x => x.Id == from)) s.Id = to; foreach (var a in c.P.Accounts) { if (a.SigNew == from) a.SigNew = to; if (a.SigReply == from) a.SigReply = to; } } },
            new SyncType { Name = "sigdefault",
                Extract = c => c.P.Accounts.Where(a => !string.IsNullOrEmpty(a.Email)).Select(a => R(a.Email.ToLowerInvariant(), F("new", a.SigNew, "reply", a.SigReply))),
                Apply = (c, id, f) => { var a = c.P.Accounts.FirstOrDefault(x => string.Equals(x.Email, id, StringComparison.OrdinalIgnoreCase)); if (a == null) return false; a.SigNew = SJson.S(G(f, "new")); a.SigReply = SJson.S(G(f, "reply")); return true; },
                Delete = (c, id) => { } },
            new SyncType { Name = "template",
                Extract = c => c.P.Templates.Where(t => t.Id != null).Select(t => R(t.Id, F("name", t.Name, "subject", t.Subject, "body", t.Body))),
                Apply = (c, id, f) => { var t = c.P.Templates.FirstOrDefault(x => x.Id == id); if (t == null) c.P.Templates.Add(t = new Template { Id = id }); t.Name = SJson.S(G(f, "name")); t.Subject = SJson.S(G(f, "subject")); t.Body = SJson.S(G(f, "body")); return true; },
                Delete = (c, id) => c.P.Templates.RemoveAll(x => x.Id == id),
                Twin = (c, id, f, known) => { var t = c.P.Templates.FirstOrDefault(x => !known.Contains(x.Id) && x.Name == SJson.S(G(f, "name")) && (x.Body ?? "") == (SJson.S(G(f, "body")) ?? "")); return t == null ? null : t.Id; },
                Rename = (c, from, to) => { foreach (var t in c.P.Templates.Where(x => x.Id == from)) t.Id = to; } },
            new SyncType { Name = "contact",   // learned and hand-made contacts only - ones from a synced address book come from the server
                Extract = c => c.P.Contacts.Where(x => (x.Links == null || x.Links.Count == 0) && !string.IsNullOrEmpty(x.Email)).GroupBy(x => x.Email.ToLowerInvariant()).Select(g => { var x = g.First();
                    return R(g.Key, F("name", x.Name, "emails", x.Emails ?? new List<string>(), "favourite", x.Favourite, "note", x.Note, "edited", x.Edited, "phone", x.Phone, "company", x.Company, "birthday", x.Birthday, "added", x.Added)); }),
                Apply = (c, id, f) =>
                {
                    var emails = SJson.L(G(f, "emails")).Select(Norm).Where(e => e.Length > 0).ToList(); if (!emails.Contains(id)) emails.Insert(0, id);
                    var x = c.P.Contacts.FirstOrDefault(k => k.Emails != null && k.Emails.Count > 0 && string.Equals(k.Emails[0], id, StringComparison.OrdinalIgnoreCase)) ?? c.P.Contacts.FirstOrDefault(k => k.Emails != null && k.Emails.Any(e => string.Equals(e, id, StringComparison.OrdinalIgnoreCase)));
                    if (x != null && x.Links != null && x.Links.Count > 0) return false;   // a synced address book has it: the server is in charge
                    if (x == null) c.P.Contacts.Add(x = new Contact { Id = Templates.New(), Links = new List<ContactLink>() });
                    x.Name = SJson.S(G(f, "name")); x.Emails = emails; x.Favourite = SJson.B(G(f, "favourite")); x.Note = SJson.S(G(f, "note")); x.Edited = SJson.B(G(f, "edited"));
                    x.Phone = SJson.S(G(f, "phone")); x.Company = SJson.S(G(f, "company")); x.Birthday = SJson.S(G(f, "birthday")); x.Added = SJson.S(G(f, "added"));
                    return true;
                },
                Delete = (c, id) => c.P.Contacts.RemoveAll(k => (k.Links == null || k.Links.Count == 0) && k.Emails != null && k.Emails.Count > 0 && string.Equals(k.Emails[0], id, StringComparison.OrdinalIgnoreCase)) },
            new SyncType { Name = "group",
                Extract = c => c.P.Groups.Where(g => g.Id != null).Select(g => R(g.Id, F("name", g.Name, "members", g.Members ?? new List<string>()))),
                Apply = (c, id, f) => { var g = c.P.Groups.FirstOrDefault(x => x.Id == id); if (g == null) c.P.Groups.Add(g = new ContactGroup { Id = id }); g.Name = SJson.S(G(f, "name")); g.Members = SJson.L(G(f, "members")); return true; },
                Delete = (c, id) => c.P.Groups.RemoveAll(x => x.Id == id),
                Twin = (c, id, f, known) => { var g = c.P.Groups.FirstOrDefault(x => !known.Contains(x.Id) && x.Name == SJson.S(G(f, "name"))); return g == null ? null : g.Id; },
                Rename = (c, from, to) => { foreach (var g in c.P.Groups.Where(x => x.Id == from)) g.Id = to; } },
            new SyncType { Name = "snooze",   // id = account address|Message-ID: the same mail on every device
                Extract = c => c.P.Snoozed.Where(s => !string.IsNullOrEmpty(s.MessageId) && c.Email(s.Account) != null).Select(s => R(c.Email(s.Account) + "|" + s.MessageId, F("until", s.Until, "subject", s.Subject))),
                Apply = (c, id, f) =>
                {
                    var k = id.Split(new[] { '|' }, 2); if (k.Length < 2) return false; bool missing; var acc = c.AccountId(k[0], out missing); if (acc == null) return false;
                    var item = c.Store == null ? null : c.Store.Items(acc).FirstOrDefault(i => i.MessageId == k[1]); if (item == null) return false;   // not on this PC yet: tried again later
                    var s = c.P.Snoozed.FirstOrDefault(x => x.Account == acc && x.MessageId == k[1]); if (s == null) c.P.Snoozed.Add(s = new Snooze { Account = acc, MessageId = k[1] });
                    s.Key = item.Key; s.Until = SJson.S(G(f, "until")); s.Subject = SJson.S(G(f, "subject")); return true;
                },
                Delete = (c, id) => { var k = id.Split(new[] { '|' }, 2); if (k.Length < 2) return; bool m; var acc = c.AccountId(k[0], out m); c.P.Snoozed.RemoveAll(x => x.Account == acc && x.MessageId == k[1]); } },
            new SyncType { Name = "followup",
                Extract = c => c.P.FollowUps.Where(x => x.Id != null && c.Email(x.Account) != null).Select(x => R(x.Id, F("kind", x.Kind, "account", c.Email(x.Account), "messageId", x.MessageId, "refs", x.Refs ?? new List<string>(), "subject", x.Subject, "to", x.To, "sent", x.Sent, "due", x.Due, "fired", x.Fired))),
                Apply = (c, id, f) =>
                {
                    bool missing; var acc = c.AccountId(SJson.S(G(f, "account")), out missing); if (acc == null) return false;
                    var x = c.P.FollowUps.FirstOrDefault(k => k.Id == id); if (x == null) c.P.FollowUps.Add(x = new FollowUp { Id = id });
                    x.Kind = SJson.S(G(f, "kind")); x.Account = acc; x.MessageId = SJson.S(G(f, "messageId")); x.Refs = SJson.L(G(f, "refs")); x.Subject = SJson.S(G(f, "subject")); x.To = SJson.S(G(f, "to")); x.Sent = SJson.S(G(f, "sent")); x.Due = SJson.S(G(f, "due")); x.Fired = SJson.S(G(f, "fired"));
                    return true;
                },
                Delete = (c, id) => c.P.FollowUps.RemoveAll(k => k.Id == id) },
            new SyncType { Name = "ignored",
                Extract = c => c.P.Ignored.Where(m => m.Thread != null && c.Email(m.Account) != null).Select(m => R(c.Email(m.Account) + "|" + m.Thread, F("ids", m.Ids ?? new List<string>(), "subject", m.Subject, "when", m.When))),
                Apply = (c, id, f) =>
                {
                    var k = id.Split(new[] { '|' }, 2); if (k.Length < 2) return false; bool missing; var acc = c.AccountId(k[0], out missing); if (acc == null) return false;
                    var m = c.P.Ignored.FirstOrDefault(x => x.Account == acc && x.Thread == k[1]); if (m == null) c.P.Ignored.Add(m = new ConvMark { Account = acc, Thread = k[1] });
                    m.Ids = SJson.L(G(f, "ids")); m.Subject = SJson.S(G(f, "subject")); m.When = SJson.S(G(f, "when")); return true;
                },
                Delete = (c, id) => { var k = id.Split(new[] { '|' }, 2); if (k.Length < 2) return; bool m; var acc = c.AccountId(k[0], out m); c.P.Ignored.RemoveAll(x => x.Account == acc && x.Thread == k[1]); } },
            Blocking.SyncType(),   // 2.1: blocked senders (Block210.cs) - a new type, older versions skip it
            MaskedSync.SyncType(),   // 2.1.1: masked addresses (MaskedSync211.cs) - a new type, older versions skip it
            PgpKeySync.SyncType(),   // 2.3: other people's PGP public keys (PgpSync230.cs) - a new type, older versions skip it
            new SyncType { Name = "look", Enabled = c => c.S != null && c.S.SyncLook,
                Extract = c => new[] { R("settings", F("look", c.S.Look, "accent", c.S.UseHallowAccent, "density", c.S.Density, "readingPane", c.S.ReadingPane, "conversations", c.S.Conversations, "textSize", c.S.TextSize)) },
                Apply = (c, id, f) =>
                {
                    if (id != "settings") return false; var l = SJson.S(G(f, "look")); c.S.Look = l == "light" || l == "dark" ? l : "hallow"; c.S.UseHallowAccent = SJson.B(G(f, "accent"));
                    c.S.Density = SJson.S(G(f, "density")) == "compact" ? "compact" : "comfortable"; var rp = SJson.S(G(f, "readingPane")); c.S.ReadingPane = rp == "bottom" || rp == "off" ? rp : "right";
                    c.S.Conversations = SJson.B(G(f, "conversations")); var ts = SJson.I(G(f, "textSize")); c.S.TextSize = ts <= 0 ? 100 : Math.Max(90, Math.Min(150, ts)); return true;
                },
                Delete = (c, id) => { } },
        };
        public static SyncType Find(string name) { return All.FirstOrDefault(t => t.Name == name); }
    }

    // ---------------- one sync run against the folder
    public class SyncEngine
    {
        public const string Del = "_del", DeviceType = "device";
        public readonly SyncState St; public readonly string Folder; readonly byte[] seed, key;
        public SyncCtx Ctx; public string Platform = "windows";
        public Func<byte[]> NewNonce = () => { var n = new byte[Gcm.NonceBytes]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(n); return n; };
        public int CompactAfter = 40;   // own change files before they're folded into a snapshot
        public int Merged, Written, Applied; public List<string> Notes = new List<string>();
        public SyncEngine(SyncState st, byte[] seed, SyncCtx ctx) { St = st; Folder = st.Folder; this.seed = seed; key = SyncFormat.Key(seed); Ctx = ctx; }

        static string K(string t, string i, string f) { return t + "\n" + i + "\n" + f; }
        Dictionary<string, SyncField> index;
        Dictionary<string, SyncField> Index() { if (index == null) { index = new Dictionary<string, SyncField>(StringComparer.Ordinal); foreach (var f in St.Fields) index[K(f.T, f.I, f.F)] = f; } return index; }
        bool Live(string t, string i) { SyncField d; return !Index().TryGetValue(K(t, i, Del), out d) || d.V != "true"; }
        bool Known(string t, string i) { return St.Fields.Any(f => f.T == t && f.I == i); }

        // a record merged in: newer clock wins (true = it changed something)
        public bool Merge(SyncRecord r)
        {
            Hlc.Seen(St, r.Hlc);
            SyncField f; var k = K(r.Type, r.Id, r.Field);
            if (Index().TryGetValue(k, out f)) { if (Hlc.Compare(r.Hlc, f.H) <= 0) return false; f.V = r.Value; f.H = r.Hlc; return true; }
            f = new SyncField { T = r.Type, I = r.Id, F = r.Field, V = r.Value, H = r.Hlc }; St.Fields.Add(f); Index()[k] = f; return true;
        }
        SyncRecord Set(string t, string i, string f, string v) { var r = new SyncRecord { Type = t, Id = i, Field = f, Value = v, Hlc = Hlc.Next(St) }; Merge(r); return r; }

        // what this device has now that the shared state doesn't (or has differently)
        public List<SyncRecord> LocalChanges(bool joining, ICollection<string> only = null, ICollection<string> skip = null)
        {
            var outRecs = new List<SyncRecord>(); var seen = new HashSet<string>(StringComparer.Ordinal);
            lock (Ctx.P)
                foreach (var type in SyncTypes.All)
                {
                    if (!type.Enabled(Ctx) || only != null && !only.Contains(type.Name) || skip != null && skip.Contains(type.Name)) continue;
                    foreach (var rec in type.Extract(Ctx).GroupBy(x => x.Key).Select(g => g.First()))
                    {
                        seen.Add(type.Name + "\n" + rec.Key);
                        bool known = Known(type.Name, rec.Key);
                        if (joining && known) continue;   // joining: what the folder already had wins over this device's copy
                        if (known && !Live(type.Name, rec.Key)) outRecs.Add(Set(type.Name, rec.Key, Del, "false"));
                        foreach (var kv in rec.Value)
                        {
                            var v = SJson.Val(kv.Value); SyncField f;
                            if (!Index().TryGetValue(K(type.Name, rec.Key, kv.Key), out f) || f.V != v) outRecs.Add(Set(type.Name, rec.Key, kv.Key, v));
                        }
                    }
                    // 2.3: a type that deletes only what you removed (PGP public keys): a tombstone for each of those, nothing for the rest
                    if (type.Removed != null)
                    {
                        foreach (var id in type.Removed(Ctx).ToList())
                        {
                            if (!seen.Contains(type.Name + "\n" + id) && Known(type.Name, id) && Live(type.Name, id)) outRecs.Add(Set(type.Name, id, Del, "true"));
                            if (type.Forget != null) type.Forget(Ctx, id);
                        }
                        continue;
                    }
                    // gone here: a tombstone (unless it never reached this device - parked - or the type is off here)
                    foreach (var id in St.Fields.Where(f => f.T == type.Name).Select(f => f.I).Distinct().ToList())
                        if (!seen.Contains(type.Name + "\n" + id) && Live(type.Name, id) && !St.Parked.Contains(type.Name + "\n" + id)) outRecs.Add(Set(type.Name, id, Del, "true"));
                }
            return outRecs;
        }
        // the shared state into the profile, for the records that changed (and the parked ones, which may fit now)
        public void ApplyToLocal(HashSet<string> changed)
        {
            var todo = new HashSet<string>(changed, StringComparer.Ordinal); foreach (var p in St.Parked) todo.Add(p);
            lock (Ctx.P)
            {
                var knownIds = new Dictionary<string, HashSet<string>>();
                foreach (var tk in todo.OrderBy(x => x))
                {
                    var parts = tk.Split(new[] { '\n' }, 2); var type = SyncTypes.Find(parts[0]); if (type == null || parts.Length < 2) continue; var id = parts[1];
                    if (!type.Enabled(Ctx)) { if (!St.Parked.Contains(tk)) St.Parked.Add(tk); continue; }
                    if (!Live(type.Name, id)) { try { type.Delete(Ctx, id); } catch { } St.Parked.Remove(tk); Applied++; continue; }
                    var fields = St.Fields.Where(f => f.T == type.Name && f.I == id && f.F != Del).ToDictionary(f => f.F, f => SJson.Parse(f.V));
                    if (type.Twin != null && type.Rename != null)
                    {
                        HashSet<string> known; if (!knownIds.TryGetValue(type.Name, out known)) knownIds[type.Name] = known = new HashSet<string>(St.Fields.Where(f => f.T == type.Name).Select(f => f.I));
                        var twin = type.Twin(Ctx, id, fields, known); if (twin != null && twin != id) type.Rename(Ctx, twin, id);
                    }
                    bool ok; try { ok = type.Apply(Ctx, id, fields); } catch { ok = false; }
                    if (ok) { St.Parked.Remove(tk); Applied++; } else if (!St.Parked.Contains(tk)) St.Parked.Add(tk);
                }
            }
        }

        // ---- files
        string Dir(string kind) { return Path.Combine(Folder, kind == "snapshot" ? "snapshots" : "changes"); }
        string FileName(string kind, long seq) { return St.DeviceId + "-e" + St.Epoch + "-" + seq.ToString("D8", CultureInfo.InvariantCulture) + ".json"; }
        static string Sha(byte[] b) { using (var h = SHA256.Create()) return SyncFormat.Hex(h.ComputeHash(b)).Substring(0, 16); }
        public string WriteFile(string kind, IEnumerable<SyncRecord> recs)
        {
            var list = recs.ToList(); var seq = ++St.Seq;
            var text = SyncFormat.Seal(key, kind, St.SyncId, St.Epoch, St.DeviceId, seq, SyncFormat.RecordsJson(list), NewNonce());
            var d = Dir(kind); Directory.CreateDirectory(d); var path = Path.Combine(d, FileName(kind, seq)); var bytes = Encoding.UTF8.GetBytes(text);
            File.WriteAllBytes(path + ".tmp", bytes); if (File.Exists(path)) File.Delete(path); File.Move(path + ".tmp", path);
            St.Applied.Add(kind + "|" + St.DeviceId + "|" + St.Epoch + "|" + seq + "|" + Sha(bytes)); Written += list.Count; St.Sent += list.Count;
            return path;
        }
        public List<SyncRecord> Everything() { return St.Fields.Select(f => new SyncRecord { Type = f.T, Id = f.I, Field = f.F, Value = f.V, Hlc = f.H }).ToList(); }
        HashSet<string> RemovedDevices() { return new HashSet<string>(St.Fields.Where(f => f.T == DeviceType && f.F == "removed" && f.V == "true").Select(f => f.I)); }

        // read every file not taken in yet; returns the records that changed something
        public HashSet<string> ReadAll()
        {
            var changed = new HashSet<string>(StringComparer.Ordinal); int waiting = 0; var present = new HashSet<string>(); var removed = RemovedDevices();
            foreach (var kind in new[] { "snapshot", "changes" })
            {
                var d = Dir(kind); if (!Directory.Exists(d)) continue;
                foreach (var path in Directory.GetFiles(d, "*.json").OrderBy(x => x, StringComparer.Ordinal))
                {
                    byte[] bytes; try { bytes = File.ReadAllBytes(path); } catch { waiting++; continue; }   // locked or still arriving
                    var o = SyncFormat.Open(Encoding.UTF8.GetString(bytes), key, St.SyncId, St.Epoch);
                    if (o.Error == "other-key" || o.Error == "other-sync") continue;   // an older key's file
                    if (o.Error != null) { waiting++; continue; }   // half-synced or damaged: next time
                    var id = o.Kind + "|" + o.Device + "|" + o.Epoch + "|" + o.Seq + "|" + Sha(bytes); present.Add(id);
                    if (St.Applied.Contains(id)) continue;
                    if (removed.Contains(o.Device) && o.Device != St.DeviceId) { St.Applied.Add(id); continue; }   // a removed device's later files are ignored
                    foreach (var r in o.Records) if (Merge(r)) { changed.Add(r.Type + "\n" + r.Id); Merged++; St.Received++; }
                    St.Applied.Add(id);
                }
            }
            St.Applied.RemoveAll(a => !present.Contains(a));   // files that were compacted away
            St.Waiting = waiting;
            return changed;
        }
        // own change files folded into one snapshot; older own files go
        public bool Compact(bool force = false)
        {
            var d = Dir("changes"); if (!Directory.Exists(d)) return false;
            var mine = Directory.GetFiles(d, St.DeviceId + "-e" + St.Epoch + "-*.json"); if (!force && mine.Length < CompactAfter) return false;
            var cutoff = Hlc.Format(Hlc.NowMs() - (long)TimeSpan.FromDays(180).TotalMilliseconds, 0, "");
            var dead = new HashSet<string>(St.Fields.Where(f => f.F == Del && f.V == "true" && Hlc.Compare(f.H, cutoff) < 0).Select(f => f.T + "\n" + f.I));
            if (dead.Count > 0) { St.Fields.RemoveAll(f => dead.Contains(f.T + "\n" + f.I)); index = null; }   // tombstones older than 180 days
            var snap = WriteFile("snapshot", Everything());
            foreach (var f in mine) try { File.Delete(f); } catch { }
            var sd = Dir("snapshot"); foreach (var f in Directory.GetFiles(sd, St.DeviceId + "-*.json")) if (!string.Equals(f, snap, StringComparison.OrdinalIgnoreCase)) try { File.Delete(f); } catch { }
            return true;
        }
        void DeviceRecord()
        {
            var me = St.DeviceId; var recs = new List<SyncRecord>();
            Action<string, object> put = (f, v) => { var val = SJson.Val(v); SyncField x; if (!Index().TryGetValue(K(DeviceType, me, f), out x) || x.V != val) recs.Add(Set(DeviceType, me, f, val)); };
            put("name", St.DeviceName); put("platform", Platform); put("app", Program.Version);
            var today = Hlc.NowMs() / 86400000L * 86400000L; SyncField seenF; long last = 0;
            if (!Index().TryGetValue(K(DeviceType, me, "seen"), out seenF) || !long.TryParse(seenF.V, out last) || last < today) recs.Add(Set(DeviceType, me, "seen", today.ToString(CultureInfo.InvariantCulture)));
            pendingDevice = recs;
        }
        List<SyncRecord> pendingDevice = new List<SyncRecord>();

        // one full run: manifest check, read, local changes, write, apply, compact
        public string Run()
        {
            if (!Directory.Exists(Folder)) return "The sync folder isn't there any more: " + Folder;
            var man = SyncFormat.ReadManifest(Folder);
            if (man == null) return "The sync folder has no Hallow Email Sync in it (hallow-email-sync.json is missing).";
            if (man.KeyCheck != SyncFormat.KeyCheck(seed) || man.Epoch != St.Epoch)
            {
                if (man.Epoch > St.Epoch || man.KeyCheck != SyncFormat.KeyCheck(seed)) { St.NeedsPhrase = true; return "The sync key was changed on another device - type its new 12 words here to carry on."; }
            }
            St.NeedsPhrase = false;
            bool joining = !St.Joined; HashSet<string> changed;
            if (joining)
            {
                // joining: the folder's data first, so this device's older copies of the same things don't win; then what only this device has
                changed = ReadAll();
                if (RemovedDevices().Contains(St.DeviceId)) { St.Removed = true; St.On = false; return "This PC was removed from Hallow Email Sync on another device."; }
                ApplyToLocal(changed);
                DeviceRecord(); var mine = LocalChanges(true); mine.InsertRange(0, pendingDevice);
                if (mine.Count > 0) WriteFile("changes", mine);
            }
            else
            {
                // this device's changes since the last run (against the state as it was), then everyone else's - the newest of each field wins;
                // a type switched on here since the last run (the look) joins like a new device: what the others share comes first
                var newly = St.TypesOn == null ? new List<string>() : EnabledTypes().Where(t => !St.TypesOn.Contains(t)).ToList();
                DeviceRecord(); var mine = LocalChanges(false, null, newly); mine.InsertRange(0, pendingDevice);
                if (mine.Count > 0) WriteFile("changes", mine);
                changed = ReadAll();
                if (RemovedDevices().Contains(St.DeviceId)) { St.Removed = true; St.On = false; return "This PC was removed from Hallow Email Sync on another device."; }
                // 2.1.1: a type new here may already be in the shared state (an older version kept it without knowing it): that comes first
                // too, or the late join below would take this device's empty list for deletions
                if (newly.Count > 0) foreach (var f in St.Fields) if (newly.Contains(f.T)) changed.Add(f.T + "\n" + f.I);
                ApplyToLocal(changed);
                if (newly.Count > 0) { var late = LocalChanges(true, newly); if (late.Count > 0) WriteFile("changes", late); }
            }
            Requests();
            St.Joined = true; St.TypesOn = EnabledTypes();
            Compact();
            St.LastSync = DateTime.Now.ToString("s"); St.LastError = null;
            return null;
        }

        // 2.1.1: the phone's requests for masked addresses (turn off / on / delete) are carried out here on Cloudflare by a PC that has the
        // domain (MaskedSync211.cs), and what changed goes out in the same run, so the phone stops showing "Waiting for your PC"
        void Requests()
        {
            int n; try { n = MaskedSync.ApplyRequests(Ctx); } catch (Exception e) { n = 0; MaskedSync.Log(Ctx, "masked-address requests: " + e.Message); }
            if (n <= 0) return;
            Applied += n;
            var done = LocalChanges(false, new[] { MaskedSync.Type }); if (done.Count > 0) WriteFile("changes", done);
        }
        List<string> EnabledTypes() { return SyncTypes.All.Where(t => t.Enabled(Ctx)).Select(t => t.Name).ToList(); }
        // files of this device under an older key (after a rotation, or new words typed here)
        public void DropOldEpochs()
        {
            foreach (var sub in new[] { "changes", "snapshots" }) { var d = Path.Combine(Folder, sub); if (Directory.Exists(d)) foreach (var f in Directory.GetFiles(d, St.DeviceId + "-e*.json")) if (!Path.GetFileName(f).StartsWith(St.DeviceId + "-e" + St.Epoch + "-")) try { File.Delete(f); } catch { } }
        }

        // ---- setting up, joining, rotating
        public static string NewDeviceId() { var b = new byte[5]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return "d" + SyncFormat.Hex(b); }
        public static byte[] NewSeed() { var b = new byte[16]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return b; }
        public static string Create(string folder, byte[] seed, int epoch)
        {
            Directory.CreateDirectory(folder); Directory.CreateDirectory(Path.Combine(folder, "changes")); Directory.CreateDirectory(Path.Combine(folder, "snapshots"));
            var path = Path.Combine(folder, SyncFormat.Manifest);
            File.WriteAllText(path + ".tmp", SyncFormat.ManifestJson(SyncFormat.SyncId(seed), epoch, SyncFormat.KeyCheck(seed), DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path); File.Move(path + ".tmp", path);
            return path;
        }
        // a new key: everything this device knows goes into a snapshot under it; devices with the old words are asked for the new ones
        public byte[] Rotate()
        {
            var nseed = NewSeed(); St.Epoch++; St.SyncId = SyncFormat.SyncId(nseed);
            Create(Folder, nseed, St.Epoch);
            var e2 = new SyncEngine(St, nseed, Ctx) { NewNonce = NewNonce };
            e2.WriteFile("snapshot", Everything());
            DropOldEpochs();
            St.Applied.Clear();
            return nseed;
        }
        public void RemoveDevice(string id) { var r = new List<SyncRecord> { Set(DeviceType, id, "removed", "true") }; WriteFile("changes", r); }
        public class Device { public string Id, Name, Platform, App; public DateTime? Seen; public bool Removed, Me; }
        public List<Device> Devices()
        {
            return St.Fields.Where(f => f.T == DeviceType).GroupBy(f => f.I).Select(g =>
            {
                Func<string, string> v = n => { var x = g.FirstOrDefault(f => f.F == n); return x == null ? null : SJson.S(SJson.Parse(x.V)); };
                long ms; var seen = long.TryParse(v("seen"), out ms) ? (DateTime?)new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms).ToLocalTime() : null;
                return new Device { Id = g.Key, Name = v("name"), Platform = v("platform"), App = v("app"), Seen = seen, Removed = v("removed") == "True" || g.Any(f => f.F == "removed" && f.V == "true"), Me = g.Key == St.DeviceId };
            }).OrderByDescending(d => d.Me).ThenBy(d => d.Name).ToList();
        }
    }
}
