// Hallow Email 1.8 test stand-ins: more of Microsoft Graph (mailboxes shared with you under /users/{address}, inbox rules,
// the master category list, $search, meeting rooms, listing and creating messages in a folder for backups) on top of the 1.7
// mail stand-in, and Gmail filters + labels. Runs on 127.0.0.1 only. Made-up data only.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MimeKit;

namespace HallowEmail.Tests
{
    public class FakeGraph180 : FakeGraphMail
    {
        public string SharedToken = "shared-access-1", RulesToken = "rules-access-1", CatToken = "cat-access-1", RoomToken = "room-access-1";
        public class Box { public string Address; public List<Fold> Folders = new List<Fold>(); public List<Msg> Msgs = new List<Msg>(); public bool CanSendAs; }
        public readonly Dictionary<string, Box> Boxes = new Dictionary<string, Box>(StringComparer.OrdinalIgnoreCase);
        public readonly List<Dictionary<string, object>> Rules = new List<Dictionary<string, object>>();
        public readonly List<Dictionary<string, object>> Masters = new List<Dictionary<string, object>> { new Dictionary<string, object> { { "id", "mc1" }, { "displayName", "Red category" }, { "color", "preset0" } } };
        public readonly List<string> SentAs = new List<string>();   // address the shared sendMail went out as
        public bool RoomsForbidden; public readonly List<Dictionary<string, object>> Rooms = new List<Dictionary<string, object>>();
        public FakeGraph180()
        {
            var inner = W.Handle; W.Handle = q => More(q) ?? inner(q);
        }
        public Box AddBox(string address, bool sendAs)
        {
            var b = new Box { Address = address, CanSendAs = sendAs };
            b.Folders.Add(new Fold { Id = "s-inbox-" + N++, Name = "Inbox", Well = "inbox" }); b.Folders.Add(new Fold { Id = "s-sent-" + N++, Name = "Sent Items", Well = "sentitems" });
            Boxes[address] = b; return b;
        }
        public Msg AddShared(Box b, byte[] mime, bool read = false) { lock (W) { var m = new Msg { Id = "SHRD" + N++, Folder = b.Folders[0].Id, Mime = mime, Read = read }; b.Msgs.Add(m); return m; } }
        static FakeWeb.Resp Err(int status, string code) { return FakeWeb.J(new Dictionary<string, object> { { "error", new Dictionary<string, object> { { "code", code }, { "message", code } } } }, status); }
        static string Subj(Msg m) { return Subject(m); }
        Dictionary<string, object> Brief(Msg m, string parent)
        {
            MimeMessage mm; using (var ms = new MemoryStream(m.Mime)) mm = MimeMessage.Load(ms);
            var f = mm.From.Mailboxes.FirstOrDefault();
            return new Dictionary<string, object> { { "id", m.Id }, { "subject", mm.Subject ?? "" }, { "from", f == null ? null : new Dictionary<string, object> { { "emailAddress", new Dictionary<string, object> { { "name", f.Name ?? "" }, { "address", f.Address } } } } },
                { "toRecipients", new object[0] }, { "receivedDateTime", (mm.Date == DateTimeOffset.MinValue ? new DateTimeOffset(m.When) : mm.Date).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ") }, { "isRead", m.Read },
                { "flag", new Dictionary<string, object> { { "flagStatus", m.Flagged ? "flagged" : "notFlagged" } } }, { "hasAttachments", false }, { "internetMessageId", "<" + (mm.MessageId ?? m.Id) + ">" },
                { "bodyPreview", (mm.TextBody ?? "").Length > 80 ? mm.TextBody.Substring(0, 80) : mm.TextBody ?? "" }, { "categories", m.Cats.ToArray() }, { "parentFolderId", parent ?? m.Folder }, { "conversationId", "c" + m.Id } };
        }
        FakeWeb.Resp More(FakeWeb.Req q)
        {
            var p = q.Path; Match mt;
            // ---- mailboxes shared with you
            if ((mt = Regex.Match(p, "^/users/([^/]+)(/.*)$")).Success)
            {
                if (q.Auth != "Bearer " + SharedToken) return Err(401, "InvalidAuthenticationToken");
                Box b; if (!Boxes.TryGetValue(mt.Groups[1].Value, out b)) return Err(404, "ErrorInvalidUser");
                var rest = mt.Groups[2].Value;
                if (rest == "/mailFolders/inbox" && q.Method == "GET") return FakeWeb.J(new Dictionary<string, object> { { "id", b.Folders[0].Id } });
                if (rest == "/mailFolders" && q.Method == "GET") return FakeWeb.J(new Dictionary<string, object> { { "value", b.Folders.Select(f => (object)new Dictionary<string, object> { { "id", f.Id }, { "displayName", f.Name }, { "childFolderCount", 0 }, { "totalItemCount", b.Msgs.Count(m => m.Folder == f.Id) }, { "unreadItemCount", 0 } }).ToArray() } });
                if ((mt = Regex.Match(rest, "^/mailFolders/([^/]+)/messages$")).Success && q.Method == "GET") { var fid = mt.Groups[1].Value; lock (W) return FakeWeb.J(new Dictionary<string, object> { { "value", b.Msgs.Where(m => m.Folder == fid).Select(m => (object)Brief(m, fid)).ToArray() } }); }
                if ((mt = Regex.Match(rest, "^/messages/([^/]+)/\\$value$")).Success) { var m = b.Msgs.FirstOrDefault(x => x.Id == mt.Groups[1].Value); if (m == null) return NotFound(); return new FakeWeb.Resp { Body = Encoding.UTF8.GetString(m.Mime), Type = "message/rfc822" }; }
                if ((mt = Regex.Match(rest, "^/messages/([^/]+)$")).Success && q.Method == "PATCH")
                {
                    var m = b.Msgs.FirstOrDefault(x => x.Id == mt.Groups[1].Value); if (m == null) return NotFound(); var j = Obj(q.Body);
                    if (j.ContainsKey("isRead")) m.Read = (bool)j["isRead"];
                    if (j.ContainsKey("categories")) m.Cats = ((System.Collections.IEnumerable)j["categories"]).Cast<object>().Select(o => (string)o).ToList();
                    if (j.ContainsKey("flag")) m.Flagged = (string)((Dictionary<string, object>)j["flag"])["flagStatus"] == "flagged";
                    return FakeWeb.J(Brief(m, null));
                }
                if (rest == "/sendMail" && q.Method == "POST")
                {
                    if (!b.CanSendAs) return Err(403, "ErrorSendAsDenied");
                    var mime = Convert.FromBase64String(q.Body); lock (W) { SentAs.Add(b.Address); Sent.Add(new Msg { Id = "sent" + N++, Mime = mime }); }
                    return new FakeWeb.Resp { Status = 202, Body = "" };
                }
                return NotFound();
            }
            // ---- inbox rules
            if (p.StartsWith("/me/mailFolders/inbox/messageRules"))
            {
                if (q.Auth != "Bearer " + RulesToken) return Err(401, "InvalidAuthenticationToken");
                var id = p.Length > "/me/mailFolders/inbox/messageRules/".Length ? p.Substring("/me/mailFolders/inbox/messageRules/".Length) : null;
                lock (W)
                {
                    if (id == null && q.Method == "GET") return FakeWeb.J(new Dictionary<string, object> { { "value", Rules.ToArray() } });
                    if (id == null && q.Method == "POST") { var j = Obj(q.Body); j["id"] = "rule" + N++; Rules.Add(j); return FakeWeb.J(j, 201); }
                    var r = Rules.FirstOrDefault(x => (string)x["id"] == id); if (r == null) return NotFound();
                    if (q.Method == "PATCH") { foreach (var kv in Obj(q.Body)) r[kv.Key] = kv.Value; return FakeWeb.J(r); }
                    if (q.Method == "DELETE") { Rules.Remove(r); return new FakeWeb.Resp { Status = 204, Body = "" }; }
                }
                return NotFound();
            }
            // ---- the master category list
            if (p == "/me/outlook/masterCategories")
            {
                if (q.Auth != "Bearer " + CatToken) return Err(401, "InvalidAuthenticationToken");
                lock (W)
                {
                    if (q.Method == "GET") return FakeWeb.J(new Dictionary<string, object> { { "value", Masters.ToArray() } });
                    if (q.Method == "POST") { var j = Obj(q.Body); j["id"] = "mc" + N++; Masters.Add(j); return FakeWeb.J(j, 201); }
                }
            }
            // ---- meeting rooms
            if (p == "/places/microsoft.graph.room")
            {
                if (q.Auth != "Bearer " + RoomToken) return Err(401, "InvalidAuthenticationToken");
                if (RoomsForbidden) return Err(403, "ErrorAccessDenied");
                return FakeWeb.J(new Dictionary<string, object> { { "value", Rooms.ToArray() } });
            }
            if (!Authed(q)) return null;   // the 1.7 stand-in answers the rest (and says no to a wrong token)
            // ---- $search over every folder
            if (p == "/me/messages" && q.Method == "GET" && q.Q("$search") != null)
            {
                var words = q.Q("$search").Trim('"').Split(' ').Where(w => w.Length > 0 && !w.Contains(":")).ToList();
                lock (W) return FakeWeb.J(new Dictionary<string, object> { { "value", Msgs.Where(m => words.All(w => Encoding.UTF8.GetString(m.Mime).IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)).Select(m => (object)Brief(m, null)).ToArray() } });
            }
            // ---- a folder's messages (backups) and creating one from MIME
            if ((mt = Regex.Match(p, "^/me/mailFolders/([^/]+)/messages$")).Success)
            {
                var fid = mt.Groups[1].Value;
                if (q.Method == "GET") lock (W) return FakeWeb.J(new Dictionary<string, object> { { "value", Msgs.Where(m => m.Folder == fid).Select(m => (object)Brief(m, fid)).ToArray() } });
                if (q.Method == "POST" && (q.H("Content-Type") ?? "").StartsWith("text/plain")) { var m = Add(fid, Convert.FromBase64String(q.Body)); return FakeWeb.J(Brief(m, fid), 201); }
            }
            return null;
        }
    }

    // ---------------- Gmail filters and labels (gmail.settings.basic)
    public class FakeGmail180 : FakeRest
    {
        public readonly List<Dictionary<string, object>> Filters = new List<Dictionary<string, object>>();
        public readonly List<Dictionary<string, object>> Labels = new List<Dictionary<string, object>> { new Dictionary<string, object> { { "id", "INBOX" }, { "name", "INBOX" } }, new Dictionary<string, object> { { "id", "Label_1" }, { "name", "Receipts" } } };
        public FakeGmail180() { Token = "gmail-settings-1"; W.Handle = Handle; }
        FakeWeb.Resp Handle(FakeWeb.Req q)
        {
            if (!Authed(q)) return Unauth();
            if (q.Path == "/users/me/labels")
            {
                if (q.Method == "GET") return FakeWeb.J(new Dictionary<string, object> { { "labels", Labels.ToArray() } });
                var j = Obj(q.Body); j["id"] = "Label_" + (N++ + 10); Labels.Add(j); return FakeWeb.J(j);
            }
            if (q.Path == "/users/me/settings/filters" && q.Method == "POST") { var j = Obj(q.Body); j["id"] = "flt" + N++; Filters.Add(j); return FakeWeb.J(j); }
            var m = Regex.Match(q.Path, "^/users/me/settings/filters/([^/]+)$");
            if (m.Success && q.Method == "DELETE") { var f = Filters.FirstOrDefault(x => (string)x["id"] == m.Groups[1].Value); if (f == null) return NotFound(); Filters.Remove(f); return new FakeWeb.Resp { Status = 204, Body = "" }; }
            return NotFound();
        }
    }
}
