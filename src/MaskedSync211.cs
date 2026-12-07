// Hallow Email 2.1.1 - masked addresses in Hallow Email Sync: the record type "masked" (EMAIL-SYNC-CONTRACT.md 5.2), so your other PCs
// and the phone app know them. A record carries the address (its id), the site, who made it ("keys" / "app"), on / off, where its mail is
// forwarded (an e-mail address) and when it was made - never the Cloudflare token, the zone id or the rule id.
//  - An address learned from another PC shows "from your other PC". Turning it off / on or deleting it here still needs this PC's own
//    Cloudflare setup for the same domain (its rule is then found by address); otherwise the page says where to do it.
//  - The phone has no Cloudflare token, so its Turn off / Turn on / Delete are requests: the field "want" ("off" / "on" / "delete").
//    A PC with the domain set up carries one out on its next sync - only for an address it already knows (made here, or learned from a
//    whole record) on its own domain, and only on a rule Hallow Email made - then clears "want" (or deletes the address) and logs it.
//    A request for an address nobody shared is ignored and logged.
// Older versions ignore the type (and keep it in their state), so the format stays v1.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace HallowEmail
{
    public static partial class Cloudflare
    {
        // the rule that forwards an address (for one learned from another PC there's no rule id here). Only Hallow Email's own rules
        // ("Hallow Email masked: ...") count, so a hand-made rule or another app's is never touched. null + error null = not there.
        public static string FindRule(string token, string zoneId, string alias, out string error)
        {
            error = null; int st;
            try
            {
                for (int page = 1; page <= 20; page++)
                {
                    var d = Http.Call("GET", Api + "/zones/" + zoneId + "/email/routing/rules?per_page=50&page=" + page, token, null, null, out st);
                    if (!Ok(d, st)) { error = Err(d, st); return null; }
                    var res = d.ContainsKey("result") ? d["result"] as System.Collections.ArrayList : null;
                    if (res == null || res.Count == 0) return null;
                    foreach (var r in res.OfType<Dictionary<string, object>>())
                    {
                        if (!(Http.Str(r, "name") ?? "").StartsWith("Hallow Email masked", StringComparison.Ordinal)) continue;
                        var ms = r.ContainsKey("matchers") ? r["matchers"] as System.Collections.ArrayList : null; if (ms == null) continue;
                        if (ms.OfType<Dictionary<string, object>>().Any(m => Http.Str(m, "field") == "to" && string.Equals(Http.Str(m, "value"), alias, StringComparison.OrdinalIgnoreCase)))
                            return Http.Str(r, "id") ?? Http.Str(r, "tag");
                    }
                    if (res.Count < 50) return null;
                }
                return null;
            }
            catch (Exception e) { error = "Couldn't reach your domain's mail forwarding. Details: Cloudflare: " + e.Message; return null; }
        }
    }

    public static class MaskedSync
    {
        public const string Type = "masked";
        public static readonly string[] Fields = { "site", "by", "on", "to", "created", "want" };
        public static string NormAddr(string s) { var a = (s ?? "").Trim().ToLowerInvariant(); return Regex.IsMatch(a, @"^[^@\s,;<>""|]+@[a-z0-9-]+(\.[a-z0-9-]+)+$") ? a : null; }
        public static string NormWant(string w) { return w == "on" || w == "off" || w == "delete" ? w : null; }
        public static string Domain(string address) { var a = NormAddr(address); return a == null ? null : a.Substring(a.IndexOf('@') + 1); }
        // on this PC's own domain (the one its token is for)
        public static bool OnZone(Profile p, Masked m) { var d = Domain(m.Address); return d != null && string.Equals(d, (p.CfZone ?? "").Trim(), StringComparison.OrdinalIgnoreCase); }
        // where its mail goes: what the PC that made it said, else this PC's own setting
        public static string Dest(Profile p, Masked m) { return !string.IsNullOrWhiteSpace(m.To) ? m.To.Trim() : p.CfForwardTo; }
        static string Site(Masked m) { return !string.IsNullOrWhiteSpace(m.Site) ? m.Site : !string.IsNullOrWhiteSpace(m.Note) ? m.Note : null; }
        static string To(Profile p, Masked m) { var t = m.FromSync ? m.To : (!string.IsNullOrWhiteSpace(m.To) ? m.To : p.CfForwardTo); return string.IsNullOrWhiteSpace(t) ? null : t.Trim().ToLowerInvariant(); }
        public static void Log(SyncCtx c, string s) { var l = c == null ? null : c.Log; if (l != null) try { l(s); } catch { } }
        public static string WantWords(string want) { return want == "delete" ? "delete it" : want == "on" ? "turn it on" : "turn it off"; }

        public static SyncType SyncType()
        {
            Func<IDictionary<string, object>, string, object> G = (f, k) => { object v; return f != null && f.TryGetValue(k, out v) ? v : null; };
            return new SyncType
            {
                Name = Type,
                Extract = c => c.P.MaskedAddresses.Where(m => m != null && NormAddr(m.Address) != null).GroupBy(m => NormAddr(m.Address)).Select(g =>
                {
                    var m = g.First();
                    return new KeyValuePair<string, Dictionary<string, object>>(g.Key, new Dictionary<string, object> { { "site", Site(m) }, { "by", m.Source == "keys" ? "keys" : "app" }, { "on", !m.Off },
                        { "to", To(c.P, m) }, { "created", m.Created }, { "want", NormWant(m.Want) } });
                }).ToList(),
                Apply = (c, id, f) =>
                {
                    var a = NormAddr(id); if (a == null) return true;   // nothing sensible to keep
                    var m = c.P.MaskedAddresses.FirstOrDefault(x => x != null && NormAddr(x.Address) == a); var want = NormWant(SJson.S(G(f, "want")));
                    if (m == null)
                    {
                        // only a whole record (from the PC that made it) adds an address; a bare request for one nobody shared is ignored
                        if (G(f, "created") == null && G(f, "site") == null && G(f, "by") == null)
                        {
                            if (want != null) Log(c, "masked address: ignored a request from another device for an address this PC doesn't know");
                            return true;
                        }
                        c.P.MaskedAddresses.Add(m = new Masked { Address = a, FromSync = true });
                    }
                    if (m.FromSync)
                    {
                        var site = SJson.S(G(f, "site")); m.Site = string.IsNullOrWhiteSpace(site) ? null : site; m.Note = null;
                        m.Source = SJson.S(G(f, "by")) == "keys" ? "keys" : "app"; m.Created = SJson.S(G(f, "created")) ?? m.Created; m.To = SJson.S(G(f, "to"));
                    }
                    var on = G(f, "on");
                    if (on is bool && (bool)on == m.Off)
                    {
                        // turned on / off on the domain by another PC: that's how it is now (its rule was kept, as 2.1 does)
                        if ((bool)on && m.Off && !m.Kept && !m.FromSync) m.RuleId = null;   // turned back on elsewhere with a new rule: found by address next time
                        m.Off = !(bool)on; m.Kept = m.Off;
                    }
                    m.Want = want;
                    return true;
                },
                Delete = (c, id) => { var a = NormAddr(id); c.P.MaskedAddresses.RemoveAll(x => x == null || NormAddr(x.Address) == a); }
            };
        }

        // why this PC can't carry out a change (a request from the phone, or a click here) for an address - null = it can
        public static string Refuse(Profile p, Masked m)
        {
            if (!Masks.SetUp(p)) return "this PC hasn't got your domain connected (Your addresses: domain + token)";
            if (!OnZone(p, m)) return "it's on " + (Domain(m.Address) ?? "another domain") + ", and this PC is connected to " + p.CfZone;
            if (string.IsNullOrEmpty(m.RuleId) && !m.FromSync && !m.Off) return "this PC has no forwarding rule for it";
            return null;
        }

        // ---- the phone's requests, carried out by a PC that has the domain (SyncEngine.Run calls this after taking in the other devices' files)
        static readonly HashSet<string> told = new HashSet<string>();   // a waiting request is logged once, not every 2 minutes
        public static void Forget() { lock (told) told.Clear(); }   // tests
        public static int ApplyRequests(SyncCtx c)
        {
            List<Masked> todo; lock (c.P) todo = c.P.MaskedAddresses.Where(m => m != null && NormWant(m.Want) != null && NormAddr(m.Address) != null).ToList();
            int done = 0;
            foreach (var m in todo)
            {
                var want = NormWant(m.Want);
                if (want == "off" && m.Off || want == "on" && !m.Off) { m.Want = null; done++; Log(c, "masked address " + m.Address + ": your phone asked to " + WantWords(want) + " - it already was"); continue; }
                var why = Refuse(c.P, m);
                if (why != null) { lock (told) if (told.Add(m.Address + "|" + want + "|" + why)) Log(c, "masked address " + m.Address + ": your phone asked to " + WantWords(want) + " - waiting, because " + why); continue; }
                var err = want == "delete" ? Masks.Delete(c.P, m) : Masks.SetOn(c.P, m, want == "on");
                if (err != null) { lock (told) if (told.Add(m.Address + "|" + want + "|" + err)) Log(c, "masked address " + m.Address + ": your phone asked to " + WantWords(want) + " - Cloudflare didn't take it, tried again next time: " + Family.OneLine(err)); continue; }
                if (want != "delete") m.Want = null;
                done++;
                Log(c, "masked address " + m.Address + ": " + (want == "delete" ? "deleted" : "turned " + want) + " on " + c.P.CfZone + " because your phone asked");
            }
            return done;
        }
    }
}
