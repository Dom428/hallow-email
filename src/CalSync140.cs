// Hallow Email 1.4 - two-way calendar sync, per account, only once you turn the calendar on for it (Settings > Accounts > Calendar...):
//  - CalDAV (iCloud, Fastmail, Yahoo, your own server) with the account's app password
//  - Google Calendar and Outlook / Microsoft 365 (Graph) with a SEPARATE sign-in that asks only for the calendar ("crt:<account>" in
//    secrets.dat), using the client ID you registered for mail. Mail keeps working whether or not you ever grant it.
// Edits made here are marked Dirty and sent on the next sync (so they wait while you're offline). If an event changed here AND on the
// server since the last sync, it's a conflict: the event shows both and you pick (Keep mine / Keep theirs).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Xml;

namespace HallowEmail
{
    public class CalAuthException : Exception { public CalAuthException(string m) : base(m) { } }

    public class CalResp
    {
        public int Status; public string Body, ETag, Location;
        public bool Ok { get { return Status >= 200 && Status < 300; } }
        Dictionary<string, object> json;
        public Dictionary<string, object> Json { get { if (json == null) { try { json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 }.Deserialize<Dictionary<string, object>>(Body ?? ""); } catch { } if (json == null) json = new Dictionary<string, object>(); } return json; } }
    }

    public static class CalHttp
    {
        public static int TimeoutMs = 20000;
        // one request; network trouble throws (the sync then says "offline" and keeps your edits for later)
        public static CalResp Send(string method, string url, string auth, string body, string contentType, params string[] headers)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            bool retried = false;
            for (int hop = 0; ; hop++)
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = method; req.UserAgent = "HallowEmail"; req.Timeout = TimeoutMs; req.ReadWriteTimeout = TimeoutMs; req.AllowAutoRedirect = false; req.ServicePoint.Expect100Continue = false;
                if (auth != null) req.Headers[HttpRequestHeader.Authorization] = auth;
                for (int i = 0; i + 1 < headers.Length; i += 2) { if (headers[i + 1] == null) continue; if (headers[i] == "Accept") req.Accept = headers[i + 1]; else req.Headers[headers[i]] = headers[i + 1]; }
                if (body != null)
                {
                    var b = Encoding.UTF8.GetBytes(body); req.ContentType = contentType ?? "application/json"; req.ContentLength = b.Length;
                    using (var s = req.GetRequestStream()) s.Write(b, 0, b.Length);
                }
                else if (method != "GET" && method != "DELETE" && method != "HEAD") req.ContentLength = 0;
                HttpWebResponse resp;
                try { resp = (HttpWebResponse)req.GetResponse(); }
                catch (WebException e)
                {
                    resp = e.Response as HttpWebResponse;
                    // a kept-alive connection the server had already closed: the request never got there, so once more on a new one
                    if (resp == null && e.Status == WebExceptionStatus.KeepAliveFailure && !retried) { retried = true; hop--; continue; }
                    if (resp == null) throw;
                }
                using (resp)
                {
                    var r = new CalResp { Status = (int)resp.StatusCode, ETag = resp.Headers["ETag"], Location = resp.Headers["Location"] };
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) r.Body = sr.ReadToEnd();
                    if ((r.Status == 301 || r.Status == 302 || r.Status == 307 || r.Status == 308) && r.Location != null && hop < 5) { url = new Uri(new Uri(url), r.Location).AbsoluteUri; continue; }
                    return r;
                }
            }
        }
        public static string Basic(string user, string pw) { return "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes((user ?? "") + ":" + (pw ?? ""))); }
        public static string Json(object o) { return new JavaScriptSerializer().Serialize(o); }
        public static Dictionary<string, object> O(object d, string k) { var x = d as Dictionary<string, object>; object v; return x != null && x.TryGetValue(k, out v) ? v as Dictionary<string, object> : null; }
        public static List<object> A(object d, string k)
        {
            var x = d as Dictionary<string, object>; object v; var r = new List<object>();
            if (x != null && x.TryGetValue(k, out v) && v is IEnumerable && !(v is string)) foreach (var o in (IEnumerable)v) r.Add(o);
            return r;
        }
        public static string S(object d, string k) { return Http.Str(d as Dictionary<string, object>, k); }
        public static bool B(object d, string k) { var x = d as Dictionary<string, object>; object v; return x != null && x.TryGetValue(k, out v) && v is bool && (bool)v; }
        public static string Err(CalResp r, string who)
        {
            if (r.Status == 401 || r.Status == 403) return who + " didn't accept the sign-in (" + r.Status + ").";
            var m = S(O(r.Json, "error"), "message") ?? S(r.Json, "error_description");
            return who + " answered " + r.Status + (m != null ? ": " + m.Split('\n')[0] : ".");
        }
    }

    public class PullResult
    {
        public bool Unchanged; public List<CalItem> Items = new List<CalItem>();
        public HashSet<string> Present;   // every event the server has (a full listing) - anything else of ours with a RemoteId is gone
        public List<string> Gone = new List<string>();
        public string Tag, SyncToken; public bool ResetToken;
    }
    public class PushResult { public bool Conflict; public string Error, RemoteId, ETag; }

    public abstract class CalProvider
    {
        public Account A;
        public abstract string Kind { get; }
        public abstract string Who { get; }
        public abstract List<CalCalendar> Discover();
        public abstract PullResult Pull(CalCalendar c, CalStore s);
        public abstract CalItem Get(CalCalendar c, string remoteId);
        public abstract PushResult Put(CalCalendar c, CalEvent master, List<CalEvent> exceptions);
        public abstract PushResult Remove(CalCalendar c, CalEvent master);
        protected void Auth(CalResp r) { if (r.Status == 401) throw new CalAuthException(Who + " didn't accept the sign-in. Settings > Accounts > Calendar... to sign in again."); }
    }

    // ---------------- the calendar sign-in (separate from mail: only the calendar scope, only when you ask)
    public static class CalAuth
    {
        public static readonly OAuthProvider Google = new OAuthProvider { Id = "cal-google", Name = "Google", AuthUrl = OAuth.Google.AuthUrl, TokenUrl = OAuth.Google.TokenUrl, Scope = "https://www.googleapis.com/auth/calendar",
            ConsoleHelp = "In the Google Cloud console project you made for mail: APIs & Services > Library > Google Calendar API > Enable. Then OAuth consent screen > Data access (Scopes) > Add \".../auth/calendar\"." };
        public static readonly OAuthProvider Microsoft = new OAuthProvider { Id = "cal-microsoft", Name = "Microsoft", AuthUrl = OAuth.Microsoft.AuthUrl, TokenUrl = OAuth.Microsoft.TokenUrl, Scope = "https://graph.microsoft.com/Calendars.ReadWrite offline_access",
            ConsoleHelp = "In the Microsoft Entra app registration you made for mail: API permissions > Add a permission > Microsoft Graph > Delegated > Calendars.ReadWrite." };
        public static OAuthProvider For(Account a) { return a == null ? null : a.Auth == OAuth.Google.Id ? Google : a.Auth == OAuth.Microsoft.Id ? Microsoft : null; }
        public static string Kind(Account a) { return a.Auth == OAuth.Google.Id ? "google" : a.Auth == OAuth.Microsoft.Id ? "graph" : "caldav"; }
        public static bool Granted(Account a) { return For(a) == null || Secrets.Has("crt:" + a.Id); }
        static readonly Dictionary<string, OAuth.Tokens> tokens = new Dictionary<string, OAuth.Tokens>();
        public static void Forget(Account a) { lock (tokens) tokens.Remove(a.Id); Secrets.Set("crt:" + a.Id, null); }
        public static string Token(Account a)
        {
            var p = For(a); OAuth.Tokens t; lock (tokens) tokens.TryGetValue(a.Id, out t);
            if (t != null && t.Access != null && t.Expires > DateTime.UtcNow) return t.Access;
            var rt = Secrets.Get("crt:" + a.Id); if (rt == null) throw new CalAuthException("Calendar access isn't granted yet. Settings > Accounts > Calendar... to allow it.");
            t = OAuth.Refresh(p, a.OAuthClientId, Secrets.Get("cs:" + a.Id), rt);
            if (t.Access == null) throw new CalAuthException("Sign in to the calendar again (Settings > Accounts > Calendar...): " + t.Error);
            if (t.Refresh != rt) Secrets.Set("crt:" + a.Id, t.Refresh);
            lock (tokens) tokens[a.Id] = t; return t.Access;
        }
        // the browser sign-in that grants the calendar scope; returns an error or null
        public static string Grant(Account a, Action<string> openBrowser, CancellationToken ct)
        {
            var p = For(a); if (p == null) return "This account signs in with a password - its calendar uses CalDAV instead.";
            if (string.IsNullOrEmpty(a.OAuthClientId)) return "This account has no client ID.";
            var t = OAuth.SignIn(p, a.OAuthClientId, Secrets.Get("cs:" + a.Id), a.Email, openBrowser, ct);
            if (t.Error != null) return t.Error; if (t.Refresh == null) return "The sign-in didn't give Hallow Email a lasting token. Try again.";
            Secrets.Set("crt:" + a.Id, t.Refresh); lock (tokens) tokens[a.Id] = t; return null;
        }
    }

    // ---------------- CalDAV (RFC 4791)
    public class CalDavProvider : CalProvider
    {
        public override string Kind { get { return "caldav"; } }
        public override string Who { get { return "The calendar server"; } }
        readonly string auth, start;
        public CalDavProvider(Account a, string password = null)
        {
            A = a; start = UrlFor(a);
            auth = CalHttp.Basic(string.IsNullOrWhiteSpace(a.CalUser) ? (a.UserName ?? a.Email) : a.CalUser, password ?? Secrets.Get("pw:" + a.Id));
        }
        public static string UrlFor(Account a)
        {
            if (!string.IsNullOrWhiteSpace(a.CalDavUrl)) return a.CalDavUrl.Trim();
            var u = Preset(a.Preset); if (u != null) return u;
            var dom = (a.Email ?? "").Split('@').Last().ToLowerInvariant();
            if (dom == "fastmail.com" || dom == "fastmail.fm") return "https://caldav.fastmail.com/";
            if (dom == "icloud.com" || dom == "me.com" || dom == "mac.com") return "https://caldav.icloud.com/";
            return "https://" + dom + "/.well-known/caldav";
        }
        public static string Preset(string preset) { return preset == "icloud" ? "https://caldav.icloud.com/" : preset == "fastmail" ? "https://caldav.fastmail.com/" : preset == "yahoo" ? "https://caldav.calendar.yahoo.com/" : null; }
        const string Ns = "xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\" xmlns:cs=\"http://calendarserver.org/ns/\" xmlns:ic=\"http://apple.com/ns/ical/\"";
        CalResp Dav(string method, string url, string body, string depth)
        {
            var r = CalHttp.Send(method, url, auth, body, "application/xml; charset=utf-8", "Depth", depth); Auth(r); return r;
        }
        static string Prop(string inner) { return "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind " + Ns + "><d:prop>" + inner + "</d:prop></d:propfind>"; }
        public class DavResp { public string Href; public Dictionary<string, XmlElement> Props = new Dictionary<string, XmlElement>(); }
        public static List<DavResp> Multi(string xml, string baseUrl)
        {
            var l = new List<DavResp>(); var doc = new XmlDocument();
            try { using (var xr = XmlReader.Create(new StringReader(xml ?? ""), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null })) doc.Load(xr); } catch { return l; }
            foreach (XmlElement r in doc.GetElementsByTagName("response", "DAV:"))
            {
                var d = new DavResp(); var h = Kid(r, "href"); if (h == null) continue; d.Href = Abs(baseUrl, h.InnerText.Trim());
                foreach (var ps in r.ChildNodes.OfType<XmlElement>().Where(x => x.LocalName == "propstat"))
                {
                    var st = Kid(ps, "status"); if (st != null && !Regex.IsMatch(st.InnerText, @"\s2\d\d\b")) continue;
                    var prop = Kid(ps, "prop"); if (prop != null) foreach (var p in prop.ChildNodes.OfType<XmlElement>()) d.Props[p.LocalName] = p;
                }
                l.Add(d);
            }
            return l;
        }
        static XmlElement Kid(XmlElement e, string local) { return e == null ? null : e.ChildNodes.OfType<XmlElement>().FirstOrDefault(x => x.LocalName == local); }
        static string HrefIn(XmlElement e) { var h = e == null ? null : e.GetElementsByTagName("href", "DAV:").OfType<XmlElement>().FirstOrDefault(); return h == null ? null : h.InnerText.Trim(); }
        public static string Abs(string baseUrl, string href) { try { return new Uri(new Uri(baseUrl), href).AbsoluteUri; } catch { return href; } }
        static string Text(DavResp d, string k) { XmlElement e; return d.Props.TryGetValue(k, out e) ? e.InnerText.Trim() : null; }

        public override List<CalCalendar> Discover()
        {
            var r = Dav("PROPFIND", start, Prop("<d:current-user-principal/>"), "0");
            if (r.Status == 404 && start.EndsWith("/.well-known/caldav")) throw new Exception("No CalDAV server found at " + start + " - set the calendar address in Settings > Accounts > Calendar...");
            if (r.Status != 207) throw new Exception(CalHttp.Err(r, Who));
            var me = Multi(r.Body, start).FirstOrDefault(); string principal = start;
            XmlElement cup; if (me != null && me.Props.TryGetValue("current-user-principal", out cup) && HrefIn(cup) != null) principal = Abs(start, HrefIn(cup));
            var r2 = Dav("PROPFIND", principal, Prop("<c:calendar-home-set/>"), "0"); string home = principal;
            var hs = Multi(r2.Body, principal).FirstOrDefault(); XmlElement he; if (hs != null && hs.Props.TryGetValue("calendar-home-set", out he) && HrefIn(he) != null) home = Abs(principal, HrefIn(he));
            var r3 = Dav("PROPFIND", home, Prop("<d:resourcetype/><d:displayname/><ic:calendar-color/><cs:getctag/><c:supported-calendar-component-set/><d:current-user-privilege-set/><d:owner/>"), "1");
            if (r3.Status != 207) throw new Exception(CalHttp.Err(r3, Who));
            var l = new List<CalCalendar>();
            foreach (var d in Multi(r3.Body, home))
            {
                XmlElement rt; if (!d.Props.TryGetValue("resourcetype", out rt) || Kid(rt, "calendar") == null) continue;
                XmlElement comps; if (d.Props.TryGetValue("supported-calendar-component-set", out comps))
                {
                    var names = comps.ChildNodes.OfType<XmlElement>().Select(x => (x.GetAttribute("name") ?? "").ToUpperInvariant()).ToList();
                    if (names.Count > 0 && !names.Contains("VEVENT")) continue;
                }
                bool ro = false; XmlElement priv; if (d.Props.TryGetValue("current-user-privilege-set", out priv)) { var all = priv.GetElementsByTagName("*").OfType<XmlElement>().Select(x => x.LocalName).ToList(); ro = !all.Contains("write") && !all.Contains("write-content") && !all.Contains("all"); }
                var color = Text(d, "calendar-color"); if (color != null && Regex.IsMatch(color, "^#[0-9A-Fa-f]{6}")) color = color.Substring(0, 7); else color = null;
                // 1.7: owned by another principal = shared with you
                string owner = null; XmlElement ow; if (d.Props.TryGetValue("owner", out ow) && HrefIn(ow) != null) owner = Abs(home, HrefIn(ow));
                bool shared = owner != null && owner.TrimEnd('/') != principal.TrimEnd('/');
                l.Add(new CalCalendar { Kind = Kind, RemoteId = d.Href, Name = Text(d, "displayname") ?? "Calendar", Color = color, ReadOnly = ro, Shared = shared, Owner = shared ? OwnerName(owner) : null });
            }
            return l;
        }
        static string OwnerName(string principalUrl) { var p = principalUrl.TrimEnd('/'); var n = Uri.UnescapeDataString(p.Substring(p.LastIndexOf('/') + 1)); return n.Length == 0 ? null : n; }
        public override PullResult Pull(CalCalendar c, CalStore s)
        {
            var r0 = Dav("PROPFIND", c.RemoteId, Prop("<cs:getctag/>"), "0");
            var me = Multi(r0.Body, c.RemoteId).FirstOrDefault(); var ctag = me == null ? null : Text(me, "getctag");
            if (ctag != null && ctag == c.CTag) return new PullResult { Unchanged = true };
            var q = "<?xml version=\"1.0\" encoding=\"utf-8\"?><c:calendar-query " + Ns + "><d:prop><d:getetag/></d:prop><c:filter><c:comp-filter name=\"VCALENDAR\"><c:comp-filter name=\"VEVENT\"/></c:comp-filter></c:filter></c:calendar-query>";
            var r = Dav("REPORT", c.RemoteId, q, "1");
            if (r.Status != 207) throw new Exception(CalHttp.Err(r, Who));
            var list = Multi(r.Body, c.RemoteId).Where(d => d.Href.TrimEnd('/') != c.RemoteId.TrimEnd('/')).ToList();
            var res = new PullResult { Present = new HashSet<string>(list.Select(d => d.Href)), Tag = ctag };
            Dictionary<string, string> mine; lock (s.Lock) mine = s.Data.Events.Where(e => e.CalendarId == c.Id && e.MasterId == null && e.RemoteId != null).GroupBy(e => e.RemoteId).ToDictionary(g => g.Key, g => g.First().ETag);
            var need = list.Where(d => { string et; return !mine.TryGetValue(d.Href, out et) || et != Text(d, "getetag"); }).Select(d => d.Href).ToList();
            for (int i = 0; i < need.Count; i += 50)
            {
                var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?><c:calendar-multiget " + Ns + "><d:prop><d:getetag/><c:calendar-data/></d:prop>");
                foreach (var h in need.Skip(i).Take(50)) sb.Append("<d:href>").Append(SecurityElement.Escape(new Uri(h).AbsolutePath)).Append("</d:href>");
                sb.Append("</c:calendar-multiget>");
                var m = Dav("REPORT", c.RemoteId, sb.ToString(), "1");
                if (m.Status != 207) throw new Exception(CalHttp.Err(m, Who));
                foreach (var d in Multi(m.Body, c.RemoteId))
                {
                    var data = Text(d, "calendar-data"); if (data == null) continue;
                    var it = CalIcs.Parse(data).FirstOrDefault(); if (it == null || it.Master == null) continue;
                    it.RemoteId = d.Href; it.ETag = Text(d, "getetag"); res.Items.Add(it);
                }
            }
            return res;
        }
        public override CalItem Get(CalCalendar c, string remoteId)
        {
            var r = CalHttp.Send("GET", remoteId, auth, null, null, "Accept", "text/calendar"); Auth(r);
            if (!r.Ok) return null;
            var it = CalIcs.Parse(r.Body).FirstOrDefault(); if (it == null) return null; it.RemoteId = remoteId; it.ETag = r.ETag; return it;
        }
        public override PushResult Put(CalCalendar c, CalEvent m, List<CalEvent> ex)
        {
            var url = m.RemoteId ?? c.RemoteId.TrimEnd('/') + "/" + Regex.Replace(m.Uid ?? Cal.NewId(), @"[^A-Za-z0-9_.-]", "_") + ".ics";
            var r = CalHttp.Send("PUT", url, auth, CalIcs.ToIcs(m, ex), "text/calendar; charset=utf-8", m.RemoteId != null && m.ETag != null ? "If-Match" : "If-None-Match", m.RemoteId != null && m.ETag != null ? m.ETag : "*"); Auth(r);
            if (r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok) return new PushResult { Error = CalHttp.Err(r, Who) };
            return new PushResult { RemoteId = url, ETag = r.ETag };
        }
        public override PushResult Remove(CalCalendar c, CalEvent m)
        {
            var r = CalHttp.Send("DELETE", m.RemoteId, auth, null, null, "If-Match", m.ETag); Auth(r);
            if (r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok && r.Status != 404 && r.Status != 410) return new PushResult { Error = CalHttp.Err(r, Who) };
            return new PushResult();
        }
    }

    // ---------------- Google Calendar API v3
    public class GoogleCalProvider : CalProvider
    {
        public static string ApiOverride;   // tests: the fake on 127.0.0.1
        static string Api { get { return (ApiOverride ?? "https://www.googleapis.com/calendar/v3").TrimEnd('/'); } }
        public override string Kind { get { return "google"; } }
        public override string Who { get { return "Google Calendar"; } }
        readonly Func<string> token;
        public GoogleCalProvider(Account a, Func<string> token = null) { A = a; this.token = token ?? (() => CalAuth.Token(a)); }
        static string E(string s) { return Uri.EscapeDataString(s ?? ""); }
        CalResp G(string method, string path, object body, string ifMatch = null)
        {
            var r = CalHttp.Send(method, path.StartsWith("http") ? path : Api + path, "Bearer " + token(), body == null ? null : CalHttp.Json(body), "application/json", "If-Match", ifMatch, "Accept", "application/json"); Auth(r); return r;
        }
        public override List<CalCalendar> Discover()
        {
            var r = G("GET", "/users/me/calendarList?maxResults=250", null); if (!r.Ok) throw new Exception(CalHttp.Err(r, Who));
            return CalHttp.A(r.Json, "items").Select(x => new CalCalendar { Kind = Kind, RemoteId = CalHttp.S(x, "id"), Name = CalHttp.S(x, "summaryOverride") ?? CalHttp.S(x, "summary") ?? "Calendar",
                Color = Hex(CalHttp.S(x, "backgroundColor")), ReadOnly = CalHttp.S(x, "accessRole") != "owner" && CalHttp.S(x, "accessRole") != "writer",
                // 1.7: someone's calendar shared with you (a person's address, not yours and not a group / holiday calendar)
                Shared = CalHttp.S(x, "accessRole") != "owner" && !CalHttp.B(x, "primary") && (CalHttp.S(x, "id") ?? "").Contains("@") && !(CalHttp.S(x, "id") ?? "").Contains("calendar.google.com") && !(CalHttp.S(x, "id") ?? "").Contains("@group."),
                Owner = CalHttp.S(x, "accessRole") != "owner" ? CalHttp.S(x, "id") : null, OnlineProviders = OnlineMeetings.GoogleProviders(x) }).ToList();
        }
        static string Hex(string c) { return c != null && Regex.IsMatch(c, "^#[0-9A-Fa-f]{6}$") ? c.ToUpperInvariant() : null; }
        public override PullResult Pull(CalCalendar c, CalStore s)
        {
            var res = new PullResult(); var raw = new List<object>(); string page = null; bool full = c.SyncToken == null;
            while (true)
            {
                var path = "/calendars/" + E(c.RemoteId) + "/events?maxResults=250" + (full ? "" : "&syncToken=" + E(c.SyncToken)) + (page != null ? "&pageToken=" + E(page) : "");
                var r = G("GET", path, null);
                if (r.Status == 410 && !full) { full = true; page = null; raw.Clear(); res.ResetToken = true; continue; }   // the token expired: start over
                if (!r.Ok) throw new Exception(CalHttp.Err(r, Who));
                raw.AddRange(CalHttp.A(r.Json, "items"));
                page = CalHttp.S(r.Json, "nextPageToken"); if (page == null) { res.SyncToken = CalHttp.S(r.Json, "nextSyncToken"); break; }
            }
            // a series' version = its own ETag + its changed meetings' ETags (one meeting can change while the series' ETag stays)
            var kids = raw.Where(x => CalHttp.S(x, "recurringEventId") != null).GroupBy(x => CalHttp.S(x, "recurringEventId")).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var x in raw.Where(x => CalHttp.S(x, "recurringEventId") == null))
            {
                var id = CalHttp.S(x, "id"); List<object> mine; kids.TryGetValue(id, out mine); kids.Remove(id);
                if (CalHttp.S(x, "status") == "cancelled") { res.Gone.Add(id); continue; }
                CalItem it;
                if (!full && (mine != null || CalHttp.A(x, "recurrence").Count > 0)) { it = Get(c, id); if (it == null) continue; }   // only what changed came: fetch the whole series
                else { it = new CalItem { RemoteId = id, ETag = CalHttp.S(x, "etag"), Version = Ver(x, mine) }; it.Events.Add(From(x)); if (mine != null) foreach (var k in mine) AddException(it, k); }
                res.Items.Add(it);
            }
            foreach (var g in kids)   // only meetings of a series changed: fetch the whole series
            {
                if (res.Gone.Contains(g.Key)) continue; var it = Get(c, g.Key); if (it != null) res.Items.Add(it);
            }
            if (full) res.Present = new HashSet<string>(res.Items.Select(i => i.RemoteId));
            return res;
        }
        static string Ver(object master, List<object> kids)
        {
            var e = CalHttp.S(master, "etag"); if (kids == null || kids.Count == 0) return e;
            return e + "|" + string.Join(",", kids.Select(k => CalHttp.S(k, "id") + "=" + CalHttp.S(k, "etag")).OrderBy(k => k, StringComparer.Ordinal));
        }
        void AddException(CalItem it, object x)
        {
            var m = it.Master; var ost = CalHttp.O(x, "originalStartTime"); var rec = When(ost, m.AllDay, m.TzId); if (rec == null) return;
            if (CalHttp.S(x, "status") == "cancelled") { if (!m.ExDates.Contains(rec)) m.ExDates.Add(rec); return; }
            var e = From(x); e.RecurrenceId = rec; e.Uid = m.Uid; e.Rrule = null; it.Events.Add(e);
        }
        public override CalItem Get(CalCalendar c, string id)
        {
            var r = G("GET", "/calendars/" + E(c.RemoteId) + "/events/" + E(id), null);
            if (r.Status == 404 || r.Status == 410 || CalHttp.S(r.Json, "status") == "cancelled") return null;
            if (!r.Ok) throw new Exception(CalHttp.Err(r, Who));
            var it = new CalItem { RemoteId = id, ETag = CalHttp.S(r.Json, "etag") }; it.Events.Add(From(r.Json));
            if (CalHttp.A(r.Json, "recurrence").Count > 0)
            {
                var r2 = G("GET", "/calendars/" + E(c.RemoteId) + "/events?showDeleted=true&maxResults=250&iCalUID=" + E(CalHttp.S(r.Json, "iCalUID")), null);
                if (r2.Ok) { var ks = CalHttp.A(r2.Json, "items").Where(x => CalHttp.S(x, "recurringEventId") == id).ToList(); foreach (var x in ks) AddException(it, x); it.Version = Ver(r.Json, ks); }
            }
            return it;
        }
        // a Google start/end -> our wall time in the event's zone
        static string When(Dictionary<string, object> t, bool allDay, string tz)
        {
            if (t == null) return null;
            var d = CalHttp.S(t, "date"); if (d != null) return d + "T00:00:00";
            var dt = CalHttp.S(t, "dateTime"); if (dt == null) return null; DateTimeOffset o;
            if (!Regex.IsMatch(dt, @"(Z|[+-]\d\d:?\d\d)$"))   // no offset: a wall time in the zone it names
            {
                DateTime wl; if (!DateTime.TryParse(dt, CultureInfo.InvariantCulture, DateTimeStyles.None, out wl)) return null;
                var own = CalHttp.S(t, "timeZone"); var oz = own == null ? null : own == "UTC" ? TimeZoneInfo.Utc : Invites.Zone(own);
                o = Cal.ToUtc(wl, oz ?? TimeZoneInfo.Utc);
            }
            else if (!DateTimeOffset.TryParse(dt, CultureInfo.InvariantCulture, DateTimeStyles.None, out o)) return null;
            var z = tz == "UTC" ? TimeZoneInfo.Utc : tz == null ? Cal.Zone : Invites.Zone(tz) ?? TimeZoneInfo.Utc;
            return Cal.Wall(Cal.ToWall(o, z));
        }
        static readonly Dictionary<string, string> Resp = new Dictionary<string, string> { { "needsAction", "NEEDS-ACTION" }, { "accepted", "ACCEPTED" }, { "tentative", "TENTATIVE" }, { "declined", "DECLINED" } };
        public static CalEvent From(object x)
        {
            var e = new CalEvent { Id = Cal.NewId(), Uid = CalHttp.S(x, "iCalUID") ?? Cal.NewUid(), Summary = CalHttp.S(x, "summary") ?? "", Location = CalHttp.S(x, "location"), Description = CalHttp.S(x, "description") };
            var st = CalHttp.S(x, "status"); e.Status = st == null ? "CONFIRMED" : st.ToUpperInvariant();
            int seq; if (int.TryParse(CalHttp.S(x, "sequence"), out seq)) e.Sequence = seq;
            var s = CalHttp.O(x, "start"); var en = CalHttp.O(x, "end");
            e.AllDay = s != null && CalHttp.S(s, "date") != null;
            if (!e.AllDay) { var tz = CalHttp.S(s, "timeZone"); e.TzId = tz != null && Invites.Zone(tz) != null ? tz : "UTC"; }
            e.Start = When(s, e.AllDay, e.TzId); e.End = When(en, e.AllDay, e.TzId) ?? e.Start;
            foreach (var line in CalHttp.A(x, "recurrence").Select(o => Convert.ToString(o)))
            {
                if (line.StartsWith("RRULE:")) e.Rrule = line.Substring(6);
                else if (line.StartsWith("EXDATE"))
                {
                    var ics = "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:x\r\nDTSTART" + (e.AllDay ? ";VALUE=DATE:" + e.StartWall.ToString("yyyyMMdd") : e.TzId == "UTC" ? ":" + e.StartWall.ToString("yyyyMMdd'T'HHmmss") + "Z" : ";TZID=" + e.TzId + ":" + e.StartWall.ToString("yyyyMMdd'T'HHmmss")) + "\r\n" + line + "\r\nEND:VEVENT\r\nEND:VCALENDAR";
                    var p = CalIcs.Parse(ics).FirstOrDefault(); if (p != null) foreach (var d in p.Master.ExDates) if (!e.ExDates.Contains(d)) e.ExDates.Add(d);
                }
            }
            var org = CalHttp.O(x, "organizer"); if (org != null && !CalHttp.B(org, "self")) { e.Organizer = (CalHttp.S(org, "email") ?? "").ToLowerInvariant(); e.OrganizerName = CalHttp.S(org, "displayName"); }
            foreach (var a in CalHttp.A(x, "attendees"))
            {
                string rs; Resp.TryGetValue(CalHttp.S(a, "responseStatus") ?? "", out rs);
                e.Attendees.Add(new CalPerson { Email = (CalHttp.S(a, "email") ?? "").ToLowerInvariant(), Name = CalHttp.S(a, "displayName"), Status = rs ?? "NEEDS-ACTION" });
                if (CalHttp.B(a, "self")) e.MyStatus = rs;
            }
            if (e.Organizer == null && e.Attendees.Count > 0) e.Invite = true;   // 1.8: your own meeting (Google sends its updates)
            var rem = CalHttp.O(x, "reminders");
            if (rem != null) { if (CalHttp.B(rem, "useDefault")) e.Reminders.Add(10); foreach (var o in CalHttp.A(rem, "overrides")) { int mi; if (int.TryParse(CalHttp.S(o, "minutes"), out mi) && !e.Reminders.Contains(mi)) e.Reminders.Add(mi); } }
            OnlineMeetings.FromGoogle(x, e);   // 1.9: its Meet link
            return e;
        }
        static Dictionary<string, object> Time(CalEvent e, DateTime wall)
        {
            if (e.AllDay) return new Dictionary<string, object> { { "date", wall.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) } };
            return new Dictionary<string, object> { { "dateTime", Cal.Wall(wall) }, { "timeZone", e.TzId == "UTC" ? "UTC" : Cal.IanaOf(e) } };
        }
        public static Dictionary<string, object> To(CalEvent e, bool series, bool insert)
        {
            var d = new Dictionary<string, object> { { "summary", e.Summary ?? "" }, { "location", e.Location ?? "" }, { "description", e.Description ?? "" }, { "start", Time(e, e.StartWall) }, { "end", Time(e, e.EndWall) },
                { "status", (e.Status ?? "CONFIRMED").ToLowerInvariant() },
                { "reminders", new Dictionary<string, object> { { "useDefault", false }, { "overrides", e.Reminders.Select(m => new Dictionary<string, object> { { "method", "popup" }, { "minutes", m } }).ToArray() } } } };
            if (insert) d["iCalUID"] = e.Uid;
            Meetings.Decorate(d, e, "google");   // 1.8: attendees for meetings you organise
            OnlineMeetings.ToGoogle(d, e);   // 1.9: Add a Google Meet
            if (series)
            {
                var rec = new List<string>();
                if (e.Repeats) { rec.Add("RRULE:" + e.Rrule.Replace("RRULE:", "")); if (e.ExDates.Count > 0) rec.Add(e.AllDay ? "EXDATE;VALUE=DATE:" + string.Join(",", e.ExDates.Select(x => Cal.ParseWall(x).ToString("yyyyMMdd"))) : "EXDATE;TZID=" + (e.TzId == "UTC" ? "UTC" : Cal.IanaOf(e)) + ":" + string.Join(",", e.ExDates.Select(x => Cal.ParseWall(x).ToString("yyyyMMdd'T'HHmmss")))); }
                d["recurrence"] = rec.ToArray();
            }
            return d;
        }
        // the id Google gives one meeting of a series: <series id>_<original start in UTC>
        public static string InstanceId(CalEvent m, string recurrenceId)
        {
            var w = Cal.ParseWall(recurrenceId);
            return m.RemoteId + "_" + (m.AllDay ? w.ToString("yyyyMMdd") : Cal.ToUtc(w, Cal.ZoneOf(m)).UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'"));
        }
        public override PushResult Put(CalCalendar c, CalEvent m, List<CalEvent> ex)
        {
            CalResp r; var cal = "/calendars/" + E(c.RemoteId) + "/events"; var su = Meetings.Organising(m) ? "?sendUpdates=all" : "";   // 1.8: Google emails the people
            if (OnlineMeetings.GoogleWants(m)) su = (su == "" ? "?" : su + "&") + "conferenceDataVersion=1";   // 1.9: so Google makes / keeps the Meet
            if (m.RemoteId == null) r = G("POST", cal + su, To(m, true, true));
            else r = G("PATCH", cal + "/" + E(m.RemoteId) + su, To(m, true, false), m.ETag);
            if (r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok) return new PushResult { Error = CalHttp.Err(r, Who) };
            var res = new PushResult { RemoteId = CalHttp.S(r.Json, "id") ?? m.RemoteId, ETag = CalHttp.S(r.Json, "etag") };
            var mm = m.Copy(); mm.RemoteId = res.RemoteId;
            foreach (var x in ex.Where(x => x.Dirty || x.RemoteId == null))
            {
                var r2 = G("PATCH", cal + "/" + E(x.RemoteId ?? InstanceId(mm, x.RecurrenceId)), To(x, false, false));
                if (!r2.Ok && r2.Status != 404) return new PushResult { Error = CalHttp.Err(r2, Who), RemoteId = res.RemoteId };
            }
            return res;
        }
        public override PushResult Remove(CalCalendar c, CalEvent m)
        {
            var r = G("DELETE", "/calendars/" + E(c.RemoteId) + "/events/" + E(m.RemoteId) + (Meetings.Organising(m) ? "?sendUpdates=all" : ""), null, m.ETag);
            if (r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok && r.Status != 404 && r.Status != 410) return new PushResult { Error = CalHttp.Err(r, Who) };
            return new PushResult();
        }
    }

    // ---------------- Microsoft Graph (Outlook.com / Microsoft 365)
    public class GraphCalProvider : CalProvider
    {
        public static string ApiOverride;
        static string Api { get { return (ApiOverride ?? "https://graph.microsoft.com/v1.0").TrimEnd('/'); } }
        public override string Kind { get { return "graph"; } }
        public override string Who { get { return "Microsoft"; } }
        readonly Func<string> token;
        public GraphCalProvider(Account a, Func<string> token = null) { A = a; this.token = token ?? (() => CalAuth.Token(a)); }
        static string E(string s) { return Uri.EscapeDataString(s ?? ""); }
        CalResp G(string method, string path, object body, string ifMatch = null)
        {
            var r = CalHttp.Send(method, path.StartsWith("http") ? path : Api + path, "Bearer " + token(), body == null ? null : CalHttp.Json(body), "application/json", "If-Match", ifMatch, "Prefer", "outlook.timezone=\"UTC\"", "Accept", "application/json"); Auth(r); return r;
        }
        public override List<CalCalendar> Discover()
        {
            var r = G("GET", "/me/calendars?$top=100", null); if (!r.Ok) throw new Exception(CalHttp.Err(r, Who));
            return CalHttp.A(r.Json, "value").Select(x => new CalCalendar { Kind = Kind, RemoteId = CalHttp.S(x, "id"), Name = CalHttp.S(x, "name") ?? "Calendar",
                Color = Regex.IsMatch(CalHttp.S(x, "hexColor") ?? "", "^#[0-9A-Fa-f]{6}$") ? CalHttp.S(x, "hexColor").ToUpperInvariant() : null, ReadOnly = !CalHttp.B(x, "canEdit"),
                // 1.7: another person owns it = shared with you
                Shared = CalHttp.S(CalHttp.O(x, "owner"), "address") != null && !string.Equals(CalHttp.S(CalHttp.O(x, "owner"), "address"), A.Email, StringComparison.OrdinalIgnoreCase),
                Owner = CalHttp.S(CalHttp.O(x, "owner"), "name") ?? CalHttp.S(CalHttp.O(x, "owner"), "address"), OnlineProviders = OnlineMeetings.GraphProviders(x) }).ToList();
        }
        public override PullResult Pull(CalCalendar c, CalStore s)
        {
            var res = new PullResult(); string next = "/me/calendars/" + E(c.RemoteId) + "/events?$top=100&$expand=exceptionOccurrences";
            while (next != null)
            {
                var r = G("GET", next, null); if (!r.Ok) throw new Exception(CalHttp.Err(r, Who));
                foreach (var x in CalHttp.A(r.Json, "value")) { var t = CalHttp.S(x, "type"); if (t == "occurrence" || t == "exception") continue; res.Items.Add(Item(x)); }
                next = CalHttp.S(r.Json, "@odata.nextLink");
            }
            res.Present = new HashSet<string>(res.Items.Select(i => i.RemoteId));
            return res;
        }
        CalItem Item(object x)
        {
            var it = new CalItem { RemoteId = CalHttp.S(x, "id"), ETag = CalHttp.S(x, "@odata.etag") }; var m = From(x); it.Events.Add(m);
            var ver = new StringBuilder(it.ETag);
            foreach (var o in CalHttp.A(x, "exceptionOccurrences"))
            {
                var e = From(o); e.Rrule = null; e.Uid = m.Uid; e.RemoteId = CalHttp.S(o, "id"); ver.Append("|").Append(CalHttp.S(o, "@odata.etag"));
                DateTimeOffset os; var ost = CalHttp.S(o, "originalStart");
                if (ost != null && DateTimeOffset.TryParse(ost, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out os)) e.RecurrenceId = Cal.Wall(m.AllDay ? os.UtcDateTime.Date : Cal.ToWall(os, Cal.ZoneOf(m)));
                if (e.RecurrenceId != null) it.Events.Add(e);
            }
            foreach (var co in CalHttp.A(x, "cancelledOccurrences").Select(o => Convert.ToString(o)))
            {
                var dm = Regex.Match(co, @"(\d{4}-\d{2}-\d{2})$"); DateTime d;
                if (dm.Success && DateTime.TryParseExact(dm.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) { var k = Cal.Wall(d.Date + m.StartWall.TimeOfDay); if (!m.ExDates.Contains(k)) m.ExDates.Add(k); if (!m.RemoteExDates.Contains(k)) m.RemoteExDates.Add(k); ver.Append("|x").Append(dm.Value); }
            }
            it.Version = ver.ToString();
            return it;
        }
        static readonly Dictionary<string, string> Resp = new Dictionary<string, string> { { "accepted", "ACCEPTED" }, { "tentativelyAccepted", "TENTATIVE" }, { "declined", "DECLINED" }, { "notResponded", "NEEDS-ACTION" }, { "none", "NEEDS-ACTION" } };
        static DateTime Utc(Dictionary<string, object> t)
        {
            DateTime d; var s = CalHttp.S(t, "dateTime") ?? ""; if (s.Length > 19) s = s.Substring(0, 19);
            return DateTime.TryParseExact(s, "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.MinValue;
        }
        public static CalEvent From(object x)
        {
            var e = new CalEvent { Id = Cal.NewId(), Uid = CalHttp.S(x, "iCalUId") ?? Cal.NewUid(), Summary = CalHttp.S(x, "subject") ?? "", Location = CalHttp.S(CalHttp.O(x, "location"), "displayName"), AllDay = CalHttp.B(x, "isAllDay") };
            var body = CalHttp.O(x, "body"); var text = CalHttp.S(body, "content");
            if (text != null && CalHttp.S(body, "contentType") == "html") text = WebUtilityDecode(Regex.Replace(Regex.Replace(text, @"<(br|/p|/div)[^>]*>", "\n", RegexOptions.IgnoreCase), "<[^>]+>", ""));
            e.Description = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
            if (string.IsNullOrEmpty(e.Location)) e.Location = null;
            var s = Utc(CalHttp.O(x, "start")); var en = Utc(CalHttp.O(x, "end"));
            if (e.AllDay) { e.StartWall = s.Date; e.EndWall = en.Date; }
            else
            {
                var tz = CalHttp.S(x, "originalStartTimeZone"); var z = tz == null ? null : Invites.Zone(tz);
                if (z == null || tz == "tzone://Microsoft/Utc") { e.TzId = "UTC"; z = TimeZoneInfo.Utc; } else e.TzId = tz;
                e.StartWall = Cal.ToWall(new DateTimeOffset(s, TimeSpan.Zero), z); e.EndWall = Cal.ToWall(new DateTimeOffset(en, TimeSpan.Zero), z);
            }
            e.Status = CalHttp.B(x, "isCancelled") ? "CANCELLED" : "CONFIRMED";
            var org = CalHttp.O(CalHttp.O(x, "organizer"), "emailAddress"); if (org != null && !CalHttp.B(x, "isOrganizer")) { e.Organizer = (CalHttp.S(org, "address") ?? "").ToLowerInvariant(); e.OrganizerName = CalHttp.S(org, "name"); }
            foreach (var a in CalHttp.A(x, "attendees"))
            {
                var ea = CalHttp.O(a, "emailAddress"); string rs; Resp.TryGetValue(CalHttp.S(CalHttp.O(a, "status"), "response") ?? "", out rs);
                e.Attendees.Add(new CalPerson { Email = (CalHttp.S(ea, "address") ?? "").ToLowerInvariant(), Name = CalHttp.S(ea, "name"), Status = rs ?? "NEEDS-ACTION" });
            }
            if (CalHttp.B(x, "isOrganizer") && e.Attendees.Count > 0) e.Invite = true;   // 1.8: your own meeting (Microsoft sends its updates)
            var cats = CalHttp.A(x, "categories").Select(o => Convert.ToString(o)).Where(t => !string.IsNullOrEmpty(t)).ToList(); if (cats.Count > 0) e.Categories = cats;
            if (!CalHttp.B(x, "isOrganizer")) { string my; if (Resp.TryGetValue(CalHttp.S(CalHttp.O(x, "responseStatus"), "response") ?? "", out my) && my != "NEEDS-ACTION") e.MyStatus = my; }
            int mins; if (CalHttp.B(x, "isReminderOn") && int.TryParse(CalHttp.S(x, "reminderMinutesBeforeStart"), out mins)) e.Reminders.Add(mins);
            var rec = CalHttp.O(x, "recurrence"); if (rec != null) e.Rrule = ToRrule(rec, e.StartWall);
            OnlineMeetings.FromGraph(x, e);   // 1.9: its Teams link
            return e;
        }
        static string WebUtilityDecode(string s) { return WebUtility.HtmlDecode(s); }
        static readonly string[] Idx = { "first", "second", "third", "fourth", "last" };
        static string Dow(string name) { var d = Enum.GetNames(typeof(DayOfWeek)).FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)); return d == null ? null : Rrule.Day((DayOfWeek)Enum.Parse(typeof(DayOfWeek), d)); }
        // Graph's recurrence pattern + range <-> RRULE
        public static string ToRrule(Dictionary<string, object> rec, DateTime start)
        {
            var p = CalHttp.O(rec, "pattern"); var rg = CalHttp.O(rec, "range"); if (p == null) return null;
            var type = CalHttp.S(p, "type"); int iv; int.TryParse(CalHttp.S(p, "interval"), out iv); var days = CalHttp.A(p, "daysOfWeek").Select(o => Dow(Convert.ToString(o))).Where(d => d != null).ToList();
            var idx = Array.IndexOf(Idx, CalHttp.S(p, "index") ?? "first"); var nth = idx == 4 ? -1 : idx + 1;
            var sb = new StringBuilder();
            switch (type)
            {
                case "daily": sb.Append("FREQ=DAILY"); break;
                case "weekly": sb.Append("FREQ=WEEKLY"); if (days.Count > 0) sb.Append(";BYDAY=" + string.Join(",", days)); break;
                case "absoluteMonthly": sb.Append("FREQ=MONTHLY;BYMONTHDAY=" + (CalHttp.S(p, "dayOfMonth") ?? start.Day.ToString())); break;
                case "relativeMonthly": sb.Append("FREQ=MONTHLY;BYDAY=" + string.Join(",", days.Select(d => nth + d))); break;
                case "absoluteYearly": sb.Append("FREQ=YEARLY;BYMONTH=" + (CalHttp.S(p, "month") ?? start.Month.ToString()) + ";BYMONTHDAY=" + (CalHttp.S(p, "dayOfMonth") ?? start.Day.ToString())); break;
                case "relativeYearly": sb.Append("FREQ=YEARLY;BYMONTH=" + (CalHttp.S(p, "month") ?? start.Month.ToString()) + ";BYDAY=" + string.Join(",", days.Select(d => nth + d))); break;
                default: return null;
            }
            if (iv > 1) sb.Append(";INTERVAL=" + iv);
            var rt = CalHttp.S(rg, "type"); int n;
            if (rt == "numbered" && int.TryParse(CalHttp.S(rg, "numberOfOccurrences"), out n) && n > 0) sb.Append(";COUNT=" + n);
            else if (rt == "endDate" && CalHttp.S(rg, "endDate") != null) sb.Append(";UNTIL=" + CalHttp.S(rg, "endDate").Replace("-", "") + "T235959");
            return sb.ToString();
        }
        public static Dictionary<string, object> FromRrule(CalEvent e)
        {
            var p = Rrule.Parse(e.Rrule, Cal.ZoneOf(e)); var s = e.StartWall; var pat = new Dictionary<string, object> { { "interval", p.Interval }, { "firstDayOfWeek", "monday" } };
            Func<DayOfWeek, string> name = d => d.ToString().ToLowerInvariant();
            Func<int, string> index = n => n == -1 ? "last" : n >= 1 && n <= 4 ? Idx[n - 1] : "first";
            switch (p.Freq)
            {
                case "DAILY":
                    if (p.ByDay.Count > 0) { pat["type"] = "weekly"; pat["daysOfWeek"] = p.ByDay.Select(b => name(b.Item2)).ToArray(); } else pat["type"] = "daily"; break;
                case "WEEKLY": pat["type"] = "weekly"; pat["daysOfWeek"] = (p.ByDay.Count > 0 ? p.ByDay.Select(b => b.Item2) : new[] { s.DayOfWeek }).Select(name).ToArray(); break;
                case "MONTHLY":
                    if (p.ByDay.Count > 0) { pat["type"] = "relativeMonthly"; pat["daysOfWeek"] = p.ByDay.Select(b => name(b.Item2)).ToArray(); pat["index"] = index(p.ByDay[0].Item1 != 0 ? p.ByDay[0].Item1 : p.BySetPos.FirstOrDefault()); }
                    else { pat["type"] = "absoluteMonthly"; pat["dayOfMonth"] = p.ByMonthDay.Count > 0 && p.ByMonthDay[0] > 0 ? p.ByMonthDay[0] : s.Day; }
                    break;
                case "YEARLY":
                    pat["month"] = p.ByMonth.Count > 0 ? p.ByMonth[0] : s.Month;
                    if (p.ByDay.Count > 0) { pat["type"] = "relativeYearly"; pat["daysOfWeek"] = p.ByDay.Select(b => name(b.Item2)).ToArray(); pat["index"] = index(p.ByDay[0].Item1); }
                    else { pat["type"] = "absoluteYearly"; pat["dayOfMonth"] = p.ByMonthDay.Count > 0 && p.ByMonthDay[0] > 0 ? p.ByMonthDay[0] : s.Day; }
                    break;
                default: return null;
            }
            var range = new Dictionary<string, object> { { "startDate", s.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }, { "recurrenceTimeZone", GZone(e) } };
            if (p.Count.HasValue) { range["type"] = "numbered"; range["numberOfOccurrences"] = p.Count.Value; }
            else if (p.Until.HasValue) { range["type"] = "endDate"; range["endDate"] = p.Until.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
            else range["type"] = "noEnd";
            return new Dictionary<string, object> { { "pattern", pat }, { "range", range } };
        }
        static string GZone(CalEvent e) { return e.AllDay || e.TzId == null ? Cal.Zone.Id : e.TzId == "UTC" ? "UTC" : Cal.ZoneOf(e).Id; }
        public static Dictionary<string, object> To(CalEvent e, bool series)
        {
            var z = GZone(e); Func<DateTime, Dictionary<string, object>> t = w => new Dictionary<string, object> { { "dateTime", Cal.Wall(e.AllDay ? w.Date : w) }, { "timeZone", z } };
            var d = new Dictionary<string, object> { { "subject", e.Summary ?? "" }, { "body", new Dictionary<string, object> { { "contentType", "text" }, { "content", e.Description ?? "" } } },
                { "location", new Dictionary<string, object> { { "displayName", e.Location ?? "" } } }, { "isAllDay", e.AllDay }, { "start", t(e.StartWall) }, { "end", t(e.EndWall) },
                { "isReminderOn", e.Reminders.Count > 0 }, { "reminderMinutesBeforeStart", e.Reminders.Count > 0 ? e.Reminders.Min() : 15 } };
            if (series) d["recurrence"] = e.Repeats ? (object)FromRrule(e) : null;
            Meetings.Decorate(d, e, "graph");   // 1.8: attendees (and categories)
            OnlineMeetings.ToGraph(d, e);   // 1.9: Add a Teams meeting
            return d;
        }
        // one meeting of a series, found by its original start
        string Instance(CalEvent m, string recurrenceId)
        {
            var w = Cal.ParseWall(recurrenceId); var z = m.AllDay ? Cal.Zone : Cal.ZoneOf(m); var u = Cal.ToUtc(w, z).UtcDateTime;
            var r = G("GET", "/me/events/" + E(m.RemoteId) + "/instances?startDateTime=" + E(u.AddMinutes(-1).ToString("s") + "Z") + "&endDateTime=" + E(u.Add(m.Duration).AddMinutes(1).ToString("s") + "Z"), null);
            if (!r.Ok) return null;
            var hit = CalHttp.A(r.Json, "value").FirstOrDefault(x => Math.Abs((Utc(CalHttp.O(x, "start")) - u).TotalMinutes) < 1 || CalHttp.S(x, "originalStart") != null) ?? CalHttp.A(r.Json, "value").FirstOrDefault();
            return CalHttp.S(hit, "id");
        }
        public override CalItem Get(CalCalendar c, string id)
        {
            var r = G("GET", "/me/events/" + E(id) + "?$expand=exceptionOccurrences", null);
            if (r.Status == 404 || r.Status == 410) return null;
            if (!r.Ok) throw new Exception(CalHttp.Err(r, Who));
            return Item(r.Json);
        }
        public override PushResult Put(CalCalendar c, CalEvent m, List<CalEvent> ex)
        {
            CalResp r;
            if (m.RemoteId == null) r = G("POST", "/me/calendars/" + E(c.RemoteId) + "/events", To(m, true));
            else r = G("PATCH", "/me/events/" + E(m.RemoteId), To(m, true), m.ETag);
            if (r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok) return new PushResult { Error = CalHttp.Err(r, Who) };
            var res = new PushResult { RemoteId = CalHttp.S(r.Json, "id") ?? m.RemoteId, ETag = CalHttp.S(r.Json, "@odata.etag") };
            var mm = m.Copy(); mm.RemoteId = res.RemoteId;
            if (m.Repeats)
            {
                foreach (var k in m.ExDates.Where(k => !m.RemoteExDates.Contains(k)).ToList())   // a day left out of the series: delete that one meeting
                {
                    var iid = Instance(mm, k); if (iid == null) continue;
                    var d = G("DELETE", "/me/events/" + E(iid), null); if (!d.Ok && d.Status != 404) return new PushResult { Error = CalHttp.Err(d, Who), RemoteId = res.RemoteId };
                }
                foreach (var x in ex.Where(x => x.Dirty || x.RemoteId == null))
                {
                    var iid = x.RemoteId ?? Instance(mm, x.RecurrenceId); if (iid == null) continue;
                    var p = G("PATCH", "/me/events/" + E(iid), To(x, false)); if (!p.Ok && p.Status != 404) return new PushResult { Error = CalHttp.Err(p, Who), RemoteId = res.RemoteId };
                }
            }
            return res;
        }
        public override PushResult Remove(CalCalendar c, CalEvent m)
        {
            if (Meetings.Organising(m)) { var cr = G("POST", "/me/events/" + E(m.RemoteId) + "/cancel", new Dictionary<string, object> { { "comment", "This meeting has been cancelled." } }); if (cr.Ok || cr.Status == 404 || cr.Status == 410) return new PushResult(); }   // 1.8: Microsoft tells the attendees
            var r = G("DELETE", "/me/events/" + E(m.RemoteId), null, m.ETag);
            if (r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok && r.Status != 404 && r.Status != 410) return new PushResult { Error = CalHttp.Err(r, Who) };
            return new PushResult();
        }
    }

    // ---------------- the sync engine: pull, then push what's queued; conflicts wait for you
    public class CalSync
    {
        public static CalSync Current;
        public readonly CalStore S; readonly Func<List<Account>> accounts; readonly Action<string> log;
        public Func<Account, CalProvider> Factory = ProviderFor;
        public TimeSpan Every = TimeSpan.FromMinutes(5), EditDelay = TimeSpan.FromSeconds(3);
        readonly AutoResetEvent wake = new AutoResetEvent(false); Thread th; volatile bool stop; DateTime due = DateTime.MaxValue, nextRound = DateTime.MinValue;
        public volatile bool Busy; public event Action Finished;
        public CalSync(CalStore s, Func<List<Account>> accounts, Action<string> log) { S = s; this.accounts = accounts; this.log = log ?? (x => { }); }
        public static CalProvider ProviderFor(Account a) { var k = CalAuth.Kind(a); return k == "google" ? (CalProvider)new GoogleCalProvider(a) : k == "graph" ? (CalProvider)new GraphCalProvider(a) : new CalDavProvider(a); }

        public void Start()
        {
            S.Edited += Kick;
            th = new Thread(() =>
            {
                while (!stop)
                {
                    var now = DateTime.UtcNow; var at = due < nextRound ? due : nextRound;
                    if (at > now) { wake.WaitOne(at - now > TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : at - now); continue; }
                    due = DateTime.MaxValue; nextRound = DateTime.UtcNow + Every;
                    try { RunOnce(); } catch (Exception e) { log("calendar sync: " + e.GetType().Name); }
                }
            }) { IsBackground = true, Name = "calendar sync" };
            th.Start();
        }
        public void Stop() { stop = true; S.Edited -= Kick; wake.Set(); }
        public void Kick() { var d = DateTime.UtcNow + EditDelay; if (d < due) due = d; wake.Set(); }
        public void SyncNow() { due = DateTime.UtcNow; wake.Set(); }

        public void RunOnce()
        {
            Busy = true;
            try
            {
                var list = accounts() ?? new List<Account>(); var ids = new HashSet<string>(list.Select(a => a.Id));
                lock (S.Lock)   // calendars of accounts that are gone or turned off: their unsent changes move to "On this PC", the rest goes
                    foreach (var c in S.Data.Calendars.Where(c => c.Account != null && (!ids.Contains(c.Account) || !list.First(a => a.Id == c.Account).CalendarOn)).ToList()) DropCalendar(S, c);
                foreach (var a in list.Where(a => a.CalendarOn && !a.Off))
                {
                    string state;
                    try { SyncAccount(S, a, Factory(a)); state = "ok|" + Cal.Wall(DateTime.Now); }
                    catch (CalAuthException e) { state = "signin|" + e.Message; }
                    catch (WebException e) { state = "offline|" + (e.Status == WebExceptionStatus.Timeout ? "The server didn't answer in time." : "Couldn't reach the calendar server - changes wait and go when it's back."); }
                    catch (Exception e) { state = "error|" + e.Message; }
                    lock (S.Lock) S.Data.SyncState[a.Id] = state;
                    log("calendar sync " + state.Split('|')[0]);
                }
            }
            finally { Busy = false; S.Save(); S.Fire(); var f = Finished; if (f != null) f(); }
        }
        public static void DropCalendar(CalStore s, CalCalendar c)
        {
            lock (s.Lock)
            {
                foreach (var e in s.Data.Events.Where(e => e.CalendarId == c.Id).ToList())
                {
                    if (e.MasterId == null && e.Dirty && !e.PendingDelete) { e.CalendarId = "local"; e.RemoteId = null; e.ETag = null; e.Version = null; e.Dirty = false; e.Conflict = false; e.Theirs = null; foreach (var k in s.Data.Events.Where(k => k.MasterId == e.Id)) { k.CalendarId = "local"; k.Dirty = false; k.RemoteId = null; } }
                    else if (e.MasterId == null) { s.Data.Events.Remove(e); s.Data.Events.RemoveAll(k => k.MasterId == e.Id); }
                }
                s.Data.Calendars.Remove(c);
            }
        }

        public static void SyncAccount(CalStore s, Account a, CalProvider p)
        {
            var remote = p.Discover().Where(r => r.RemoteId != null).ToList(); List<CalCalendar> mine;
            lock (s.Lock)
            {
                var existing = s.Data.Calendars.Where(c => c.Account == a.Id).ToList();
                foreach (var r in remote)
                {
                    var c = existing.FirstOrDefault(x => x.RemoteId == r.RemoteId);
                    if (c == null) { r.Id = Cal.NewId(); r.Account = a.Id; r.Kind = p.Kind; if (r.Color == null) r.Color = Cal.Colors[(s.Data.Calendars.Count) % Cal.Colors.Length]; s.Data.Calendars.Add(r); }
                    else { c.Name = r.Name; c.ReadOnly = r.ReadOnly; c.Shared = r.Shared; c.Owner = r.Shared ? r.Owner : null; c.OnlineProviders = r.OnlineProviders; }   // 1.7: shared with you (1.9: and its online meetings)
                }
                if (remote.Count > 0) foreach (var c in existing.Where(x => !remote.Any(r => r.RemoteId == x.RemoteId))) DropCalendar(s, c);
                mine = s.Data.Calendars.Where(c => c.Account == a.Id).ToList();
            }
            foreach (var c in mine) { Pull(s, p, c); Push(s, p, c); }
        }
        static string Ver(CalItem it) { return it.Version ?? it.ETag; }
        static string Theirs(CalItem it) { return it == null ? null : Encoding.UTF8.GetString(Json.Bytes(it)); }
        public static void Pull(CalStore s, CalProvider p, CalCalendar c)
        {
            var r = p.Pull(c, s); if (r == null || r.Unchanged) return;
            lock (s.Lock)
            {
                foreach (var it in r.Items)
                {
                    var m0 = it.Master; if (m0 == null) continue;
                    var local = s.Data.Events.FirstOrDefault(e => e.MasterId == null && e.CalendarId == c.Id && e.RemoteId == it.RemoteId)
                             ?? s.Data.Events.FirstOrDefault(e => e.MasterId == null && e.CalendarId == c.Id && e.RemoteId == null && e.Uid == m0.Uid);
                    if (local == null) { var nm = s.Upsert(c.Id, it, false); nm.Version = Ver(it); continue; }
                    if (local.RemoteId == null)   // made here, already there (an earlier send whose answer got lost): the same event
                    { local.RemoteId = it.RemoteId; local.ETag = it.ETag; local.Version = Ver(it); if (!local.Dirty) { var nm = s.Upsert(c.Id, it, false); nm.Version = Ver(it); } continue; }
                    if (!it.Changed && Ver(it) == (local.Version ?? local.ETag)) continue;
                    if (local.Dirty) { local.Conflict = true; local.Theirs = Theirs(it); continue; }
                    var n2 = s.Upsert(c.Id, it, false); n2.Version = Ver(it);
                }
                var gone = s.Data.Events.Where(e => e.MasterId == null && e.CalendarId == c.Id && e.RemoteId != null && (r.Gone.Contains(e.RemoteId) || (r.Present != null && !r.Present.Contains(e.RemoteId)))).ToList();
                foreach (var g in gone)
                {
                    if (g.Dirty && !g.PendingDelete) { g.Conflict = true; g.Theirs = null; continue; }
                    s.Data.Events.Remove(g); s.Data.Events.RemoveAll(k => k.MasterId == g.Id);
                }
                if (r.Tag != null) c.CTag = r.Tag;
                if (r.ResetToken) c.SyncToken = null;
                if (r.SyncToken != null) c.SyncToken = r.SyncToken;
            }
        }
        public static void Push(CalStore s, CalProvider p, CalCalendar c)
        {
            List<CalEvent> todo; lock (s.Lock) todo = s.Data.Events.Where(e => e.MasterId == null && e.CalendarId == c.Id && e.Dirty && !e.Conflict).ToList();
            foreach (var m in todo)
            {
                CalEvent snap; List<CalEvent> kids; string stamp;
                lock (s.Lock) { if (!s.Data.Events.Contains(m)) continue; snap = m.Copy(); kids = s.Data.Events.Where(e => e.MasterId == m.Id).Select(e => e.Copy()).ToList(); stamp = m.Updated; }
                if (c.ReadOnly) { lock (s.Lock) { m.Conflict = true; m.Theirs = Theirs(m.RemoteId == null ? null : p.Get(c, m.RemoteId)); } continue; }
                if (snap.PendingDelete)
                {
                    if (snap.RemoteId != null)
                    {
                        var d = p.Remove(c, snap);
                        if (d.Conflict) { MarkConflict(s, p, c, m); continue; }
                        if (d.Error != null) throw new Exception(d.Error);
                    }
                    lock (s.Lock) { s.Data.Events.Remove(m); s.Data.Events.RemoveAll(k => k.MasterId == m.Id); }
                    continue;
                }
                var res = p.Put(c, snap, kids);
                if (res.Conflict) { MarkConflict(s, p, c, m); continue; }
                if (res.Error != null) throw new Exception(res.Error);
                var fresh = p.Get(c, res.RemoteId);
                lock (s.Lock)
                {
                    if (!s.Data.Events.Contains(m)) continue;
                    if (m.Updated == stamp && fresh != null) { m.RemoteId = res.RemoteId; var nm = s.Upsert(c.Id, fresh, false); nm.Version = Ver(fresh); nm.Reminders = snap.Reminders.Count > 0 && nm.Reminders.Count == 0 ? snap.Reminders : nm.Reminders; }
                    else
                    {
                        m.RemoteId = res.RemoteId; m.ETag = fresh != null ? fresh.ETag : res.ETag; m.Version = fresh != null ? Ver(fresh) : res.ETag;
                        if (m.Updated == stamp) { m.Dirty = false; foreach (var k in s.Data.Events.Where(k => k.MasterId == m.Id)) k.Dirty = false; }
                    }
                }
            }
        }
        static void MarkConflict(CalStore s, CalProvider p, CalCalendar c, CalEvent m)
        {
            var theirs = m.RemoteId == null ? null : p.Get(c, m.RemoteId);
            lock (s.Lock) { m.Conflict = true; m.Theirs = Theirs(theirs); }
        }
        // the user's pick for a conflict
        public static void Resolve(CalStore s, CalEvent m, bool keepMine)
        {
            lock (s.Lock)
            {
                if (!m.Conflict) return;
                var t = m.Theirs == null ? null : Json.Read<CalItem>(Encoding.UTF8.GetBytes(m.Theirs));
                if (keepMine)
                {
                    if (t == null) { m.RemoteId = null; m.ETag = null; m.Version = null; if (m.PendingDelete) { s.Data.Events.Remove(m); s.Data.Events.RemoveAll(k => k.MasterId == m.Id); } }
                    else { m.ETag = t.ETag; m.Version = Ver(t); }
                    m.Conflict = false; m.Theirs = null; m.Dirty = true;
                    foreach (var k in s.Data.Events.Where(k => k.MasterId == m.Id)) k.Dirty = true;
                }
                else
                {
                    if (t == null) { s.Data.Events.Remove(m); s.Data.Events.RemoveAll(k => k.MasterId == m.Id); }
                    else { var nm = s.Upsert(m.CalendarId, t, false); nm.Version = Ver(t); }
                }
            }
            s.Done();
        }
        public static string State(CalStore s, string accountId, out string kind)
        {
            string v; lock (s.Lock) s.Data.SyncState.TryGetValue(accountId, out v); kind = null; if (v == null) return null;
            var i = v.IndexOf('|'); kind = i < 0 ? v : v.Substring(0, i); var text = i < 0 ? "" : v.Substring(i + 1);
            if (kind == "ok") { var w = Cal.ParseWall(text); return "Synced " + (w.Date == DateTime.Now.Date ? w.ToString("HH:mm") : w.ToString("d MMM HH:mm")); }
            return text;
        }
    }
}
