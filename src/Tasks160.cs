// Hallow Email 1.6 - tasks, like Outlook's To Do: flag a message as a task (today / tomorrow / this week / a date, with an optional
// reminder), or make one in the Tasks view. Steps, notes, repeating tasks, a reminder note, and tasks with a due date in the calendar's
// agenda and in "Next up". Kept encrypted on this PC (tasks.bin) and, once you turn tasks on for an account (Settings > Accounts >
// Tasks...), synced both ways with:
//  - CalDAV task lists (VTODO: iCloud Reminders, Fastmail...) with the account's app password
//  - Google Tasks (its own sign-in: .../auth/tasks) - Google keeps no reminder or repeat, so those stay on this PC
//  - Microsoft To Do (Graph, Tasks.ReadWrite) - steps are its checklist items; a task flagged from a message links back to it
// Edits wait while you're offline (Dirty) and go up on the next sync; changed here AND there = a conflict you settle (Keep mine /
// Keep theirs), exactly like the calendar (CalSync140.cs).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace HallowEmail
{
    [DataContract]
    public class TaskList
    {
        [DataMember] public string Id, Account, Name, Color, RemoteId, CTag, SyncToken;
        [DataMember] public string Kind = "local";   // local, caldav, google, graph
        [DataMember] public bool ReadOnly, Hidden;
        public bool Local { get { return Kind == "local"; } }
    }
    [DataContract] public class TaskStep { [DataMember] public string Id, Title, RemoteId; [DataMember] public bool Done; }

    [DataContract]
    public class TaskItem
    {
        [DataMember] public string Id, ListId, Uid, RemoteId, ETag, Version;
        [DataMember] public string Title, Notes;
        [DataMember] public string Due;        // "yyyy-MM-dd" or null
        [DataMember] public string Reminder;   // local wall time "yyyy-MM-ddTHH:mm:ss" or null
        [DataMember] public string Repeat;     // FREQ=DAILY / WEEKLY[;BYDAY=MO,TU,WE,TH,FR] / MONTHLY / YEARLY [;INTERVAL=n], or null
        [DataMember] public bool Done, Important;
        [DataMember] public string Completed;
        [DataMember] public List<TaskStep> Steps = new List<TaskStep>();
        [DataMember] public List<string> RemoteSteps = new List<string>();   // step ids the server had at the last sync (to delete removed ones)
        // a task made from a message: where to find the message again
        [DataMember] public string MailAccount, MailKey, MailId, MailSubject, MailFrom;
        [DataMember] public string Created, Updated;
        [DataMember] public bool Dirty, PendingDelete, Conflict;
        [DataMember] public string Theirs;     // the server's version (JSON of a TaskItem), null = deleted there
        public DateTime? DueDate { get { DateTime d; return Due != null && DateTime.TryParseExact(Due, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : (DateTime?)null; } set { Due = value == null ? null : value.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); } }
        public DateTime? ReminderAt { get { var d = Cal.ParseWall(Reminder); return d == DateTime.MinValue ? (DateTime?)null : d; } set { Reminder = value == null ? null : Cal.Wall(value.Value); } }
        public TaskItem Copy() { return Json.Read<TaskItem>(Json.Bytes(this)); }
        public void Become(TaskItem o) { foreach (var f in typeof(TaskItem).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)) f.SetValue(this, f.GetValue(o)); }
        public string Shown { get { return string.IsNullOrWhiteSpace(Title) ? "(no title)" : Title; } }
    }

    [DataContract]
    public class TaskData
    {
        [DataMember] public List<TaskList> Lists = new List<TaskList>();
        [DataMember] public List<TaskItem> Tasks = new List<TaskItem>();
        [DataMember] public List<string> RemindersDone = new List<string>();
        [DataMember] public Dictionary<string, string> SyncState = new Dictionary<string, string>();
        public void Fix()
        {
            if (Lists == null) Lists = new List<TaskList>(); if (Tasks == null) Tasks = new List<TaskItem>(); if (RemindersDone == null) RemindersDone = new List<string>(); if (SyncState == null) SyncState = new Dictionary<string, string>();
            foreach (var t in Tasks) { if (t.Steps == null) t.Steps = new List<TaskStep>(); if (t.RemoteSteps == null) t.RemoteSteps = new List<string>(); }
            if (!Lists.Any(l => l.Id == "local")) Lists.Insert(0, new TaskList { Id = "local", Name = "On this PC", Kind = "local", Color = Cal.Colors[0] });
        }
    }

    // repeating: the next due date after one is done
    public static class TaskRepeat
    {
        public static readonly string[][] Choices = { new[] { null, "Doesn't repeat" }, new[] { "FREQ=DAILY", "Every day" }, new[] { "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR", "Every weekday" }, new[] { "FREQ=WEEKLY", "Every week" }, new[] { "FREQ=MONTHLY", "Every month" }, new[] { "FREQ=YEARLY", "Every year" } };
        public static string Describe(string r) { if (string.IsNullOrEmpty(r)) return null; var c = Choices.FirstOrDefault(x => x[0] == r); if (c != null) return c[1]; var iv = Interval(r); var f = Freq(r); return "Every " + iv + " " + (f == "DAILY" ? "days" : f == "WEEKLY" ? "weeks" : f == "MONTHLY" ? "months" : "years"); }
        static string Freq(string r) { var m = Regex.Match(r ?? "", "FREQ=([A-Z]+)"); return m.Success ? m.Groups[1].Value : null; }
        static int Interval(string r) { var m = Regex.Match(r ?? "", @"INTERVAL=(\d+)"); int n; return m.Success && int.TryParse(m.Groups[1].Value, out n) && n > 0 ? n : 1; }
        public static DateTime Next(DateTime due, string r)
        {
            var iv = Interval(r);
            switch (Freq(r))
            {
                case "DAILY": return due.AddDays(iv);
                case "WEEKLY":
                    if ((r ?? "").Contains("BYDAY=MO,TU,WE,TH,FR")) { var d = due.AddDays(1); while (d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday) d = d.AddDays(1); return d; }
                    return due.AddDays(7 * iv);
                case "MONTHLY": return due.AddMonths(iv);
                case "YEARLY": return due.AddYears(iv);
            }
            return due.AddDays(1);
        }
    }

    public class TaskStore
    {
        public static TaskStore Current;
        public readonly object Lock = new object(); public TaskData Data; readonly string path;
        public event Action Changed; public event Action Edited;
        public static DateTime Today { get { return Cal.Now.Date; } }
        public TaskStore(string path)
        {
            this.path = path;
            try { var b = path == null ? null : Vault.ReadFile(path); Data = b == null ? null : Json.Read<TaskData>(b); } catch { Data = null; }
            if (Data == null) Data = new TaskData(); Data.Fix();
        }
        public void Save() { if (path == null || MailSettings.Frozen) return; byte[] b; lock (Lock) b = Json.Bytes(Data); try { Vault.WriteFile(path, b); } catch { } }
        public void Fire() { var c = Changed; if (c != null) c(); }
        public void Done() { Save(); Fire(); var e = Edited; if (e != null) e(); }
        void Touch(TaskItem t) { t.Updated = DateTime.UtcNow.ToString("s"); var l = List(t.ListId); if (l != null && !l.Local) t.Dirty = true; }

        public TaskList List(string id) { lock (Lock) return Data.Lists.FirstOrDefault(l => l.Id == id); }
        public List<TaskList> Lists() { lock (Lock) return Data.Lists.ToList(); }
        public TaskItem Get(string id) { lock (Lock) return Data.Tasks.FirstOrDefault(t => t.Id == id); }
        public List<TaskItem> All() { lock (Lock) return Data.Tasks.Where(t => !t.PendingDelete).ToList(); }
        public TaskList DefaultFor(string account)
        {
            lock (Lock) return Data.Lists.FirstOrDefault(l => account != null && l.Account == account && !l.ReadOnly) ?? Data.Lists.First(l => l.Id == "local");
        }
        public TaskItem ForMail(string messageId, string key = null)
        {
            lock (Lock) return Data.Tasks.FirstOrDefault(t => !t.PendingDelete && ((!string.IsNullOrEmpty(messageId) && t.MailId == messageId) || (key != null && t.MailKey == key)));
        }

        public TaskItem Add(TaskItem t)
        {
            if (t.Id == null) t.Id = Cal.NewId(); if (t.Uid == null) t.Uid = Cal.NewUid(); if (t.ListId == null || List(t.ListId) == null) t.ListId = "local";
            if (t.Steps == null) t.Steps = new List<TaskStep>(); foreach (var s in t.Steps) if (s.Id == null) s.Id = Cal.NewId();
            t.Created = DateTime.UtcNow.ToString("s");
            lock (Lock) { Data.Tasks.Add(t); Touch(t); } Done(); return t;
        }
        public void Update(TaskItem t) { lock (Lock) { foreach (var s in t.Steps) if (s.Id == null) s.Id = Cal.NewId(); Touch(t); } Done(); }
        // done / not done. A repeating task moves on to its next date (Microsoft To Do makes the next one itself, so there it's only marked done)
        public TaskItem Complete(TaskItem t, bool done)
        {
            TaskItem copy = null;
            lock (Lock)
            {
                var l = List(t.ListId);
                if (done && !string.IsNullOrEmpty(t.Repeat) && (l == null || l.Kind != "graph"))
                {
                    copy = t.Copy(); copy.Id = Cal.NewId(); copy.Uid = Cal.NewUid(); copy.RemoteId = null; copy.ETag = null; copy.Version = null; copy.Repeat = null; copy.Done = true; copy.Completed = DateTime.UtcNow.ToString("s"); copy.RemoteSteps = new List<string>();
                    foreach (var s in copy.Steps) s.RemoteId = null;
                    Data.Tasks.Add(copy); Touch(copy);
                    var from = t.DueDate ?? Today; t.DueDate = TaskRepeat.Next(from, t.Repeat);
                    if (t.ReminderAt != null) t.ReminderAt = t.DueDate.Value.Date + t.ReminderAt.Value.TimeOfDay;
                    foreach (var s in t.Steps) s.Done = false;
                    t.Done = false; t.Completed = null;
                }
                else { t.Done = done; t.Completed = done ? DateTime.UtcNow.ToString("s") : null; }
                Touch(t);
            }
            Done();
            var fin = Completed; if (done && fin != null) fin(t);   // 2.1: Timebox offers to free time booked for it
            return copy;
        }
        public static event Action<TaskItem> Completed;
        // delete: from a synced list it waits to be deleted there too (PendingDelete); Restore undoes it
        public TaskItem Delete(TaskItem t)
        {
            var copy = t.Copy();
            lock (Lock)
            {
                var l = List(t.ListId);
                if (l != null && !l.Local && t.RemoteId != null) { t.PendingDelete = true; Touch(t); }
                else Data.Tasks.Remove(t);
            }
            Done(); return copy;
        }
        public TaskItem Restore(TaskItem copy)
        {
            TaskItem t;
            lock (Lock)
            {
                t = Data.Tasks.FirstOrDefault(x => x.Id == copy.Id);
                if (t != null) { t.PendingDelete = false; t.Dirty = copy.Dirty; }   // not sent yet: just keep it
                else { t = copy; t.PendingDelete = false; t.RemoteId = null; t.ETag = null; t.Version = null; t.RemoteSteps = new List<string>(); foreach (var s in t.Steps) s.RemoteId = null; Data.Tasks.Add(t); Touch(t); }
            }
            Done(); return t;
        }
        // to another list (another account too): a fresh copy there, deleted here
        public TaskItem MoveTo(TaskItem t, string listId)
        {
            if (t.ListId == listId) return t;
            var n = t.Copy(); n.Id = Cal.NewId(); n.ListId = listId; n.RemoteId = null; n.ETag = null; n.Version = null; n.RemoteSteps = new List<string>(); n.Dirty = false; n.Conflict = false; n.Theirs = null; n.PendingDelete = false;
            foreach (var s in n.Steps) s.RemoteId = null;
            lock (Lock) Data.Tasks.Add(n);
            Delete(t); Update(n); return n;
        }
        public TaskList AddList(string name)
        {
            var l = new TaskList { Id = Cal.NewId(), Name = string.IsNullOrWhiteSpace(name) ? "New list" : name.Trim(), Kind = "local" };
            lock (Lock) { l.Color = Cal.Colors[Data.Lists.Count % Cal.Colors.Length]; Data.Lists.Add(l); } Done(); return l;
        }
        // a server's copy (sync): replaces ours, keeping what only this PC knows (the link to the message; Google's missing reminder / repeat)
        public TaskItem Upsert(string listId, TaskItem it, string kind)
        {
            lock (Lock)
            {
                var cur = Data.Tasks.FirstOrDefault(t => t.ListId == listId && it.RemoteId != null && t.RemoteId == it.RemoteId)
                       ?? Data.Tasks.FirstOrDefault(t => t.ListId == listId && t.RemoteId == null && t.Uid != null && t.Uid == it.Uid);
                var n = it.Copy(); n.ListId = listId; n.Dirty = false; n.Conflict = false; n.Theirs = null; n.PendingDelete = false;
                if (n.Steps == null) n.Steps = new List<TaskStep>(); foreach (var s in n.Steps) if (s.Id == null) s.Id = Cal.NewId();
                if (cur == null) { n.Id = Cal.NewId(); if (n.Uid == null) n.Uid = Cal.NewUid(); if (n.Created == null) n.Created = DateTime.UtcNow.ToString("s"); Data.Tasks.Add(n); return n; }
                n.Id = cur.Id; n.Created = cur.Created ?? n.Created; if (n.Uid == null) n.Uid = cur.Uid;
                if (n.MailId == null) { n.MailId = cur.MailId; } if (n.MailKey == null) n.MailKey = cur.MailKey; if (n.MailAccount == null) n.MailAccount = cur.MailAccount; if (n.MailSubject == null) n.MailSubject = cur.MailSubject; if (n.MailFrom == null) n.MailFrom = cur.MailFrom;
                if (kind == "google") { if (n.Reminder == null) n.Reminder = cur.Reminder; if (n.Repeat == null) n.Repeat = cur.Repeat; }
                foreach (var s in n.Steps) { var old = cur.Steps.FirstOrDefault(x => x.RemoteId != null && x.RemoteId == s.RemoteId); if (old != null) s.Id = old.Id; }
                cur.Become(n); return cur;
            }
        }

        // what's due: overdue and today first (not done)
        public List<TaskItem> DueBy(DateTime day) { return All().Where(t => !t.Done && t.DueDate != null && t.DueDate.Value.Date <= day.Date && !Hidden(t)).OrderBy(t => t.DueDate).ThenBy(t => t.Title).ToList(); }
        public bool Hidden(TaskItem t) { var l = List(t.ListId); return l != null && l.Hidden; }
        // reminders that came due (and weren't shown yet)
        public List<TaskItem> RemindersDue(DateTime now)
        {
            lock (Lock) return Data.Tasks.Where(t => !t.Done && !t.PendingDelete && t.ReminderAt != null && t.ReminderAt.Value <= now && !Data.RemindersDone.Contains(t.Id + "|" + t.Reminder)).ToList();
        }
        public void ReminderShown(TaskItem t) { lock (Lock) { Data.RemindersDone.Add(t.Id + "|" + t.Reminder); if (Data.RemindersDone.Count > 2000) Data.RemindersDone.RemoveRange(0, 500); } Save(); }
    }

    // ---------------- VTODO (RFC 5545) for CalDAV task lists
    public static class TaskIcs
    {
        static string Esc(string s) { return (s ?? "").Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r\n", "\\n").Replace("\n", "\\n"); }
        static string Unesc(string s) { var sb = new StringBuilder(); for (int i = 0; i < s.Length; i++) { if (s[i] == '\\' && i + 1 < s.Length) { var n = s[++i]; sb.Append(n == 'n' || n == 'N' ? '\n' : n); } else sb.Append(s[i]); } return sb.ToString(); }
        static void Line(StringBuilder sb, string l)
        {
            var b = Encoding.UTF8.GetBytes(l); if (b.Length <= 75) { sb.Append(l).Append("\r\n"); return; }
            int pos = 0, first = 75; var chars = l.ToCharArray(); var cur = new StringBuilder(); int bytes = 0;
            foreach (var ch in chars) { var n = Encoding.UTF8.GetByteCount(new[] { ch }); if (bytes + n > (pos == 0 ? first : 74)) { sb.Append(cur).Append("\r\n "); cur.Clear(); bytes = 0; pos++; } cur.Append(ch); bytes += n; }
            sb.Append(cur).Append("\r\n");
        }
        public static string ToIcs(TaskItem t)
        {
            var sb = new StringBuilder("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Hallow//Hallow Email " + Program.Version + "//EN\r\nBEGIN:VTODO\r\n");
            Line(sb, "UID:" + t.Uid);
            Line(sb, "DTSTAMP:" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'"));
            Line(sb, "SUMMARY:" + Esc(t.Title));
            if (!string.IsNullOrEmpty(t.Notes)) Line(sb, "DESCRIPTION:" + Esc(t.Notes));
            if (t.DueDate != null) Line(sb, "DUE;VALUE=DATE:" + t.DueDate.Value.ToString("yyyyMMdd"));
            Line(sb, "STATUS:" + (t.Done ? "COMPLETED" : "NEEDS-ACTION"));
            DateTime cd; if (t.Done) Line(sb, "COMPLETED:" + (DateTime.TryParse(t.Completed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out cd) ? cd : DateTime.UtcNow).ToString("yyyyMMdd'T'HHmmss'Z'"));
            if (t.Important) Line(sb, "PRIORITY:1");
            if (!string.IsNullOrEmpty(t.Repeat)) Line(sb, "RRULE:" + t.Repeat);
            foreach (var s in t.Steps) Line(sb, "X-HALLOW-STEP;X-DONE=" + (s.Done ? "1" : "0") + ":" + Esc(s.Title));
            if (!string.IsNullOrEmpty(t.MailId)) Line(sb, "X-HALLOW-MAIL:" + Esc(t.MailId));
            if (t.ReminderAt != null) { sb.Append("BEGIN:VALARM\r\nACTION:DISPLAY\r\n"); Line(sb, "DESCRIPTION:" + Esc(t.Title)); Line(sb, "TRIGGER;VALUE=DATE-TIME:" + Cal.ToUtc(t.ReminderAt.Value, Cal.Zone).UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'")); sb.Append("END:VALARM\r\n"); }
            sb.Append("END:VTODO\r\nEND:VCALENDAR\r\n");
            return sb.ToString();
        }
        public static TaskItem Parse(string text)
        {
            var lines = new List<string>();
            foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n')) { if ((raw.StartsWith(" ") || raw.StartsWith("\t")) && lines.Count > 0) lines[lines.Count - 1] += raw.Substring(1); else if (raw.Length > 0) lines.Add(raw); }
            TaskItem t = null; bool alarm = false;
            foreach (var l in lines)
            {
                var ci = l.IndexOf(':'); if (ci < 0) continue; var head = l.Substring(0, ci); var val = l.Substring(ci + 1); var name = head.Split(';')[0].ToUpperInvariant();
                if (name == "BEGIN" && val.Trim().ToUpperInvariant() == "VTODO") { t = new TaskItem(); continue; }
                if (t == null) continue;
                if (name == "BEGIN" && val.Trim().ToUpperInvariant() == "VALARM") { alarm = true; continue; }
                if (name == "END" && val.Trim().ToUpperInvariant() == "VALARM") { alarm = false; continue; }
                if (name == "END" && val.Trim().ToUpperInvariant() == "VTODO") break;
                if (alarm)
                {
                    if (name == "TRIGGER" && head.ToUpperInvariant().Contains("VALUE=DATE-TIME")) { DateTime u; if (DateTime.TryParseExact(val.Trim(), "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out u)) t.ReminderAt = Cal.ToWall(new DateTimeOffset(u, TimeSpan.Zero), Cal.Zone); }
                    continue;
                }
                switch (name)
                {
                    case "UID": t.Uid = val.Trim(); break;
                    case "SUMMARY": t.Title = Unesc(val); break;
                    case "DESCRIPTION": t.Notes = Unesc(val); break;
                    case "DUE": { var v = val.Trim(); DateTime d; if (v.Length >= 8 && DateTime.TryParseExact(v.Substring(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) t.DueDate = d; break; }
                    case "STATUS": t.Done = val.Trim().ToUpperInvariant() == "COMPLETED"; break;
                    case "COMPLETED": { DateTime u; if (DateTime.TryParseExact(val.Trim(), "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out u)) t.Completed = u.ToString("s"); break; }
                    case "PRIORITY": { int p; t.Important = int.TryParse(val.Trim(), out p) && p >= 1 && p <= 4; break; }
                    case "RRULE": t.Repeat = val.Trim(); break;
                    case "X-HALLOW-STEP": t.Steps.Add(new TaskStep { Id = Cal.NewId(), Title = Unesc(val), Done = head.ToUpperInvariant().Contains("X-DONE=1") }); break;
                    case "X-HALLOW-MAIL": t.MailId = Unesc(val); break;
                }
            }
            return t;
        }
    }

    // ---------------- the servers
    public class TaskPull { public List<TaskItem> Items = new List<TaskItem>(); public HashSet<string> Present; public List<string> Gone = new List<string>(); public string Tag; public bool Unchanged; }
    public abstract class TaskProvider
    {
        public Account A;
        public abstract string Kind { get; }
        public abstract string Who { get; }
        public abstract List<TaskList> Discover();
        public abstract TaskPull Pull(TaskList l);
        public abstract PushResult Put(TaskList l, TaskItem t);
        public abstract PushResult Remove(TaskList l, TaskItem t);
        protected void Auth(CalResp r) { if (r.Status == 401) throw new CalAuthException(Who + " didn't accept the sign-in. Settings > Accounts > Tasks... to sign in again."); }
        public static string Ver(string etag, IEnumerable<TaskStep> steps) { var l = steps.Where(s => s.RemoteId != null).Select(s => s.RemoteId + "=" + (s.Done ? 1 : 0) + s.Title).ToList(); return l.Count == 0 ? etag : etag + "|" + string.Join(",", l); }
    }

    public static class TaskAuth
    {
        public static readonly FeatureAuth Auth = new FeatureAuth("trt", "your tasks", "Settings > Accounts > Tasks...")
        {
            Google = FeatureAuth.G("tasks-google", "https://www.googleapis.com/auth/tasks", "In the Google Cloud console project you made for mail: APIs & Services > Library > Google Tasks API > Enable. Then OAuth consent screen > Data access (Scopes) > Add \".../auth/tasks\"."),
            Microsoft = FeatureAuth.M("tasks-microsoft", "https://graph.microsoft.com/Tasks.ReadWrite", "In the Microsoft Entra app registration you made for mail: API permissions > Add a permission > Microsoft Graph > Delegated > Tasks.ReadWrite.")
        };
        public static string Kind(Account a) { return a.Auth == OAuth.Google.Id ? "google" : a.Auth == OAuth.Microsoft.Id ? "graph" : "caldav"; }
    }

    // CalDAV calendars that hold VTODOs (iCloud Reminders, Fastmail, Nextcloud...)
    public class CalDavTaskProvider : TaskProvider
    {
        public override string Kind { get { return "caldav"; } }
        public override string Who { get { return "The task server"; } }
        readonly string auth, start;
        public CalDavTaskProvider(Account a, string url = null, string user = null, string password = null)
        {
            A = a; start = url ?? CalDavProvider.UrlFor(a);
            auth = CalHttp.Basic(user ?? (string.IsNullOrWhiteSpace(a.CalUser) ? (a.UserName ?? a.Email) : a.CalUser), password ?? Secrets.Get("pw:" + a.Id));
        }
        const string Ns = "xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\" xmlns:cs=\"http://calendarserver.org/ns/\" xmlns:ic=\"http://apple.com/ns/ical/\"";
        CalResp Dav(string method, string url, string body, string depth) { var r = CalHttp.Send(method, url, auth, body, "application/xml; charset=utf-8", "Depth", depth); Auth(r); return r; }
        static string Prop(string inner) { return "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind " + Ns + "><d:prop>" + inner + "</d:prop></d:propfind>"; }
        static string Text(CalDavProvider.DavResp d, string k) { XmlElement e; return d.Props.TryGetValue(k, out e) ? e.InnerText.Trim() : null; }
        static string Href(XmlElement e) { var h = e == null ? null : e.GetElementsByTagName("href", "DAV:").OfType<XmlElement>().FirstOrDefault(); return h == null ? null : h.InnerText.Trim(); }
        public override List<TaskList> Discover()
        {
            var r = Dav("PROPFIND", start, Prop("<d:current-user-principal/>"), "0");
            if (r.Status != 207) throw new Exception(CalHttp.Err(r, Who));
            var me = CalDavProvider.Multi(r.Body, start).FirstOrDefault(); var principal = start; XmlElement x;
            if (me != null && me.Props.TryGetValue("current-user-principal", out x) && Href(x) != null) principal = CalDavProvider.Abs(start, Href(x));
            var r2 = Dav("PROPFIND", principal, Prop("<c:calendar-home-set/>"), "0"); var home = principal;
            var hs = CalDavProvider.Multi(r2.Body, principal).FirstOrDefault(); if (hs != null && hs.Props.TryGetValue("calendar-home-set", out x) && Href(x) != null) home = CalDavProvider.Abs(principal, Href(x));
            var r3 = Dav("PROPFIND", home, Prop("<d:resourcetype/><d:displayname/><ic:calendar-color/><cs:getctag/><c:supported-calendar-component-set/><d:current-user-privilege-set/>"), "1");
            if (r3.Status != 207) throw new Exception(CalHttp.Err(r3, Who));
            var l = new List<TaskList>();
            foreach (var d in CalDavProvider.Multi(r3.Body, home))
            {
                XmlElement rt; if (!d.Props.TryGetValue("resourcetype", out rt) || !rt.ChildNodes.OfType<XmlElement>().Any(e => e.LocalName == "calendar")) continue;
                XmlElement comps; if (!d.Props.TryGetValue("supported-calendar-component-set", out comps)) continue;   // only collections that say they take tasks
                if (!comps.ChildNodes.OfType<XmlElement>().Any(e => (e.GetAttribute("name") ?? "").ToUpperInvariant() == "VTODO")) continue;
                bool ro = false; XmlElement priv; if (d.Props.TryGetValue("current-user-privilege-set", out priv)) { var all = priv.GetElementsByTagName("*").OfType<XmlElement>().Select(e => e.LocalName).ToList(); ro = !all.Contains("write") && !all.Contains("write-content") && !all.Contains("all"); }
                var color = Text(d, "calendar-color"); color = color != null && Regex.IsMatch(color, "^#[0-9A-Fa-f]{6}") ? color.Substring(0, 7) : null;
                l.Add(new TaskList { Kind = Kind, RemoteId = d.Href, Name = Text(d, "displayname") ?? "Tasks", Color = color, ReadOnly = ro });
            }
            return l;
        }
        public override TaskPull Pull(TaskList c)
        {
            var r0 = Dav("PROPFIND", c.RemoteId, Prop("<cs:getctag/>"), "0");
            var me = CalDavProvider.Multi(r0.Body, c.RemoteId).FirstOrDefault(); var ctag = me == null ? null : Text(me, "getctag");
            if (ctag != null && ctag == c.CTag) return new TaskPull { Unchanged = true };
            var q = "<?xml version=\"1.0\" encoding=\"utf-8\"?><c:calendar-query " + Ns + "><d:prop><d:getetag/><c:calendar-data/></d:prop><c:filter><c:comp-filter name=\"VCALENDAR\"><c:comp-filter name=\"VTODO\"/></c:comp-filter></c:filter></c:calendar-query>";
            var r = Dav("REPORT", c.RemoteId, q, "1"); if (r.Status != 207) throw new Exception(CalHttp.Err(r, Who));
            var res = new TaskPull { Tag = ctag }; var list = CalDavProvider.Multi(r.Body, c.RemoteId).Where(d => d.Href.TrimEnd('/') != c.RemoteId.TrimEnd('/')).ToList();
            res.Present = new HashSet<string>(list.Select(d => d.Href));
            var need = new List<string>();
            foreach (var d in list)
            {
                var data = Text(d, "calendar-data");
                if (data == null) { need.Add(d.Href); continue; }
                var t = TaskIcs.Parse(data); if (t == null) { res.Present.Remove(d.Href); continue; }
                t.RemoteId = d.Href; t.ETag = Text(d, "getetag"); t.Version = t.ETag; res.Items.Add(t);
            }
            if (need.Count > 0)
            {
                var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?><c:calendar-multiget " + Ns + "><d:prop><d:getetag/><c:calendar-data/></d:prop>");
                foreach (var h in need) sb.Append("<d:href>").Append(SecurityElement.Escape(new Uri(h).AbsolutePath)).Append("</d:href>");
                sb.Append("</c:calendar-multiget>");
                var m = Dav("REPORT", c.RemoteId, sb.ToString(), "1");
                foreach (var d in CalDavProvider.Multi(m.Body, c.RemoteId)) { var t = TaskIcs.Parse(Text(d, "calendar-data")); if (t == null) { res.Present.Remove(d.Href); continue; } t.RemoteId = d.Href; t.ETag = Text(d, "getetag"); t.Version = t.ETag; res.Items.Add(t); }
            }
            return res;
        }
        public override PushResult Put(TaskList c, TaskItem t)
        {
            var url = t.RemoteId ?? c.RemoteId.TrimEnd('/') + "/" + Regex.Replace(t.Uid ?? Cal.NewId(), @"[^A-Za-z0-9_.-]", "_") + ".ics";
            var r = CalHttp.Send("PUT", url, auth, TaskIcs.ToIcs(t), "text/calendar; charset=utf-8", t.RemoteId != null && t.ETag != null ? "If-Match" : "If-None-Match", t.RemoteId != null && t.ETag != null ? t.ETag : "*"); Auth(r);
            if (r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok) return new PushResult { Error = CalHttp.Err(r, Who) };
            return new PushResult { RemoteId = url, ETag = r.ETag };
        }
        public override PushResult Remove(TaskList c, TaskItem t)
        {
            var r = CalHttp.Send("DELETE", t.RemoteId, auth, null, null, "If-Match", t.ETag); Auth(r);
            if (r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok && r.Status != 404 && r.Status != 410) return new PushResult { Error = CalHttp.Err(r, Who) };
            return new PushResult();
        }
        public TaskItem Get(string href) { var r = CalHttp.Send("GET", href, auth, null, null, "Accept", "text/calendar"); Auth(r); if (!r.Ok) return null; var t = TaskIcs.Parse(r.Body); if (t != null) { t.RemoteId = href; t.ETag = r.ETag; t.Version = r.ETag; } return t; }
    }

    // Google Tasks API v1: lists, tasks, and sub-tasks (a task's "parent") as its steps
    public class GoogleTasksProvider : TaskProvider
    {
        public static string ApiOverride;
        static string Api { get { return (ApiOverride ?? "https://tasks.googleapis.com/tasks/v1").TrimEnd('/'); } }
        public override string Kind { get { return "google"; } }
        public override string Who { get { return "Google Tasks"; } }
        readonly Func<string> token;
        public GoogleTasksProvider(Account a, Func<string> token = null) { A = a; this.token = token ?? (() => TaskAuth.Auth.Token(a)); }
        static string E(string s) { return Uri.EscapeDataString(s ?? ""); }
        CalResp G(string method, string path, object body, string ifMatch = null) { var r = CalHttp.Send(method, path.StartsWith("http") ? path : Api + path, "Bearer " + token(), body == null ? null : CalHttp.Json(body), "application/json", "If-Match", ifMatch, "Accept", "application/json"); Auth(r); return r; }
        public override List<TaskList> Discover()
        {
            var r = G("GET", "/users/@me/lists?maxResults=100", null); if (!r.Ok) throw new Exception(CalHttp.Err(r, Who));
            return CalHttp.A(r.Json, "items").Select(x => new TaskList { Kind = Kind, RemoteId = CalHttp.S(x, "id"), Name = CalHttp.S(x, "title") ?? "Tasks" }).ToList();
        }
        public override TaskPull Pull(TaskList l)
        {
            var raw = new List<object>(); string page = null;
            do
            {
                var r = G("GET", "/lists/" + E(l.RemoteId) + "/tasks?maxResults=100&showCompleted=true&showHidden=true" + (page != null ? "&pageToken=" + E(page) : ""), null);
                if (!r.Ok) throw new Exception(CalHttp.Err(r, Who));
                raw.AddRange(CalHttp.A(r.Json, "items")); page = CalHttp.S(r.Json, "nextPageToken");
            } while (page != null);
            raw = raw.Where(x => !CalHttp.B(x, "deleted")).ToList();
            var kids = raw.Where(x => CalHttp.S(x, "parent") != null).GroupBy(x => CalHttp.S(x, "parent")).ToDictionary(g => g.Key, g => g.OrderBy(x => CalHttp.S(x, "position") ?? "", StringComparer.Ordinal).ToList());
            var res = new TaskPull();
            foreach (var x in raw.Where(x => CalHttp.S(x, "parent") == null))
            {
                var t = From(x); List<object> ks;
                if (kids.TryGetValue(t.RemoteId, out ks)) foreach (var k in ks) { t.Steps.Add(new TaskStep { RemoteId = CalHttp.S(k, "id"), Title = CalHttp.S(k, "title") ?? "", Done = CalHttp.S(k, "status") == "completed" }); }
                t.RemoteSteps = t.Steps.Select(s => s.RemoteId).ToList();
                t.Version = Ver(t.ETag, t.Steps) + (ks == null ? "" : "|" + string.Join(",", ks.Select(k => CalHttp.S(k, "etag"))));
                res.Items.Add(t);
            }
            res.Present = new HashSet<string>(res.Items.Select(i => i.RemoteId));
            return res;
        }
        public static TaskItem From(object x)
        {
            var t = new TaskItem { RemoteId = CalHttp.S(x, "id"), ETag = CalHttp.S(x, "etag"), Title = CalHttp.S(x, "title") ?? "", Notes = CalHttp.S(x, "notes"), Done = CalHttp.S(x, "status") == "completed" };
            var due = CalHttp.S(x, "due"); if (due != null && due.Length >= 10) t.Due = due.Substring(0, 10);
            var comp = CalHttp.S(x, "completed"); DateTimeOffset co; if (comp != null && DateTimeOffset.TryParse(comp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out co)) t.Completed = co.UtcDateTime.ToString("s");
            var link = CalHttp.A(x, "links").FirstOrDefault(o => (CalHttp.S(o, "type") ?? "") == "email");   // Gmail's "task from an email" link
            if (link != null) t.MailSubject = CalHttp.S(link, "description");
            return t;
        }
        static Dictionary<string, object> To(TaskItem t)
        {
            return new Dictionary<string, object> { { "title", t.Title ?? "" }, { "notes", t.Notes ?? "" }, { "status", t.Done ? "completed" : "needsAction" }, { "due", t.DueDate == null ? null : t.DueDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00.000Z" } };
        }
        public override PushResult Put(TaskList l, TaskItem t)
        {
            var path = "/lists/" + E(l.RemoteId) + "/tasks";
            var r = t.RemoteId == null ? G("POST", path, To(t)) : G("PATCH", path + "/" + E(t.RemoteId), To(t), t.ETag);
            if (r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok) return new PushResult { Error = CalHttp.Err(r, Who) };
            var id = CalHttp.S(r.Json, "id") ?? t.RemoteId; var res = new PushResult { RemoteId = id, ETag = CalHttp.S(r.Json, "etag") };
            // the steps: sub-tasks under it
            foreach (var s in t.Steps)
            {
                var body = new Dictionary<string, object> { { "title", s.Title ?? "" }, { "status", s.Done ? "completed" : "needsAction" } };
                var sr = s.RemoteId == null ? G("POST", path + "?parent=" + E(id), body) : G("PATCH", path + "/" + E(s.RemoteId), body);
                if (sr.Ok && s.RemoteId == null) s.RemoteId = CalHttp.S(sr.Json, "id");
            }
            foreach (var gone in t.RemoteSteps.Where(x => !t.Steps.Any(s => s.RemoteId == x)).ToList()) G("DELETE", path + "/" + E(gone), null);
            t.RemoteSteps = t.Steps.Where(s => s.RemoteId != null).Select(s => s.RemoteId).ToList();
            return res;
        }
        public override PushResult Remove(TaskList l, TaskItem t)
        {
            var r = G("DELETE", "/lists/" + E(l.RemoteId) + "/tasks/" + E(t.RemoteId), null, t.ETag);
            if (r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok && r.Status != 404 && r.Status != 410) return new PushResult { Error = CalHttp.Err(r, Who) };
            return new PushResult();
        }
    }

    // Microsoft To Do (Graph): lists, tasks with their checklist items (steps) and a link back to the message
    public class GraphTodoProvider : TaskProvider
    {
        public static string ApiOverride;
        static string Api { get { return (ApiOverride ?? "https://graph.microsoft.com/v1.0").TrimEnd('/'); } }
        public override string Kind { get { return "graph"; } }
        public override string Who { get { return "Microsoft To Do"; } }
        readonly Func<string> token;
        public GraphTodoProvider(Account a, Func<string> token = null) { A = a; this.token = token ?? (() => TaskAuth.Auth.Token(a)); }
        static string E(string s) { return Uri.EscapeDataString(s ?? ""); }
        CalResp G(string method, string path, object body, string ifMatch = null) { var r = CalHttp.Send(method, path.StartsWith("http") ? path : Api + path, "Bearer " + token(), body == null ? null : CalHttp.Json(body), "application/json", "If-Match", ifMatch, "Accept", "application/json"); Auth(r); return r; }
        public override List<TaskList> Discover()
        {
            var r = G("GET", "/me/todo/lists", null); if (!r.Ok) throw new Exception(CalHttp.Err(r, Who));
            return CalHttp.A(r.Json, "value").Select(x => new TaskList { Kind = Kind, RemoteId = CalHttp.S(x, "id"), Name = CalHttp.S(x, "wellknownListName") == "defaultList" ? (CalHttp.S(x, "displayName") ?? "Tasks") : CalHttp.S(x, "displayName") ?? "Tasks" }).ToList();
        }
        public override TaskPull Pull(TaskList l)
        {
            var res = new TaskPull(); string next = "/me/todo/lists/" + E(l.RemoteId) + "/tasks?$top=100&$expand=checklistItems,linkedResources";
            while (next != null)
            {
                var r = G("GET", next, null); if (!r.Ok) throw new Exception(CalHttp.Err(r, Who));
                foreach (var x in CalHttp.A(r.Json, "value")) res.Items.Add(From(x));
                next = CalHttp.S(r.Json, "@odata.nextLink");
            }
            res.Present = new HashSet<string>(res.Items.Select(i => i.RemoteId));
            return res;
        }
        static readonly string[] Dows = { "sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday" };
        public static TaskItem From(object x)
        {
            var t = new TaskItem { RemoteId = CalHttp.S(x, "id"), ETag = CalHttp.S(x, "@odata.etag"), Title = CalHttp.S(x, "title") ?? "", Done = CalHttp.S(x, "status") == "completed", Important = CalHttp.S(x, "importance") == "high" };
            var body = CalHttp.O(x, "body"); var text = CalHttp.S(body, "content");
            if (text != null && CalHttp.S(body, "contentType") == "html") text = WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(text, @"<(br|/p|/div)[^>]*>", "\n", RegexOptions.IgnoreCase), "<[^>]+>", ""));
            t.Notes = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
            var due = CalHttp.S(CalHttp.O(x, "dueDateTime"), "dateTime"); if (due != null && due.Length >= 10) t.Due = due.Substring(0, 10);
            if (CalHttp.B(x, "isReminderOn"))
            {
                var rem = CalHttp.O(x, "reminderDateTime"); var rs = CalHttp.S(rem, "dateTime"); DateTime ru;
                if (rs != null && DateTime.TryParse(rs.Length > 19 ? rs.Substring(0, 19) : rs, CultureInfo.InvariantCulture, DateTimeStyles.None, out ru))
                { var tz = CalHttp.S(rem, "timeZone"); var z = tz == null || tz == "UTC" ? TimeZoneInfo.Utc : Invites.Zone(tz) ?? TimeZoneInfo.Utc; t.ReminderAt = Cal.ToWall(Cal.ToUtc(ru, z), Cal.Zone); }
            }
            var comp = CalHttp.S(CalHttp.O(x, "completedDateTime"), "dateTime"); DateTime cu; if (comp != null && DateTime.TryParse(comp.Length > 19 ? comp.Substring(0, 19) : comp, CultureInfo.InvariantCulture, DateTimeStyles.None, out cu)) t.Completed = cu.ToString("s");
            var pat = CalHttp.O(CalHttp.O(x, "recurrence"), "pattern");
            if (pat != null)
            {
                var type = CalHttp.S(pat, "type"); int iv; int.TryParse(CalHttp.S(pat, "interval"), out iv); var days = CalHttp.A(pat, "daysOfWeek").Select(o => Convert.ToString(o).ToLowerInvariant()).ToList();
                string f = type == "daily" ? "FREQ=DAILY" : type == "weekly" ? (days.Count == 5 && !days.Contains("saturday") && !days.Contains("sunday") ? "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR" : "FREQ=WEEKLY") : type != null && type.EndsWith("Monthly") ? "FREQ=MONTHLY" : type != null && type.EndsWith("Yearly") ? "FREQ=YEARLY" : null;
                if (f != null && iv > 1) f += ";INTERVAL=" + iv; t.Repeat = f;
            }
            foreach (var c in CalHttp.A(x, "checklistItems")) t.Steps.Add(new TaskStep { RemoteId = CalHttp.S(c, "id"), Title = CalHttp.S(c, "displayName") ?? "", Done = CalHttp.B(c, "isChecked") });
            t.RemoteSteps = t.Steps.Select(s => s.RemoteId).ToList();
            var lr = CalHttp.A(x, "linkedResources").FirstOrDefault(o => CalHttp.S(o, "applicationName") == "Hallow Email" || CalHttp.S(o, "externalId") != null);
            if (lr != null) { t.MailId = CalHttp.S(lr, "externalId"); t.MailSubject = CalHttp.S(lr, "displayName"); }
            t.Version = Ver(t.ETag, t.Steps);
            return t;
        }
        public static Dictionary<string, object> To(TaskItem t, bool insert)
        {
            var d = new Dictionary<string, object> { { "title", t.Title ?? "" }, { "body", new Dictionary<string, object> { { "content", t.Notes ?? "" }, { "contentType", "text" } } },
                { "status", t.Done ? "completed" : "notStarted" }, { "importance", t.Important ? "high" : "normal" },
                { "dueDateTime", t.DueDate == null ? null : new Dictionary<string, object> { { "dateTime", t.DueDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00" }, { "timeZone", "UTC" } } },
                { "isReminderOn", t.ReminderAt != null },
                { "reminderDateTime", t.ReminderAt == null ? null : new Dictionary<string, object> { { "dateTime", Cal.ToUtc(t.ReminderAt.Value, Cal.Zone).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) }, { "timeZone", "UTC" } } } };
            if (!string.IsNullOrEmpty(t.Repeat) && t.DueDate != null)
            {
                var r = t.Repeat; var iv = Regex.Match(r, @"INTERVAL=(\d+)"); var pat = new Dictionary<string, object> { { "interval", iv.Success ? int.Parse(iv.Groups[1].Value) : 1 } };
                var due = t.DueDate.Value;
                if (r.StartsWith("FREQ=DAILY")) pat["type"] = "daily";
                else if (r.StartsWith("FREQ=WEEKLY")) { pat["type"] = "weekly"; pat["daysOfWeek"] = r.Contains("BYDAY=MO,TU,WE,TH,FR") ? new[] { "monday", "tuesday", "wednesday", "thursday", "friday" } : new[] { Dows[(int)due.DayOfWeek] }; }
                else if (r.StartsWith("FREQ=MONTHLY")) { pat["type"] = "absoluteMonthly"; pat["dayOfMonth"] = due.Day; }
                else { pat["type"] = "absoluteYearly"; pat["dayOfMonth"] = due.Day; pat["month"] = due.Month; }
                d["recurrence"] = new Dictionary<string, object> { { "pattern", pat }, { "range", new Dictionary<string, object> { { "type", "noEnd" }, { "startDate", due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) } } } };
            }
            else if (!insert) d["recurrence"] = null;
            if (insert && !string.IsNullOrEmpty(t.MailId))   // "flagged email" link: the task points back at the message
                d["linkedResources"] = new[] { new Dictionary<string, object> { { "applicationName", "Hallow Email" }, { "displayName", t.MailSubject ?? t.Title ?? "" }, { "externalId", t.MailId }, { "webUrl", "" } } };
            return d;
        }
        public override PushResult Put(TaskList l, TaskItem t)
        {
            var path = "/me/todo/lists/" + E(l.RemoteId) + "/tasks";
            var r = t.RemoteId == null ? G("POST", path, To(t, true)) : G("PATCH", path + "/" + E(t.RemoteId), To(t, false), t.ETag);
            if (r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok) return new PushResult { Error = CalHttp.Err(r, Who) };
            var id = CalHttp.S(r.Json, "id") ?? t.RemoteId; var res = new PushResult { RemoteId = id, ETag = CalHttp.S(r.Json, "@odata.etag") };
            var cl = path + "/" + E(id) + "/checklistItems";
            foreach (var s in t.Steps)
            {
                var body = new Dictionary<string, object> { { "displayName", s.Title ?? "" }, { "isChecked", s.Done } };
                var sr = s.RemoteId == null ? G("POST", cl, body) : G("PATCH", cl + "/" + E(s.RemoteId), body);
                if (sr.Ok && s.RemoteId == null) s.RemoteId = CalHttp.S(sr.Json, "id");
            }
            foreach (var gone in t.RemoteSteps.Where(x => !t.Steps.Any(s => s.RemoteId == x)).ToList()) G("DELETE", cl + "/" + E(gone), null);
            t.RemoteSteps = t.Steps.Where(s => s.RemoteId != null).Select(s => s.RemoteId).ToList();
            return res;
        }
        public override PushResult Remove(TaskList l, TaskItem t)
        {
            var r = G("DELETE", "/me/todo/lists/" + E(l.RemoteId) + "/tasks/" + E(t.RemoteId), null, t.ETag);
            if (r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok && r.Status != 404 && r.Status != 410) return new PushResult { Error = CalHttp.Err(r, Who) };
            return new PushResult();
        }
    }

    // ---------------- the sync engine: pull, then push what waits; conflicts wait for you
    public class TaskSync
    {
        public static TaskSync Current;
        public readonly TaskStore S; readonly Func<List<Account>> accounts; readonly Action<string> log;
        public Func<Account, TaskProvider> Factory = ProviderFor;
        public TimeSpan Every = TimeSpan.FromMinutes(5), EditDelay = TimeSpan.FromSeconds(3);
        readonly AutoResetEvent wake = new AutoResetEvent(false); volatile bool stop; DateTime due = DateTime.MaxValue, nextRound = DateTime.MinValue;
        public TaskSync(TaskStore s, Func<List<Account>> accounts, Action<string> log) { S = s; this.accounts = accounts; this.log = log ?? (x => { }); }
        public static TaskProvider ProviderFor(Account a) { var k = TaskAuth.Kind(a); return k == "google" ? (TaskProvider)new GoogleTasksProvider(a) : k == "graph" ? (TaskProvider)new GraphTodoProvider(a) : new CalDavTaskProvider(a); }
        public void Start()
        {
            S.Edited += Kick;
            new Thread(() =>
            {
                while (!stop)
                {
                    var now = DateTime.UtcNow; var at = due < nextRound ? due : nextRound;
                    if (at > now) { wake.WaitOne(at - now > TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : at - now); continue; }
                    due = DateTime.MaxValue; nextRound = DateTime.UtcNow + Every;
                    try { RunOnce(); } catch (Exception e) { log("task sync: " + e.GetType().Name); }
                }
            }) { IsBackground = true, Name = "task sync" }.Start();
        }
        public void Stop() { stop = true; S.Edited -= Kick; wake.Set(); }
        public void Kick() { var d = DateTime.UtcNow + EditDelay; if (d < due) due = d; wake.Set(); }
        public void SyncNow() { due = DateTime.UtcNow; wake.Set(); }
        public void RunOnce()
        {
            try
            {
                var list = accounts() ?? new List<Account>(); var on = new HashSet<string>(list.Where(a => a.TasksOn && !a.Off).Select(a => a.Id));
                lock (S.Lock) foreach (var l in S.Data.Lists.Where(l => l.Account != null && !on.Contains(l.Account)).ToList()) DropList(S, l);
                foreach (var a in list.Where(a => a.TasksOn && !a.Off))
                {
                    string state;
                    try { SyncAccount(S, a, Factory(a)); state = "ok|" + Cal.Wall(DateTime.Now); }
                    catch (CalAuthException e) { state = "signin|" + e.Message; }
                    catch (WebException e) { state = "offline|" + (e.Status == WebExceptionStatus.Timeout ? "The server didn't answer in time." : "Couldn't reach the task server - changes wait and go when it's back."); }
                    catch (Exception e) { state = "error|" + e.Message; }
                    lock (S.Lock) S.Data.SyncState[a.Id] = state;
                    log("task sync " + state.Split('|')[0]);
                }
            }
            finally { S.Save(); S.Fire(); }
        }
        // a list whose account went (or turned tasks off): unsent tasks move to "On this PC", the rest goes
        public static void DropList(TaskStore s, TaskList l)
        {
            lock (s.Lock)
            {
                foreach (var t in s.Data.Tasks.Where(t => t.ListId == l.Id).ToList())
                {
                    if (t.Dirty && !t.PendingDelete) { t.ListId = "local"; t.RemoteId = null; t.ETag = null; t.Version = null; t.Dirty = false; t.Conflict = false; t.Theirs = null; t.RemoteSteps = new List<string>(); }
                    else s.Data.Tasks.Remove(t);
                }
                s.Data.Lists.Remove(l);
            }
        }
        public static void SyncAccount(TaskStore s, Account a, TaskProvider p)
        {
            var remote = p.Discover().Where(r => r.RemoteId != null).ToList(); List<TaskList> mine;
            lock (s.Lock)
            {
                var existing = s.Data.Lists.Where(l => l.Account == a.Id).ToList();
                foreach (var r in remote)
                {
                    var l = existing.FirstOrDefault(x => x.RemoteId == r.RemoteId);
                    if (l == null) { r.Id = Cal.NewId(); r.Account = a.Id; r.Kind = p.Kind; if (r.Color == null) r.Color = Cal.Colors[s.Data.Lists.Count % Cal.Colors.Length]; s.Data.Lists.Add(r); }
                    else { l.Name = r.Name; l.ReadOnly = r.ReadOnly; }
                }
                if (remote.Count > 0) foreach (var l in existing.Where(x => !remote.Any(r => r.RemoteId == x.RemoteId))) DropList(s, l);
                mine = s.Data.Lists.Where(l => l.Account == a.Id).ToList();
            }
            foreach (var l in mine) { Pull(s, p, l); Push(s, p, l); }
        }
        static string Theirs(TaskItem t) { return t == null ? null : Encoding.UTF8.GetString(Json.Bytes(t)); }
        public static void Pull(TaskStore s, TaskProvider p, TaskList l)
        {
            var r = p.Pull(l); if (r == null || r.Unchanged) return;
            lock (s.Lock)
            {
                foreach (var it in r.Items)
                {
                    var local = s.Data.Tasks.FirstOrDefault(t => t.ListId == l.Id && t.RemoteId == it.RemoteId) ?? s.Data.Tasks.FirstOrDefault(t => t.ListId == l.Id && t.RemoteId == null && it.Uid != null && t.Uid == it.Uid);
                    if (local == null) { s.Upsert(l.Id, it, p.Kind); continue; }
                    if (local.RemoteId == null) { local.RemoteId = it.RemoteId; local.ETag = it.ETag; local.Version = it.Version; if (!local.Dirty) s.Upsert(l.Id, it, p.Kind); continue; }
                    if (local.Version == null) { local.ETag = it.ETag; local.Version = it.Version; if (!local.Dirty) s.Upsert(l.Id, it, p.Kind); continue; }   // the first look since we sent it: that's ours
                    if (it.Version == local.Version) continue;
                    if (local.Dirty) { local.Conflict = true; local.Theirs = Theirs(it); continue; }
                    s.Upsert(l.Id, it, p.Kind);
                }
                foreach (var g in s.Data.Tasks.Where(t => t.ListId == l.Id && t.RemoteId != null && (r.Gone.Contains(t.RemoteId) || (r.Present != null && !r.Present.Contains(t.RemoteId)))).ToList())
                {
                    if (g.Dirty && !g.PendingDelete) { g.Conflict = true; g.Theirs = null; continue; }
                    s.Data.Tasks.Remove(g);
                }
                if (r.Tag != null) l.CTag = r.Tag;
            }
        }
        public static void Push(TaskStore s, TaskProvider p, TaskList l)
        {
            List<TaskItem> todo; lock (s.Lock) todo = s.Data.Tasks.Where(t => t.ListId == l.Id && t.Dirty && !t.Conflict).ToList();
            foreach (var t in todo)
            {
                TaskItem snap; string stamp; lock (s.Lock) { if (!s.Data.Tasks.Contains(t)) continue; snap = t.Copy(); stamp = t.Updated; }
                if (l.ReadOnly) { lock (s.Lock) { t.Conflict = true; t.Theirs = null; } continue; }
                if (snap.PendingDelete)
                {
                    if (snap.RemoteId != null)
                    {
                        var d = p.Remove(l, snap);
                        if (d.Conflict) { lock (s.Lock) { t.Conflict = true; t.Theirs = null; } continue; }
                        if (d.Error != null) throw new Exception(d.Error);
                    }
                    lock (s.Lock) s.Data.Tasks.Remove(t);
                    continue;
                }
                var res = p.Put(l, snap);
                if (res.Conflict) { lock (s.Lock) { t.Conflict = true; t.Theirs = null; } continue; }
                if (res.Error != null) throw new Exception(res.Error);
                lock (s.Lock)
                {
                    if (!s.Data.Tasks.Contains(t)) continue;
                    t.RemoteId = res.RemoteId; t.ETag = res.ETag; t.Version = null; t.RemoteSteps = snap.RemoteSteps;
                    foreach (var st in snap.Steps) { var mine = t.Steps.FirstOrDefault(x => x.Id == st.Id); if (mine != null && mine.RemoteId == null) mine.RemoteId = st.RemoteId; }
                    if (t.Updated == stamp) t.Dirty = false;
                }
            }
        }
        // the user's pick for a conflict
        public static void Resolve(TaskStore s, TaskItem t, bool keepMine)
        {
            lock (s.Lock)
            {
                if (!t.Conflict) return;
                var theirs = t.Theirs == null ? null : Json.Read<TaskItem>(Encoding.UTF8.GetBytes(t.Theirs));
                var l = s.Data.Lists.FirstOrDefault(x => x.Id == t.ListId);
                if (keepMine)
                {
                    if (theirs == null) { t.RemoteId = null; t.ETag = null; t.Version = null; t.RemoteSteps = new List<string>(); foreach (var st in t.Steps) st.RemoteId = null; if (t.PendingDelete) s.Data.Tasks.Remove(t); }
                    else { t.ETag = theirs.ETag; t.Version = theirs.Version; t.RemoteSteps = theirs.RemoteSteps ?? new List<string>(); }
                    if (l != null && l.ReadOnly) { t.ListId = "local"; t.RemoteId = null; t.Dirty = false; } else t.Dirty = true;
                    t.Conflict = false; t.Theirs = null;
                }
                else
                {
                    if (theirs == null) s.Data.Tasks.Remove(t);
                    else s.Upsert(t.ListId, theirs, l == null ? null : l.Kind);
                    t.Conflict = false; t.Theirs = null;
                }
            }
            s.Done();
        }
        public static string State(TaskStore s, string accountId, out string kind)
        {
            string v; lock (s.Lock) s.Data.SyncState.TryGetValue(accountId, out v); kind = null; if (v == null) return null;
            var i = v.IndexOf('|'); kind = i < 0 ? v : v.Substring(0, i); var text = i < 0 ? "" : v.Substring(i + 1);
            if (kind == "ok") { var w = Cal.ParseWall(text); return "Synced " + (w.Date == DateTime.Now.Date ? w.ToString("HH:mm") : w.ToString("d MMM HH:mm")); }
            return text;
        }
    }
}
