// Hallow Email 1.6 test stand-ins on 127.0.0.1: Google Tasks, Microsoft To Do, CardDAV, Google People, Graph contacts, Graph mailbox
// settings, Gmail's vacation setting and a ManageSieve server (RFC 5804, no TLS - the client allows that only in tests, on 127.0.0.1).
// Made-up lists, tasks, people and scripts only; nothing here ever talks to a real service.
using System;
using System.Collections.Generic;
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
    // a small JSON object store shared by the REST stand-ins
    public class FakeRest
    {
        public readonly FakeWeb W = new FakeWeb(); public string Token = "feature-access-1"; public int N = 1;
        public string Url { get { return W.Url; } }
        protected static readonly JavaScriptSerializer Js = new JavaScriptSerializer();
        public static Dictionary<string, object> Obj(string body) { return string.IsNullOrEmpty(body) ? new Dictionary<string, object>() : Js.Deserialize<Dictionary<string, object>>(body); }
        protected bool Authed(FakeWeb.Req q) { return q.Auth == "Bearer " + Token; }
        protected static FakeWeb.Resp Unauth() { return FakeWeb.J(new Dictionary<string, object> { { "error", new Dictionary<string, object> { { "message", "Invalid Credentials" } } } }, 401); }
        protected static FakeWeb.Resp NotFound() { return new FakeWeb.Resp { Status = 404, Body = "{}" }; }
        protected static FakeWeb.Resp Pre() { return FakeWeb.J(new Dictionary<string, object> { { "error", new Dictionary<string, object> { { "message", "Precondition Failed" } } } }, 412); }
    }

    // ---------------- Google Tasks API v1: one list, tasks with sub-tasks (parent)
    public class FakeGoogleTasks : FakeRest
    {
        public readonly List<Dictionary<string, object>> Lists = new List<Dictionary<string, object>> { new Dictionary<string, object> { { "id", "gl1" }, { "title", "My Tasks" } } };
        public readonly Dictionary<string, List<Dictionary<string, object>>> Tasks = new Dictionary<string, List<Dictionary<string, object>>> { { "gl1", new List<Dictionary<string, object>>() } };
        public FakeGoogleTasks() { W.Handle = Handle; }
        public Dictionary<string, object> Add(string list, Dictionary<string, object> t) { lock (W) { if (!t.ContainsKey("id")) t["id"] = "gt" + N++; t["etag"] = "\"ge" + N++ + "\""; if (!t.ContainsKey("status")) t["status"] = "needsAction"; Tasks[list].Add(t); return t; } }
        public Dictionary<string, object> Find(string title) { lock (W) return Tasks.Values.SelectMany(x => x).FirstOrDefault(t => (string)t["title"] == title); }
        public void Touch(Dictionary<string, object> t) { t["etag"] = "\"ge" + N++ + "\""; }
        FakeWeb.Resp Handle(FakeWeb.Req q)
        {
            if (!Authed(q)) return Unauth();
            if (q.Path == "/users/@me/lists") return FakeWeb.J(new Dictionary<string, object> { { "items", Lists.ToArray() } });
            var m = Regex.Match(q.Path, "^/lists/([^/]+)/tasks(?:/([^/]+))?$"); if (!m.Success) return NotFound();
            List<Dictionary<string, object>> l; if (!Tasks.TryGetValue(m.Groups[1].Value, out l)) return NotFound();
            var id = m.Groups[2].Success ? m.Groups[2].Value : null; var cur = id == null ? null : l.FirstOrDefault(t => (string)t["id"] == id);
            if (q.Method == "GET" && id == null) return FakeWeb.J(new Dictionary<string, object> { { "items", l.ToArray() } });
            if (q.Method == "POST") { var j = Obj(q.Body); j.Remove("id"); if (q.Q("parent") != null) j["parent"] = q.Q("parent"); return FakeWeb.J(Add(m.Groups[1].Value, j)); }
            if (cur == null) return NotFound();
            var im = q.H("If-Match"); if (im != null && im != (string)cur["etag"]) return Pre();
            if (q.Method == "PATCH") { foreach (var kv in Obj(q.Body)) cur[kv.Key] = kv.Value; Touch(cur); return FakeWeb.J(cur); }
            if (q.Method == "DELETE") { l.Remove(cur); l.RemoveAll(t => t.ContainsKey("parent") && (string)t["parent"] == id); return new FakeWeb.Resp { Status = 204 }; }
            return new FakeWeb.Resp { Status = 405 };
        }
    }

    // ---------------- Microsoft To Do (Graph): lists, tasks, checklist items, linked resources
    public class FakeTodo : FakeRest
    {
        public readonly Dictionary<string, List<Dictionary<string, object>>> Tasks = new Dictionary<string, List<Dictionary<string, object>>> { { "tl1", new List<Dictionary<string, object>>() } };
        public FakeTodo() { W.Handle = Handle; }
        public Dictionary<string, object> Find(string title) { lock (W) return Tasks.Values.SelectMany(x => x).FirstOrDefault(t => (string)t["title"] == title); }
        public void Touch(Dictionary<string, object> t) { t["@odata.etag"] = "W/\"te" + N++ + "\""; }
        static List<object> L(Dictionary<string, object> t, string k) { object o; if (!t.TryGetValue(k, out o) || !(o is System.Collections.IEnumerable) || o is string) { var n = new List<object>(); t[k] = n; return n; } var l = o as List<object>; if (l == null) { l = ((System.Collections.IEnumerable)o).Cast<object>().ToList(); t[k] = l; } return l; }
        public Dictionary<string, object> Add(string list, Dictionary<string, object> j) { lock (W) { j["id"] = "AAT" + N++; Touch(j); if (!j.ContainsKey("status")) j["status"] = "notStarted"; L(j, "checklistItems"); L(j, "linkedResources"); Tasks[list].Add(j); return j; } }
        FakeWeb.Resp Handle(FakeWeb.Req q)
        {
            if (!Authed(q)) return Unauth();
            if (q.Path == "/me/todo/lists") return FakeWeb.J(new Dictionary<string, object> { { "value", new object[] { new Dictionary<string, object> { { "id", "tl1" }, { "displayName", "Tasks" }, { "wellknownListName", "defaultList" } } } } });
            var m = Regex.Match(q.Path, "^/me/todo/lists/([^/]+)/tasks(?:/([^/]+))?(?:/checklistItems(?:/([^/]+))?)?$"); if (!m.Success) return NotFound();
            List<Dictionary<string, object>> l; if (!Tasks.TryGetValue(m.Groups[1].Value, out l)) return NotFound();
            var id = m.Groups[2].Success ? m.Groups[2].Value : null; var cur = id == null ? null : l.FirstOrDefault(t => (string)t["id"] == id);
            bool cl = q.Path.Contains("/checklistItems");
            if (q.Method == "GET" && id == null) return FakeWeb.J(new Dictionary<string, object> { { "value", l.ToArray() } });
            if (q.Method == "POST" && id == null) return FakeWeb.J(Add(m.Groups[1].Value, Obj(q.Body)), 201);
            if (cur == null) return NotFound();
            if (cl)
            {
                var items = L(cur, "checklistItems"); var cid = m.Groups[3].Success ? m.Groups[3].Value : null; var ci = cid == null ? null : items.Cast<Dictionary<string, object>>().FirstOrDefault(x => (string)x["id"] == cid);
                if (q.Method == "POST") { var j = Obj(q.Body); j["id"] = "CL" + N++; items.Add(j); Touch(cur); return FakeWeb.J(j, 201); }
                if (ci == null) return NotFound();
                if (q.Method == "PATCH") { foreach (var kv in Obj(q.Body)) ci[kv.Key] = kv.Value; Touch(cur); return FakeWeb.J(ci); }
                if (q.Method == "DELETE") { items.Remove(ci); Touch(cur); return new FakeWeb.Resp { Status = 204 }; }
            }
            var im = q.H("If-Match"); if (im != null && im != (string)cur["@odata.etag"]) return Pre();
            if (q.Method == "PATCH") { foreach (var kv in Obj(q.Body)) cur[kv.Key] = kv.Value; Touch(cur); return FakeWeb.J(cur); }
            if (q.Method == "DELETE") { l.Remove(cur); return new FakeWeb.Resp { Status = 204 }; }
            return new FakeWeb.Resp { Status = 405 };
        }
    }

    // ---------------- CardDAV: /principals/alex/ -> /card/alex/ with one address book "main"
    public class FakeCardDav
    {
        public readonly FakeWeb W = new FakeWeb(); public string User = "alex@example.test", Pass = "app-pass-card-1";
        public readonly Dictionary<string, string[]> Cards = new Dictionary<string, string[]>();   // href -> { vcard, etag }
        public int CTag = 1, Next = 1; public const string Book = "/card/alex/main/";
        public string Url { get { return W.Url; } }
        public FakeCardDav() { W.Handle = Handle; }
        public void Put(string name, string vcf) { lock (W) { Cards[Book + name] = new[] { vcf, "\"c" + Next++ + "\"" }; CTag++; } }
        static string Esc(string s) { return System.Security.SecurityElement.Escape(s); }
        static FakeWeb.Resp Multi(string inner) { return new FakeWeb.Resp { Status = 207, Type = "application/xml; charset=utf-8", Body = "<?xml version=\"1.0\"?><d:multistatus xmlns:d=\"DAV:\" xmlns:card=\"urn:ietf:params:xml:ns:carddav\" xmlns:cs=\"http://calendarserver.org/ns/\">" + inner + "</d:multistatus>" }; }
        static string R(string href, string props) { return "<d:response><d:href>" + Esc(href) + "</d:href><d:propstat><d:prop>" + props + "</d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>"; }
        FakeWeb.Resp Handle(FakeWeb.Req q)
        {
            if (q.Auth != CalHttp.Basic(User, Pass)) return new FakeWeb.Resp { Status = 401, Body = "Unauthorized", Type = "text/plain" };
            var p = q.Path;
            if (q.Method == "PROPFIND")
            {
                if (p == "/" || p == "/.well-known/carddav") return Multi(R(p, "<d:current-user-principal><d:href>/principals/alex/</d:href></d:current-user-principal>"));
                if (p == "/principals/alex/") return Multi(R(p, "<card:addressbook-home-set><d:href>/card/alex/</d:href></card:addressbook-home-set>"));
                if (p == "/card/alex/") return Multi(R("/card/alex/", "<d:resourcetype><d:collection/></d:resourcetype>") + R(Book, "<d:resourcetype><d:collection/><card:addressbook/></d:resourcetype><d:displayname>Contacts</d:displayname><cs:getctag>" + CTag + "</cs:getctag>"));
                if (p == Book && q.H("Depth") == "0") return Multi(R(p, "<cs:getctag>" + CTag + "</cs:getctag>"));
                if (p == Book) return Multi(R(Book, "<d:resourcetype><d:collection/><card:addressbook/></d:resourcetype>") + string.Concat(Cards.Select(kv => R(kv.Key, "<d:getetag>" + Esc(kv.Value[1]) + "</d:getetag><d:resourcetype/>"))));
                return new FakeWeb.Resp { Status = 404 };
            }
            if (q.Method == "REPORT" && p == Book)
            {
                var sb = new StringBuilder();
                foreach (Match m in Regex.Matches(q.Body, "<d:href>([^<]+)</d:href>")) { string[] c; var href = WebUtility.HtmlDecode(m.Groups[1].Value); if (Cards.TryGetValue(href, out c)) sb.Append(R(href, "<d:getetag>" + Esc(c[1]) + "</d:getetag><card:address-data>" + Esc(c[0]) + "</card:address-data>")); }
                return Multi(sb.ToString());
            }
            if (!p.StartsWith(Book)) return new FakeWeb.Resp { Status = 404 };
            string[] cur; Cards.TryGetValue(p, out cur);
            var im = q.H("If-Match"); var inm = q.H("If-None-Match");
            if (q.Method == "GET") return cur == null ? new FakeWeb.Resp { Status = 404 } : new FakeWeb.Resp { Body = cur[0], Type = "text/vcard", Headers = { { "ETag", cur[1] } } };
            if (q.Method == "PUT")
            {
                if ((im != null && (cur == null || im != cur[1])) || (inm == "*" && cur != null)) return new FakeWeb.Resp { Status = 412 };
                var et = "\"c" + Next++ + "\""; Cards[p] = new[] { q.Body, et }; CTag++;
                return new FakeWeb.Resp { Status = cur == null ? 201 : 204, Headers = { { "ETag", et } } };
            }
            if (q.Method == "DELETE")
            {
                if (cur == null) return new FakeWeb.Resp { Status = 404 };
                if (im != null && im != cur[1]) return new FakeWeb.Resp { Status = 412 };
                Cards.Remove(p); CTag++; return new FakeWeb.Resp { Status = 204 };
            }
            return new FakeWeb.Resp { Status = 405 };
        }
    }

    // ---------------- Google People API: connections, createContact, updateContact (etag checked), deleteContact
    public class FakePeople : FakeRest
    {
        public readonly List<Dictionary<string, object>> People = new List<Dictionary<string, object>>();
        public FakePeople() { W.Handle = Handle; }
        public Dictionary<string, object> Add(string name, string email)
        {
            lock (W) { var p = new Dictionary<string, object> { { "resourceName", "people/c" + N++ }, { "etag", "%E" + N++ }, { "names", new object[] { new Dictionary<string, object> { { "displayName", name } } } }, { "emailAddresses", new object[] { new Dictionary<string, object> { { "value", email } } } } }; People.Add(p); return p; }
        }
        public Dictionary<string, object> Find(string resource) { lock (W) return People.FirstOrDefault(x => (string)x["resourceName"] == resource); }
        static Dictionary<string, object> FromBody(Dictionary<string, object> j)
        {
            var names = j.ContainsKey("names") ? ((System.Collections.IEnumerable)j["names"]).Cast<Dictionary<string, object>>().Select(n => (object)new Dictionary<string, object> { { "displayName", n.ContainsKey("unstructuredName") ? n["unstructuredName"] : n["displayName"] } }).ToArray() : new object[0];
            var r = new Dictionary<string, object>(j); r["names"] = names; r.Remove("etag"); return r;
        }
        FakeWeb.Resp Handle(FakeWeb.Req q)
        {
            if (!Authed(q)) return Unauth();
            if (q.Method == "GET" && q.Path == "/people/me/connections") return FakeWeb.J(new Dictionary<string, object> { { "connections", People.ToArray() }, { "totalItems", People.Count } });
            if (q.Method == "POST" && q.Path == "/people:createContact") { var x = FromBody(Obj(q.Body)); x["resourceName"] = "people/c" + N++; x["etag"] = "%E" + N++; lock (W) People.Add(x); return FakeWeb.J(x); }
            var m = Regex.Match(q.Path, "^/(people/[^:]+):(updateContact|deleteContact)$"); if (!m.Success) return NotFound();
            var cur = Find(m.Groups[1].Value); if (cur == null) return NotFound();
            if (m.Groups[2].Value == "deleteContact") { lock (W) People.Remove(cur); return FakeWeb.J(new Dictionary<string, object>()); }
            var j = Obj(q.Body); if (!j.ContainsKey("etag") || (string)j["etag"] != (string)cur["etag"]) return FakeWeb.J(new Dictionary<string, object> { { "error", new Dictionary<string, object> { { "status", "FAILED_PRECONDITION" }, { "message", "Request person.etag is different than the current person.etag." } } } }, 400);
            foreach (var kv in FromBody(j)) cur[kv.Key] = kv.Value; cur["etag"] = "%E" + N++; return FakeWeb.J(cur);
        }
    }

    // ---------------- Graph contacts, mailbox settings (automatic replies) and Gmail's vacation setting on one stand-in
    public class FakeGraphMisc : FakeRest
    {
        public readonly List<Dictionary<string, object>> Contacts = new List<Dictionary<string, object>>();
        public Dictionary<string, object> Mailbox = new Dictionary<string, object> { { "automaticRepliesSetting", new Dictionary<string, object> { { "status", "disabled" }, { "externalAudience", "all" }, { "internalReplyMessage", "" }, { "externalReplyMessage", "" } } }, { "timeZone", "UTC" } };
        public Dictionary<string, object> Vacation = new Dictionary<string, object> { { "enableAutoReply", false } };
        public string LastPatch, LastPut;
        public FakeGraphMisc() { W.Handle = Handle; }
        public Dictionary<string, object> AddContact(string name, string email) { lock (W) { var c = new Dictionary<string, object> { { "id", "AAC" + N++ }, { "@odata.etag", "W/\"k" + N++ + "\"" }, { "displayName", name }, { "emailAddresses", new object[] { new Dictionary<string, object> { { "address", email }, { "name", name } } } }, { "companyName", null }, { "personalNotes", "" } }; Contacts.Add(c); return c; } }
        FakeWeb.Resp Handle(FakeWeb.Req q)
        {
            if (!Authed(q)) return Unauth();
            if (q.Path == "/me/mailboxSettings") { if (q.Method == "PATCH") { LastPatch = q.Body; foreach (var kv in Obj(q.Body)) Mailbox[kv.Key] = kv.Value; } return FakeWeb.J(Mailbox); }
            if (q.Path == "/users/me/settings/vacation") { if (q.Method == "PUT") { LastPut = q.Body; Vacation = Obj(q.Body); } return FakeWeb.J(Vacation); }
            if (q.Path == "/me/contacts" && q.Method == "GET") return FakeWeb.J(new Dictionary<string, object> { { "value", Contacts.ToArray() } });
            if (q.Path == "/me/contacts" && q.Method == "POST") { var j = Obj(q.Body); j["id"] = "AAC" + N++; j["@odata.etag"] = "W/\"k" + N++ + "\""; lock (W) Contacts.Add(j); return FakeWeb.J(j, 201); }
            var m = Regex.Match(q.Path, "^/me/contacts/([^/]+)$"); if (!m.Success) return NotFound();
            var cur = Contacts.FirstOrDefault(x => (string)x["id"] == m.Groups[1].Value); if (cur == null) return NotFound();
            if (q.Method == "PATCH") { var im = q.H("If-Match"); if (im != null && im != (string)cur["@odata.etag"]) return Pre(); foreach (var kv in Obj(q.Body)) cur[kv.Key] = kv.Value; cur["@odata.etag"] = "W/\"k" + N++ + "\""; return FakeWeb.J(cur); }
            if (q.Method == "DELETE") { lock (W) Contacts.Remove(cur); return new FakeWeb.Resp { Status = 204 }; }
            return new FakeWeb.Resp { Status = 405 };
        }
    }

    // ---------------- ManageSieve (RFC 5804) on 127.0.0.1 - plain text, PLAIN auth, scripts in memory
    public class FakeSieve
    {
        public readonly int Port; readonly TcpListener l; public string User = "alex@example.test", Pass = "app-pass-sieve-1";
        public readonly Dictionary<string, string> Scripts = new Dictionary<string, string>(); public string Active; public bool StartTls, NoVacation, Imap4Flags;   // 1.8: Imap4Flags
        public readonly List<string> Log = new List<string>();
        public FakeSieve()
        {
            l = new TcpListener(IPAddress.Loopback, 0); l.Start(); Port = ((IPEndPoint)l.LocalEndpoint).Port;
            new Thread(() => { while (true) { TcpClient c; try { c = l.AcceptTcpClient(); } catch { return; } new Thread(() => Serve(c)) { IsBackground = true }.Start(); } }) { IsBackground = true }.Start();
        }
        public void Stop() { try { l.Stop(); } catch { } }
        static string ReadLine(Stream s)
        {
            var b = new List<byte>(); int x;
            while ((x = s.ReadByte()) >= 0) { if (x == '\n') break; if (x != '\r') b.Add((byte)x); }
            return x < 0 && b.Count == 0 ? null : Encoding.UTF8.GetString(b.ToArray());
        }
        static string Quoted(string line, int n) { var ms = Regex.Matches(line, "\"((?:[^\"\\\\]|\\\\.)*)\""); return ms.Count > n ? ms[n].Groups[1].Value : null; }
        void Serve(TcpClient c)
        {
            try
            {
                using (c) using (var s = c.GetStream())
                {
                    Action<string> send = t => { var b = Encoding.UTF8.GetBytes(t + "\r\n"); s.Write(b, 0, b.Length); };
                    send("\"IMPLEMENTATION\" \"Hallow test Sieve\""); send("\"SASL\" \"PLAIN\""); send("\"SIEVE\" \"fileinto reject envelope" + (NoVacation ? "" : " vacation") + (Imap4Flags ? " imap4flags" : "") + " date relational\"");
                    if (StartTls) send("\"STARTTLS\""); send("\"VERSION\" \"1.0\""); send("OK \"Hallow test Sieve ready\"");
                    bool authed = false; string line;
                    while ((line = ReadLine(s)) != null)
                    {
                        var cmd = line.Split(' ')[0].ToUpperInvariant(); lock (Log) Log.Add(cmd);
                        if (cmd == "LOGOUT") { send("OK \"Bye\""); return; }
                        if (cmd == "STARTTLS") { send("NO \"No TLS in the test server\""); continue; }
                        if (cmd == "AUTHENTICATE")
                        {
                            var raw = Encoding.UTF8.GetString(Convert.FromBase64String(Quoted(line, 1) ?? "")).Split('\0');
                            authed = raw.Length == 3 && raw[1] == User && raw[2] == Pass; send(authed ? "OK \"Logged in\"" : "NO \"Authentication failed\""); continue;
                        }
                        if (!authed) { send("NO \"Log in first\""); continue; }
                        if (cmd == "LISTSCRIPTS") { lock (Scripts) foreach (var k in Scripts.Keys) send("\"" + k + "\"" + (k == Active ? " ACTIVE" : "")); send("OK \"Listscripts completed\""); continue; }
                        if (cmd == "GETSCRIPT") { string sc; lock (Scripts) Scripts.TryGetValue(Quoted(line, 0) ?? "", out sc); if (sc == null) { send("NO \"No such script\""); continue; } send("{" + Encoding.UTF8.GetByteCount(sc) + "}"); send(sc); send("OK \"Getscript completed\""); continue; }
                        if (cmd == "PUTSCRIPT")
                        {
                            var name = Quoted(line, 0); var m = Regex.Match(line, @"\{(\d+)\+?\}$"); var n = int.Parse(m.Groups[1].Value);
                            var buf = new byte[n]; int got = 0; while (got < n) { var k = s.Read(buf, got, n - got); if (k <= 0) break; got += k; }
                            ReadLine(s);
                            lock (Scripts) Scripts[name] = Encoding.UTF8.GetString(buf); send("OK \"Putscript completed\""); continue;
                        }
                        if (cmd == "SETACTIVE") { var name = Quoted(line, 0); lock (Scripts) { if (name != "" && !Scripts.ContainsKey(name)) { send("NO \"No such script\""); continue; } Active = name == "" ? null : name; } send("OK \"Setactive completed\""); continue; }
                        send("NO \"Unknown command\"");
                    }
                }
            }
            catch { }
        }
    }
}
