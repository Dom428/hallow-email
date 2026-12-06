// Hallow Email 1.8 - rules on the server, so they keep working while this PC is off. A rule can run on this PC (as before) or on the
// mail server too: Sieve through ManageSieve (your other scripts and the 1.6 automatic reply are kept - only our own marked block
// changes), Outlook / Microsoft 365 inbox rules (messageRules, MailboxSettings.ReadWrite) or Gmail filters (gmail.settings.basic).
// Before it's sent, Hallow Email shows what converts and what can't; whatever can't (a note on this PC, the inbox tab, conditions the
// server can't check) keeps running here. Each rule shows where it runs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace HallowEmail
{
    public static class ServerRules
    {
        public static readonly FeatureAuth Auth = new FeatureAuth("rlt", "rules on the server", "Settings > Rules > Run on the server")
        {
            Google = FeatureAuth.G("rules-google", "https://www.googleapis.com/auth/gmail.settings.basic", "In the Google Cloud console project you made for mail: APIs & Services > Library > Gmail API > Enable. Then OAuth consent screen > Data access (Scopes) > Add gmail.settings.basic."),
            Microsoft = FeatureAuth.M("rules-microsoft", "https://graph.microsoft.com/MailboxSettings.ReadWrite", "In the Microsoft Entra app registration you made for mail: API permissions > Add a permission > Microsoft Graph > Delegated > MailboxSettings.ReadWrite.")
        };
        public static readonly FeatureSpec Spec = new FeatureSpec { Name = "Rules on the server", Button = "Run on the server...", Thing = "your rules on the server", GooglePerm = "see and change your Gmail filters", MicrosoftPerm = "read and change your mailbox settings (inbox rules)", Auth = Auth,
            IsOn = a => Auth.Granted(a), SetOn = (a, on) => { }, TurnOff = (c, a) => Auth.Forget(a), State = a => null };
        public static string GraphApiOverride, GmailApiOverride;   // tests: the stand-ins
        static string GraphApi { get { return (GraphApiOverride ?? "https://graph.microsoft.com/v1.0").TrimEnd('/'); } }
        static string GmailApi { get { return (GmailApiOverride ?? "https://gmail.googleapis.com/gmail/v1").TrimEnd('/'); } }
        public static Func<Account, string> TokenOverride, PasswordFor;   // tests
        static string Token(Account a) { return TokenOverride != null ? TokenOverride(a) : Auth.Token(a); }

        static readonly HashSet<string> none = new HashSet<string>();
        public static HashSet<string> Done(Rule r) { return r.RunsOn == "server" && r.ServerDoes != null && r.On ? new HashSet<string>(r.ServerDoes) : none; }
        public static string Kind(Account a)
        {
            if (a == null) return null;
            if (GraphMail.Is(a) || a.Auth == OAuth.Microsoft.Id) return "graph";
            if (a.Auth == OAuth.Google.Id) return "gmail";
            if (a.Preset == "gmail" || a.Preset == "outlook" || a.Preset == "icloud" || a.Preset == "yahoo") return null;
            return "sieve";
        }
        public static string Who(string kind) { return kind == "graph" ? "Outlook (inbox rules)" : kind == "gmail" ? "Gmail (filters)" : kind == "sieve" ? "the mail server (Sieve)" : "this PC"; }
        public static string NotHere(Account a)
        {
            if (a == null) return "Pick which account this rule is for first - a rule for every account runs on this PC.";
            if (Kind(a) != null) return null;
            if (a.Preset == "gmail") return "Gmail filters need Google sign-in: change the account to \"Sign in with Google\" first.";
            if (a.Preset == "outlook") return "Outlook.com inbox rules need Microsoft sign-in: change the account to \"Sign in with Microsoft\" first.";
            return (a.Preset == "icloud" ? "iCloud" : "Yahoo") + " doesn't let other apps make server rules - the rule keeps running on this PC.";
        }

        // ---- what converts
        public class Conversion { public string Kind; public List<string> Does = new List<string>(); public List<string> DoesText = new List<string>(); public List<string> Cant = new List<string>(); public string Blocker; }
        public static Conversion Convert(Rule r, Account a, List<string> sieveCaps = null)
        {
            var cv = new Conversion { Kind = Kind(a) }; var why = NotHere(a);
            if (why != null) { cv.Blocker = why; return cv; }
            bool flags = cv.Kind != "sieve" || sieveCaps == null || sieveCaps.Contains("EXT:imap4flags") || sieveCaps.Contains("imap4flags");
            // conditions: every one must convert (dropping one would catch more mail than you asked for)
            if (r.HasAttachment.HasValue && cv.Kind == "sieve") { cv.Blocker = "Sieve can't check for attachments here, so this rule stays on this PC."; return cv; }
            if (r.HasAttachment == false && cv.Kind == "graph") { cv.Blocker = "Outlook inbox rules can't check for \"no attachment\", so this rule stays on this PC."; return cv; }
            Action<string, string> does = (k, t) => { cv.Does.Add(k); cv.DoesText.Add(t); };
            if (!string.IsNullOrEmpty(r.MoveTo)) does("move", "move to " + r.MoveTo);
            if (r.SkipInbox) does("archive", "skip the inbox (archive)");
            if (r.Delete) does("delete", "move to Trash");
            if (r.MarkRead) { if (flags) does("read", "mark as read"); else cv.Cant.Add("mark as read (this server's Sieve has no imap4flags)"); }
            if (r.Star) { if (cv.Kind == "graph") cv.Cant.Add("star it (Outlook inbox rules can't flag)"); else if (flags) does("star", "star it"); else cv.Cant.Add("star it (no imap4flags)"); }
            if (!string.IsNullOrEmpty(r.Label)) { if (flags) does("label", (cv.Kind == "graph" ? "category " : cv.Kind == "gmail" ? "label " : "keyword ") + r.Label); else cv.Cant.Add("label " + r.Label + " (no imap4flags)"); }
            if (r.Notify) cv.Cant.Add("notify me (only this PC can show a note)");
            if (!string.IsNullOrEmpty(r.Category)) cv.Cant.Add("show in " + Sorter.Title(r.Category) + " (the inbox tabs are on this PC)");
            if (cv.Does.Count == 0) cv.Blocker = "None of this rule's actions can run on " + Who(cv.Kind) + ", so it stays on this PC.";
            return cv;
        }
        public static string Note(Conversion cv) { return cv.Cant.Count == 0 ? null : "Stays on this PC: " + string.Join(", ", cv.Cant) + "."; }

        // ---- turn on / off for one rule; push = send the account's server rules again
        public static string RunOnServer(Profile p, Rule r, Account a, out Conversion cv)
        {
            cv = Convert(r, a); if (cv.Blocker != null) return cv.Blocker;
            r.Account = a.Id; r.RunsOn = "server"; r.ServerDoes = cv.Does.ToList(); r.ServerNote = Note(cv);
            var err = Push(p, a); if (err != null) { r.RunsOn = null; r.ServerDoes = new List<string>(); r.ServerNote = null; Push(p, a); }
            p.Save(); return err;
        }
        public static string RunHereOnly(Profile p, Rule r)
        {
            var a = p.Find(r.Account); r.RunsOn = null; r.ServerDoes = new List<string>(); r.ServerNote = null;
            var err = a == null ? null : Push(p, a, r); r.ServerId = null; p.Save(); return err;
        }
        // a deleted rule: off the server too
        public static string Forget(Profile p, Rule r) { if (r.RunsOn != "server") return null; var a = p.Find(r.Account); if (a == null) return null; r.RunsOn = null; return Push(p, a, r); }
        public static string Push(Profile p, Account a, Rule gone = null)
        {
            try
            {
                List<Rule> rules; lock (p) rules = p.Rules.Where(x => x.RunsOn == "server" && x.Account == a.Id).ToList();
                var k = Kind(a);
                if (k == "sieve") return PushSieve(p, a, rules);
                if (k == "graph") return PushGraph(a, rules, gone);
                if (k == "gmail") return PushGmail(a, rules, gone);
                return NotHere(a);
            }
            catch (Exception x) { return x.Message; }
        }

        // ---- Sieve: one marked block with every server rule of the account (plus its own require line at the top)
        public const string Begin = "# BEGIN Hallow Email rules", End = "# END Hallow Email rules";
        static readonly Regex Block = new Regex(@"(?m)^# BEGIN Hallow Email rules[^\n]*\n[\s\S]*?^# END Hallow Email rules[^\n]*(\r?\n)?");
        public static string Strip(string script) { return Block.Replace(script ?? "", ""); }
        static string Q(string s) { return "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", " ") + "\""; }
        public static string SieveRule(Rule r, string archive, string trash)
        {
            var conds = new List<string>();
            if (!string.IsNullOrEmpty(r.From)) conds.Add("address :contains \"from\" " + Q(r.From.Trim()));
            if (!string.IsNullOrEmpty(r.Subject)) conds.Add("header :contains \"subject\" " + Q(r.Subject.Trim()));
            if (!string.IsNullOrEmpty(r.To)) conds.Add("address :contains [\"to\", \"cc\"] " + Q(r.To.Trim()));
            if (!string.IsNullOrEmpty(r.ListId)) conds.Add("header :contains \"list-id\" " + Q(r.ListId.Trim()));
            var d = new HashSet<string>(r.ServerDoes ?? new List<string>()); var acts = new List<string>();
            if (d.Contains("read")) acts.Add("addflag \"\\\\Seen\";");
            if (d.Contains("star")) acts.Add("addflag \"\\\\Flagged\";");
            if (d.Contains("label")) acts.Add("addflag " + Q(CategoryList.Keyword(r.Label)) + ";");
            if (d.Contains("delete")) acts.Add("fileinto " + Q(trash) + ";");
            else if (d.Contains("move")) acts.Add("fileinto " + Q(r.MoveTo.Trim()) + ";");
            else if (d.Contains("archive")) acts.Add("fileinto " + Q(archive) + ";");
            return "# rule " + r.Id + ": " + (r.Name ?? "").Replace("\n", " ") + "\nif allof (" + string.Join(", ", conds) + ") {\n" + string.Join("", acts.Select(x => "    " + x + "\n")) + "}\n";
        }
        public static string ApplySieve(string script, List<Rule> rules, string archive, string trash) { return ApplySieve(script, rules, archive, trash, null, null); }
        // 2.1: blocked senders first (to Junk, then stop), then the rules
        public static string ApplySieve(string script, List<Rule> rules, string archive, string trash, List<BlockedSender> blocked, string junk)
        {
            var s = Strip(script ?? "").Replace("\r\n", "\n");
            var on = rules.Where(r => r.On).ToList(); var bl = blocked ?? new List<BlockedSender>(); if (on.Count == 0 && bl.Count == 0) return s;
            var reqs = new List<string> { "fileinto" }; if (on.Any(r => (r.ServerDoes ?? new List<string>()).Any(x => x == "read" || x == "star" || x == "label"))) reqs.Add("imap4flags");
            var top = Begin + " (requires)\nrequire [" + string.Join(", ", reqs.Select(Q)) + "];\n" + End + " (requires)\n";
            var body = Begin + " - " + on.Count + " rule" + (on.Count == 1 ? "" : "s") + ", set " + Cal.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "\n" + Blocking.SieveBlock(bl, junk ?? "Junk") + string.Concat(on.Select(r => SieveRule(r, archive, trash))) + End + "\n";
            var lead = SieveScript.Lead(s);
            return top + s.Substring(0, lead) + body + s.Substring(lead);
        }
        public static MailStore StoreForNames;   // the app's cache: the account's real Archive / Trash folder names
        static string Folder(Account a, string role, string fallback)
        {
            var s = StoreForNames; if (s == null) return fallback;
            var idx = s.Index(a.Id); lock (s.Lock) { var f = idx.Folders.FirstOrDefault(x => x.Role == role); return f == null ? fallback : f.Name; }
        }
        static string PushSieve(Profile p, Account a, List<Rule> rules)
        {
            var host = string.IsNullOrWhiteSpace(a.SieveHost) ? a.ImapHost : a.SieveHost.Trim(); var port = a.SievePort > 0 ? a.SievePort : SieveAutoReply.DefaultPort;
            var pw = PasswordFor != null ? PasswordFor(a) : Secrets.Get("pw:" + a.Id);
            using (var m = new ManageSieve())
            {
                try { m.Connect(host, port, a.UserName ?? a.Email, pw); } catch (SocketException) { return "No Sieve server answers at " + host + ":" + port + ", so the rule can't run on the server. It keeps running on this PC."; }
                if (!m.Caps.Contains("EXT:fileinto")) return "This server's Sieve can't file mail into folders (no \"fileinto\"), so the rule stays on this PC.";
                // drop what the server can't do now that we know its extensions
                foreach (var r in rules) { var cv = Convert(r, a, m.Caps); r.ServerDoes = cv.Does.ToList(); r.ServerNote = Note(cv); }
                var list = m.List(); var act = list.FirstOrDefault(x => x.Value);
                var name = act.Key ?? SieveScript.ScriptName; var cur = act.Key == null ? "" : m.Get(act.Key);
                List<BlockedSender> bl; lock (p) bl = p.Blocked.ToList();   // 2.1
                if (act.Key == null && rules.Count == 0 && bl.Count == 0) return null;
                var next = ApplySieve(cur, rules, Folder(a, "archive", "Archive"), Folder(a, "trash", "Trash"), bl, Folder(a, "junk", "Junk"));
                m.Put(name, next); if (act.Key == null) m.Activate(name);
                return null;
            }
        }

        // ---- Outlook / Microsoft 365 inbox rules (messageRules)
        internal static CalResp G(Account a, string method, string path, object body)
        {
            var r = CalHttp.Send(method, path.StartsWith("http") ? path : GraphApi + path, "Bearer " + Token(a), body == null ? null : CalHttp.Json(body), "application/json", "Accept", "application/json");
            if (r.Status == 401) throw new CalAuthException("Microsoft didn't accept the permission for rules (401) - allow it again in Settings > Rules."); return r;
        }
        internal static string FolderId(Account a, string name, string wellKnown)
        {
            if (wellKnown != null) { var w = G(a, "GET", "/me/mailFolders/" + wellKnown + "?$select=id", null); if (w.Ok) return CalHttp.S(w.Json, "id"); }
            if (name == null) return null;
            var r = G(a, "GET", "/me/mailFolders?$top=200&$select=id,displayName", null); if (!r.Ok) return null;
            var hit = CalHttp.A(r.Json, "value").FirstOrDefault(x => string.Equals(CalHttp.S(x, "displayName"), name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (hit != null) return CalHttp.S(hit, "id");
            var mk = G(a, "POST", "/me/mailFolders", new Dictionary<string, object> { { "displayName", name.Trim() } }); return mk.Ok ? CalHttp.S(mk.Json, "id") : null;
        }
        public static Dictionary<string, object> GraphRule(Account a, Rule r, int seq, Func<string, string, string> folder)
        {
            var c = new Dictionary<string, object>(); var x = new Dictionary<string, object>(); var d = new HashSet<string>(r.ServerDoes ?? new List<string>());
            if (!string.IsNullOrEmpty(r.From)) c["senderContains"] = new[] { r.From.Trim() };
            if (!string.IsNullOrEmpty(r.Subject)) c["subjectContains"] = new[] { r.Subject.Trim() };
            if (!string.IsNullOrEmpty(r.To)) c["recipientContains"] = new[] { r.To.Trim() };
            if (!string.IsNullOrEmpty(r.ListId)) c["headerContains"] = new[] { r.ListId.Trim() };
            if (r.HasAttachment == true) c["hasAttachments"] = true;
            if (d.Contains("read")) x["markAsRead"] = true;
            if (d.Contains("label")) x["assignCategories"] = new[] { r.Label };
            if (d.Contains("delete")) x["delete"] = true;
            else if (d.Contains("move")) { var id = folder(r.MoveTo, null); if (id == null) throw new InvalidOperationException("Outlook has no folder called " + r.MoveTo + " and didn't let Hallow Email make one."); x["moveToFolder"] = id; }
            else if (d.Contains("archive")) { var id = folder("Archive", "archive"); if (id != null) x["moveToFolder"] = id; }
            x["stopProcessingRules"] = false;
            return new Dictionary<string, object> { { "displayName", "Hallow Email: " + (r.Name ?? "Rule") }, { "sequence", seq }, { "isEnabled", r.On }, { "conditions", c }, { "actions", x } };
        }
        static string PushGraph(Account a, List<Rule> rules, Rule gone)
        {
            const string path = "/me/mailFolders/inbox/messageRules";
            if (gone != null && gone.ServerId != null) { var d = G(a, "DELETE", path + "/" + Uri.EscapeDataString(gone.ServerId), null); if (!d.Ok && d.Status != 404) return CalHttp.Err(d, "Outlook"); gone.ServerId = null; }
            int seq = 10;
            foreach (var r in rules)
            {
                var body = GraphRule(a, r, seq++, (n, wk) => FolderId(a, n, wk));
                CalResp res = null;
                if (r.ServerId != null) { res = G(a, "PATCH", path + "/" + Uri.EscapeDataString(r.ServerId), body); if (res.Status == 404) r.ServerId = null; }
                if (r.ServerId == null) res = G(a, "POST", path, body);
                if (!res.Ok) return CalHttp.Err(res, "Outlook");
                r.ServerId = CalHttp.S(res.Json, "id") ?? r.ServerId;
            }
            return null;
        }

        // ---- Gmail filters (they can't be changed in place: an edit is delete + create)
        internal static CalResp M(Account a, string method, string path, object body)
        {
            var r = CalHttp.Send(method, GmailApi + path, "Bearer " + Token(a), body == null ? null : CalHttp.Json(body), "application/json", "Accept", "application/json");
            if (r.Status == 401) throw new CalAuthException("Google didn't accept the permission for filters (401) - allow it again in Settings > Rules."); return r;
        }
        internal static string LabelId(Account a, string name, Dictionary<string, string> cache)
        {
            string id; if (cache.TryGetValue(name.ToLowerInvariant(), out id)) return id;
            var mk = M(a, "POST", "/users/me/labels", new Dictionary<string, object> { { "name", name }, { "labelListVisibility", "labelShow" }, { "messageListVisibility", "show" } });
            if (!mk.Ok) throw new InvalidOperationException(CalHttp.Err(mk, "Gmail"));
            id = CalHttp.S(mk.Json, "id"); cache[name.ToLowerInvariant()] = id; return id;
        }
        public static Dictionary<string, object> GmailFilter(Rule r, Func<string, string> label)
        {
            var c = new Dictionary<string, object>(); var add = new List<string>(); var rem = new List<string>(); var d = new HashSet<string>(r.ServerDoes ?? new List<string>()); var q = new List<string>();
            if (!string.IsNullOrEmpty(r.From)) c["from"] = r.From.Trim();
            if (!string.IsNullOrEmpty(r.To)) c["to"] = r.To.Trim();
            if (!string.IsNullOrEmpty(r.Subject)) c["subject"] = r.Subject.Trim();
            if (!string.IsNullOrEmpty(r.ListId)) q.Add("list:" + r.ListId.Trim());
            if (r.HasAttachment == true) c["hasAttachment"] = true; if (r.HasAttachment == false) q.Add("-has:attachment");
            if (q.Count > 0) c["query"] = string.Join(" ", q);
            if (d.Contains("delete")) add.Add("TRASH");
            else { if (d.Contains("move")) { add.Add(label(r.MoveTo.Trim())); rem.Add("INBOX"); } else if (d.Contains("archive")) rem.Add("INBOX"); }
            if (d.Contains("read")) rem.Add("UNREAD"); if (d.Contains("star")) add.Add("STARRED"); if (d.Contains("label")) add.Add(label(r.Label.Trim()));
            var act = new Dictionary<string, object>(); if (add.Count > 0) act["addLabelIds"] = add.Distinct().ToArray(); if (rem.Count > 0) act["removeLabelIds"] = rem.Distinct().ToArray();
            return new Dictionary<string, object> { { "criteria", c }, { "action", act } };
        }
        static string PushGmail(Account a, List<Rule> rules, Rule gone)
        {
            const string path = "/users/me/settings/filters";
            Action<Rule> drop = r => { if (r.ServerId == null) return; var d = M(a, "DELETE", path + "/" + Uri.EscapeDataString(r.ServerId), null); if (!d.Ok && d.Status != 404) throw new InvalidOperationException(CalHttp.Err(d, "Gmail")); r.ServerId = null; };
            if (gone != null) drop(gone);
            var labels = new Dictionary<string, string>();
            var lr = M(a, "GET", "/users/me/labels", null); if (lr.Ok) foreach (var l in CalHttp.A(lr.Json, "labels")) { var n = CalHttp.S(l, "name"); if (n != null) labels[n.ToLowerInvariant()] = CalHttp.S(l, "id"); }
            foreach (var r in rules)
            {
                drop(r); if (!r.On) continue;
                var res = M(a, "POST", path, GmailFilter(r, n => LabelId(a, n, labels)));
                if (!res.Ok) return CalHttp.Err(res, "Gmail");
                r.ServerId = CalHttp.S(res.Json, "id");
            }
            return null;
        }

        // ---- the Rules page: where it runs, and the "Run on the server" dialog
        public static FrameworkElement Badge(Profile p, Rule r)
        {
            if (r.RunsOn != "server") return Ui.Pill("This PC", "Muted", "PanelHi");
            var a = p.Find(r.Account); return Ui.Pill("Server - " + (a == null ? "?" : Who(Kind(a))), "Green", "PanelHi");
        }
        public static Window Dialog(MainWindow w, Rule r, Action done)
        {
            var c = w.c; var win = Dialogs.Make("Hallow Email", 500, w); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = sp;
            sp.Children.Add(Ui.T("Run \"" + r.Name + "\" on the server", 15, true, null, 6));
            sp.Children.Add(Ui.Muted("Then it works even while this PC is off - on your phone, on the web, everywhere.", 12, 10));
            var acc = new ComboBox { Style = Ui.S("Combo"), Margin = new Thickness(0, 0, 0, 10) };
            foreach (var a in c.P.Accounts) { var it = new ComboBoxItem { Content = a.Display + "  -  " + a.Email, Tag = a, Style = Ui.S("ComboItem") }; acc.Items.Add(it); if (a.Id == r.Account) acc.SelectedItem = it; }
            if (acc.SelectedItem == null && acc.Items.Count > 0) acc.SelectedIndex = 0;
            if (r.Account == null) { sp.Children.Add(Ui.Muted("Which account's server? (The rule then only looks at that account's mail.)", 11.5, 4)); sp.Children.Add(acc); }
            var plan = new StackPanel(); sp.Children.Add(plan);
            var msg = Ui.Muted("", 12); msg.TextWrapping = TextWrapping.Wrap; msg.Margin = new Thickness(0, 8, 0, 0); sp.Children.Add(msg);
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            Button go = null;
            Action show = () =>
            {
                plan.Children.Clear(); var a = acc.SelectedItem == null ? null : (Account)((ComboBoxItem)acc.SelectedItem).Tag; var cv = Convert(r, a);
                if (cv.Blocker != null) { var t = Ui.Muted(cv.Blocker, 12.5, 6); t.Foreground = Ui.R("Amber"); plan.Children.Add(t); if (go != null) go.IsEnabled = false; return; }
                plan.Children.Add(Ui.T(Who(cv.Kind) + " will:", 12.5, true, null, 4));
                foreach (var d in cv.DoesText) plan.Children.Add(Ui.Muted("  -  " + d, 12.5, 2));
                if (cv.Cant.Count > 0) { var t = Ui.T("Keeps running on this PC:", 12.5, true, null, 4); t.Margin = new Thickness(0, 8, 0, 4); plan.Children.Add(t); foreach (var d in cv.Cant) plan.Children.Add(Ui.Muted("  -  " + d, 12.5, 2)); }
                if (Auth.Needs(a) && !Auth.Granted(a)) plan.Children.Add(Ui.Muted("The first time, " + (a.Auth == OAuth.Google.Id ? "Google" : "Microsoft") + " is asked for one more permission (" + (a.Auth == OAuth.Google.Id ? "gmail.settings.basic" : "MailboxSettings.ReadWrite") + ").", 11.5, 0));
                if (go != null) go.IsEnabled = true;
            };
            acc.SelectionChanged += (s, e) => show();
            row.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            go = Ui.Btn("Run on the server", () =>
            {
                var a = (Account)((ComboBoxItem)acc.SelectedItem).Tag;
                if (Auth.Needs(a) && !Auth.Granted(a) && TokenOverride == null) { FeatureWindow.Make(win, c, a, Spec).ShowDialog(); if (!Auth.Granted(a)) { msg.Text = "The rule needs that permission to run on the server."; return; } }
                msg.Text = "Sending it to the server..."; go.IsEnabled = false; var ui = win.Dispatcher;
                new Thread(() =>
                {
                    Conversion cv; string err; try { err = RunOnServer(c.P, r, a, out cv); } catch (Exception x) { err = x.Message; }
                    ui.BeginInvoke(new Action(() => { if (err != null) { msg.Text = "It stays on this PC: " + err; msg.Foreground = Ui.R("Red"); go.IsEnabled = true; return; } w.Say("\"" + r.Name + "\" now runs on the server."); win.Close(); if (done != null) done(); }));
                }) { IsBackground = true }.Start();
            }, true);
            go.Margin = new Thickness(0); row.Children.Add(go); sp.Children.Add(row);
            show(); return win;
        }
        public static void Back(MainWindow w, Rule r, Action done)
        {
            if (!Dialogs.Confirm(w, "Run \"" + r.Name + "\" on this PC only?", "It's taken off the server; this PC runs all of it again (while it's on).", "This PC only", false)) return;
            var c = w.c; var ui = w.Dispatcher;
            new Thread(() => { var err = RunHereOnly(c.P, r); ui.BeginInvoke(new Action(() => { w.Say(err == null ? "\"" + r.Name + "\" runs on this PC only now." : "Changed here, but the server said: " + err); if (done != null) done(); })); }) { IsBackground = true }.Start();
        }
        public static void PushLater(Controller c, Rule r)
        {
            if (r.RunsOn != "server") return; var a = c.P.Find(r.Account); if (a == null) return;
            ThreadPool.QueueUserWorkItem(_ => { var cv = Convert(r, a); if (cv.Blocker == null) { r.ServerDoes = cv.Does.ToList(); r.ServerNote = Note(cv); } var err = Push(c.P, a); c.P.Save(); if (err != null) c.Log("server rules: " + err); });
        }
    }
}
