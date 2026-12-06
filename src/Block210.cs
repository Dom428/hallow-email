// Hallow Email 2.1 - Block sender (the way Outlook does it) and Report phishing.
// A blocked address or domain goes to Junk from then on. Where the account's server can do it, the block is made there too so it
// works on the phone and the web: a Gmail filter (gmail.settings.basic), a Sieve rule (inside the server-rules block) or an
// Outlook inbox rule (messageRule, MailboxSettings.ReadWrite) - the same permission "Rules > Run on the server" already uses.
// Otherwise it runs on this PC and the app says so. The list (Settings > Blocked senders) syncs through Hallow Email Sync as the
// new record type "blocked" (older versions ignore it).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace HallowEmail
{
    [DataContract]
    public class BlockedSender
    {
        [DataMember] public string Value;     // "name@example.com" or "@example.com" (a whole domain), lower case
        [DataMember] public string Added;     // ISO time
        [DataMember] public string Note;      // where it's blocked, in plain words ("Gmail and this PC")
        [DataMember] public List<string> Server = new List<string>();   // "<account id>|<gmail|graph|sieve>|<server id>"
        [DataMember] public int Hits;
        public bool Domain { get { return (Value ?? "").StartsWith("@"); } }
    }

    public static class Blocking
    {
        public const string JunkWhy = "You blocked this sender.";
        public static string Norm(string v)
        {
            v = (v ?? "").Trim().Trim('<', '>').ToLowerInvariant(); if (v.Length == 0) return null;
            if (v.StartsWith("@")) return Regex.IsMatch(v, @"^@[a-z0-9.-]+\.[a-z0-9-]+$") ? v : null;
            return Regex.IsMatch(v, @"^[^@\s]+@[a-z0-9.-]+\.[a-z0-9-]+$") ? v : null;
        }
        public static string DomainOf(string addr) { var a = (addr ?? "").ToLowerInvariant(); var i = a.LastIndexOf('@'); return i < 0 || i == a.Length - 1 ? null : "@" + a.Substring(i + 1); }
        public static BlockedSender Match(Profile p, string from)
        {
            var a = (from ?? "").Trim().ToLowerInvariant(); if (a.Length == 0) return null; var d = DomainOf(a);
            lock (p) return p.Blocked.FirstOrDefault(b => b.Value == a) ?? (d == null ? null : p.Blocked.FirstOrDefault(b => b.Value == d));
        }
        public static bool Is(Profile p, string from) { return Match(p, from) != null; }
        // the engine: new mail from a blocked sender goes to Junk (whatever the spam filter thinks)
        public static bool Check(Profile p, MailItem m)
        {
            var b = Match(p, m.FromAddr); if (b == null) return false;
            lock (p) b.Hits++; m.SpamWhy = JunkWhy; return true;
        }

        // ---- block / unblock (the server parts run on a worker; status comes back in plain words)
        public static BlockedSender Add(Profile p, string value)
        {
            var v = Norm(value); if (v == null) return null; BlockedSender b;
            lock (p)
            {
                b = p.Blocked.FirstOrDefault(x => x.Value == v);
                if (b == null) p.Blocked.Add(b = new BlockedSender { Value = v, Added = DateTime.UtcNow.ToString("o") });
                // a blocked sender isn't trusted / a VIP any more
                if (!v.StartsWith("@")) { p.Trusted.RemoveAll(x => string.Equals(x, v, StringComparison.OrdinalIgnoreCase)); p.ScreenerOk.RemoveAll(x => string.Equals(x, v, StringComparison.OrdinalIgnoreCase)); }
            }
            p.Save(); return b;
        }
        public static void Remove(Profile p, BlockedSender b) { lock (p) p.Blocked.RemoveAll(x => x.Value == b.Value); p.Save(); }

        // where the block can live for an account: "gmail" / "graph" / "sieve" (allowed and reachable) or null = this PC
        public static Func<Account, bool> Allowed = a => !ServerRules.Auth.Needs(a) || ServerRules.Auth.Granted(a) || ServerRules.TokenOverride != null;
        public static string KindFor(Account a) { var k = ServerRules.Kind(a); return k == null ? null : k == "sieve" || Allowed(a) ? k : null; }
        public static string Where(Account a) { var k = KindFor(a); return k == "gmail" ? "Gmail" : k == "graph" ? "Outlook" : k == "sieve" ? "the mail server" : "this PC"; }

        // push one sender to every account's server; returns a short note of where it's blocked (for the dialog / Settings)
        public static string PushAll(Profile p, BlockedSender b, bool on)
        {
            var places = new List<string>(); var errs = new List<string>(); List<Account> accs; lock (p) accs = p.Accounts.ToList();
            var sieveDone = new HashSet<string>();
            foreach (var a in accs)
            {
                var k = KindFor(a); if (k == null) continue;
                try
                {
                    string err = null;
                    if (k == "sieve") { if (sieveDone.Add(a.Id)) err = ServerRules.Push(p, a); }
                    else if (k == "graph") err = on ? GraphOn(a, b) : GraphOff(a, b);
                    else if (k == "gmail") err = on ? GmailOn(a, b) : GmailOff(a, b);
                    if (err != null) errs.Add(a.Display + ": " + err); else if (on) places.Add(k == "gmail" ? "Gmail" : k == "graph" ? "Outlook" : a.Display + "'s server");
                }
                catch (Exception x) { errs.Add(a.Display + ": " + x.Message); }
            }
            if (!on) return errs.Count == 0 ? null : string.Join("; ", errs);
            var where = places.Distinct().ToList(); where.Add("this PC");
            lock (p) b.Note = string.Join(", ", where.Take(where.Count - 1)) + (where.Count > 1 ? " and " : "") + where.Last();
            p.Save();
            return errs.Count == 0 ? null : string.Join("; ", errs);
        }
        static string Key(Account a, string kind) { return a.Id + "|" + kind + "|"; }
        static string ServerId(BlockedSender b, Account a, string kind) { lock (b) { var s = b.Server.FirstOrDefault(x => x.StartsWith(Key(a, kind))); return s == null ? null : s.Substring(Key(a, kind).Length); } }
        static void SetServerId(BlockedSender b, Account a, string kind, string id) { lock (b) { b.Server.RemoveAll(x => x.StartsWith(Key(a, kind))); if (id != null) b.Server.Add(Key(a, kind) + id); } }

        // Outlook: one inbox rule per blocked sender, first in line, to Junk and stop
        public static Dictionary<string, object> GraphRule(BlockedSender b, string junkId)
        {
            var c = new Dictionary<string, object>();
            if (b.Domain) c["senderContains"] = new[] { b.Value };
            else c["fromAddresses"] = new object[] { new Dictionary<string, object> { { "emailAddress", new Dictionary<string, object> { { "address", b.Value } } } } };
            var x = new Dictionary<string, object> { { "stopProcessingRules", true } }; if (junkId != null) x["moveToFolder"] = junkId; else x["delete"] = false;
            return new Dictionary<string, object> { { "displayName", "Hallow Email: blocked " + b.Value }, { "sequence", 1 }, { "isEnabled", true }, { "conditions", c }, { "actions", x } };
        }
        const string GraphPath = "/me/mailFolders/inbox/messageRules";
        static string GraphOn(Account a, BlockedSender b)
        {
            var junk = ServerRules.FolderId(a, null, "junkemail"); if (junk == null) return "Outlook didn't say where its Junk Email folder is.";
            var id = ServerId(b, a, "graph"); CalResp r = null;
            if (id != null) { r = ServerRules.G(a, "PATCH", GraphPath + "/" + Uri.EscapeDataString(id), GraphRule(b, junk)); if (r.Status == 404) id = null; }
            if (id == null) r = ServerRules.G(a, "POST", GraphPath, GraphRule(b, junk));
            if (!r.Ok) return CalHttp.Err(r, "Outlook");
            SetServerId(b, a, "graph", CalHttp.S(r.Json, "id") ?? id); return null;
        }
        static string GraphOff(Account a, BlockedSender b)
        {
            var id = ServerId(b, a, "graph"); if (id == null) return null;
            var r = ServerRules.G(a, "DELETE", GraphPath + "/" + Uri.EscapeDataString(id), null); if (!r.Ok && r.Status != 404) return CalHttp.Err(r, "Outlook");
            SetServerId(b, a, "graph", null); return null;
        }
        // Gmail: a filter "from: ... -> Spam". If Gmail refuses the Spam label in a filter, the mail skips the inbox into a "Blocked" label instead.
        public static Dictionary<string, object> GmailFilter(BlockedSender b, string label)
        {
            var act = new Dictionary<string, object> { { "addLabelIds", new[] { label ?? "SPAM" } }, { "removeLabelIds", new[] { "INBOX" } } };
            return new Dictionary<string, object> { { "criteria", new Dictionary<string, object> { { "from", b.Domain ? b.Value.Substring(1) : b.Value } } }, { "action", act } };
        }
        const string GmailPath = "/users/me/settings/filters";
        static string GmailOn(Account a, BlockedSender b)
        {
            if (ServerId(b, a, "gmail") != null) return null;   // filters can't change; it's already there
            var r = ServerRules.M(a, "POST", GmailPath, GmailFilter(b, null));
            if (r.Status == 400)
            {
                var labels = new Dictionary<string, string>();
                var lr = ServerRules.M(a, "GET", "/users/me/labels", null); if (lr.Ok) foreach (var l in CalHttp.A(lr.Json, "labels")) { var n = CalHttp.S(l, "name"); if (n != null) labels[n.ToLowerInvariant()] = CalHttp.S(l, "id"); }
                r = ServerRules.M(a, "POST", GmailPath, GmailFilter(b, ServerRules.LabelId(a, "Blocked", labels)));
            }
            if (!r.Ok) return CalHttp.Err(r, "Gmail");
            SetServerId(b, a, "gmail", CalHttp.S(r.Json, "id")); return null;
        }
        static string GmailOff(Account a, BlockedSender b)
        {
            var id = ServerId(b, a, "gmail"); if (id == null) return null;
            var r = ServerRules.M(a, "DELETE", GmailPath + "/" + Uri.EscapeDataString(id), null); if (!r.Ok && r.Status != 404) return CalHttp.Err(r, "Gmail");
            SetServerId(b, a, "gmail", null); return null;
        }
        // Sieve: inside the server-rules block, before the rules (ServerRules.ApplySieve)
        public static string SieveBlock(IEnumerable<BlockedSender> list, string junk)
        {
            var l = list.ToList(); if (l.Count == 0) return "";
            Func<string, string> q = s => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            var addrs = l.Where(b => !b.Domain).Select(b => q(b.Value)).ToList(); var doms = l.Where(b => b.Domain).Select(b => q(b.Value.Substring(1))).ToList();
            var conds = new List<string>();
            if (addrs.Count > 0) conds.Add("address :is \"from\" [" + string.Join(", ", addrs) + "]");
            if (doms.Count > 0) conds.Add("address :domain :is \"from\" [" + string.Join(", ", doms) + "]");
            return "# blocked senders\nif anyof (" + string.Join(", ", conds) + ") {\n    fileinto " + q(junk) + ";\n    stop;\n}\n";
        }

        // ---- moving what's already here
        public static List<MailItem> Existing(MailStore s, BlockedSender b)
        {
            return s.All().Where(i => i.Folder != null && !string.IsNullOrEmpty(i.FromAddr) && (b.Domain ? string.Equals(DomainOf(i.FromAddr), b.Value) : string.Equals(i.FromAddr, b.Value, StringComparison.OrdinalIgnoreCase))).Where(i => InInbox(s, i)).ToList();
        }
        static bool InInbox(MailStore s, MailItem i) { var idx = s.Index(i.Account); lock (s.Lock) { var f = idx.Folders.FirstOrDefault(x => x.Name == i.Folder); return f != null && f.Role == "inbox"; } }

        // ---- the UI: "Block sender..." / "Block domain..." (reader, list, right-click) and the Settings list
        public static void Ask(MainWindow w, MailItem m, bool domain)
        {
            var c = w.c; var who = domain ? DomainOf(m.FromAddr) : (m.FromAddr ?? "").ToLowerInvariant();
            if (Norm(who) == null) { w.Say("There's no sender address to block."); return; }
            if (c.E.IsMine(m.FromAddr)) { w.Say("That's one of your own addresses."); return; }
            var a = c.P.Find(m.Account); var where = Where(a);
            var shown = domain ? "everyone at " + who.Substring(1) : (string.IsNullOrEmpty(m.FromName) ? who : m.FromName + " <" + who + ">");
            var tmp = new BlockedSender { Value = who }; var already = Existing(c.Store, tmp).Count;
            var body = "New mail from " + shown + " goes straight to Junk. " + (where == "this PC" ? "It's blocked on this PC (Hallow Email has to be running) - " + (a != null && ServerRules.Kind(a) != null ? "allow \"Rules > Run on the server\" once to block it on the server too." : "this account's server doesn't take rules from other apps.") : "It's blocked on " + where + " too, so your phone and the web do the same.")
                + (already > 1 ? " The " + already + " emails from them in your inbox move to Junk now." : already == 1 ? " This email moves to Junk now." : "") + " Settings > Blocked senders undoes it.";
            if (!Dialogs.Confirm(w, "Block " + (domain ? who.Substring(1) : who) + "?", body, domain ? "Block the domain" : "Block sender", true)) return;
            var b = Add(c.P, who); if (b == null) return;
            foreach (var i in Existing(c.Store, b).Concat(new[] { m }).GroupBy(x => x.Key).Select(g => g.First()).ToList()) { i.SpamWhy = JunkWhy; c.E.Move(i, "junk", null); }
            w.Say((domain ? who.Substring(1) : who) + " is blocked.");
            ThreadPool.QueueUserWorkItem(_ => { if (Snap.On) return; var err = PushAll(c.P, b, true); if (err != null) w.Dispatcher.BeginInvoke(new Action(() => w.Say("Blocked on this PC. The server didn't take it: " + err))); });
        }
        public static void Unblock(MainWindow w, BlockedSender b, Action after)
        {
            var c = w.c;
            if (!Dialogs.Confirm(w, "Unblock " + (b.Domain ? b.Value.Substring(1) : b.Value) + "?", "New mail from " + (b.Domain ? "anyone at " + b.Value.Substring(1) : b.Value) + " comes to your inbox again (the spam filter still checks it). Mail already in Junk stays there.", "Unblock", false)) return;
            Remove(c.P, b); w.Say((b.Domain ? b.Value.Substring(1) : b.Value) + " isn't blocked any more."); if (after != null) after();
            ThreadPool.QueueUserWorkItem(_ => { if (Snap.On) return; var err = PushAll(c.P, b, false); if (err != null) w.Dispatcher.BeginInvoke(new Action(() => w.Say("Unblocked on this PC. The server didn't take it: " + err))); });
        }
        public static FrameworkElement List(MainWindow w)
        {
            var sp = new StackPanel(); List<BlockedSender> l; lock (w.c.P) l = w.c.P.Blocked.OrderBy(x => x.Value).ToList();
            sp.Children.Add(Ui.Muted("Mail from these goes straight to Junk. Use \"Block sender...\" on an email to add one.", 12, 8));
            if (l.Count == 0) { sp.Children.Add(Ui.Muted("Nobody is blocked.", 12)); return sp; }
            foreach (var b in l)
            {
                var bb = b; var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var un = Ui.Ghost("Unblock", () => Unblock(w, bb, () => w.Show("settings")), "Asks first"); DockPanel.SetDock(un, Dock.Right); row.Children.Add(un);
                var st = new StackPanel();
                var t = Ui.T(b.Domain ? "Everyone at " + b.Value.Substring(1) : b.Value, 12.5); t.TextTrimming = TextTrimming.CharacterEllipsis; st.Children.Add(t);
                var note = "Blocked on " + (b.Note ?? "this PC") + (b.Hits > 0 ? " - " + b.Hits + (b.Hits == 1 ? " email" : " emails") + " sent to Junk" : "");
                st.Children.Add(Ui.Muted(note, 11.5));
                row.Children.Add(st);
                System.Windows.Automation.AutomationProperties.SetName(row, "Blocked: " + b.Value);
                sp.Children.Add(row);
            }
            return sp;
        }

        // ---- Report phishing: asks, then trains the filter, moves it to Junk and tells the server (Gmail: into Spam; Outlook: into Junk Email)
        public static void ReportPhishing(MainWindow w, MailItem m, Action after)
        {
            if (!Dialogs.Confirm(w, "Report this email as phishing?", "It moves to Junk" + (m.GmId != 0 ? " (Gmail's Spam, which reports it to Google)" : "") + " and the spam filter learns from it. Don't click its links or open its attachments. If it asked for a password you already typed in, change that password now.", "Report phishing", true)) return;
            var err = w.c.E.MarkSpam(m, true); m.SpamWhy = "You reported it as phishing.";
            w.Say(err ?? "Reported as phishing and moved to Junk."); if (after != null) after();
        }
        public static void AddMenu(ContextMenu menu, MainWindow w, MailItem m, Action after)
        {
            if (string.IsNullOrEmpty(m.FromAddr) || w.c.E.IsMine(m.FromAddr)) return;
            Action<string, Action> add = (t, a) => { var mi = new MenuItem { Header = t }; mi.Click += (s, e) => a(); menu.Items.Add(mi); };
            var b = Match(w.c.P, m.FromAddr);
            if (b != null) add("Unblock " + (b.Domain ? b.Value.Substring(1) : b.Value) + "...", () => Unblock(w, b, after));
            else
            {
                add("Block sender...", () => { Ask(w, m, false); if (after != null) after(); });
                var d = DomainOf(m.FromAddr); if (d != null && !Webmail.Contains(d.Substring(1))) add("Block everyone at " + d.Substring(1) + "...", () => { Ask(w, m, true); if (after != null) after(); });
            }
            add("Report phishing...", () => ReportPhishing(w, m, after));
        }
        // big free-mail domains: blocking all of gmail.com is never what anyone means
        public static readonly HashSet<string> Webmail = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "gmail.com", "googlemail.com", "outlook.com", "hotmail.com", "live.com", "msn.com", "yahoo.com", "icloud.com", "me.com", "aol.com", "proton.me", "protonmail.com", "gmx.com", "gmx.de", "web.de", "mail.com", "yandex.com", "zoho.com", "hotmail.co.uk", "yahoo.co.uk", "btinternet.com" };

        // ---- sync: the "blocked" record (2.1). id = the value; the server ids travel with account addresses, not ids
        public static SyncType SyncType()
        {
            Func<IDictionary<string, object>, string, object> G = (f, k) => { object v; return f != null && f.TryGetValue(k, out v) ? v : null; };
            return new SyncType
            {
                Name = "blocked",
                Extract = c => c.P.Blocked.Where(b => Norm(b.Value) != null).Select(b => new KeyValuePair<string, Dictionary<string, object>>(b.Value, new Dictionary<string, object> { { "added", b.Added }, { "note", b.Note }, { "server", b.Server.Select(s => ServerOut(c, s)).Where(s => s != null).ToList() } })),
                Apply = (c, id, f) =>
                {
                    var v = Norm(id); if (v == null) return true;   // nothing sensible to keep
                    var b = c.P.Blocked.FirstOrDefault(x => x.Value == v); if (b == null) c.P.Blocked.Add(b = new BlockedSender { Value = v });
                    b.Added = SJson.S(G(f, "added")) ?? b.Added; b.Note = SJson.S(G(f, "note"));
                    var srv = SJson.L(G(f, "server")) ?? new List<string>(); var mine = new List<string>();
                    foreach (var s in srv) { var x = ServerIn(c, s); if (x != null) mine.Add(x); }
                    b.Server = mine; return true;
                },
                Delete = (c, id) => c.P.Blocked.RemoveAll(x => x.Value == Norm(id))
            };
        }
        static string ServerOut(SyncCtx c, string s) { var k = (s ?? "").Split(new[] { '|' }, 3); if (k.Length < 3) return null; var e = c.Email(k[0]); return e == null ? null : e + "|" + k[1] + "|" + k[2]; }
        static string ServerIn(SyncCtx c, string s) { var k = (s ?? "").Split(new[] { '|' }, 3); if (k.Length < 3) return null; bool missing; var id = c.AccountId(k[0], out missing); return id == null ? null : id + "|" + k[1] + "|" + k[2]; }
    }
}
