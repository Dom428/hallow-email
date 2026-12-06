// Hallow Email 1.4 test stand-ins on 127.0.0.1: a CalDAV server, Google Calendar API v3 and Microsoft Graph calendar endpoints.
// Made-up calendars and events only; nothing here ever talks to a real service.
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace HallowEmail.Tests
{
    public class FakeWeb
    {
        public class Req { public byte[] Raw; public string Method, Path, Query, Auth, Body; public NameValueCollection Headers; public string H(string k) { return Headers[k]; } public string Q(string k) { var m = Regex.Match("&" + (Query ?? "").TrimStart('?'), "&" + Regex.Escape(k) + "=([^&]*)"); return m.Success ? Uri.UnescapeDataString(m.Groups[1].Value) : null; } }
        public class Resp { public int Status = 200; public string Body = "", Type = "application/json"; public Dictionary<string, string> Headers = new Dictionary<string, string>(); }
        public readonly string Url; readonly HttpListener h = new HttpListener();
        public readonly List<Req> Log = new List<Req>(); public Func<Req, Resp> Handle; public volatile bool Down;
        public FakeWeb()
        {
            int port; var t = new TcpListener(IPAddress.Loopback, 0); t.Start(); port = ((IPEndPoint)t.LocalEndpoint).Port; t.Stop();
            Url = "http://127.0.0.1:" + port + "/"; h.Prefixes.Add(Url); h.Start();
            new Thread(() =>
            {
                while (h.IsListening)
                {
                    HttpListenerContext ctx; try { ctx = h.GetContext(); } catch { return; }
                    try
                    {
                        if (Down) { ctx.Response.Abort(); continue; }   // "offline": the connection just drops
                        byte[] raw; using (var ms = new MemoryStream()) { ctx.Request.InputStream.CopyTo(ms); raw = ms.ToArray(); }   // 1.7: the bytes too (upload pieces)
                        var body = Encoding.UTF8.GetString(raw);
                        var req = new Req { Raw = raw, Method = ctx.Request.HttpMethod, Path = Uri.UnescapeDataString(ctx.Request.Url.AbsolutePath), Query = ctx.Request.Url.Query, Auth = ctx.Request.Headers["Authorization"], Body = body, Headers = ctx.Request.Headers };
                        lock (Log) Log.Add(req);
                        Resp a; lock (this) a = Handle == null ? new Resp() : Handle(req);
                        var b = Encoding.UTF8.GetBytes(a.Body ?? ""); ctx.Response.StatusCode = a.Status; ctx.Response.ContentType = a.Type; if (a.Status == 401) ctx.Response.KeepAlive = false;
                        foreach (var kv in a.Headers) ctx.Response.Headers[kv.Key] = kv.Value;
                        ctx.Response.OutputStream.Write(b, 0, b.Length); ctx.Response.Close();
                    }
                    catch { try { ctx.Response.Abort(); } catch { } }
                }
            }) { IsBackground = true }.Start();
        }
        public int Count(string method, string pathPart = null) { lock (Log) return Log.Count(r => r.Method == method && (pathPart == null || (r.Path + r.Query).Contains(pathPart))); }
        public void Clear() { lock (Log) Log.Clear(); }
        public void Stop() { try { h.Stop(); } catch { } }
        public static Resp J(object o, int status = 200) { return new Resp { Status = status, Body = new JavaScriptSerializer().Serialize(o) }; }
    }

    // ---------------- CalDAV: /principals/alex/ -> /cal/alex/ with "home" (events), "tasks" (VTODO only) and "shared" (read-only)
    public class FakeCalDav
    {
        public readonly FakeWeb W = new FakeWeb(); public string User = "alex@example.test", Pass = "app-pass-cal-1";
        public class Obj { public string Ics; public int Tag; }
        public readonly Dictionary<string, Dictionary<string, Obj>> Cols = new Dictionary<string, Dictionary<string, Obj>> { { "/cal/alex/home/", new Dictionary<string, Obj>() }, { "/cal/alex/shared/", new Dictionary<string, Obj>() } };
        public int CTag = 1, Next = 1; public bool ConflictOnNextPut;
        public string Url { get { return W.Url; } }
        public FakeCalDav() { W.Handle = Handle; }
        public readonly Dictionary<string, List<string[]>> Busy = new Dictionary<string, List<string[]>>(StringComparer.OrdinalIgnoreCase);   // 1.7: free/busy answers (email -> start, end, FBTYPE)
        public void Put(string col, string name, string ics) { lock (W) { Cols[col][col + name] = new Obj { Ics = ics, Tag = Next++ }; CTag++; } }
        public Obj Find(string href) { lock (W) foreach (var c in Cols.Values) { Obj o; if (c.TryGetValue(href, out o)) return o; } return null; }
        static string ET(Obj o) { return "\"e" + o.Tag + "\""; }
        static string Esc(string s) { return System.Security.SecurityElement.Escape(s); }
        static FakeWeb.Resp Multi(string inner) { return new FakeWeb.Resp { Status = 207, Type = "application/xml; charset=utf-8", Body = "<?xml version=\"1.0\"?><d:multistatus xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\" xmlns:cs=\"http://calendarserver.org/ns/\" xmlns:ic=\"http://apple.com/ns/ical/\">" + inner + "</d:multistatus>" }; }
        static string R(string href, string props) { return "<d:response><d:href>" + Esc(href) + "</d:href><d:propstat><d:prop>" + props + "</d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>"; }
        FakeWeb.Resp Handle(FakeWeb.Req q)
        {
            if (q.Auth != CalHttp.Basic(User, Pass)) return new FakeWeb.Resp { Status = 401, Body = "Unauthorized", Type = "text/plain" };   // (no WWW-Authenticate: HttpListener drops the connection on a 401 challenge; real servers answer it normally)
            var p = q.Path;
            if (q.Method == "PROPFIND")
            {
                if (p == "/" || p == "/.well-known/caldav") return Multi(R(p, "<d:current-user-principal><d:href>/principals/alex/</d:href></d:current-user-principal>"));
                if (p == "/principals/alex/") return Multi(R(p, "<c:calendar-home-set><d:href>/cal/alex/</d:href></c:calendar-home-set>" + (q.Body.Contains("schedule-outbox-URL") ? "<c:schedule-outbox-URL><d:href>/cal/alex/outbox/</d:href></c:schedule-outbox-URL>" : "")));   // 1.7: the scheduling outbox
                if (p == "/cal/alex/")
                    return Multi(R("/cal/alex/", "<d:resourcetype><d:collection/></d:resourcetype>") +
                        R("/cal/alex/home/", "<d:resourcetype><d:collection/><c:calendar/></d:resourcetype><d:displayname>Home</d:displayname><ic:calendar-color>#3DBE8BFF</ic:calendar-color><cs:getctag>" + CTag + "</cs:getctag><c:supported-calendar-component-set><c:comp name=\"VEVENT\"/></c:supported-calendar-component-set><d:current-user-privilege-set><d:privilege><d:read/></d:privilege><d:privilege><d:write/></d:privilege></d:current-user-privilege-set>") +
                        R("/cal/alex/tasks/", "<d:resourcetype><d:collection/><c:calendar/></d:resourcetype><d:displayname>Tasks</d:displayname><c:supported-calendar-component-set><c:comp name=\"VTODO\"/></c:supported-calendar-component-set>") +
                        R("/cal/alex/shared/", "<d:resourcetype><d:collection/><c:calendar/></d:resourcetype><d:displayname>Club (shared)</d:displayname><d:current-user-privilege-set><d:privilege><d:read/></d:privilege></d:current-user-privilege-set><d:owner><d:href>/principals/club/</d:href></d:owner>"));   // 1.7: someone else owns it
                if (Cols.ContainsKey(p)) return Multi(R(p, "<cs:getctag>" + (p == "/cal/alex/shared/" ? 1 : CTag) + "</cs:getctag>"));   // 1.6: the tasks list changes its tag too
                return new FakeWeb.Resp { Status = 404 };
            }
            if (q.Method == "POST" && p == "/cal/alex/outbox/")   // 1.7: RFC 6638 free/busy
            {
                if (!q.Body.Contains("BEGIN:VFREEBUSY") || q.H("Originator") == null) return new FakeWeb.Resp { Status = 400 };
                var sb = new StringBuilder("<?xml version=\"1.0\"?><c:schedule-response xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\">");
                foreach (Match am in Regex.Matches(q.Body, "ATTENDEE[^:]*:mailto:([^\r\n]+)"))
                {
                    var who = am.Groups[1].Value.Trim(); List<string[]> l;
                    sb.Append("<c:response><c:recipient><d:href>mailto:" + Esc(who) + "</d:href></c:recipient>");
                    if (!Busy.TryGetValue(who, out l)) { sb.Append("<c:request-status>3.7;Invalid calendar user</c:request-status></c:response>"); continue; }
                    var ics = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nMETHOD:REPLY\r\nBEGIN:VFREEBUSY\r\n" + string.Concat(l.Select(b => "FREEBUSY;FBTYPE=" + b[2] + ":" + b[0] + "/" + b[1] + "\r\n")) + "END:VFREEBUSY\r\nEND:VCALENDAR\r\n";
                    sb.Append("<c:request-status>2.0;Success</c:request-status><c:calendar-data>" + Esc(ics) + "</c:calendar-data></c:response>");
                }
                return new FakeWeb.Resp { Body = sb.Append("</c:schedule-response>").ToString(), Type = "application/xml; charset=utf-8" };
            }
            Dictionary<string, Obj> col;
            if (q.Method == "REPORT" && Cols.TryGetValue(p, out col))
            {
                if (q.Body.Contains("calendar-multiget"))
                {
                    var sb = new StringBuilder();
                    foreach (Match m in Regex.Matches(q.Body, "<d:href>([^<]+)</d:href>")) { Obj o; var href = WebUtility.HtmlDecode(m.Groups[1].Value); if (col.TryGetValue(href, out o)) sb.Append(R(href, "<d:getetag>" + Esc(ET(o)) + "</d:getetag><c:calendar-data>" + Esc(o.Ics) + "</c:calendar-data>")); }
                    return Multi(sb.ToString());
                }
                return Multi(string.Concat(col.Select(kv => R(kv.Key, "<d:getetag>" + Esc(ET(kv.Value)) + "</d:getetag>"))));
            }
            var dir = p.Substring(0, p.LastIndexOf('/') + 1);
            if (!Cols.TryGetValue(dir, out col)) return new FakeWeb.Resp { Status = 404 };
            Obj cur; col.TryGetValue(p, out cur);
            if (q.Method == "GET") return cur == null ? new FakeWeb.Resp { Status = 404 } : new FakeWeb.Resp { Body = cur.Ics, Type = "text/calendar", Headers = { { "ETag", ET(cur) } } };
            var im = q.H("If-Match"); var inm = q.H("If-None-Match");
            if (q.Method == "PUT")
            {
                if (dir == "/cal/alex/shared/") return new FakeWeb.Resp { Status = 403 };
                if (ConflictOnNextPut && cur != null) { ConflictOnNextPut = false; cur.Tag = Next++; CTag++; return new FakeWeb.Resp { Status = 412 }; }
                if ((im != null && (cur == null || im != ET(cur))) || (inm == "*" && cur != null)) return new FakeWeb.Resp { Status = 412 };
                var o = new Obj { Ics = q.Body, Tag = Next++ }; col[p] = o; CTag++;
                return new FakeWeb.Resp { Status = cur == null ? 201 : 204, Headers = { { "ETag", ET(o) } } };
            }
            if (q.Method == "DELETE")
            {
                if (cur == null) return new FakeWeb.Resp { Status = 404 };
                if (im != null && im != ET(cur)) return new FakeWeb.Resp { Status = 412 };
                col.Remove(p); CTag++; return new FakeWeb.Resp { Status = 204 };
            }
            return new FakeWeb.Resp { Status = 405 };
        }
    }

    // ---------------- Google Calendar API v3 (the parts Hallow Email uses)
    public class FakeGoogleCal
    {
        public readonly FakeWeb W = new FakeWeb(); public string Token = "cal-access-1";
        public class Ev { public Dictionary<string, object> J; public int Seq; public string Cal; }
        public readonly List<Ev> Events = new List<Ev>(); public int Seq = 1, PageSize = 2; public bool ExpireToken;
        public string Url { get { return W.Url; } }
        public FakeGoogleCal() { W.Handle = Handle; }
        public bool WithShared; public readonly Dictionary<string, List<string[]>> Busy = new Dictionary<string, List<string[]>>(StringComparer.OrdinalIgnoreCase);   // 1.7
        static Dictionary<string, object> Copy(Dictionary<string, object> d) { var js = new JavaScriptSerializer(); return js.Deserialize<Dictionary<string, object>>(js.Serialize(d)); }
        public Ev Add(string cal, Dictionary<string, object> j) { lock (W) { var e = new Ev { J = j, Seq = Seq++, Cal = cal }; if (!j.ContainsKey("etag")) j["etag"] = "\"g" + e.Seq + "\""; if (!j.ContainsKey("status")) j["status"] = "confirmed"; Events.Add(e); return e; } }
        public Ev Get(string id) { lock (W) return Events.FirstOrDefault(e => (string)e.J["id"] == id); }
        public void Touch(Ev e) { e.Seq = Seq++; e.J["etag"] = "\"g" + e.Seq + "\""; }
        FakeWeb.Resp Handle(FakeWeb.Req q)
        {
            if (q.Auth != "Bearer " + Token) return FakeWeb.J(new Dictionary<string, object> { { "error", new Dictionary<string, object> { { "message", "Invalid Credentials" } } } }, 401);
            var p = q.Path;
            if (p == "/freeBusy" && q.Method == "POST")   // 1.7
            {
                var req = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(q.Body); var cals = new Dictionary<string, object>();
                if (!req.ContainsKey("timeMin") || !req.ContainsKey("timeMax")) return new FakeWeb.Resp { Status = 400 };
                foreach (var it in ((System.Collections.IEnumerable)req["items"]).Cast<Dictionary<string, object>>())
                {
                    var cid = (string)it["id"]; List<string[]> l;
                    cals[cid] = Busy.TryGetValue(cid, out l) ? (object)new Dictionary<string, object> { { "busy", l.Select(b => new Dictionary<string, object> { { "start", b[0] }, { "end", b[1] } }).ToArray() } }
                        : new Dictionary<string, object> { { "errors", new object[] { new Dictionary<string, object> { { "domain", "global" }, { "reason", "notFound" } } } }, { "busy", new object[0] } };
                }
                return FakeWeb.J(new Dictionary<string, object> { { "kind", "calendar#freeBusy" }, { "calendars", cals } });
            }
            if (p == "/users/me/calendarList" && WithShared) return FakeWeb.J(new Dictionary<string, object> { { "items", new object[] {
                new Dictionary<string, object> { { "id", "alex@example.test" }, { "summary", "alex@example.test" }, { "backgroundColor", "#4f8ef7" }, { "accessRole", "owner" }, { "primary", true } },
                new Dictionary<string, object> { { "id", "sam@example.org" }, { "summary", "Sam Lee" }, { "backgroundColor", "#2a9d8f" }, { "accessRole", "reader" } } } } });
            if (p == "/users/me/calendarList") return FakeWeb.J(new Dictionary<string, object> { { "items", new object[] {
                new Dictionary<string, object> { { "id", "alex@example.test" }, { "summary", "alex@example.test" }, { "summaryOverride", "Alex" }, { "backgroundColor", "#4f8ef7" }, { "accessRole", "owner" }, { "primary", true }, { "conferenceProperties", new Dictionary<string, object> { { "allowedConferenceSolutionTypes", new object[] { "hangoutsMeet" } } } } },
                new Dictionary<string, object> { { "id", "holidays@group.example" }, { "summary", "Holidays" }, { "backgroundColor", "#d9a21b" }, { "accessRole", "reader" } } } } });
            var m = Regex.Match(p, "^/calendars/([^/]+)/events(?:/([^/]+))?$"); if (!m.Success) return new FakeWeb.Resp { Status = 404 };
            var cal = m.Groups[1].Value; var id = m.Groups[2].Success ? m.Groups[2].Value : null;
            if (q.Method == "GET" && id == null)
            {
                IEnumerable<Ev> l = Events.Where(e => e.Cal == cal);
                var tok = q.Q("syncToken"); var uid = q.Q("iCalUID");
                if (tok != null) { if (ExpireToken) { ExpireToken = false; return FakeWeb.J(new Dictionary<string, object> { { "error", new Dictionary<string, object> { { "message", "Sync token is no longer valid" } } } }, 410); } int t = int.Parse(tok); l = l.Where(e => e.Seq > t); }
                else if (uid != null) l = l.Where(e => (string)e.J["iCalUID"] == uid);
                else l = l.Where(e => (string)e.J["status"] != "cancelled" || e.J.ContainsKey("recurringEventId"));
                var all = l.OrderBy(e => e.Seq).ToList(); int start = 0; int.TryParse(q.Q("pageToken"), out start);
                var page = all.Skip(start).Take(PageSize).Select(e => (object)e.J).ToArray();
                var r = new Dictionary<string, object> { { "items", page } };
                if (start + PageSize < all.Count) r["nextPageToken"] = (start + PageSize).ToString(); else r["nextSyncToken"] = (Seq - 1).ToString();
                return FakeWeb.J(r);
            }
            var cur = id == null ? null : Events.FirstOrDefault(e => e.Cal == cal && (string)e.J["id"] == id);
            var im = q.H("If-Match");
            var js = new JavaScriptSerializer();
            if (q.Method == "GET") return cur == null ? new FakeWeb.Resp { Status = 404 } : FakeWeb.J(cur.J);
            if (q.Method == "POST")
            {
                var j = js.Deserialize<Dictionary<string, object>>(q.Body); j["id"] = "gev" + Seq; if (!j.ContainsKey("iCalUID")) j["iCalUID"] = j["id"] + "@google.example"; FakeOnline190.Google(j, q);   // 1.9: Meet
                var e = Add(cal, j); return FakeWeb.J(e.J);
            }
            if (q.Method == "PATCH")
            {
                if (cur == null)
                {
                    var im2 = Regex.Match(id, "^(.+)_(\\d{8}(?:T\\d{6}Z)?)$"); var master = im2.Success ? Events.FirstOrDefault(e => (string)e.J["id"] == im2.Groups[1].Value) : null;
                    if (master == null) return new FakeWeb.Resp { Status = 404 };
                    var x = Copy(master.J); x.Remove("recurrence"); x["id"] = id; x["recurringEventId"] = master.J["id"];
                    var os = im2.Groups[2].Value; x["originalStartTime"] = os.Length == 8 ? (object)new Dictionary<string, object> { { "date", os.Substring(0, 4) + "-" + os.Substring(4, 2) + "-" + os.Substring(6, 2) } } : new Dictionary<string, object> { { "dateTime", DateTime.ParseExact(os, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") } };
                    cur = Add(cal, x);
                }
                else if (im != null && im != (string)cur.J["etag"]) return FakeWeb.J(new Dictionary<string, object> { { "error", new Dictionary<string, object> { { "message", "Precondition Failed" } } } }, 412);
                foreach (var kv in js.Deserialize<Dictionary<string, object>>(q.Body)) cur.J[kv.Key] = kv.Value;
                FakeOnline190.Google(cur.J, q);   // 1.9
                Touch(cur); return FakeWeb.J(cur.J);
            }
            if (q.Method == "DELETE")
            {
                if (cur == null || (string)cur.J["status"] == "cancelled") return new FakeWeb.Resp { Status = 410 };
                if (im != null && im != (string)cur.J["etag"]) return new FakeWeb.Resp { Status = 412 };
                cur.J["status"] = "cancelled"; Touch(cur); return new FakeWeb.Resp { Status = 204 };
            }
            return new FakeWeb.Resp { Status = 405 };
        }
    }

    // ---------------- Microsoft Graph calendars (times kept in UTC, as with Prefer: outlook.timezone="UTC")
    public class FakeGraphCal
    {
        public readonly FakeWeb W = new FakeWeb(); public string Token = "cal-access-1";
        public readonly Dictionary<string, Dictionary<string, object>> Events = new Dictionary<string, Dictionary<string, object>>(); public readonly Dictionary<string, string> CalOf = new Dictionary<string, string>();
        public int N = 1, PageSize = 2;
        public string Url { get { return W.Url; } }
        public FakeGraphCal() { W.Handle = Handle; }
        public bool WithShared; public readonly Dictionary<string, List<string[]>> Busy = new Dictionary<string, List<string[]>>(StringComparer.OrdinalIgnoreCase);   // 1.7
        public Dictionary<string, object> Add(string cal, Dictionary<string, object> j) { lock (W) { var id = "AAMk" + N++; j["id"] = id; j["@odata.etag"] = "W/\"m" + N++ + "\""; if (!j.ContainsKey("iCalUId")) j["iCalUId"] = id + "@graph.example"; if (!j.ContainsKey("type")) j["type"] = j.ContainsKey("recurrence") && j["recurrence"] != null ? "seriesMaster" : "singleInstance"; Events[id] = j; CalOf[id] = cal; return j; } }
        public void Touch(Dictionary<string, object> j) { j["@odata.etag"] = "W/\"m" + N++ + "\""; }
        static List<object> L(Dictionary<string, object> j, string k) { object v; if (!j.TryGetValue(k, out v) || v == null) { var l = new List<object>(); j[k] = l; return l; } if (v is List<object>) return (List<object>)v; var r = ((System.Collections.IEnumerable)v).Cast<object>().ToList(); j[k] = r; return r; }
        FakeWeb.Resp Handle(FakeWeb.Req q)
        {
            if (q.Auth != "Bearer " + Token) return FakeWeb.J(new Dictionary<string, object> { { "error", new Dictionary<string, object> { { "code", "InvalidAuthenticationToken" }, { "message", "Access token is empty." } } } }, 401);
            var p = q.Path; var js = new JavaScriptSerializer(); Match m;
            if (p == "/me/calendar/getSchedule" && q.Method == "POST")   // 1.7
            {
                var req = js.Deserialize<Dictionary<string, object>>(q.Body); var val = new List<object>();
                if (!req.ContainsKey("startTime") || !req.ContainsKey("endTime")) return new FakeWeb.Resp { Status = 400 };
                foreach (var who in ((System.Collections.IEnumerable)req["schedules"]).Cast<string>())
                {
                    List<string[]> l;
                    if (!Busy.TryGetValue(who, out l)) { val.Add(new Dictionary<string, object> { { "scheduleId", who }, { "error", new Dictionary<string, object> { { "message", "The user isn't in your organisation." }, { "responseCode", "ErrorMailRecipientNotFound" } } } }); continue; }
                    val.Add(new Dictionary<string, object> { { "scheduleId", who }, { "availabilityView", "" }, { "scheduleItems", l.Select(b => new Dictionary<string, object> { { "status", b[2] }, { "start", new Dictionary<string, object> { { "dateTime", b[0] }, { "timeZone", "UTC" } } }, { "end", new Dictionary<string, object> { { "dateTime", b[1] }, { "timeZone", "UTC" } } } }).ToArray() } });
                }
                return FakeWeb.J(new Dictionary<string, object> { { "value", val.ToArray() } });
            }
            if (p == "/me/calendars" && WithShared) return FakeWeb.J(new Dictionary<string, object> { { "value", new object[] {
                new Dictionary<string, object> { { "id", "cal-main" }, { "name", "Calendar" }, { "hexColor", "#e5484d" }, { "canEdit", true }, { "isDefaultCalendar", true }, { "owner", new Dictionary<string, object> { { "name", "Alex" }, { "address", "alex@example.test" } } } },
                new Dictionary<string, object> { { "id", "cal-sam" }, { "name", "Sam's calendar" }, { "hexColor", "#2a9d8f" }, { "canEdit", false }, { "owner", new Dictionary<string, object> { { "name", "Sam Lee" }, { "address", "sam@example.org" } } } } } } });
            if (p == "/me/calendars") return FakeWeb.J(new Dictionary<string, object> { { "value", new object[] {
                new Dictionary<string, object> { { "id", "cal-main" }, { "name", "Calendar" }, { "hexColor", "#e5484d" }, { "canEdit", true }, { "isDefaultCalendar", true }, { "allowedOnlineMeetingProviders", new object[] { "teamsForBusiness" } } },
                new Dictionary<string, object> { { "id", "cal-bdays" }, { "name", "Birthdays" }, { "hexColor", "" }, { "canEdit", false } } } } });
            if ((m = Regex.Match(p, "^/me/calendars/([^/]+)/events$")).Success)
            {
                var cal = m.Groups[1].Value;
                if (q.Method == "POST") { var j = js.Deserialize<Dictionary<string, object>>(q.Body); FakeOnline190.Graph(j); return FakeWeb.J(Add(cal, j), 201); }   // 1.9: Teams
                var all = Events.Where(kv => CalOf[kv.Key] == cal).Select(kv => kv.Value).ToList(); int skip = 0; int.TryParse(q.Q("$skip"), out skip);
                var r = new Dictionary<string, object> { { "value", all.Skip(skip).Take(PageSize).ToArray() } };
                if (skip + PageSize < all.Count) r["@odata.nextLink"] = Url + "me/calendars/" + cal + "/events?$top=" + PageSize + "&$expand=exceptionOccurrences&$skip=" + (skip + PageSize);
                return FakeWeb.J(r);
            }
            if ((m = Regex.Match(p, "^/me/events/([^/]+)/instances$")).Success)
            {
                Dictionary<string, object> ev; if (!Events.TryGetValue(m.Groups[1].Value, out ev)) return new FakeWeb.Resp { Status = 404 };
                var from = DateTime.Parse(q.Q("startDateTime"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal).AddMinutes(1);
                var st = (Dictionary<string, object>)ev["start"]; var t0 = DateTime.Parse((string)st["dateTime"], CultureInfo.InvariantCulture);
                var at = from.Date + t0.TimeOfDay;
                return FakeWeb.J(new Dictionary<string, object> { { "value", new object[] { new Dictionary<string, object> { { "id", "inst-" + ev["id"] + "-" + at.ToString("yyyyMMdd") }, { "start", new Dictionary<string, object> { { "dateTime", at.ToString("yyyy-MM-dd'T'HH:mm:ss.0000000") }, { "timeZone", "UTC" } } } } } } });
            }
            if ((m = Regex.Match(p, "^/me/events/([^/]+)$")).Success)
            {
                var id = m.Groups[1].Value; Dictionary<string, object> ev;
                var inst = Regex.Match(id, "^inst-(.+)-(\\d{8})$");
                if (inst.Success)
                {
                    if (!Events.TryGetValue(inst.Groups[1].Value, out ev)) return new FakeWeb.Resp { Status = 404 };
                    var day = DateTime.ParseExact(inst.Groups[2].Value, "yyyyMMdd", CultureInfo.InvariantCulture);
                    if (q.Method == "DELETE") { L(ev, "cancelledOccurrences").Add("OID." + ev["id"] + "." + day.ToString("yyyy-MM-dd")); Touch(ev); return new FakeWeb.Resp { Status = 204 }; }
                    if (q.Method == "PATCH")
                    {
                        var ex = js.Deserialize<Dictionary<string, object>>(js.Serialize(ev)); ex.Remove("recurrence"); ex.Remove("exceptionOccurrences"); ex.Remove("cancelledOccurrences"); ex["id"] = id; ex["type"] = "exception"; ex["seriesMasterId"] = ev["id"];
                        var t0 = DateTime.Parse((string)((Dictionary<string, object>)ev["start"])["dateTime"], CultureInfo.InvariantCulture);
                        ex["originalStart"] = (day + t0.TimeOfDay).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
                        foreach (var kv in js.Deserialize<Dictionary<string, object>>(q.Body)) ex[kv.Key] = kv.Value;
                        ex["@odata.etag"] = "W/\"x" + N++ + "\""; var exl = L(ev, "exceptionOccurrences"); exl.RemoveAll(o => (string)((Dictionary<string, object>)o)["id"] == id); exl.Add(ex); Touch(ev);
                        return FakeWeb.J(ex);
                    }
                }
                if (!Events.TryGetValue(id, out ev)) return new FakeWeb.Resp { Status = 404 };
                var im = q.H("If-Match");
                if (q.Method == "GET") return FakeWeb.J(ev);
                if (im != null && im != (string)ev["@odata.etag"]) return FakeWeb.J(new Dictionary<string, object> { { "error", new Dictionary<string, object> { { "code", "ErrorIrresolvableConflict" }, { "message", "The change key passed in the request does not match the current change key for the item." } } } }, 412);
                if (q.Method == "DELETE") { Events.Remove(id); return new FakeWeb.Resp { Status = 204 }; }
                if (q.Method == "PATCH") { foreach (var kv in js.Deserialize<Dictionary<string, object>>(q.Body)) ev[kv.Key] = kv.Value; FakeOnline190.Graph(ev); ev["type"] = ev.ContainsKey("recurrence") && ev["recurrence"] != null ? "seriesMaster" : "singleInstance"; Touch(ev); return FakeWeb.J(ev); }
            }
            return new FakeWeb.Resp { Status = 404 };
        }
    }
}
