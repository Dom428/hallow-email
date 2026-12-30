// Hallow Email 1.6 - automatic replies ("out of office"), per account, set on the server so they answer even while this PC is off:
//  - Microsoft 365 / Outlook.com: Graph mailboxSettings.automaticRepliesSetting (MailboxSettings.ReadWrite) - a message for people
//    inside your organisation and another for everyone else
//  - Gmail: settings.updateVacation (gmail.settings.basic) - one message, optionally only to your contacts
//  - other mail hosts: a Sieve "vacation" rule over ManageSieve (port 4190, RFC 5804). Your own Sieve rules stay as they are: Hallow
//    Email only adds or removes its own marked block ("# BEGIN Hallow Email" ... "# END Hallow Email").
//  - anything else: says plainly it can't be done from here.
// While one is on, a banner sits above the mail list with "Turn off". Each permission is asked for only when you first set one.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HallowEmail
{
    [DataContract]
    public class AutoReply
    {
        [DataMember] public string Account; [DataMember] public bool On;
        [DataMember] public string Start, End;           // local wall time "yyyy-MM-ddTHH:mm:ss", or null = from now on / until you turn it off
        [DataMember] public string Subject, Inside, Outside;
        [DataMember] public string Audience = "all";    // who outside gets a reply: none, contacts, all
        [DataMember] public string Synced;               // when the server last took it
        public bool ActiveAt(DateTime now) { if (!On) return false; var s = Cal.ParseWall(Start); var e = Cal.ParseWall(End); return (Start == null || s <= now) && (End == null || e > now); }
        public AutoReply Copy() { return Json.Read<AutoReply>(Json.Bytes(this)); }
    }

    public static class AutoReplyAuth
    {
        public static readonly FeatureAuth Auth = new FeatureAuth("art", "automatic replies", "Settings > Accounts > Automatic replies...")
        {
            Google = FeatureAuth.G("vacation-google", "https://www.googleapis.com/auth/gmail.settings.basic", "In the Google Cloud console project you made for mail: APIs & Services > Library > Gmail API > Enable. Then OAuth consent screen > Data access (Scopes) > Add \".../auth/gmail.settings.basic\"."),
            Microsoft = FeatureAuth.M("vacation-microsoft", "https://graph.microsoft.com/MailboxSettings.ReadWrite", "In the Microsoft Entra app registration you made for mail: API permissions > Add a permission > Microsoft Graph > Delegated > MailboxSettings.ReadWrite.")
        };
    }

    public abstract class AutoReplyProvider
    {
        public Account A; public abstract string Who { get; }
        public virtual bool Separate { get { return false; } }       // a second message for people outside your organisation
        public virtual bool ContactsOnly { get { return false; } }   // "only reply to my contacts"
        public abstract AutoReply Get();
        public abstract string Set(AutoReply r);                    // error or null
        public static AutoReplyProvider For(Account a)
        {
            if (a.Auth == OAuth.Microsoft.Id) return new GraphAutoReply(a);
            if (a.Auth == OAuth.Google.Id) return new GmailAutoReply(a);
            return new SieveAutoReply(a);
        }
        public static string NotHere(Account a)
        {
            if (a.Auth == OAuth.Microsoft.Id || a.Auth == OAuth.Google.Id) return null;
            if (a.Preset == "gmail") return "Gmail's automatic replies need Google sign-in: change the account to \"Sign in with Google\" (Edit) first, or set them on gmail.com.";
            if (a.Preset == "outlook") return "Outlook.com's automatic replies need Microsoft sign-in: change the account to \"Sign in with Microsoft\" (Edit) first, or set them on outlook.com.";
            if (a.Preset == "icloud") return "iCloud Mail doesn't let other apps set automatic replies. Set them on icloud.com/mail (Settings > Vacation).";
            if (a.Preset == "yahoo") return "Yahoo doesn't let other apps set automatic replies. Set them on mail.yahoo.com (Settings > Vacation response).";
            return null;   // try ManageSieve
        }
        protected static string Wall(DateTime d) { return Cal.Wall(d); }
    }

    public class GraphAutoReply : AutoReplyProvider
    {
        public static string ApiOverride; static string Api { get { return (ApiOverride ?? "https://graph.microsoft.com/v1.0").TrimEnd('/'); } }
        readonly Func<string> token;
        public GraphAutoReply(Account a, Func<string> token = null) { A = a; this.token = token ?? (() => AutoReplyAuth.Auth.Token(a)); }
        public override string Who { get { return "Microsoft"; } }
        public override bool Separate { get { return true; } }
        public override bool ContactsOnly { get { return true; } }
        CalResp G(string method, object body) { var r = CalHttp.Send(method, Api + "/me/mailboxSettings", "Bearer " + token(), body == null ? null : CalHttp.Json(body), "application/json", "Accept", "application/json"); if (r.Status == 401) throw new CalAuthException("Microsoft didn't accept the sign-in for automatic replies - allow access again."); return r; }
        static DateTime? When(object o) { var s = CalHttp.S(o, "dateTime"); DateTime d; if (s == null || !DateTime.TryParse(s.Length > 19 ? s.Substring(0, 19) : s, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return null; var tz = CalHttp.S(o, "timeZone"); var z = tz == null || tz == "UTC" ? TimeZoneInfo.Utc : Invites.Zone(tz) ?? TimeZoneInfo.Utc; return Cal.ToWall(Cal.ToUtc(d, z), Cal.Zone); }
        public override AutoReply Get()
        {
            var r = G("GET", null); if (!r.Ok) throw new Exception(CalHttp.Err(r, Who));
            var s = CalHttp.O(r.Json, "automaticRepliesSetting"); var st = CalHttp.S(s, "status") ?? "disabled";
            var a = new AutoReply { Account = A.Id, On = st != "disabled", Inside = Html.ToText(CalHttp.S(s, "internalReplyMessage")), Outside = Html.ToText(CalHttp.S(s, "externalReplyMessage")) };
            var aud = CalHttp.S(s, "externalAudience"); a.Audience = aud == "none" ? "none" : aud == "contactsOnly" ? "contacts" : "all";
            if (st == "scheduled") { var b = When(CalHttp.O(s, "scheduledStartDateTime")); var e = When(CalHttp.O(s, "scheduledEndDateTime")); a.Start = b == null ? null : Wall(b.Value); a.End = e == null ? null : Wall(e.Value); }
            return a;
        }
        public override string Set(AutoReply a)
        {
            var s = new Dictionary<string, object> { { "status", !a.On ? "disabled" : a.Start != null || a.End != null ? "scheduled" : "alwaysEnabled" },
                { "externalAudience", a.Audience == "none" ? "none" : a.Audience == "contacts" ? "contactsOnly" : "all" },
                { "internalReplyMessage", Html.FromText(a.Inside) }, { "externalReplyMessage", Html.FromText(string.IsNullOrWhiteSpace(a.Outside) ? a.Inside : a.Outside) } };
            if (a.On && (a.Start != null || a.End != null))
            {
                var b = a.Start == null ? Cal.Now : Cal.ParseWall(a.Start); var e = a.End == null ? b.AddYears(1) : Cal.ParseWall(a.End);
                s["scheduledStartDateTime"] = new Dictionary<string, object> { { "dateTime", Cal.ToUtc(b, Cal.Zone).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) }, { "timeZone", "UTC" } };
                s["scheduledEndDateTime"] = new Dictionary<string, object> { { "dateTime", Cal.ToUtc(e, Cal.Zone).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) }, { "timeZone", "UTC" } };
            }
            var r = G("PATCH", new Dictionary<string, object> { { "automaticRepliesSetting", s } });
            return r.Ok ? null : CalHttp.Err(r, Who);
        }
    }

    public class GmailAutoReply : AutoReplyProvider
    {
        public static string ApiOverride; static string Api { get { return (ApiOverride ?? "https://gmail.googleapis.com/gmail/v1").TrimEnd('/'); } }
        readonly Func<string> token;
        public GmailAutoReply(Account a, Func<string> token = null) { A = a; this.token = token ?? (() => AutoReplyAuth.Auth.Token(a)); }
        public override string Who { get { return "Gmail"; } }
        public override bool ContactsOnly { get { return true; } }
        CalResp G(string method, object body) { var r = CalHttp.Send(method, Api + "/users/me/settings/vacation", "Bearer " + token(), body == null ? null : CalHttp.Json(body), "application/json", "Accept", "application/json"); if (r.Status == 401) throw new CalAuthException("Google didn't accept the sign-in for automatic replies - allow access again."); return r; }
        static long Ms(DateTime wall) { return (long)(Cal.ToUtc(wall, Cal.Zone).UtcDateTime - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }
        static DateTime FromMs(string s) { long ms; return long.TryParse(s, out ms) ? Cal.ToWall(new DateTimeOffset(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms)), Cal.Zone) : DateTime.MinValue; }
        public override AutoReply Get()
        {
            var r = G("GET", null); if (!r.Ok) throw new Exception(CalHttp.Err(r, Who)); var j = r.Json;
            var a = new AutoReply { Account = A.Id, On = CalHttp.B(j, "enableAutoReply"), Subject = CalHttp.S(j, "responseSubject"), Inside = CalHttp.S(j, "responseBodyPlainText") ?? Html.ToText(CalHttp.S(j, "responseBodyHtml")), Audience = CalHttp.B(j, "restrictToContacts") ? "contacts" : "all" };
            var st = Convert.ToString(j.ContainsKey("startTime") ? j["startTime"] : null); var en = Convert.ToString(j.ContainsKey("endTime") ? j["endTime"] : null);
            if (!string.IsNullOrEmpty(st)) a.Start = Wall(FromMs(st)); if (!string.IsNullOrEmpty(en)) a.End = Wall(FromMs(en));
            return a;
        }
        public override string Set(AutoReply a)
        {
            var d = new Dictionary<string, object> { { "enableAutoReply", a.On }, { "responseSubject", a.Subject ?? "" }, { "responseBodyPlainText", a.Inside ?? "" }, { "restrictToContacts", a.Audience == "contacts" }, { "restrictToDomain", false } };
            if (a.Start != null) d["startTime"] = Ms(Cal.ParseWall(a.Start)).ToString(CultureInfo.InvariantCulture);
            if (a.End != null) d["endTime"] = Ms(Cal.ParseWall(a.End)).ToString(CultureInfo.InvariantCulture);
            var r = G("PUT", d); return r.Ok ? null : CalHttp.Err(r, Who);
        }
    }

    // ---------------- ManageSieve (RFC 5804): just enough to read, change and activate one script
    public class ManageSieve : IDisposable
    {
        public static bool AllowPlainForTests;   // tests: the stand-in on 127.0.0.1 has no TLS
        TcpClient tcp; Stream s; StreamReader rd; public List<string> Caps = new List<string>(); public string Implementation;
        public static int TimeoutMs = 15000;
        public void Connect(string host, int port, string user, string password)
        {
            tcp = new TcpClient(); var ar = tcp.BeginConnect(host, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(TimeoutMs)) throw new IOException("The Sieve server at " + host + ":" + port + " didn't answer.");
            tcp.EndConnect(ar); tcp.ReceiveTimeout = TimeoutMs; tcp.SendTimeout = TimeoutMs;
            s = tcp.GetStream(); rd = new StreamReader(s, new UTF8Encoding(false));
            ReadCaps(Response());
            if (Caps.Contains("STARTTLS"))
            {
                Send("STARTTLS"); Ok(Response());
                var ssl = new SslStream(tcp.GetStream(), false); ssl.AuthenticateAsClient(host); s = ssl; rd = new StreamReader(s, new UTF8Encoding(false));
                ReadCaps(Response());   // the server says its capabilities again after TLS
            }
            else if (!(AllowPlainForTests && (host == "127.0.0.1" || host == "localhost"))) throw new IOException("The Sieve server doesn't offer encryption (STARTTLS), so Hallow Email won't send your password to it.");
            var sasl = Convert.ToBase64String(Encoding.UTF8.GetBytes("\0" + user + "\0" + password));
            Send("AUTHENTICATE \"PLAIN\" \"" + sasl + "\"");
            var r = Response(); if (!r.Ok) throw new CalAuthException("The Sieve server didn't accept the app password" + (r.Text != null ? " (" + r.Text + ")" : "") + ".");
        }
        void ReadCaps(Resp r) { Caps.Clear(); foreach (var l in r.Lines) { var m = Regex.Match(l, "^\"([^\"]+)\"(?:\\s+\"([^\"]*)\")?"); if (!m.Success) continue; var k = m.Groups[1].Value.ToUpperInvariant(); Caps.Add(k); if (k == "IMPLEMENTATION") Implementation = m.Groups[2].Value; if (k == "SIEVE") foreach (var x in m.Groups[2].Value.Split(' ')) Caps.Add("EXT:" + x.ToLowerInvariant()); } }
        public class Resp { public bool Ok; public string Text; public List<string> Lines = new List<string>(); public string Literal; }
        void Send(string line) { var b = Encoding.UTF8.GetBytes(line + "\r\n"); s.Write(b, 0, b.Length); s.Flush(); }
        Resp Response()
        {
            var r = new Resp();
            while (true)
            {
                var l = rd.ReadLine(); if (l == null) throw new IOException("The Sieve server closed the connection.");
                var lit = Regex.Match(l, @"^\{(\d+)\+?\}$");
                if (lit.Success) { var n = int.Parse(lit.Groups[1].Value); var buf = new char[n]; int got = 0; while (got < n) { var k = rd.Read(buf, got, n - got); if (k <= 0) break; got += k; } r.Literal = new string(buf, 0, got); rd.ReadLine(); continue; }
                var up = l.ToUpperInvariant();
                if (up.StartsWith("OK") || up.StartsWith("NO") || up.StartsWith("BYE")) { r.Ok = up.StartsWith("OK"); var q = Regex.Match(l, "\"((?:[^\"\\\\]|\\\\.)*)\"\\s*$"); r.Text = q.Success ? q.Groups[1].Value : null; return r; }
                r.Lines.Add(l);
            }
        }
        static void Ok(Resp r) { if (!r.Ok) throw new IOException("The Sieve server said no" + (r.Text != null ? ": " + r.Text : ".")); }
        static string Lit(string text) { return "{" + Encoding.UTF8.GetByteCount(text) + "+}\r\n" + text; }
        public List<KeyValuePair<string, bool>> List()
        {
            Send("LISTSCRIPTS"); var r = Response(); Ok(r);
            return r.Lines.Select(l => Regex.Match(l, "^\"((?:[^\"\\\\]|\\\\.)*)\"(\\s+ACTIVE)?", RegexOptions.IgnoreCase)).Where(m => m.Success).Select(m => new KeyValuePair<string, bool>(m.Groups[1].Value, m.Groups[2].Success)).ToList();
        }
        public string Get(string name) { Send("GETSCRIPT \"" + name + "\""); var r = Response(); Ok(r); return r.Literal ?? ""; }
        public void Put(string name, string script) { Send("PUTSCRIPT \"" + name + "\" " + Lit(script)); Ok(Response()); }
        public void Activate(string name) { Send("SETACTIVE \"" + name + "\""); Ok(Response()); }
        public void Dispose() { try { if (s != null) { Send("LOGOUT"); Response(); } } catch { } try { if (tcp != null) tcp.Close(); } catch { } }
    }

    // the Sieve script text: our block in, our block out - nothing else in your script changes
    public static class SieveScript
    {
        public const string Begin = "# BEGIN Hallow Email", End = "# END Hallow Email", ScriptName = "hallow-email";
        // 1.8: not the server rules block ("# BEGIN Hallow Email rules", ServerRules180.cs) - each part keeps out of the other's way
        static readonly Regex Block = new Regex(@"(?m)^# BEGIN Hallow Email(?! rules)[^\n]*\n[\s\S]*?^# END Hallow Email(?! rules)[^\n]*(\r?\n)?");
        static readonly Regex LeadRx = new Regex(@"^(?:[ \t]*(?:#(?! BEGIN Hallow Email -| BEGIN Hallow Email rules -)[^\n]*)?\n|[ \t]*require\s[^;]*;[ \t]*\n?)*");
        public static int Lead(string s) { return LeadRx.Match(s ?? "").Length; }   // where the requires (and comments) at the top end
        public static string Strip(string script) { return Block.Replace(script ?? "", ""); }
        static string Q(string s) { return "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r\n", "\n") + "\""; }
        public static string Rule(AutoReply a, string me)
        {
            var sb = new StringBuilder(); var conds = new List<string>();
            if (a.Start != null) conds.Add("currentdate :value \"ge\" \"iso8601\" " + Q(Cal.ParseWall(a.Start).ToString("yyyy-MM-dd'T'HH:mm:ss")));
            if (a.End != null) conds.Add("currentdate :value \"lt\" \"iso8601\" " + Q(Cal.ParseWall(a.End).ToString("yyyy-MM-dd'T'HH:mm:ss")));
            var vac = "vacation :days 1" + (string.IsNullOrWhiteSpace(a.Subject) ? "" : " :subject " + Q(a.Subject)) + (me != null ? " :addresses [" + Q(me) + "]" : "") + " " + Q(a.Inside ?? "") + ";";
            if (conds.Count == 0) sb.Append(vac).Append("\n");
            else sb.Append("if allof(").Append(string.Join(", ", conds)).Append(") {\n    ").Append(vac).Append("\n}\n");
            return sb.ToString();
        }
        // the new script: our require line at the very top (Sieve wants requires first), our rule right after your own requires
        public static string Apply(string script, AutoReply a, string me)
        {
            var s = Strip(script ?? "").Replace("\r\n", "\n");
            if (!a.On) return s;
            var lead = LeadRx.Match(s);
            var reqs = new List<string> { "vacation" }; if (a.Start != null || a.End != null) { reqs.Add("date"); reqs.Add("relational"); }
            var top = Begin + " (requires)\nrequire [" + string.Join(", ", reqs.Select(Q)) + "];\n" + End + " (requires)\n";
            var rule = Begin + " - automatic reply, set " + Cal.Now.ToString("yyyy-MM-dd") + "\n" + Rule(a, me) + End + "\n";
            return top + s.Substring(0, lead.Length) + rule + s.Substring(lead.Length);
        }
        public static AutoReply Read(string script)
        {
            var m = Regex.Match(script ?? "", @"(?m)^# BEGIN Hallow Email - automatic reply[^\n]*\n([\s\S]*?)^# END Hallow Email"); if (!m.Success) return null;
            var a = new AutoReply { On = true }; var body = m.Groups[1].Value;
            var ge = Regex.Match(body, "\"ge\" \"iso8601\" \"([^\"]+)\""); if (ge.Success) a.Start = ge.Groups[1].Value;
            var lt = Regex.Match(body, "\"lt\" \"iso8601\" \"([^\"]+)\""); if (lt.Success) a.End = lt.Groups[1].Value;
            var sub = Regex.Match(body, ":subject \"((?:[^\"\\\\]|\\\\.)*)\""); if (sub.Success) a.Subject = Regex.Unescape(sub.Groups[1].Value);
            var msg = Regex.Match(body, "\"((?:[^\"\\\\]|\\\\.)*)\";\\s*\\n"); if (msg.Success) a.Inside = msg.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\");
            return a;
        }
    }

    public class SieveAutoReply : AutoReplyProvider
    {
        public static int DefaultPort = 4190;
        public override string Who { get { return "The Sieve server"; } }
        readonly string host, user, password; readonly int port;
        public SieveAutoReply(Account a, string password = null)
        {
            A = a; host = string.IsNullOrWhiteSpace(a.SieveHost) ? a.ImapHost : a.SieveHost.Trim(); port = a.SievePort > 0 ? a.SievePort : DefaultPort;
            user = a.UserName ?? a.Email; this.password = password ?? Secrets.Get("pw:" + a.Id);
        }
        ManageSieve Open() { var m = new ManageSieve(); try { m.Connect(host, port, user, password); } catch (SocketException) { m.Dispose(); throw new IOException("No Sieve server answers at " + host + ":" + port + ", so automatic replies can't be set from here. Set them in your mail host's web mail."); } catch { m.Dispose(); throw; } return m; }
        public override AutoReply Get()
        {
            using (var m = Open())
            {
                var act = m.List().FirstOrDefault(x => x.Value); if (act.Key == null) return new AutoReply { Account = A.Id };
                var a = SieveScript.Read(m.Get(act.Key)) ?? new AutoReply(); a.Account = A.Id; return a;
            }
        }
        public override string Set(AutoReply a)
        {
            using (var m = Open())
            {
                if (a.On && !m.Caps.Contains("EXT:vacation")) return "This server's Sieve doesn't have the \"vacation\" extension, so it can't send automatic replies.";
                var list = m.List(); var act = list.FirstOrDefault(x => x.Value);
                var name = act.Key ?? SieveScript.ScriptName; var cur = act.Key == null ? "" : m.Get(act.Key);
                var next = SieveScript.Apply(cur, a, A.Email);
                if (act.Key == null && !a.On) return null;   // nothing of ours there, nothing to turn off
                m.Put(name, next); if (act.Key == null) m.Activate(name);
                return null;
            }
        }
    }

    // plain text <-> the bit of HTML Graph and Gmail keep
    public static class Html
    {
        public static string ToText(string h) { if (string.IsNullOrEmpty(h)) return h; var t = Regex.Replace(h, @"<(br|/p|/div)[^>]*>", "\n", RegexOptions.IgnoreCase); t = Regex.Replace(t, "<[^>]+>", ""); return System.Net.WebUtility.HtmlDecode(t).Trim(); }
        public static string FromText(string t) { return "<p>" + System.Net.WebUtility.HtmlEncode(t ?? "").Replace("\r\n", "\n").Replace("\n", "<br>") + "</p>"; }
    }

    // ---------------- the dialog and the banner
    public static class AutoReplies
    {
        public static AutoReply Of(Profile p, string account) { lock (p) return p.AutoReplies.FirstOrDefault(r => r.Account == account); }
        public static List<AutoReply> Active(Profile p, DateTime now) { lock (p) return p.AutoReplies.Where(r => r.ActiveAt(now) && p.Accounts.Any(a => a.Id == r.Account)).ToList(); }
        public static void Keep(Profile p, AutoReply r) { lock (p) { p.AutoReplies.RemoveAll(x => x.Account == r.Account); p.AutoReplies.Add(r); } p.Save(); }
        public static Func<Account, AutoReplyProvider> Factory = AutoReplyProvider.For;   // tests
        public static string Save(Controller c, Account a, AutoReply r)
        {
            string err; try { err = Factory(a).Set(r); } catch (Exception e) { err = e.Message; }
            if (err != null) return err;
            r.Account = a.Id; r.Synced = Cal.Wall(DateTime.Now); Keep(c.P, r); c.Log("automatic replies " + (r.On ? "on" : "off")); return null;
        }
        public static void Open(MainWindow owner, Account a)
        {
            bool asked = AutoReplyAuth.Auth.For(a) != null && !AutoReplyAuth.Auth.Granted(a);
            Make(owner, owner.c, a).ShowDialog();
            if (asked && AutoReplyAuth.Auth.Granted(a)) Make(owner, owner.c, a).ShowDialog();   // allowed: now the settings themselves
            if (owner.IsVisible) owner.BuildPage();
        }
        public static Window Make(Window owner, Controller c, Account a)
        {
            var w = Dialogs.Make("Hallow Email", 580, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; w.Content = sp;
            sp.Children.Add(Ui.T("Automatic replies for " + a.Email, 16, true, null, 6));
            var why = AutoReplyProvider.NotHere(a);
            if (why != null) { sp.Children.Add(Ui.Muted(why, 12.5, 6)); var cl = Ui.Btn("Close", () => w.Close(), true); cl.HorizontalAlignment = HorizontalAlignment.Right; sp.Children.Add(cl); return w; }
            var auth = AutoReplyAuth.Auth; var p = auth.For(a);
            if (p != null && !auth.Granted(a) && FeatureSpec.AutoGrant == null)
            {
                var spec = Spec(c); var fw = FeatureWindow.Make(owner, c, a, spec); fw.Closed += (o, e) => { }; return fw;
            }
            var prov = Factory(a); var cur = Of(c.P, a.Id) ?? new AutoReply { Account = a.Id, Inside = "Thanks for your email. I'm away until {date} and will reply when I'm back." };
            var work = cur.Copy();
            sp.Children.Add(Ui.Muted(p != null ? "Set on " + prov.Who + "'s side, so it answers even while this PC is off." : "Set as a Sieve rule on your mail server (your own rules stay as they are), so it answers even while this PC is off.", 12, 10));
            var on = Ui.Switch("Send automatic replies", work.On, null); sp.Children.Add(on);
            var timed = Ui.Switch("Only during this time", work.Start != null || work.End != null, null); timed.Margin = new Thickness(0, 8, 0, 4); sp.Children.Add(timed);
            var dates = new WrapPanel { Margin = new Thickness(26, 0, 0, 6) };
            var now = Cal.Now; var st = work.Start != null ? Cal.ParseWall(work.Start) : now.Date.AddDays(1).AddHours(8); var en = work.End != null ? Cal.ParseWall(work.End) : now.Date.AddDays(8).AddHours(8);
            var sField = Ui.Field(st.ToString("yyyy-MM-dd HH:mm"), 150); var eField = Ui.Field(en.ToString("yyyy-MM-dd HH:mm"), 150);
            System.Windows.Automation.AutomationProperties.SetName(sField, "Start"); System.Windows.Automation.AutomationProperties.SetName(eField, "End");
            var fl = Ui.Muted("From", 12); fl.VerticalAlignment = VerticalAlignment.Center; fl.Margin = new Thickness(0, 0, 8, 0); dates.Children.Add(fl); dates.Children.Add(sField);
            var tl = Ui.Muted("to", 12); tl.VerticalAlignment = VerticalAlignment.Center; tl.Margin = new Thickness(10, 0, 8, 0); dates.Children.Add(tl); dates.Children.Add(eField);
            sp.Children.Add(dates);
            TextBox subj = null; if (!prov.Separate) { sp.Children.Add(Ui.Muted("Subject (optional)", 11.5, 4)); subj = Ui.Field(work.Subject ?? ""); sp.Children.Add(subj); }
            var il = Ui.Muted(prov.Separate ? "Reply to people in my organisation" : "Reply", 11.5, 4); il.Margin = new Thickness(0, 10, 0, 4); sp.Children.Add(il);
            var inside = Ui.Field(work.Inside ?? ""); inside.AcceptsReturn = true; inside.TextWrapping = TextWrapping.Wrap; inside.MinHeight = 70; TemplatesPage.Multi(inside); sp.Children.Add(inside);
            TextBox outside = null; ComboBox aud = null;
            if (prov.Separate)
            {
                var ol = Ui.Muted("Reply to people outside my organisation", 11.5, 4); ol.Margin = new Thickness(0, 10, 0, 4); sp.Children.Add(ol);
                outside = Ui.Field(work.Outside ?? ""); outside.AcceptsReturn = true; outside.TextWrapping = TextWrapping.Wrap; outside.MinHeight = 60; TemplatesPage.Multi(outside); sp.Children.Add(outside);
            }
            if (prov.ContactsOnly)
            {
                aud = new ComboBox { Style = Ui.S("Combo"), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 260 };
                foreach (var o in (prov.Separate ? new[] { new[] { "all", "Outside: reply to everyone" }, new[] { "contacts", "Outside: only my contacts" }, new[] { "none", "Outside: nobody" } } : new[] { new[] { "all", "Reply to everyone" }, new[] { "contacts", "Only reply to my contacts" } }))
                { var it = new ComboBoxItem { Content = o[1], Tag = o[0], Style = Ui.S("ComboItem") }; aud.Items.Add(it); if (o[0] == work.Audience) aud.SelectedItem = it; }
                if (aud.SelectedItem == null) aud.SelectedIndex = 0; sp.Children.Add(aud);
            }
            sp.Children.Add(Ui.Muted("{date} becomes the end date.", 11, 0));
            var status = Ui.Muted("", 12); status.Margin = new Thickness(0, 10, 0, 0); sp.Children.Add(status);
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            row.Children.Add(Ui.Btn("Cancel", () => w.Close()));
            row.Children.Add(Ui.Btn("Save automatic replies", () =>
            {
                DateTime s1, e1; var fmt = new[] { "yyyy-MM-dd HH:mm", "yyyy-MM-dd" };
                bool t = timed.IsChecked == true;
                if (t && (!DateTime.TryParseExact(sField.Text.Trim(), fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out s1) || !DateTime.TryParseExact(eField.Text.Trim(), fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out e1))) { status.Text = "Write the dates like 2026-12-20 08:00."; status.Foreground = Ui.R("Red"); return; }
                if (t && !(DateTime.TryParseExact(sField.Text.Trim(), fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out s1) && DateTime.TryParseExact(eField.Text.Trim(), fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out e1) && e1 > s1)) { status.Text = "The end has to be after the start."; status.Foreground = Ui.R("Red"); return; }
                DateTime.TryParseExact(sField.Text.Trim(), fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out s1); DateTime.TryParseExact(eField.Text.Trim(), fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out e1);
                var r = new AutoReply { Account = a.Id, On = on.IsChecked == true, Start = t ? Cal.Wall(s1) : null, End = t ? Cal.Wall(e1) : null, Subject = subj == null ? null : subj.Text.Trim(), Audience = aud == null ? "all" : (string)((ComboBoxItem)aud.SelectedItem).Tag };
                Func<string, string> fill = x => (x ?? "").Replace("{date}", t ? e1.ToString("dddd d MMMM") : "later");
                r.Inside = fill(inside.Text); r.Outside = outside == null ? null : fill(outside.Text);
                if (r.On && string.IsNullOrWhiteSpace(r.Inside)) { status.Text = "Write the reply first."; status.Foreground = Ui.R("Red"); return; }
                status.Text = "Saving..."; status.Foreground = Ui.R("Muted");
                ThreadPool.QueueUserWorkItem(_ => { var err = Save(c, a, r); w.Dispatcher.BeginInvoke(new Action(() => { if (err != null) { status.Text = err; status.Foreground = Ui.R("Red"); return; } if (c.Main != null) c.Main.Say(r.On ? "Automatic replies are on for " + a.Email + "." : "Automatic replies are off for " + a.Email + "."); w.Close(); })); });
            }, true));
            sp.Children.Add(row);
            return w;
        }
        public static FeatureSpec Spec(Controller c)
        {
            return new FeatureSpec
            {
                Name = "Automatic replies", Button = "Automatic replies...", Thing = "your automatic replies", Auth = AutoReplyAuth.Auth,
                GooglePerm = "See, edit, create or change your email settings and filters in Gmail (basic settings)", MicrosoftPerm = "Read and write your mailbox settings (MailboxSettings.ReadWrite)",
                IsOn = a => AutoReplyAuth.Auth.Granted(a), SetOn = (a, on) => { }, NotHere = AutoReplyProvider.NotHere,
                State = a => { var r = Of(c.P, a.Id); return r != null && r.On ? "on" : "off"; },
                TurnOff = (cc, a) => { AutoReplyAuth.Auth.Forget(a); }
            };
        }
        // above the mail list while one is on
        public static FrameworkElement Banner(MainWindow w)
        {
            var on = Active(w.c.P, Cal.Now); if (on.Count == 0) return null;
            var dp = new DockPanel();
            var off = Ui.Ghost("Turn off", () =>
            {
                if (!Dialogs.Confirm(w, "Turn off automatic replies?", "People who write to " + string.Join(", ", on.Select(r => { var a = w.c.P.Find(r.Account); return a == null ? "" : a.Email; })) + " won't get your away message any more.", "Turn off", false)) return;
                foreach (var r in on) { var a = w.c.P.Find(r.Account); if (a == null) continue; var x = r.Copy(); x.On = false; var err = Save(w.c, a, x); if (err != null) { w.Say(err); return; } }
                w.Say("Automatic replies are off."); w.BuildPage();
            });
            off.Margin = new Thickness(8, -5, 0, -5); DockPanel.SetDock(off, Dock.Right); dp.Children.Add(off);
            var ic = Icons.Make("paper-plane", 12, Ui.R("Amber")); ic.Margin = new Thickness(0, 0, 8, 0); ic.VerticalAlignment = VerticalAlignment.Center; dp.Children.Add(ic);
            var first = on[0]; var acc = w.c.P.Find(first.Account);
            var t = Ui.T("Automatic replies are on" + (on.Count == 1 && acc != null ? " for " + acc.Display : " for " + on.Count + " accounts") + (first.End != null ? " until " + Cal.ParseWall(first.End).ToString("ddd d MMM HH:mm") : ""), 12, true); t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; t.TextWrapping = TextWrapping.NoWrap;
            dp.Children.Add(t);
            return new Border { Background = Ui.R("AmberBg"), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 6, 8, 6), Margin = new Thickness(0, 0, 0, 6), Child = dp };
        }
    }
}
