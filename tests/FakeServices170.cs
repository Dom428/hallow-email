// Hallow Email 1.7 test stand-ins: Microsoft Graph mail (folders, delta sync with paging / removals / an expired link, the MIME
// $value, PATCH isRead / flag / categories, move with a new id, delete, drafts from MIME, sendMail, attachments and upload sessions).
// Runs on 127.0.0.1 only. Made-up data only.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MimeKit;

namespace HallowEmail.Tests
{
    public class FakeGraphMail : FakeRest
    {
        public class Msg { public string Id, Folder; public byte[] Mime; public bool Read, Flagged, Draft; public List<string> Cats = new List<string>(); public int Ver; public DateTime When = DateTime.UtcNow; public List<Att> Atts = new List<Att>(); }
        public class Att { public string Name, Type; public byte[] Data; }
        public class Fold { public string Id, Name, Parent, Well; }
        public class Upload { public string Msg, Name, Type; public int Size; public MemoryStream Got = new MemoryStream(); public List<string> Ranges = new List<string>(); }
        public readonly List<Fold> Folders = new List<Fold>();
        public readonly List<Msg> Msgs = new List<Msg>();
        public readonly List<Tuple<string, string, int>> Removed = new List<Tuple<string, string, int>>();   // id, folder, version
        public readonly List<Msg> Sent = new List<Msg>();   // what went out (sendMail or a draft's /send)
        public readonly Dictionary<string, Upload> Uploads = new Dictionary<string, Upload>();
        public int Ver = 1, PageSize = 2; public bool ExpireNextDelta;
        public FakeGraphMail()
        {
            Token = "graph-mail-1"; W.Handle = Handle;
            foreach (var f in new[] { new[] { "f-inbox", "Inbox", "inbox" }, new[] { "f-sent", "Sent Items", "sentitems" }, new[] { "f-drafts", "Drafts", "drafts" }, new[] { "f-del", "Deleted Items", "deleteditems" }, new[] { "f-junk", "Junk Email", "junkemail" }, new[] { "f-arch", "Archive", "archive" }, new[] { "f-proj", "Projects", null } })
                Folders.Add(new Fold { Id = f[0], Name = f[1], Well = f[2] });
            Folders.Add(new Fold { Id = "f-proj-q1", Name = "Q1", Parent = "f-proj" });
        }
        public Msg Add(string folder, byte[] mime, bool read = false)
        {
            lock (W) { var m = new Msg { Id = "AAMkM" + N++, Folder = folder, Mime = mime, Read = read, Ver = Ver++ }; Msgs.Add(m); return m; }
        }
        public Msg Find(string subject) { lock (W) return Msgs.FirstOrDefault(m => Subject(m) == subject); }
        public static string Subject(Msg m) { return Load(m.Mime).Subject; }
        static MimeMessage Load(byte[] b) { using (var ms = new MemoryStream(b)) return MimeMessage.Load(ms); }
        public void Change(Msg m) { lock (W) m.Ver = Ver++; }
        public void Gone(Msg m) { lock (W) { Msgs.Remove(m); Removed.Add(Tuple.Create(m.Id, m.Folder, Ver++)); } }
        Fold F(string idOrWell) { return Folders.FirstOrDefault(f => f.Id == idOrWell || (f.Well != null && f.Well == idOrWell.ToLowerInvariant())); }
        static Dictionary<string, object> Addr(InternetAddress a) { var mb = a as MailboxAddress; return mb == null ? null : new Dictionary<string, object> { { "emailAddress", new Dictionary<string, object> { { "name", mb.Name ?? "" }, { "address", mb.Address } } } }; }
        Dictionary<string, object> Json(Msg m)
        {
            var mm = Load(m.Mime); var text = mm.TextBody ?? "";
            return new Dictionary<string, object> {
                { "id", m.Id }, { "subject", mm.Subject ?? "" }, { "from", mm.From.Count > 0 ? Addr(mm.From[0]) : null }, { "toRecipients", mm.To.Select(Addr).Where(x => x != null).ToArray() }, { "ccRecipients", mm.Cc.Select(Addr).Where(x => x != null).ToArray() },
                { "receivedDateTime", (mm.Date == DateTimeOffset.MinValue ? new DateTimeOffset(m.When) : mm.Date).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ") }, { "isRead", m.Read }, { "isDraft", m.Draft },
                { "flag", new Dictionary<string, object> { { "flagStatus", m.Flagged ? "flagged" : "notFlagged" } } }, { "hasAttachments", mm.Attachments.Any() || m.Atts.Count > 0 }, { "internetMessageId", "<" + (mm.MessageId ?? m.Id + "@graph.example") + ">" },
                { "bodyPreview", text.Length > 120 ? text.Substring(0, 120) : text }, { "categories", m.Cats.ToArray() }, { "conversationId", "conv-" + (mm.Subject ?? "").GetHashCode() } };
        }
        FakeWeb.Resp Handle(FakeWeb.Req q)
        {
            var p = q.Path; Match mt;
            // the upload address carries its own token (no Authorization header)
            if ((mt = Regex.Match(p, "^/upload/([^/]+)$")).Success && q.Method == "PUT")
            {
                Upload u; if (!Uploads.TryGetValue(mt.Groups[1].Value, out u)) return NotFound();
                var cr = Regex.Match(q.H("Content-Range") ?? "", @"^bytes (\d+)-(\d+)/(\d+)$"); if (!cr.Success) return new FakeWeb.Resp { Status = 400, Body = "{}" };
                long a = long.Parse(cr.Groups[1].Value), b = long.Parse(cr.Groups[2].Value);
                if (a != u.Got.Length || b - a + 1 != q.Raw.Length || (q.Raw.Length % (320 * 1024) != 0 && b + 1 != u.Size)) return new FakeWeb.Resp { Status = 416, Body = "{}" };
                u.Got.Write(q.Raw, 0, q.Raw.Length); u.Ranges.Add(cr.Value);
                if (u.Got.Length < u.Size) return FakeWeb.J(new Dictionary<string, object> { { "nextExpectedRanges", new[] { u.Got.Length + "-" } } });
                var dm = Msgs.FirstOrDefault(x => x.Id == u.Msg); if (dm != null) dm.Atts.Add(new Att { Name = u.Name, Type = u.Type, Data = u.Got.ToArray() });
                return FakeWeb.J(new Dictionary<string, object>(), 201);
            }
            if (!Authed(q)) return FakeWeb.J(new Dictionary<string, object> { { "error", new Dictionary<string, object> { { "code", "InvalidAuthenticationToken" }, { "message", "Access token is empty." } } } }, 401);
            // folders
            if ((mt = Regex.Match(p, "^/me/mailFolders/([^/]+)$")).Success && q.Method == "GET") { var f = F(mt.Groups[1].Value); return f == null ? NotFound() : FakeWeb.J(new Dictionary<string, object> { { "id", f.Id }, { "displayName", f.Name } }); }
            Func<string, FakeWeb.Resp> list = parent => FakeWeb.J(new Dictionary<string, object> { { "value", Folders.Where(f => f.Parent == parent).Select(f => (object)new Dictionary<string, object> {
                { "id", f.Id }, { "displayName", f.Name }, { "totalItemCount", Msgs.Count(m => m.Folder == f.Id) }, { "unreadItemCount", Msgs.Count(m => m.Folder == f.Id && !m.Read) }, { "childFolderCount", Folders.Count(x => x.Parent == f.Id) } }).ToArray() } });
            if (p == "/me/mailFolders" && q.Method == "GET") return list(null);
            if ((mt = Regex.Match(p, "^/me/mailFolders/([^/]+)/childFolders$")).Success) return list(mt.Groups[1].Value);
            if (p == "/me/mailFolders" && q.Method == "POST") { var j = Obj(q.Body); var f = new Fold { Id = "f-new" + N++, Name = (string)j["displayName"] }; Folders.Add(f); return FakeWeb.J(new Dictionary<string, object> { { "id", f.Id }, { "displayName", f.Name } }, 201); }
            // delta: pages of PageSize, then a delta link; removals as @removed
            if ((mt = Regex.Match(p, "^/me/mailFolders/([^/]+)/messages/delta$")).Success)
            {
                var f = F(mt.Groups[1].Value); if (f == null) return NotFound();
                int since = 0, skip = 0; var tok = q.Q("$deltatoken"); if (tok != null) int.TryParse(tok, out since); int.TryParse(q.Q("$skiptoken") ?? "0", out skip);
                if (tok != null && skip == 0 && ExpireNextDelta) { ExpireNextDelta = false; return FakeWeb.J(new Dictionary<string, object> { { "error", new Dictionary<string, object> { { "code", "SyncStateNotFound" }, { "message", "The sync state is gone." } } } }, 410); }
                var all = Msgs.Where(m => m.Folder == f.Id && m.Ver > since).OrderBy(m => m.Ver).Select(m => (object)Json(m))
                    .Concat(tok == null ? new object[0] : Removed.Where(r => r.Item2 == f.Id && r.Item3 > since).Select(r => (object)new Dictionary<string, object> { { "id", r.Item1 }, { "@removed", new Dictionary<string, object> { { "reason", "deleted" } } } })).ToList();
                var page = all.Skip(skip).Take(PageSize).ToArray(); var res = new Dictionary<string, object> { { "value", page } };
                var top = tok ?? "0";
                if (skip + PageSize < all.Count) res["@odata.nextLink"] = Url + "me/mailFolders/" + f.Id + "/messages/delta?$deltatoken=" + (tok ?? "0") + "&$skiptoken=" + (skip + PageSize);
                else res["@odata.deltaLink"] = Url + "me/mailFolders/" + f.Id + "/messages/delta?$deltatoken=" + (Ver - 1);
                return FakeWeb.J(res);
            }
            // one message
            if ((mt = Regex.Match(p, "^/me/messages/([^/]+)/\\$value$")).Success) { var m = Msgs.FirstOrDefault(x => x.Id == mt.Groups[1].Value); return m == null ? NotFound() : new FakeWeb.Resp { Body = Encoding.UTF8.GetString(m.Mime), Type = "message/rfc822" }; }
            if ((mt = Regex.Match(p, "^/me/messages/([^/]+)/move$")).Success)
            {
                var m = Msgs.FirstOrDefault(x => x.Id == mt.Groups[1].Value); if (m == null) return NotFound();
                var d = F((string)Obj(q.Body)["destinationId"]); if (d == null) return NotFound();
                Gone(m); var n = Add(d.Id, m.Mime, m.Read); n.Flagged = m.Flagged; n.Cats = m.Cats.ToList();
                return FakeWeb.J(Json(n), 201);
            }
            if ((mt = Regex.Match(p, "^/me/messages/([^/]+)/attachments$")).Success && q.Method == "POST")
            {
                var m = Msgs.FirstOrDefault(x => x.Id == mt.Groups[1].Value); if (m == null) return NotFound(); var j = Obj(q.Body);
                if (q.Body.Length > 4 * 1024 * 1024) return FakeWeb.J(new Dictionary<string, object> { { "error", new Dictionary<string, object> { { "message", "Request too large" } } } }, 413);
                m.Atts.Add(new Att { Name = (string)j["name"], Type = (string)j["contentType"], Data = Convert.FromBase64String((string)j["contentBytes"]) });
                return FakeWeb.J(new Dictionary<string, object> { { "id", "att" + N++ } }, 201);
            }
            if ((mt = Regex.Match(p, "^/me/messages/([^/]+)/attachments/createUploadSession$")).Success)
            {
                var m = Msgs.FirstOrDefault(x => x.Id == mt.Groups[1].Value); if (m == null) return NotFound();
                var it = (Dictionary<string, object>)Obj(q.Body)["AttachmentItem"]; var sid = "up" + N++;
                Uploads[sid] = new Upload { Msg = m.Id, Name = (string)it["name"], Type = (string)it["contentType"], Size = Convert.ToInt32(it["size"]) };
                return FakeWeb.J(new Dictionary<string, object> { { "uploadUrl", Url + "upload/" + sid }, { "nextExpectedRanges", new[] { "0-" } } });
            }
            if ((mt = Regex.Match(p, "^/me/messages/([^/]+)/send$")).Success)
            {
                var m = Msgs.FirstOrDefault(x => x.Id == mt.Groups[1].Value); if (m == null) return NotFound();
                Gone(m); var s = Add("f-sent", m.Mime, true); s.Atts = m.Atts; Sent.Add(s); return new FakeWeb.Resp { Status = 202 };
            }
            if ((mt = Regex.Match(p, "^/me/messages/([^/]+)$")).Success)
            {
                var m = Msgs.FirstOrDefault(x => x.Id == mt.Groups[1].Value); if (m == null) return NotFound();
                if (q.Method == "DELETE") { Gone(m); return new FakeWeb.Resp { Status = 204 }; }
                if (q.Method == "PATCH")
                {
                    var j = Obj(q.Body);
                    if (j.ContainsKey("isRead")) m.Read = (bool)j["isRead"];
                    if (j.ContainsKey("flag")) m.Flagged = (string)((Dictionary<string, object>)j["flag"])["flagStatus"] == "flagged";
                    if (j.ContainsKey("categories")) m.Cats = ((System.Collections.IEnumerable)j["categories"]).Cast<object>().Select(x => (string)x).ToList();
                    Change(m); return FakeWeb.J(Json(m));
                }
                return FakeWeb.J(Json(m));
            }
            // a draft from base64 MIME; sending base64 MIME
            if (p == "/me/messages" && q.Method == "POST")
            {
                if (!(q.H("Content-Type") ?? "").StartsWith("text/plain")) return new FakeWeb.Resp { Status = 415, Body = "{}" };
                var d = Add("f-drafts", Convert.FromBase64String(q.Body), true); d.Draft = true; return FakeWeb.J(Json(d), 201);
            }
            if (p == "/me/sendMail" && q.Method == "POST")
            {
                if (!(q.H("Content-Type") ?? "").StartsWith("text/plain")) return new FakeWeb.Resp { Status = 415, Body = "{}" };
                var s = Add("f-sent", Convert.FromBase64String(q.Body), true); Sent.Add(s); return new FakeWeb.Resp { Status = 202 };
            }
            return NotFound();
        }
    }
}
