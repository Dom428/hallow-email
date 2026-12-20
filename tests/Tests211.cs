// Hallow Email 2.1.1 tests: the "masked" sync record and its contract vectors (5.2: the PC's record and the phone's request), what it
// carries (never the token, zone or rule id), learned addresses ("from your other PC"), the phone's Turn off / Turn on / Delete requests
// carried out by the PC with the domain (a stand-in Cloudflare - never the real one), refused for addresses it doesn't know, a 2.1 reader
// ignoring the type, the page, and start-up with 2.1 data (profile, settings and sync state).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;

namespace HallowEmail.Tests
{
    public static partial class Run
    {
        static void Tests211()
        {
            var keepSnap = Snap.On;
            foreach (var t in new Action[] { ContractTests211, RecordTests211, FlowTests211, UiTests211, StartupTests211 })
            {
                if (Only.Count > 0 && !Only.Contains(t.Method.Name)) continue;
                try { t(); } catch (Exception e) { Ok(false, "2.1.1 " + t.Method.Name + " threw " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace); }
                finally { Snap.On = keepSnap; Secrets.Set("cf", null); Cloudflare.ApiOverride = null; MaskedSync.Forget(); }
            }
        }

        // ---------------- the contract's vectors (EMAIL-SYNC-CONTRACT.md 5.2), also recomputed independently with Node's crypto
        const string V211_Addr = "shop.1a2b3c4d@mydomain.example";
        const string V211_Plain = "{\"records\":[{\"type\":\"masked\",\"id\":\"shop.1a2b3c4d@mydomain.example\",\"field\":\"site\",\"value\":\"shop.example\",\"hlc\":\"1767225600000-0000-d0123456789\"},{\"type\":\"masked\",\"id\":\"shop.1a2b3c4d@mydomain.example\",\"field\":\"by\",\"value\":\"keys\",\"hlc\":\"1767225600000-0001-d0123456789\"},{\"type\":\"masked\",\"id\":\"shop.1a2b3c4d@mydomain.example\",\"field\":\"on\",\"value\":true,\"hlc\":\"1767225600000-0002-d0123456789\"},{\"type\":\"masked\",\"id\":\"shop.1a2b3c4d@mydomain.example\",\"field\":\"to\",\"value\":\"alex@example.test\",\"hlc\":\"1767225600000-0003-d0123456789\"},{\"type\":\"masked\",\"id\":\"shop.1a2b3c4d@mydomain.example\",\"field\":\"created\",\"value\":\"2026-12-01T10:00:00\",\"hlc\":\"1767225600000-0004-d0123456789\"},{\"type\":\"masked\",\"id\":\"shop.1a2b3c4d@mydomain.example\",\"field\":\"want\",\"value\":null,\"hlc\":\"1767225600000-0005-d0123456789\"}]}";
        const string V211_Envelope = "{\"format\":\"hallow-email-sync\",\"v\":1,\"kind\":\"changes\",\"sync\":\"01a6eed3ebd0ae0a\",\"epoch\":1,\"device\":\"d0123456789\",\"seq\":3,\"nonce\":\"oKGio6Slpqeoqaqr\",\"data\":\"5uKWC0s7QMU7aMkRwIm4T6UlYiY5XYsPm5ohJMEGjR0qMHtQ5FLOZslcqLAJGQo8GabucqnYjane9gx4tPSzvDyUUaN2D403qN6gjKnAWWEonwSjn5AD44LTwcfT2ReVgtdj9Q2m6txfXLftvKDD03oV5mfs9C54gcy8rdrBRzbHCbIH7nMnYhbh5qx7wp/g03EHvLdPphLeYnlN2Bpyv4Hfjww6oM8fpiacjd23nEeyz8MNjwWthzAu4o/pGC6fuKCcncVhjU64Nf68SKW6LRzun94Erto0J4rb62Zf/5Fery2sTtjW4OuMLYjHUvgtgYhhxtf4XIpMeRQ1kbubeUePU7qj4exziLjKbqwEiEFsbOo1a7/of9t6M/CDCA8tTgFgDHKQTVg2mAlxgFjZj6f+lyH6VlRpaKCXsVGZJY0QRTYAGg+CFX/cRfkj5jzIL9gGD6otHkP6k8w/CwTjgR2rzDeqO+rA4d6GqrJxyTEv2hLNZsAyKBxBQpYaFCMGjzKzdGRTXkEG3Lt+VbhuMnaaRn3Rd8J2qq2zpJ9MCmw0xq5hTYO4oncYC+enGtPXH/9AAINhbifXIwSauVeP8lSS58qNsbM31NtSpSp3tFfFpAPiKepYoCNo45mHNl9v50qy70VVPqZIqjxr9We3GySbo6ARRW2FdS85O1/2ysddu3Qd4gbRs9qePah+de0WXYQrnCsTdGUyX44OqaJo3dGMsWMru8MZyoA5RNf7K7vZC78K/gDlTWGdXl+sNto23v0ztBoal90QIkzOByDdy6BXK83L3pNHKQt82iz42aZ8y3DxNc0X0EvbMFMkHXIqKVM4blDDdhzY6m3uURaDNqyFJvF6oZhXmejb2AtJ+2/uHO+kBIOA688yeEqK5FYpJ6HqK5Q8GYY4eUSoy37vMsBYoW6cbSBQeVA9uvgBsQU7H8zUEuCIiBuhbJTR+LAHEMJSRpmggp7ieASdAuPBUg02drgWfd1zMiomxF43ntkCzXKBpfWJoex/wsAe9IB9eo/wYnVXngbOYjWzGFQcQeRo92PA2QKlG/DP+Z/JMsf8DBMxFFMSBg==\"}";
        const string V211_ReqPlain = "{\"records\":[{\"type\":\"masked\",\"id\":\"shop.1a2b3c4d@mydomain.example\",\"field\":\"want\",\"value\":\"off\",\"hlc\":\"1767225660000-0000-dabcdef0123\"}]}";
        const string V211_ReqEnvelope = "{\"format\":\"hallow-email-sync\",\"v\":1,\"kind\":\"changes\",\"sync\":\"01a6eed3ebd0ae0a\",\"epoch\":1,\"device\":\"dabcdef0123\",\"seq\":1,\"nonce\":\"oKGio6Slpqeoqaqr\",\"data\":\"5uKWC0s7QMU7aMkRwIm4T6UlYiY5XYsPm5ohJMEGjR0qMHtQ5FLOZslcqLAJGQo8GabucqnYjane9gx4tPSzvDyUUaN2D403qN6gjK3IQ3AonwSjn5AD44LTwdvd0EWXxcdu+1/wrc9ESOiz7bfPx3sS4GDz9it+gdHo/IiPE2ORCa5R7WBoDF9Pbn1+1kgnwEHqxfi5m3f+\"}";
        static Profile Pc211(bool setUp)
        {
            var p = new Profile(); p.Fix(); p.Accounts.Add(new Account { Id = "a1", Email = "alex@example.test", Name = "Alex", SendAs = new List<string>(), Off = true });
            if (setUp) { p.CfZone = "mydomain.example"; p.CfZoneId = "zone123"; p.CfForwardTo = "alex@example.test"; }
            return p;
        }
        static void ContractTests211()
        {
            var seed = H(V_Seed); var key = SyncFormat.Key(seed); var sid = SyncFormat.SyncId(seed);
            // the PC's record, built from a masked address the way the app does it
            var p = Pc211(true); p.MaskedAddresses.Add(new Masked { Address = V211_Addr, RuleId = "rule-secret-id", Site = "shop.example", Source = "keys", Created = "2026-12-01T10:00:00" });
            var rec = SyncTypes.Find("masked").Extract(new SyncCtx { P = p }).Single();
            var list = rec.Value.Select((kv, i) => new SyncRecord { Type = "masked", Id = rec.Key, Field = kv.Key, Value = SJson.Val(kv.Value), Hlc = Hlc.Format(1767225600000, i, "d0123456789") }).ToList();
            var plain = SyncFormat.RecordsJson(list); var env = SyncFormat.Seal(key, "changes", sid, 1, "d0123456789", 3, plain, H(V_Nonce));
            Console.WriteLine("vector211 plain " + plain); Console.WriteLine("vector211 envelope " + env);
            Eq(V211_Plain, plain, "2.1.1 contract: the masked record JSON, byte for byte (fields site, by, on, to, created, want - in that order)");
            Eq(V211_Envelope, env, "2.1.1 contract: the sealed change file (seq 3, fixed nonce), byte for byte");
            var o = SyncFormat.Open(env, key, sid, 1);
            Ok(o.Error == null && o.Records.Count == 6 && o.Records.All(r => r.Type == "masked" && r.Id == V211_Addr) && o.Seq == 3, "2.1.1 contract: the vector opens back into the six records");
            var req = new List<SyncRecord> { new SyncRecord { Type = "masked", Id = V211_Addr, Field = "want", Value = SJson.Str("off"), Hlc = Hlc.Format(1767225660000, 0, "dabcdef0123") } };
            Eq(V211_ReqPlain, SyncFormat.RecordsJson(req), "2.1.1 contract: the phone's request (want \"off\"), byte for byte");
            Eq(V211_ReqEnvelope, SyncFormat.Seal(key, "changes", sid, 1, "dabcdef0123", 1, SyncFormat.RecordsJson(req), H(V_Nonce)), "2.1.1 contract: the phone's request, sealed (device dabcdef0123, seq 1), byte for byte");
            Ok(SyncFormat.Open(V211_ReqEnvelope.Replace("\"seq\":1", "\"seq\":2"), key, sid, 1).Error == "damaged", "2.1.1 contract: the request with a changed header fails as damaged");
            Ok(!plain.Contains("rule-secret-id") && !plain.Contains("zone123") && !plain.Contains("cf-test"), "2.1.1 contract: no rule id, zone id or token in the record");
        }

        // ---------------- the record: what it carries, learned addresses, requests, a 2.1 reader
        static void RecordTests211()
        {
            var t = SyncTypes.Find("masked"); Ok(t != null && SyncTypes.All.IndexOf(t) > SyncTypes.All.IndexOf(SyncTypes.Find("blocked")), "2.1.1 sync: the \"masked\" type is in the list (after \"blocked\")");
            Secrets.Set("cf", "cf-test-token-211");
            var p = Pc211(true);
            p.MaskedAddresses.Add(new Masked { Address = "Shop.1A2B@MyDomain.example", RuleId = "r1", Site = "shop.example", Source = "keys", Created = "2026-12-01T10:00:00" });
            p.MaskedAddresses.Add(new Masked { Address = "forum.9@mydomain.example", RuleId = "r2", Note = "forum", Off = true, Kept = true, Created = "2025-01-01T00:00:00" });   // a 2.0 address: its note is the site
            p.MaskedAddresses.Add(new Masked { Address = "not an address", RuleId = "r3" });
            var recs = t.Extract(new SyncCtx { P = p }).ToList();
            Ok(recs.Count == 2 && recs[0].Key == "shop.1a2b@mydomain.example" && recs.All(r => r.Value.Keys.SequenceEqual(MaskedSync.Fields)), "2.1.1 sync: one record per address (lower case), exactly the fields site, by, on, to, created, want; a broken entry is skipped");
            var forum = recs[1].Value;
            Ok((string)forum["site"] == "forum" && (string)forum["by"] == "app" && (bool)forum["on"] == false && (string)forum["to"] == "alex@example.test" && forum["want"] == null, "2.1.1 sync: a 2.0 address - its note is the site, made by you, off, forwarded to this PC's destination");
            var text = string.Join("|", recs.SelectMany(r => r.Value.Values.Select(SJson.Val)));
            Ok(!text.Contains("cf-test-token-211") && !text.Contains("zone123") && !text.Contains("r1") && !text.Contains("r2"), "2.1.1 sync: never the Cloudflare token, the zone id or a rule id");
            // learned on a PC without Cloudflare
            Func<KeyValuePair<string, Dictionary<string, object>>, IDictionary<string, object>> asRead = r => SJson.D(SJson.Parse(SJson.Val(r.Value)));
            var b = Pc211(false); var cb = new SyncCtx { P = b }; var logs = new List<string>(); cb.Log = logs.Add;
            foreach (var r in recs) Ok(t.Apply(cb, r.Key, asRead(r)), "2.1.1 sync: applied " + r.Key);
            var shop = b.MaskedAddresses.FirstOrDefault(x => x.Address == "shop.1a2b@mydomain.example");
            Ok(shop != null && shop.FromSync && shop.RuleId == null && shop.Site == "shop.example" && shop.Source == "keys" && !shop.Off && shop.To == "alex@example.test" && shop.Created == "2026-12-01T10:00:00", "2.1.1 sync: learned on another PC - from your other PC, no rule id, the site, Hallow Keys, on, where it forwards");
            var fb = b.MaskedAddresses.First(x => x.Address == "forum.9@mydomain.example"); Ok(fb.Off && fb.Kept && Masks.SiteOf(fb) == "forum", "2.1.1 sync: ...an address that's off arrives off");
            Ok(t.Extract(cb).Select(r => SJson.Val(r.Value)).SequenceEqual(recs.Select(r => SJson.Val(r.Value))), "2.1.1 sync: the learning PC extracts the same values (nothing echoes back)");
            // the via chip and replies work for a learned address too
            var mail = new MailItem { Account = "a1", Folder = "INBOX", Uid = 9, FromAddr = "deals@shop.example", To = "shop.1a2b@mydomain.example", Subject = "Sale", Date = DateTime.Now.ToString("s") };
            Ok(Masks.Via(b, mail) == "shop.example", "2.1.1 masked: \"via shop.example\" on mail to an address learned from another PC");
            // a bare request for an address nobody shared: ignored and logged, nothing added
            Ok(t.Apply(cb, "evil.1@mydomain.example", new Dictionary<string, object> { { "want", "off" } }) && !b.MaskedAddresses.Any(x => x.Address == "evil.1@mydomain.example") && logs.Any(l => l.Contains("doesn't know")), "2.1.1 sync: a request for an address this PC doesn't know - ignored and logged");
            Ok(t.Apply(cb, "shop.1a2b@mydomain.example", new Dictionary<string, object> { { "site", "shop.example" }, { "by", "keys" }, { "on", true }, { "want", "explode" }, { "extra", 5 } }) && shop.Want == null, "2.1.1 sync: an unknown request word or field is ignored");
            Ok(t.Apply(cb, "shop.1a2b@mydomain.example", new Dictionary<string, object> { { "site", "shop.example" }, { "by", "keys" }, { "on", true }, { "want", "off" } }) && shop.Want == "off", "2.1.1 sync: the phone's request is kept until a PC carries it out");
            Ok(MaskedSync.ApplyRequests(cb) == 0 && shop.Want == "off" && !shop.Off && logs.Any(l => l.Contains("waiting, because this PC hasn't got your domain connected")), "2.1.1 sync: this PC has no Cloudflare setup - the request waits, and the log says why");
            t.Delete(cb, "SHOP.1a2b@mydomain.example"); Ok(!b.MaskedAddresses.Any(x => x.Address == "shop.1a2b@mydomain.example"), "2.1.1 sync: deleted on the PC that made it - gone here");
            Ok(t.Apply(cb, "nope", new Dictionary<string, object> { { "created", "x" } }) && b.MaskedAddresses.Count == 1, "2.1.1 sync: a record whose id isn't an address is skipped");
            // the own PC: another PC with the same domain turned it off (rule kept) - this PC follows
            var own = p.MaskedAddresses[0]; t.Apply(new SyncCtx { P = p }, "shop.1a2b@mydomain.example", new Dictionary<string, object> { { "site", "other words" }, { "by", "app" }, { "on", false } });
            Ok(own.Off && own.Kept && own.Site == "shop.example" && own.Source == "keys" && own.RuleId == "r1" && !own.FromSync, "2.1.1 sync: turned off by another PC - off here too, its own site and maker kept");
            // a 2.1 reader (no "masked" type) keeps the records in its state, and they survive its compaction
            var folder = Fresh("sync211-old"); var seed = SyncEngine.NewSeed(); SyncEngine.Create(folder, seed, 1);
            var dNew = NewDev(folder, seed, "d2110000001", "New PC"); dNew.P = Pc211(true); dNew.P.MaskedAddresses.Add(new Masked { Address = "keep.1@mydomain.example", RuleId = "k", Site = "keep.example", Created = "2026-12-02T08:00:00" });
            Eq<string>(null, dNew.Sync(), "2.1.1 sync: 2.1.1 writes its masked addresses");
            var masked = SyncTypes.Find("masked"); var at = SyncTypes.All.IndexOf(masked); SyncTypes.All.Remove(masked); Dev dOld;
            try
            {
                dOld = NewDev(folder, seed, "d2100000002", "2.1 PC"); Eq<string>(null, dOld.Sync(), "2.1.1 sync: a 2.1 PC (no masked type) syncs without a problem");
                Ok(dOld.St.Fields.Count(f => f.T == "masked") == 6 && dOld.P.MaskedAddresses.Count == 0, "2.1.1 sync: ...ignores the type but keeps its fields in its state");
                var e = dOld.E(); Ok(e.Compact(true), "2.1.1 sync: ...compacts");
                var snap = Directory.GetFiles(Path.Combine(folder, "snapshots"), "d2100000002-*.json").Single();
                var opened = SyncFormat.Open(File.ReadAllText(snap), SyncFormat.Key(seed), SyncFormat.SyncId(seed), 1);
                Ok(opened.Error == null && opened.Records.Count(r => r.Type == "masked") == 6, "2.1.1 sync: ...and its snapshot still carries the masked records");
            }
            finally { SyncTypes.All.Insert(at, masked); }
            // ...then it becomes 2.1.1: it learns the address from what it kept, and writes no tombstone for it (that would delete it on the PC that made it)
            Ok(dOld.St.TypesOn != null && !dOld.St.TypesOn.Contains("masked"), "2.1.1 sync: the 2.1 PC's state has no masked type switched on");
            Eq<string>(null, dOld.Sync(), "2.1.1 sync: the 2.1 PC, now 2.1.1, syncs");
            var learned = dOld.P.MaskedAddresses.FirstOrDefault(x => x.Address == "keep.1@mydomain.example");
            Ok(learned != null && learned.FromSync && learned.Site == "keep.example" && !learned.Off, "2.1.1 sync: ...learns the address it kept (from your other PC)");
            Ok(!dOld.St.Fields.Any(f => f.T == "masked" && f.F == "_del") && dOld.St.TypesOn.Contains("masked"), "2.1.1 sync: ...and writes no tombstone for it");
            Eq<string>(null, dNew.Sync(), "2.1.1 sync: the PC that made it syncs again");
            Ok(dNew.P.MaskedAddresses.Any(x => x.Address == "keep.1@mydomain.example" && !x.FromSync && x.RuleId == "k"), "2.1.1 sync: ...and still has it");
        }

        // ---------------- the whole way round: PC A (domain connected), PC B (no Cloudflare), the phone's requests, a stand-in Cloudflare
        static void FlowTests211()
        {
            var http = new FakeHttp(); var rules = new Dictionary<string, Tuple<string, bool>>();   // rule id -> alias, enabled
            rules["rule1"] = Tuple.Create("shop.1a2b@mydomain.example", true); rules["rule7"] = Tuple.Create("news.77@mydomain.example", true);
            http.Answer = (m, path, a, body) =>
            {
                if (a != "Bearer cf-test-token") return Tuple.Create(403, "{\"success\":false,\"errors\":[{\"message\":\"Authentication error\"}]}");
                if (m == "GET" && path.StartsWith("/zones/zone123/email/routing/rules?"))
                {
                    lock (rules)
                    {
                        var list = rules.Select(kv => "{\"id\":\"" + kv.Key + "\",\"name\":\"Hallow Email masked: x\",\"enabled\":" + (kv.Value.Item2 ? "true" : "false") + ",\"matchers\":[{\"type\":\"literal\",\"field\":\"to\",\"value\":\"" + kv.Value.Item1 + "\"}],\"actions\":[{\"type\":\"forward\",\"value\":[\"alex@example.test\"]}]}").ToList();
                        list.Add("{\"id\":\"hand\",\"name\":\"My own rule\",\"enabled\":true,\"matchers\":[{\"type\":\"literal\",\"field\":\"to\",\"value\":\"handmade@mydomain.example\"}],\"actions\":[]}");
                        return Tuple.Create(200, "{\"success\":true,\"result\":[" + string.Join(",", list) + "]}");
                    }
                }
                if (m == "PUT" && path.StartsWith("/zones/zone123/email/routing/rules/")) { var id = path.Substring(path.LastIndexOf('/') + 1); lock (rules) { if (!rules.ContainsKey(id)) return Tuple.Create(404, "{\"success\":false,\"errors\":[{\"message\":\"not found\"}]}"); rules[id] = Tuple.Create(rules[id].Item1, body.Contains("\"enabled\":true")); } return Tuple.Create(200, "{\"success\":true,\"result\":{}}"); }
                if (m == "DELETE" && path.StartsWith("/zones/zone123/email/routing/rules/")) { lock (rules) rules.Remove(path.Substring(path.LastIndexOf('/') + 1)); return Tuple.Create(200, "{\"success\":true,\"result\":{}}"); }
                return Tuple.Create(404, "{\"success\":false,\"errors\":[{\"message\":\"not found\"}]}");
            };
            Cloudflare.ApiOverride = http.Url.TrimEnd('/'); Secrets.Set("cf", "cf-test-token");
            try
            {
                var folder = Fresh("sync211-flow"); var seed = SyncEngine.NewSeed(); SyncEngine.Create(folder, seed, 1);
                var A = NewDev(folder, seed, "d211000000a", "Desk PC"); A.P = Pc211(true);
                A.P.MaskedAddresses.Add(new Masked { Address = "shop.1a2b@mydomain.example", RuleId = "rule1", Site = "shop.example", Source = "keys", Created = "2026-12-01T10:00:00" });
                var B = NewDev(folder, seed, "d211000000b", "Laptop"); B.P = Pc211(false);
                var logA = new List<string>(); var logB = new List<string>();
                Func<Dev, List<string>, string> run = (d, log) => { var e = d.E(); e.Ctx.Log = log.Add; return e.Run(); };
                Func<string, Masked> inA = a => A.P.MaskedAddresses.FirstOrDefault(x => x.Address == a); Func<string, Masked> inB = a => B.P.MaskedAddresses.FirstOrDefault(x => x.Address == a);
                Eq<string>(null, run(A, logA), "2.1.1 flow: PC A shares its masked address"); Eq<string>(null, run(B, logB), "2.1.1 flow: PC B joins");
                Ok(inB("shop.1a2b@mydomain.example") != null && inB("shop.1a2b@mydomain.example").FromSync && Masks.SiteOf(inB("shop.1a2b@mydomain.example")) == "shop.example", "2.1.1 flow: B knows it - from your other PC");
                // nothing secret in any file in the folder (every one decrypted)
                var key = SyncFormat.Key(seed); var sid = SyncFormat.SyncId(seed); var all = new StringBuilder();
                foreach (var f in Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories)) { var o = SyncFormat.Open(File.ReadAllText(f), key, sid, 1); if (o.Records != null) foreach (var r in o.Records) all.Append(r.Type + "|" + r.Id + "|" + r.Field + "|" + r.Value + "\n"); all.Append(File.ReadAllText(f)); }
                var s = all.ToString();
                Ok(s.Contains("masked|shop.1a2b@mydomain.example|site") && !s.Contains("cf-test-token") && !s.Contains("zone123") && !s.Contains("rule1"), "2.1.1 flow: every file decrypted - the masked record is there, the token, zone id and rule id never are");
                // the phone asks to turn it off: B can't (no Cloudflare), A does it at its next sync
                var phone = NewDev(folder, seed, "dabcdef0123", "Phone"); long t0 = Hlc.NowMs() + 5000; int ctr = 0;
                Action<string, string, string> ask = (addr, field, val) => { var e = phone.E(); e.WriteFile("changes", new List<SyncRecord> { new SyncRecord { Type = "masked", Id = addr, Field = field, Value = val, Hlc = Hlc.Format(t0 + ctr * 1000, ctr++, "dabcdef0123") } }); };
                ask("shop.1a2b@mydomain.example", "want", "\"off\"");
                var before = http.Requests.Count; run(B, logB);
                Ok(inB("shop.1a2b@mydomain.example").Want == "off" && !inB("shop.1a2b@mydomain.example").Off && http.Requests.Count == before && logB.Any(l => l.Contains("waiting")), "2.1.1 flow: B (no domain connected) keeps the request, asks Cloudflare nothing, logs that it waits");
                Eq<string>(null, run(A, logA), "2.1.1 flow: A syncs");
                Ok(inA("shop.1a2b@mydomain.example").Off && inA("shop.1a2b@mydomain.example").Want == null && !rules["rule1"].Item2 && http.Requests.Last()[0] == "PUT", "2.1.1 flow: A turned it off on the domain (the rule kept, disabled) and cleared the request");
                Ok(logA.Any(l => l == "masked address shop.1a2b@mydomain.example: turned off on mydomain.example because your phone asked"), "2.1.1 flow: ...and logged it");
                run(B, logB); Ok(inB("shop.1a2b@mydomain.example").Off && inB("shop.1a2b@mydomain.example").Want == null, "2.1.1 flow: B sees it off, no request waiting (the phone stops saying \"Waiting for your PC\")");
                // the shared state says the same
                var eA = A.E(); var fields = eA.St.Fields.Where(f => f.T == "masked" && f.I == "shop.1a2b@mydomain.example").ToDictionary(f => f.F, f => f.V);
                Ok(fields["on"] == "false" && fields["want"] == "null", "2.1.1 flow: shared state - on false, want null");
                // on again, then delete
                ask("shop.1a2b@mydomain.example", "want", "\"on\""); run(A, logA);
                Ok(!inA("shop.1a2b@mydomain.example").Off && rules["rule1"].Item2, "2.1.1 flow: the phone's Turn on - A turns the same rule on again");
                ask("shop.1a2b@mydomain.example", "want", "\"delete\""); run(A, logA);
                Ok(inA("shop.1a2b@mydomain.example") == null && !rules.ContainsKey("rule1") && logA.Any(l => l.Contains("deleted on mydomain.example because your phone asked")), "2.1.1 flow: the phone's Delete - A deletes the rule and the address, and logs it");
                run(B, logB); Ok(inB("shop.1a2b@mydomain.example") == null, "2.1.1 flow: ...B drops it too");
                // a request for an address nobody shared: A doesn't touch Cloudflare
                before = http.Requests.Count; ask("handmade@mydomain.example", "want", "\"delete\""); run(A, logA);
                Ok(http.Requests.Count == before && rules.Count == 1 && inA("handmade@mydomain.example") == null && logA.Any(l => l.Contains("doesn't know")), "2.1.1 flow: a request for an address A doesn't know (a hand-made rule) - nothing asked of Cloudflare, logged");
                // an address learned from a third PC on the same domain: A finds its rule by address
                var C = NewDev(folder, seed, "d211000000c", "Old PC"); C.P = Pc211(true); C.P.MaskedAddresses.Add(new Masked { Address = "news.77@mydomain.example", RuleId = "rule7", Site = "news.example", Created = "2026-11-01T09:00:00" });
                Eq<string>(null, run(C, new List<string>()), "2.1.1 flow: a third PC shares another address"); run(A, logA);
                Ok(inA("news.77@mydomain.example") != null && inA("news.77@mydomain.example").FromSync, "2.1.1 flow: A learned it");
                ask("news.77@mydomain.example", "want", "\"off\""); run(A, logA);
                Ok(inA("news.77@mydomain.example").Off && !rules["rule7"].Item2 && inA("news.77@mydomain.example").RuleId == "rule7" && http.Requests.Any(r => r[0] == "GET"), "2.1.1 flow: ...and turned it off for the phone - its rule found on the domain by address (only Hallow Email's rules)");
                // an address on another domain: A keeps the request and says why
                var D = NewDev(folder, seed, "d211000000d", "Other PC"); D.P = Pc211(false); D.P.CfZone = "other.example"; D.P.MaskedAddresses.Add(new Masked { Address = "x.1@other.example", RuleId = "z9", Site = "x.example", Created = "2026-11-02T09:00:00" });
                run(D, new List<string>()); run(A, logA); before = http.Requests.Count;
                ask("x.1@other.example", "want", "\"off\""); run(A, logA);
                Ok(!inA("x.1@other.example").Off && inA("x.1@other.example").Want == "off" && http.Requests.Count == before && logA.Any(l => l.Contains("it's on other.example")), "2.1.1 flow: an address on another domain - A leaves it to the PC that has that domain, and logs why");
                // clicking Turn off on A for that address explains where to do it; on B (no Cloudflare) too
                Ok(Masks.ElsewhereText(A.P, inA("x.1@other.example")).Contains("change it on the PC that made it"), "2.1.1 masked: Turn off on an address from another domain says where to do it");
                run(B, logB);
                Ok(Masks.ElsewhereText(B.P, inB("news.77@mydomain.example")).Contains("connect your domain on this PC first"), "2.1.1 masked: Turn off on a PC without Cloudflare says to connect the domain or use the PC that made it");
                Ok(Masks.ElsewhereText(A.P, inA("news.77@mydomain.example")) == null && Masks.SetOn(A.P, inA("news.77@mydomain.example"), true) == null && rules["rule7"].Item2, "2.1.1 masked: on the PC with the same domain, a learned address can be turned on here");
                Ok(Masks.SetOn(A.P, new Masked { Address = "gone.1@mydomain.example", FromSync = true, Kept = true }, false) == null, "2.1.1 masked: turning off a learned address whose rule isn't on the domain any more - just marked off");
            }
            finally { Cloudflare.ApiOverride = null; http.Stop(); Secrets.Set("cf", null); }
        }

        // ---------------- the page: "from your other PC" and a waiting request
        static void UiTests211()
        {
            EnsureApp200(); Snap.On = true; var keepClock = Cal.Clock; Cal.Clock = () => Now200;
            try
            {
                Profile p; MailStore store; var c = UiController200(out p, out store);
                p.MaskedAddresses.Add(new Masked { Address = "shop.1a2b@mydomain.example", Site = "shop.example", Source = "keys", Created = "2026-12-01T10:00:00", FromSync = true, Kept = false, To = "alex@example.test" });
                p.MaskedAddresses.Add(new Masked { Address = "forum.9@mydomain.example", Site = "forum.example", Source = "app", Created = "2026-11-01T10:00:00", FromSync = true, Want = "off" });
                var w = new MainWindow(c); c.Main = w; w.Show("masked"); var texts = TextsIn((DependencyObject)w.Content);
                Ok(texts.Count(x => x == "from your other PC") == 2 && texts.Contains("from Hallow Keys"), "2.1.1 masked: the page marks addresses learned from another PC \"from your other PC\"");
                Ok(texts.Any(x => x != null && x.StartsWith("Your phone asked to turn it off - the PC with your domain connected does it")), "2.1.1 masked: a request from the phone that waits says so");
                var un = A11y.Unnamed(w.Content); Ok(un.Count == 0, "2.1.1 accessibility: the page - every control named" + (un.Count == 0 ? "" : ": " + string.Join(", ", un.Take(4))));
                var dir = Path.Combine(Out, "ui211"); Directory.CreateDirectory(dir); Snap.Save(w, Path.Combine(dir, "masked-learned.png"), 1360, 0);
                c.S.WhatsNewSeen = "pending:" + Program.Version; w.Show("inbox"); w.Rebuild(); texts = TextsIn((DependencyObject)w.Content);
                Ok(Welcome.New211.Any(x => x[0] == "Masked addresses on all your devices") && Welcome.New.Any(x => x[0] == "Masked addresses on all your devices"), "2.1.1 what's new: masked addresses on all your devices is still in What's new (2.2 leads with its own)");
                Ok(Welcome.History.Any(h => h[0] == "2.1.1") && new Version(Welcome.History[0][0]) >= new Version("2.1.1"), "2.1.1 what's new: the version history has 2.1.1 (2.2 is on top now)");
                Welcome.Dismiss(c.S);
            }
            finally { Cal.Clock = keepClock; }
        }

        // ---------------- start-up with 2.1 files (profile with 2.1 masked addresses, settings, and a 2.1 sync state)
        static void StartupTests211()
        {
            Ok(new Version(Program.Version) >= new Version("2.1.1"), "2.1.1 version (or later)");
            var exe = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(Run).Assembly.Location), "..", "HallowEmail.exe"));
            var fv = FileVersionInfo.GetVersionInfo(exe).FileVersion; Eq(Program.Version + ".0.0".Substring(0, Program.Version.Count(ch => ch == '.') == 1 ? 4 : 2), fv, "2.1.1 version: HallowEmail.exe's FileVersion matches the version");
            var acc = "{\"Id\":\"o1\",\"Email\":\"alex@example.test\",\"Name\":\"Alex Rivera\",\"Label\":\"Home\",\"Preset\":\"custom\",\"ImapHost\":\"127.0.0.1\",\"ImapPort\":1,\"ImapSecurity\":\"none\",\"SmtpHost\":\"127.0.0.1\",\"SmtpPort\":1,\"SmtpSecurity\":\"none\",\"UserName\":\"alex@example.test\",\"Auth\":\"password\",\"Off\":true}";
            var prof = "{\"Accounts\":[" + acc + "],\"CfZone\":\"mydomain.example\",\"CfZoneId\":\"zone123\",\"CfForwardTo\":\"alex@example.test\",\"MaskedAddresses\":[{\"Address\":\"shop.1a2b@mydomain.example\",\"RuleId\":\"r1\",\"Note\":\"shop.example\",\"Created\":\"2026-12-01T10:00:00\",\"Off\":false,\"Site\":\"shop.example\",\"Source\":\"keys\",\"Kept\":false},{\"Address\":\"old.2@mydomain.example\",\"RuleId\":\"r2\",\"Note\":\"forum\",\"Created\":\"2026-11-01T10:00:00\",\"Off\":true,\"Site\":null,\"Source\":\"app\",\"Kept\":true}],\"Blocked\":[{\"Value\":\"@spam.example\",\"Added\":\"2026-12-01T09:00:00Z\",\"Note\":\"this PC\",\"Server\":[]}],\"SignaturesMoved\":true,\"ContactsBuilt\":true}";
            var sets = "{\"StartPage\":\"inbox\",\"WhatsNewSeen\":\"2.1\",\"LastVersion\":\"2.1\",\"DueExplained\":true,\"DueTaskOn\":false}";
            var sync = "{\"On\":false,\"Folder\":null,\"DeviceId\":\"d2100000aaa\",\"DeviceName\":\"Desk PC\",\"Epoch\":1,\"SyncId\":\"01a6eed3ebd0ae0a\",\"Seq\":4,\"ClockMs\":1767225600000,\"ClockCtr\":2,\"Joined\":true,\"Fields\":[{\"T\":\"blocked\",\"I\":\"@spam.example\",\"F\":\"note\",\"V\":\"\\\"this PC\\\"\",\"H\":\"1767225600000-0001-d2100000aaa\"}],\"Applied\":[],\"Parked\":[],\"TypesOn\":[\"vip\",\"trusted\",\"blocked\"]}";
            var env = Fresh("start211"); Directory.CreateDirectory(env);
            var keepDir = MailSettings.OverrideDir; MailSettings.OverrideDir = env; Vault.ResetKeyForTests();
            try { Vault.WriteFile(Path.Combine(env, "profile.bin"), Encoding.UTF8.GetBytes(prof)); File.WriteAllText(Path.Combine(env, "settings.json"), sets); Vault.WriteFile(Path.Combine(env, "sync.bin"), Encoding.UTF8.GetBytes(sync)); }
            finally { MailSettings.OverrideDir = keepDir; Vault.ResetKeyForTests(); }
            var psi = new ProcessStartInfo(exe, "--tray") { UseShellExecute = false, CreateNoWindow = true };
            psi.EnvironmentVariables["HALLOW_EMAIL_TESTDIR"] = env; psi.EnvironmentVariables["HALLOW_EMAIL_HEADLESS"] = "1";
            var app = Process.Start(psi); Children.Add(app);
            try
            {
                Ok(Until(() => Cmd(exe, env, "ping").StartsWith("0 ok"), 20000) && !app.HasExited, "2.1.1 start-up: 2.1 files start");
                var st = Cmd(exe, env, "status");
                Ok(st.Contains("\"version\":\"" + Program.Version + "\"") && st.Contains("\"maskedAddresses\":1") && st.Contains("\"blockedSenders\":1"), "2.1.1 start-up: status - version 2.1.1, the masked address that's on, the blocked sender: " + (st.Length > 300 ? st.Substring(0, 300) : st));
                Ok(Cmd(exe, env, "quit").StartsWith("0 ok") && app.WaitForExit(10000), "2.1.1 start-up: quits cleanly");
            }
            finally { try { if (!app.HasExited) app.Kill(); } catch { } }
            MailSettings.OverrideDir = env; Vault.ResetKeyForTests();
            try
            {
                var p = Profile.Load(); var s = MailSettings.Load(); var ss = SyncState.Load();
                Ok(p.MaskedAddresses.Count == 2 && p.MaskedAddresses.All(m => !m.FromSync && m.To == null && m.Want == null) && p.MaskedAddresses[0].RuleId == "r1" && p.MaskedAddresses[1].Off && p.MaskedAddresses[1].Kept, "2.1.1 start-up: 2.1 masked addresses kept - made here, no request waiting, rule ids and Off / Kept as they were");
                Ok(s.LastVersion == Program.Version && Welcome.Showing(s), "2.1.1 start-up: settings saved as 2.1.1, What's new waiting");
                Ok(ss.DeviceId == "d2100000aaa" && ss.Fields.Count == 1 && ss.TypesOn.Contains("blocked") && !ss.TypesOn.Contains("masked") && ss.Seq == 4, "2.1.1 start-up: the 2.1 sync state loads as it was (masked will join like a newly switched-on type)");
                var recs = SyncTypes.Find("masked").Extract(new SyncCtx { P = p }).ToList();
                Ok(recs.Count == 2 && (string)recs[1].Value["site"] == "forum" && (string)recs[0].Value["to"] == "alex@example.test", "2.1.1 start-up: 2.1 addresses go into sync with their site and destination");
            }
            finally { MailSettings.OverrideDir = keepDir; Vault.ResetKeyForTests(); }
            Ok(!Directory.Exists(Path.Combine(env, "crashes")) || Directory.GetFiles(Path.Combine(env, "crashes")).Length == 0, "2.1.1 start-up: no crash report");
        }
    }
}
