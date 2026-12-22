// Hallow Email 1.7 - Microsoft 365 work and school accounts through Microsoft Graph (no IMAP / SMTP): folders (mailFolders), new and
// changed mail by delta query, the whole message as MIME ($value), read / flag / categories, moves, deletes, drafts and sending
// (sendMail; big attachments go through an upload session). Signed in with the user's own Entra client ID and only these scopes:
// Mail.ReadWrite, Mail.Send, offline_access. Graph has no push without a public web hook, so a delta check runs every minute.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using MailKit;
using MailKit.Net.Imap;
using MimeKit;
using MimeKit.Utils;

namespace HallowEmail
{
    public static class GraphMail
    {
        public static string ApiOverride;   // tests: the stand-in on 127.0.0.1
        public static string Api { get { return (ApiOverride ?? "https://graph.microsoft.com/v1.0").TrimEnd('/'); } }
        public const string Scope = "https://graph.microsoft.com/Mail.ReadWrite https://graph.microsoft.com/Mail.Send offline_access";
        public static readonly OAuthProvider Provider = new OAuthProvider { Id = "oauth-graph", Name = "Microsoft", AuthUrl = OAuth.Microsoft.AuthUrl, TokenUrl = OAuth.Microsoft.TokenUrl, Scope = Scope,
            ConsoleHelp = "Microsoft Entra admin center (entra.microsoft.com) > App registrations > New registration: any name, \"Accounts in any organizational directory and personal Microsoft accounts\", Redirect URI type \"Public client/native\" = http://localhost. Then API permissions > Add a permission > Microsoft Graph > Delegated: Mail.ReadWrite, Mail.Send and offline_access (your organisation's admin may have to approve them). Copy the Application (client) ID." };
        public static bool Is(Account a) { return a != null && a.Kind == "graph"; }
        public static Func<Account, string> TokenOverride;   // tests: a fixed access token
        static readonly Dictionary<string, OAuth.Tokens> tokens = new Dictionary<string, OAuth.Tokens>();
        public static void Forget(string accountId) { lock (tokens) tokens.Remove(accountId); }
        public static string Token(Account a)
        {
            if (TokenOverride != null) return TokenOverride(a);
            OAuth.Tokens t; lock (tokens) tokens.TryGetValue(a.Id, out t);
            if (t != null && t.Access != null && t.Expires > DateTime.UtcNow) return t.Access;
            var rt = Secrets.Get("rt:" + a.Id); if (rt == null) throw new AuthenticationException("Sign in again (Settings > Accounts > Edit) - there's no saved sign-in.");
            t = OAuth.Refresh(Provider, a.OAuthClientId, Secrets.Get("cs:" + a.Id), rt);
            if (t.Access == null) throw new AuthenticationException("Sign in again: " + t.Error);
            if (t.Refresh != rt) Secrets.Set("rt:" + a.Id, t.Refresh);
            lock (tokens) tokens[a.Id] = t; return t.Access;
        }
        // "Test and save" for a Graph account: the inbox answers
        public static string Test(Account a)
        {
            try { var r = new GraphMailClient(a).Call("GET", "/me/mailFolders/inbox?$select=id", null, null); return r.Ok ? null : r.Error("Microsoft 365"); }
            catch (Exception e) { return "Microsoft 365: " + e.Message; }
        }
    }

    public class GraphResp
    {
        public int Status; public byte[] Bytes; public string Location;
        public bool Ok { get { return Status >= 200 && Status < 300; } }
        public string Text { get { return Bytes == null ? "" : Encoding.UTF8.GetString(Bytes); } }
        Dictionary<string, object> json;
        public Dictionary<string, object> Json { get { if (json == null) { try { json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 }.Deserialize<Dictionary<string, object>>(Text); } catch { } if (json == null) json = new Dictionary<string, object>(); } return json; } }
        public string Error(string who)
        {
            if (Status == 401) return who + " didn't accept the sign-in (401) - sign in again in Settings > Accounts.";
            if (Status == 403) return who + " said this app isn't allowed to do that (403) - check the Mail.ReadWrite / Mail.Send permissions in your app registration.";
            var m = CalHttp.S(CalHttp.O(Json, "error"), "message");
            return who + " answered " + Status + (m != null ? ": " + m.Split('\n')[0] : ".");
        }
    }

    public class GraphFolder { public string Id, Name, Role; public int Total, Unread; }
    public class GraphDelta { public List<Dictionary<string, object>> Items = new List<Dictionary<string, object>>(); public List<string> Removed = new List<string>(); public string Link; }

    public class GraphMailClient
    {
        readonly Account A; readonly Func<string> token;
        public static int TimeoutMs = 60000;
        public const int SmallLimit = 3 * 1024 * 1024;      // bigger messages go up in pieces (Graph takes 4 MB per request)
        public const int ChunkSize = 10 * 320 * 1024;       // upload session pieces must be multiples of 320 KiB
        public GraphMailClient(Account a, Func<string> token = null) { A = a; this.token = token ?? (() => GraphMail.Token(a)); }
        static string E(string s) { return Uri.EscapeDataString(s ?? ""); }
        public GraphResp Call(string method, string path, byte[] body, string type, params string[] headers) { return Raw(method, path.StartsWith("http") ? path : GraphMail.Api + path, "Bearer " + token(), body, type, headers); }
        GraphResp J(string method, string path, object body) { return Call(method, path, body == null ? null : Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body)), "application/json"); }
        public static GraphResp Raw(string method, string url, string auth, byte[] body, string type, params string[] headers)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method; req.UserAgent = "HallowEmail"; req.Timeout = TimeoutMs; req.ReadWriteTimeout = TimeoutMs; req.AllowAutoRedirect = true; req.ServicePoint.Expect100Continue = false;
            if (auth != null) req.Headers[HttpRequestHeader.Authorization] = auth;
            for (int i = 0; i + 1 < headers.Length; i += 2) { if (headers[i + 1] == null) continue; if (headers[i] == "Content-Range") req.Headers.Add("Content-Range", headers[i + 1]); else req.Headers[headers[i]] = headers[i + 1]; }
            if (body != null) { req.ContentType = type ?? "application/json"; req.ContentLength = body.Length; using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length); }
            else if (method != "GET" && method != "DELETE") req.ContentLength = 0;
            HttpWebResponse resp;
            try { resp = (HttpWebResponse)req.GetResponse(); }
            catch (WebException e) { resp = e.Response as HttpWebResponse; if (resp == null) throw; }
            using (resp)
            {
                var r = new GraphResp { Status = (int)resp.StatusCode, Location = resp.Headers["Location"] };
                using (var ms = new MemoryStream()) { var s = resp.GetResponseStream(); if (s != null) s.CopyTo(ms); r.Bytes = ms.ToArray(); }
                if (r.Status == 401) throw new AuthenticationException("Microsoft 365 didn't accept the sign-in (401).");
                return r;
            }
        }
        void Must(GraphResp r) { if (!r.Ok) throw new InvalidOperationException(r.Error("Microsoft 365")); }

        // ---- folders: the top ones and their sub-folders (three levels), with the well-known ones' roles
        static readonly string[][] Known = { new[] { "inbox", "inbox" }, new[] { "sentitems", "sent" }, new[] { "drafts", "drafts" }, new[] { "deleteditems", "trash" }, new[] { "junkemail", "junk" }, new[] { "archive", "archive" } };
        public List<GraphFolder> Folders()
        {
            var roles = new Dictionary<string, string>();
            foreach (var k in Known) { var r = Call("GET", "/me/mailFolders/" + k[0] + "?$select=id", null, null); if (r.Ok) { var id = CalHttp.S(r.Json, "id"); if (id != null && !roles.ContainsKey(id)) roles[id] = k[1]; } }
            var all = new List<GraphFolder>();
            Action<string, string, int> walk = null;
            walk = (path, prefix, depth) =>
            {
                string next = path;
                while (next != null)
                {
                    var r = Call("GET", next, null, null); Must(r);
                    foreach (var x in CalHttp.A(r.Json, "value"))
                    {
                        var id = CalHttp.S(x, "id"); var name = prefix + (CalHttp.S(x, "displayName") ?? "Folder"); string role; roles.TryGetValue(id ?? "", out role);
                        int tot, un; int.TryParse(CalHttp.S(x, "totalItemCount"), out tot); int.TryParse(CalHttp.S(x, "unreadItemCount"), out un);
                        all.Add(new GraphFolder { Id = id, Name = name, Role = role, Total = tot, Unread = un });
                        int kids; if (depth < 3 && int.TryParse(CalHttp.S(x, "childFolderCount"), out kids) && kids > 0) walk("/me/mailFolders/" + E(id) + "/childFolders?$top=100", name + "/", depth + 1);
                    }
                    next = CalHttp.S(r.Json, "@odata.nextLink");
                }
            };
            walk("/me/mailFolders?$top=100", "", 1);
            return all;
        }
        public string CreateFolder(string name) { var r = J("POST", "/me/mailFolders", new Dictionary<string, object> { { "displayName", name } }); Must(r); return CalHttp.S(r.Json, "id"); }

        // ---- new / changed / removed mail since the last delta link (null = everything, the first time)
        public const string Fields = "subject,from,sender,toRecipients,ccRecipients,replyTo,receivedDateTime,isRead,isDraft,flag,hasAttachments,internetMessageId,bodyPreview,categories,conversationId";
        public GraphDelta Delta(string folderId, string link)
        {
            var d = new GraphDelta(); string next = link ?? "/me/mailFolders/" + E(folderId) + "/messages/delta?$select=" + Fields;
            while (next != null)
            {
                var r = Call("GET", next, null, null, "Prefer", "odata.maxpagesize=100");
                if (r.Status == 410 && link != null) { return Delta(folderId, null); }   // the link expired: start over
                Must(r);
                foreach (var x in CalHttp.A(r.Json, "value").OfType<Dictionary<string, object>>())
                {
                    if (x.ContainsKey("@removed")) { var id = CalHttp.S(x, "id"); if (id != null) d.Removed.Add(id); } else d.Items.Add(x);
                }
                next = CalHttp.S(r.Json, "@odata.nextLink"); if (next == null) d.Link = CalHttp.S(r.Json, "@odata.deltaLink");
            }
            return d;
        }
        public byte[] Mime(string id) { var r = Call("GET", "/me/messages/" + E(id) + "/$value", null, null); Must(r); return r.Bytes; }
        public void Patch(string id, Dictionary<string, object> body) { Must(J("PATCH", "/me/messages/" + E(id), body)); }
        public string Move(string id, string folderId) { var r = J("POST", "/me/messages/" + E(id) + "/move", new Dictionary<string, object> { { "destinationId", folderId } }); Must(r); return CalHttp.S(r.Json, "id"); }
        public void Delete(string id) { var r = Call("DELETE", "/me/messages/" + E(id), null, null); if (r.Status != 404) Must(r); }
        // a draft from the whole MIME message (Graph puts it in Drafts)
        public string Draft(byte[] mime) { var r = Call("POST", "/me/messages", Encoding.ASCII.GetBytes(Convert.ToBase64String(mime)), "text/plain"); Must(r); return CalHttp.S(r.Json, "id"); }

        // ---- sending: small mail in one go (MIME); bigger mail as a draft without its attachments, then each attachment (big ones
        // in 3.2 MB pieces through an upload session), then send. Graph keeps the copy in Sent Items itself.
        public string Send(MimeMessage msg)
        {
            byte[] mime; using (var ms = new MemoryStream()) { msg.WriteTo(ms); mime = ms.ToArray(); }
            if (mime.Length <= SmallLimit)
            {
                var r = Call("POST", "/me/sendMail", Encoding.ASCII.GetBytes(Convert.ToBase64String(mime)), "text/plain");
                return r.Ok ? null : r.Error("Microsoft 365");
            }
            MimeMessage bare; using (var ms = new MemoryStream(mime)) bare = MimeMessage.Load(ms);
            var files = new List<MimePart>(); Strip(bare.Body, files, null);
            byte[] small; using (var ms = new MemoryStream()) { bare.WriteTo(ms); small = ms.ToArray(); }
            if (small.Length > SmallLimit) return "The text of this email is too big for Microsoft 365 (over 3 MB without its attachments).";
            var id = Draft(small);
            foreach (var f in files)
            {
                byte[] data; using (var ms = new MemoryStream()) { f.Content.DecodeTo(ms); data = ms.ToArray(); }
                var name = f.FileName ?? "attachment"; var type = f.ContentType.MimeType;
                if (data.Length < SmallLimit)
                {
                    var r = J("POST", "/me/messages/" + E(id) + "/attachments", new Dictionary<string, object> { { "@odata.type", "#microsoft.graph.fileAttachment" }, { "name", name }, { "contentType", type }, { "contentBytes", Convert.ToBase64String(data) } });
                    if (!r.Ok) return r.Error("Microsoft 365");
                    continue;
                }
                var s = J("POST", "/me/messages/" + E(id) + "/attachments/createUploadSession", new Dictionary<string, object> { { "AttachmentItem", new Dictionary<string, object> { { "attachmentType", "file" }, { "name", name }, { "size", data.Length }, { "contentType", type } } } });
                if (!s.Ok) return s.Error("Microsoft 365");
                var url = CalHttp.S(s.Json, "uploadUrl"); if (url == null) return "Microsoft 365 didn't give an upload address.";
                for (int at = 0; at < data.Length; at += ChunkSize)
                {
                    var n = Math.Min(ChunkSize, data.Length - at); var piece = new byte[n]; Buffer.BlockCopy(data, at, piece, 0, n);
                    var u = Raw("PUT", url, null, piece, "application/octet-stream", "Content-Range", "bytes " + at + "-" + (at + n - 1) + "/" + data.Length);   // the upload address carries its own token
                    if (!u.Ok) return u.Error("Microsoft 365 (upload)");
                }
            }
            var sr = Call("POST", "/me/messages/" + E(id) + "/send", null, null);
            return sr.Ok ? null : sr.Error("Microsoft 365");
        }
        // takes the attachments out of a message (into files), leaving the text and inline pictures
        static void Strip(MimeEntity e, List<MimePart> files, Multipart parent)
        {
            var mp = e as Multipart;
            if (mp != null) { foreach (var kid in mp.ToList()) Strip(kid, files, mp); return; }
            var p = e as MimePart; if (p == null || parent == null) return;
            if (p.IsAttachment || (p.FileName != null && string.IsNullOrEmpty(p.ContentId) && !(p is TextPart))) { files.Add(p); parent.Remove(p); }
        }

        // ---- a list entry from Graph's JSON (headers rebuilt so the usual parsing, sorting and spam checks apply)
        public static MailItem Item(string acc, FolderInfo f, Dictionary<string, object> x, uint uid)
        {
            var h = new HeaderList();
            Func<object, string> addr = o => { var ea = CalHttp.O(o, "emailAddress"); if (ea == null) return null; var a = CalHttp.S(ea, "address"); if (string.IsNullOrEmpty(a)) return null; return new MailboxAddress(CalHttp.S(ea, "name") ?? "", a).ToString(); };
            Func<string, string> list = k => { var l = CalHttp.A(x, k).Select(addr).Where(s => s != null).ToList(); return l.Count == 0 ? null : string.Join(", ", l); };
            var from = addr(CalHttp.O(x, "from")) ?? addr(CalHttp.O(x, "sender")); if (from != null) h.Add("From", from);
            var to = list("toRecipients"); if (to != null) h.Add("To", to); var cc = list("ccRecipients"); if (cc != null) h.Add("Cc", cc); var rt = list("replyTo"); if (rt != null) h.Add("Reply-To", rt);
            h.Add("Subject", CalHttp.S(x, "subject") ?? "");
            DateTimeOffset when; var hasDate = DateTimeOffset.TryParse(CalHttp.S(x, "receivedDateTime") ?? "", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out when);
            if (hasDate) h.Add("Date", DateUtils.FormatDate(when));
            var mid = CalHttp.S(x, "internetMessageId"); if (!string.IsNullOrEmpty(mid)) h.Add("Message-ID", mid);
            var fl = MessageFlags.None; if (CalHttp.B(x, "isRead")) fl |= MessageFlags.Seen; if (CalHttp.B(x, "isDraft")) fl |= MessageFlags.Draft;
            if (CalHttp.S(CalHttp.O(x, "flag"), "flagStatus") == "flagged") fl |= MessageFlags.Flagged;
            var it = Parse.Item(acc, f, new UniqueId(f.UidValidity == 0 ? 1 : f.UidValidity, uid), fl, h, 0, hasDate ? when : (DateTimeOffset?)null);
            it.RemoteId = CalHttp.S(x, "id"); it.HasAttachments = CalHttp.B(x, "hasAttachments");
            var pv = CalHttp.S(x, "bodyPreview"); if (!string.IsNullOrEmpty(pv)) { it.Preview = Parse.Preview(pv); if (it.Text == null) it.Text = Parse.Clip(pv, 4000); }
            return it;
        }
        public static List<string> Categories(Dictionary<string, object> x) { return CalHttp.A(x, "categories").Select(o => Convert.ToString(o)).Where(s => !string.IsNullOrEmpty(s)).ToList(); }
    }

    // ---------------- the account's worker: the same queue and actions as IMAP, done with Graph calls
    public class GraphWorker : Worker
    {
        public GraphMailClient G;
        public static int PollMs = 60000;
        public GraphWorker(Engine e, Account a) : base(e, a) { G = new GraphMailClient(a); }
        public override void Start() { new Thread(GLoop) { IsBackground = true, Name = "graph " + A.Id, Priority = ThreadPriority.BelowNormal }.Start(); }
        void GLoop()
        {
            int fails = 0;
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    State = "connecting"; LoadFolders(); E.Note(A.Id + ": signed in (Microsoft 365)"); fails = 0; AttentionCode = null; full = true;
                    while (!stop.IsCancellationRequested)
                    {
                        Action<ImapClient> a;
                        while (q.TryTake(out a)) { try { a(null); } catch (Exception e) { E.Note(A.Id + ": action failed: " + e.Message); if (e is AuthenticationException || e is WebException) throw; } }
                        if (full || (DateTime.Now - lastFull).TotalMilliseconds >= PollMs) { full = false; State = "syncing"; SyncAll(); lastFull = DateTime.Now; State = "synced"; E.Fire(); continue; }
                        if (q.Count > 0) continue;
                        if (OfflineCopy.Step(E, this, null)) continue;
                        State = "idle"; Rest((int)Math.Max(1000, PollMs - (DateTime.Now - lastFull).TotalMilliseconds));
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception e)
                {
                    fails++; AttentionCode = Attention.Classify(e); State = "error: " + (e is AuthenticationException ? "Microsoft 365 didn't accept the sign-in (" + e.Message + ")" : e.Message);
                    E.Note(A.Id + ": " + State); E.Fire();
                    Action<ImapClient> a; while (q.TryTake(out a)) { try { a(null); } catch { } }
                    Pause(Math.Min(300000, 2000 * fails * fails));
                }
            }
            State = "off";
        }
        public void LoadFolders()
        {
            var all = G.Folders(); var idx = E.Store.Index(A.Id);
            lock (E.Store.Lock)
            {
                var shared = idx.Folders.Where(f => SharedBoxes.IsSharedName(f.Name)).ToList();   // 1.8: shared mailboxes keep their folders (Shared180.cs)
                var old = idx.Folders.Where(f => f.RemoteId != null).ToDictionary(f => f.RemoteId, f => f);
                idx.Folders = all.Select(f => { FolderInfo o; old.TryGetValue(f.Id, out o); return new FolderInfo { Name = f.Name, Role = f.Role, RemoteId = f.Id, UidValidity = 1, UidNext = o == null ? 1 : o.UidNext, Delta = o == null ? null : o.Delta, Unread = o == null ? f.Unread : o.Unread, Count = o == null ? f.Total : o.Count }; }).ToList();
                // a folder renamed on the server keeps its mail (same id); a folder that's gone takes its mail with it
                foreach (var f in idx.Folders) { FolderInfo o; if (old.TryGetValue(f.RemoteId, out o) && o.Name != f.Name) foreach (var i in idx.Items.Where(i => i.Folder == o.Name)) i.Folder = f.Name; }
                idx.Folders.AddRange(shared.Where(f => SharedBoxes.IsShared(E.P, A.Id, f.Name)));
                var names = new HashSet<string>(idx.Folders.Select(f => f.Name)); idx.Items.RemoveAll(i => !names.Contains(i.Folder));
            }
        }
        void SyncAll()
        {
            try { SharedGraph.LoadFolders(this); } catch (Exception e) { if (e is AuthenticationException) throw; E.Note(A.Id + ": shared mailboxes: " + e.Message); }   // 1.8
            List<FolderInfo> fs; lock (E.Store.Lock) fs = E.Store.Index(A.Id).Folders.ToList();
            foreach (var f in fs)
            {
                if (stop.IsCancellationRequested) return;
                if (SharedBoxes.IsSharedName(f.Name)) { try { SharedGraph.SyncFolder(this, f); } catch (Exception e) { E.Note(A.Id + ": " + f.Name + ": " + e.Message); } continue; }
                if (f.Role == "trash") continue;
                try { SyncFolder(f, false); } catch (Exception e) { if (e is AuthenticationException || e is WebException) throw; E.Note(A.Id + ": " + f.Name + ": " + e.Message); }
            }
            lock (E.Store.Lock) { var idx = E.Store.Index(A.Id); idx.Synced = DateTime.Now.ToString("s"); Threads.Assign(idx.Items); }
            E.Store.Save(A.Id); E.P.Save();
        }
        public void SyncFolder(FolderInfo info, bool save)
        {
            var idx = E.Store.Index(A.Id); bool initial = info.Delta == null;
            var d = G.Delta(info.RemoteId, info.Delta);
            Dictionary<string, MailItem> have; lock (E.Store.Lock) have = idx.Items.Where(i => i.Folder == info.Name && i.RemoteId != null).GroupBy(i => i.RemoteId).ToDictionary(g => g.Key, g => g.First());
            int gone = 0;
            if (d.Removed.Count > 0) { var g = new HashSet<string>(d.Removed); gone = have.Keys.Count(k => g.Contains(k)); E.Store.Remove(A.Id, i => i.Folder == info.Name && i.RemoteId != null && g.Contains(i.RemoteId)); }
            var added = new List<MailItem>();
            foreach (var x in d.Items)
            {
                var id = CalHttp.S(x, "id"); if (id == null) continue; MailItem cur;
                if (have.TryGetValue(id, out cur))
                {
                    cur.Seen = CalHttp.B(x, "isRead"); if (x.ContainsKey("flag")) cur.Flagged = CalHttp.S(CalHttp.O(x, "flag"), "flagStatus") == "flagged";
                    if (x.ContainsKey("subject")) { var ns = CalHttp.S(x, "subject"); if (cur.OuterSubject == null || ns != cur.OuterSubject) { cur.Subject = ns; cur.OuterSubject = null; } }   // 2.3: "..." outside keeps the real subject from inside
                    Labels(cur, x); E.Store.Put(cur); continue;
                }
                uint uid; lock (E.Store.Lock) { if (info.UidNext == 0) info.UidNext = 1; uid = info.UidNext++; }
                var it = GraphMailClient.Item(A.Id, info, x, uid); Labels(it, x); added.Add(it);
            }
            // keep the newest ones (more with the full offline copy)
            var keep = OfflineCopy.Keep(E, A);
            DateTime? since = OfflineCopy.Since(A);
            var fresh = added.Where(i => since == null || i.When >= since.Value).OrderByDescending(i => i.When).Take(Math.Max(0, keep - (have.Count - gone))).ToList();
            var notify = new List<MailItem>(); var plans = new List<KeyValuePair<MailItem, Engine.Plan>>(); int bodies = 0;
            foreach (var it0 in fresh)
            {
                var it = it0; BodyView v = null;
                if (bodies < E.PrefetchBodies)
                {
                    try
                    {
                        var raw = G.Mime(it.RemoteId); bodies++;
                        v = Parse.Body(raw);
                        var full2 = Parse.Item(A.Id, info, new UniqueId(1, it.Uid), Flags(it), v.Message.Headers, raw.Length, v.Message.Date == DateTimeOffset.MinValue ? (DateTimeOffset?)null : v.Message.Date);   // the real headers: lists, authentication results
                        full2.RemoteId = it.RemoteId; full2.HasAttachments = it.HasAttachments; it = full2;
                        E.Store.PutBody(it, raw); Fill(it, v);
                    }
                    catch (Exception e) { if (e is AuthenticationException) throw; E.Note(A.Id + ": body: " + e.Message); }
                }
                if (info.Role == "inbox" && E.TakeReturning(it)) { it.Category = Sorter.Categorize(it, E.P); it.Back = DateTime.Now.ToString("s"); it.Classified = true; E.Store.Put(it); continue; }
                if (info.Role == "inbox")
                {
                    var plan = E.Classify(it, v, info);
                    if (initial) { it.Screened = false; if (plan.ToJunk) it.SpamWhy = null; E.Store.Put(it); continue; }
                    if (!plan.ToJunk && E.MutedReply(it)) { plan.MarkRead = true; it.Seen = true; it.Screened = false; if (!plan.Trash && plan.MoveTo == null) plan.Archive = true; plans.Add(new KeyValuePair<MailItem, Engine.Plan>(it, plan)); E.Store.Put(it); continue; }
                    plans.Add(new KeyValuePair<MailItem, Engine.Plan>(it, plan));
                    if (!plan.ToJunk && !plan.Trash && plan.MoveTo == null && !plan.Archive && !it.Screened && !it.Seen && !plan.MarkRead && it.Category == "people") notify.Add(it);
                    else if (plan.Notify && !plan.Trash && !plan.ToJunk) notify.Add(it);
                }
                else
                {
                    it.Category = Sorter.Categorize(it, E.P);
                    lock (E.P) { var a = (it.FromAddr ?? "").ToLowerInvariant(); if (a.Length > 0 && !E.P.Known.Contains(a)) E.P.Known.Add(a); if (info.Role == "sent") Contacts.LearnSent(E.P, it.To, it.Cc, it.Date); else if (info.Role != "junk" && info.Role != "trash" && info.Role != "drafts") Contacts.LearnReceived(E.P, it); }
                }
                E.Store.Put(it);
            }
            info.Delta = d.Link ?? info.Delta;
            lock (E.Store.Lock) { var items = idx.Items.Where(i => i.Folder == info.Name).ToList(); info.Count = items.Count; info.Unread = items.Count(i => !i.Seen); }
            foreach (var kv in plans) ApplyG(kv.Key, kv.Value);
            if (fresh.Count > 0 || gone > 0) E.Note(A.Id + ": " + info.Name + " +" + fresh.Count + " -" + gone);
            if (save) { lock (E.Store.Lock) Threads.Assign(idx.Items); E.Store.Save(A.Id); E.P.Save(); }
            if (notify.Count > 0) E.FireNew(notify);
        }
        static MessageFlags Flags(MailItem it) { var f = MessageFlags.None; if (it.Seen) f |= MessageFlags.Seen; if (it.Flagged) f |= MessageFlags.Flagged; if (it.Draft) f |= MessageFlags.Draft; return f; }
        void Labels(MailItem it, Dictionary<string, object> x) { if (!x.ContainsKey("categories")) return; foreach (var c in GraphMailClient.Categories(x)) E.AddLabel(it, c); }
        void ApplyG(MailItem it, Engine.Plan p)
        {
            try
            {
                if (p.MarkRead) Flag(null, it, MessageFlags.Seen, true);
                if (p.Star) Flag(null, it, MessageFlags.Flagged, true);
                if (p.Labels.Count > 0) Keywords(null, it, p.Labels);
                FolderInfo dest = null; var idx = E.Store.Index(A.Id);
                lock (E.Store.Lock)
                {
                    if (p.ToJunk) dest = idx.Folders.FirstOrDefault(f => f.Role == "junk");
                    else if (p.MoveTo != null) dest = idx.Folders.FirstOrDefault(f => f.Name.Equals(p.MoveTo, StringComparison.OrdinalIgnoreCase) || f.Short.Equals(p.MoveTo, StringComparison.OrdinalIgnoreCase));
                    else if (p.Trash) dest = idx.Folders.FirstOrDefault(f => f.Role == "trash");
                    else if (p.Archive) dest = idx.Folders.FirstOrDefault(f => f.Role == "archive") ?? new FolderInfo { Name = "Archive", Role = "archive" };
                }
                if (p.ToJunk && dest == null) return;
                if (dest != null && dest.Name != it.Folder) { E.Store.Remove(A.Id, x => x.Key == it.Key); MoveMsg(null, it, dest); }
            }
            catch (Exception e) { if (e is AuthenticationException) throw; E.Note(A.Id + ": rule action failed: " + e.Message); }
        }

        // ---- the actions (the ImapClient is always null here)
        string Rid(MailItem it)
        {
            if (it.RemoteId != null) return it.RemoteId;
            MailItem x; lock (E.Store.Lock) x = E.Store.Index(A.Id).Items.FirstOrDefault(i => i.Folder == it.Folder && i.Uid == it.Uid);
            if (x == null || x.RemoteId == null) throw new InvalidOperationException("That message isn't on Microsoft 365 any more.");
            return x.RemoteId;
        }
        public override byte[] FetchBody(ImapClient c, MailItem it)
        {
            var raw = SharedBoxes.IsSharedName(it.Folder) ? SharedGraph.Mime(this, it) : G.Mime(Rid(it)); E.Store.PutBody(it, raw);
            try { var v = Parse.Body(raw); Fill(it, v); E.Store.Put(it); } catch { }
            return raw;
        }
        public override void Flag(ImapClient c, MailItem it, MessageFlags fl, bool on)
        {
            var body = new Dictionary<string, object>();
            if (fl.HasFlag(MessageFlags.Seen)) body["isRead"] = on;
            if (fl.HasFlag(MessageFlags.Flagged)) body["flag"] = new Dictionary<string, object> { { "flagStatus", on ? "flagged" : "notFlagged" } };
            if (body.Count > 0) { if (SharedBoxes.IsSharedName(it.Folder)) SharedGraph.Patch(this, it, body); else G.Patch(Rid(it), body); }
        }
        public override void Keywords(ImapClient c, MailItem it, List<string> labels)
        {
            var all = E.LabelsOf(it).Union(labels).Distinct().ToList();
            if (SharedBoxes.IsSharedName(it.Folder)) { SharedGraph.Patch(this, it, new Dictionary<string, object> { { "categories", all.ToArray() } }); return; }
            G.Patch(Rid(it), new Dictionary<string, object> { { "categories", all.ToArray() } });
        }
        FolderInfo Dest(FolderInfo dest)
        {
            FolderInfo f; lock (E.Store.Lock) f = E.Store.Index(A.Id).Folders.FirstOrDefault(x => (dest.RemoteId != null && x.RemoteId == dest.RemoteId) || x.Name == dest.Name || (dest.Role != null && x.Role == dest.Role && dest.RemoteId == null && dest.Name == "Archive"));
            if (f != null) return f;
            var id = G.CreateFolder(dest.Name);
            f = new FolderInfo { Name = dest.Name, Role = dest.Role, RemoteId = id, UidValidity = 1, UidNext = 1 };
            lock (E.Store.Lock) E.Store.Index(A.Id).Folders.Add(f);
            return f;
        }
        // moved: Graph gives the message a new id in the other folder; it's listed there at once
        MailItem Moved(MailItem it, FolderInfo d, string newId)
        {
            if (newId == null) return null;
            var n = Json.Read<MailItem>(Json.Bytes(it)); n.Folder = d.Name; n.RemoteId = newId; n.UidValidity = 1;
            lock (E.Store.Lock) { n.Uid = d.UidNext == 0 ? 1 : d.UidNext; d.UidNext = n.Uid + 1; }
            var body = E.Store.Body(it); E.Store.DropBody(it); if (body != null) E.Store.PutBody(n, body);
            E.Store.Put(n); return n;
        }
        public override void MoveMsg(ImapClient c, MailItem it, FolderInfo dest)
        {
            if (SharedBoxes.IsSharedName(it.Folder) || SharedBoxes.IsSharedName(dest.Name)) throw new InvalidOperationException("Moving mail in or out of a shared mailbox isn't done from Hallow Email yet - use Outlook on the web for that one.");   // 1.8
            var d = Dest(dest); var id = G.Move(Rid(it), d.RemoteId);
            E.Store.Remove(A.Id, x => x.Key == it.Key); Moved(it, d, id); E.Fire();
        }
        public override Tuple<uint, List<uint>> FindIds(ImapClient c, string folder, List<string> ids) { return null; }   // 1.9: not for Microsoft 365 (Deleted Items is cached when it is synced)
        public override Dictionary<uint, uint> MoveBatch(ImapClient c, string folder, uint validity, List<uint> uids, FolderInfo dest)
        {
            var d = Dest(dest); var r = new Dictionary<uint, uint>();
            foreach (var u in uids)
            {
                MailItem it; lock (E.Store.Lock) it = E.Store.Index(A.Id).Items.FirstOrDefault(i => i.Folder == folder && i.Uid == u);
                if (it == null || it.RemoteId == null) continue;
                var id = G.Move(it.RemoteId, d.RemoteId); E.Store.Remove(A.Id, x => x.Key == it.Key);
                var n = Moved(it, d, id); if (n != null) r[u] = n.Uid;
            }
            E.Fire(); return r;
        }
        public override void DeleteFrom(ImapClient c, string role, uint uid)
        {
            FolderInfo fi; lock (E.Store.Lock) fi = E.Store.Index(A.Id).Folders.FirstOrDefault(x => x.Role == role);
            if (fi == null || uid == 0) return;
            MailItem it; lock (E.Store.Lock) it = E.Store.Index(A.Id).Items.FirstOrDefault(i => i.Folder == fi.Name && i.Uid == uid);
            if (it != null && it.RemoteId != null) G.Delete(it.RemoteId);
            E.Store.Remove(A.Id, x => x.Folder == fi.Name && x.Uid == uid);
        }
        public override uint AppendTo(ImapClient c, string role, MimeMessage msg, MessageFlags flags, uint replaceUid)
        {
            if (role != "drafts") return 0;   // Graph keeps sent mail in Sent Items by itself
            FolderInfo fi; lock (E.Store.Lock) fi = E.Store.Index(A.Id).Folders.FirstOrDefault(x => x.Role == "drafts");
            if (fi == null) throw new InvalidOperationException("This account has no Drafts folder.");
            byte[] raw; using (var ms = new MemoryStream()) { msg.WriteTo(ms); raw = ms.ToArray(); }
            var id = G.Draft(raw);
            uint uid; lock (E.Store.Lock) { uid = fi.UidNext == 0 ? 1 : fi.UidNext; fi.UidNext = uid + 1; }
            var it = Parse.Item(A.Id, fi, new UniqueId(1, uid), MessageFlags.Draft | MessageFlags.Seen, msg.Headers, raw.Length, DateTimeOffset.Now);
            it.RemoteId = id; E.Store.PutBody(it, raw); try { Fill(it, Parse.Body(raw)); } catch { } E.Store.Put(it);
            if (replaceUid != 0 && replaceUid != uid) DeleteFrom(null, "drafts", replaceUid);
            return uid;
        }
        public override void ApplyPlan(ImapClient c, MailItem it, Engine.Plan p) { ApplyG(it, p); }
    }
}
