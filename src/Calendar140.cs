// Hallow Email 1.4 - the calendar: events and calendars kept encrypted on this PC (calendar.bin), repeating events (RRULE with
// exceptions), .ics in and out, reminders, search, and what happens when you answer an invite (or the organiser changes / cancels it).
// Times are kept as the wall-clock time in the event's own zone (TzId; null = your zone), so a weekly 09:00 meeting stays at 09:00
// across daylight saving. Sync with CalDAV / Google / Microsoft is in CalSync140.cs, the views in CalendarUi140.cs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;

namespace HallowEmail
{
    [DataContract]
    public class CalCalendar
    {
        [DataMember] public string Id;
        [DataMember] public string Account;     // null = On this PC
        [DataMember] public string Kind = "local";   // local, caldav, google, graph
        [DataMember] public string Name;
        [DataMember] public string Color;
        [DataMember] public bool Hidden;
        [DataMember] public string RemoteId;    // CalDAV collection URL, Google calendar id, Graph calendar id
        [DataMember] public string CTag;        // CalDAV getctag (nothing changed = nothing to fetch)
        [DataMember] public string SyncToken;   // Google nextSyncToken
        [DataMember] public bool ReadOnly;
        [DataMember] public bool Shared; [DataMember] public string Owner;
        [DataMember] public List<string> OnlineProviders;   // 1.9: the online meetings the server offers for it (teamsForBusiness, hangoutsMeet...)   // 1.7: someone else's calendar shared with you (the "Shared with me" group), and whose
        public bool Local { get { return Kind == "local"; } }
    }

    [DataContract]
    public class CalPerson
    {
        [DataMember] public string Email; [DataMember] public string Name; [DataMember] public string Status;   // NEEDS-ACTION, ACCEPTED, TENTATIVE, DECLINED
        [DataMember] public bool Optional; [DataMember] public bool Room;   // 1.8: an optional attendee; a meeting room (Meetings180.cs)
        public string Shown { get { return string.IsNullOrWhiteSpace(Name) ? Email : Name; } }
    }

    [DataContract]
    public class CalEvent
    {
        [DataMember] public string Id;
        [DataMember] public string CalendarId;
        [DataMember] public string Uid;
        [DataMember] public string RemoteId;    // CalDAV href, Google event id, Graph event id
        [DataMember] public string ETag;
        [DataMember] public string Summary, Location, Description;
        [DataMember] public bool AllDay;
        [DataMember] public string Start, End;  // wall-clock time in TzId ("yyyy-MM-ddTHH:mm:ss"); all-day: midnight, End exclusive
        [DataMember] public string TzId;        // IANA or Windows id, "UTC", or null = your own zone
        [DataMember] public string Rrule;
        [DataMember] public List<string> ExDates = new List<string>();     // wall-clock starts left out of the series
        [DataMember] public List<string> RemoteExDates = new List<string>();   // Graph: the ones the server already knows
        [DataMember] public string MasterId;    // an exception: the series it belongs to ...
        [DataMember] public string RecurrenceId;  // ... and the original wall-clock start it replaces
        [DataMember] public List<int> Reminders = new List<int>();         // minutes before the start
        [DataMember] public string Organizer, OrganizerName;
        [DataMember] public List<CalPerson> Attendees = new List<CalPerson>();
        [DataMember] public string MyStatus;    // your answer to an invite
        [DataMember] public string Status;      // CONFIRMED, TENTATIVE, CANCELLED
        [DataMember] public int Sequence;
        [DataMember] public bool Dirty;         // changed on this PC, not yet on the server (the offline queue)
        [DataMember] public bool PendingDelete;
        [DataMember] public bool Conflict;      // changed here and on the server: the user picks
        [DataMember] public string Theirs;      // the server's version (JSON of a CalItem), null = deleted on the server
        [DataMember] public string Updated, Created;
        [DataMember] public string Version;     // what the server's copy looked like when we last had it (ETag, or the ETags of the series)
        // 1.8: you organise it and invitations go out (Meetings180.cs) - Google / Microsoft send them with the event, other calendars by email;
        // its colour categories (Categories180.cs)
        [DataMember] public bool Invite; [DataMember] public List<string> Categories;
        // 1.9: its online meeting (Online190.cs): the join link and provider, and what to ask the server for when saving (teams | meet)
        [DataMember] public string OnlineUrl, OnlineProvider, OnlineRequest;
        // 2.1: time booked for a task (Timebox, WorkHours210.cs) - kept on this PC; null for every other event
        [DataMember] public string TaskId;

        public DateTime StartWall { get { return Cal.ParseWall(Start); } set { Start = Cal.Wall(value); } }
        public DateTime EndWall { get { var e = Cal.ParseWall(End); var s = StartWall; return e > s ? e : AllDay ? s.AddDays(1) : s.AddHours(1); } set { End = Cal.Wall(value); } }
        public TimeSpan Duration { get { return EndWall - StartWall; } }
        public bool Repeats { get { return !string.IsNullOrEmpty(Rrule); } }
        public bool Cancelled { get { return string.Equals(Status, "CANCELLED", StringComparison.OrdinalIgnoreCase); } }
        public bool IsException { get { return MasterId != null; } }
        public CalEvent Copy() { return Json.Read<CalEvent>(Json.Bytes(this)); }
        // take over another event's contents while staying the same object (views and open editors keep a working reference)
        public void Become(CalEvent o) { foreach (var f in typeof(CalEvent).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)) f.SetValue(this, f.GetValue(o)); }
    }

    // one appearance of an event on the calendar
    public class CalOcc
    {
        public CalEvent Ev, Master; public DateTime RecId; public DateTimeOffset Start, End;
        public bool AllDay { get { return Ev.AllDay; } }
        public DateTime LocalStart { get { return AllDay ? TimeZoneInfo.ConvertTime(Start, Cal.Zone).DateTime.Date : TimeZoneInfo.ConvertTime(Start, Cal.Zone).DateTime; } }   // 1.8: a repeating all-day event shows on each of its days (it used the first day)
        public DateTime LocalEnd { get { return AllDay ? TimeZoneInfo.ConvertTime(End, Cal.Zone).DateTime.Date : TimeZoneInfo.ConvertTime(End, Cal.Zone).DateTime; } }
        public string Key { get { return Master.Id + "|" + Cal.Wall(RecId); } }
    }

    // a server's copy of one event (the series + its exceptions)
    [DataContract]
    public class CalItem
    {
        [DataMember] public string RemoteId, ETag, Version;
        public bool Changed;   // Google's "changed since your sync token" (its ETag alone can stay the same when one meeting of a series changes)
        [DataMember] public List<CalEvent> Events = new List<CalEvent>();   // [0] = the master
        public CalEvent Master { get { return Events.FirstOrDefault(e => e.RecurrenceId == null) ?? Events.FirstOrDefault(); } }
    }

    [DataContract]
    public class CalData
    {
        [DataMember] public List<CalCalendar> Calendars = new List<CalCalendar>();
        [DataMember] public List<CalEvent> Events = new List<CalEvent>();
        [DataMember] public List<string> RemindersDone = new List<string>();
        [DataMember] public string LastReminderCheck;
        [DataMember] public Dictionary<string, string> SyncState = new Dictionary<string, string>();   // account -> "ok 2026-12-05T10:00:00" / error words
        public void Fix()
        {
            if (Calendars == null) Calendars = new List<CalCalendar>(); if (Events == null) Events = new List<CalEvent>(); if (RemindersDone == null) RemindersDone = new List<string>();
            if (SyncState == null) SyncState = new Dictionary<string, string>();
            foreach (var e in Events) { if (e.ExDates == null) e.ExDates = new List<string>(); if (e.RemoteExDates == null) e.RemoteExDates = new List<string>(); if (e.Reminders == null) e.Reminders = new List<int>(); if (e.Attendees == null) e.Attendees = new List<CalPerson>(); }
            if (!Calendars.Any(c => c.Id == "local")) Calendars.Insert(0, new CalCalendar { Id = "local", Name = "On this PC", Kind = "local", Color = Cal.Colors[0] });
        }
    }

    public static class Cal
    {
        public static CalStore Current;            // the app's calendar (null until the Controller makes it)
        public static TimeZoneInfo Zone { get { return Invites.LocalZone; } }
        public static Func<DateTime> Clock = () => Snap.On ? SnapShots.Now : DateTime.Now;   // tests pin it
        public static DateTime Now { get { return Clock(); } }
        public static readonly string[] Colors = { "#E8743B", "#4F8EF7", "#3DBE8B", "#B36BEA", "#E5484D", "#D9A21B", "#2BB3C0", "#8E8E99" };
        public static readonly string[] ColorNames = { "Orange", "Blue", "Green", "Purple", "Red", "Amber", "Teal", "Grey" };
        public static string Wall(DateTime d) { return d.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture); }
        public static DateTime ParseWall(string s) { DateTime d; return s != null && DateTime.TryParseExact(s, new[] { "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.MinValue; }
        public static TimeZoneInfo ZoneOf(CalEvent e) { if (e.AllDay || string.IsNullOrEmpty(e.TzId)) return Zone; if (e.TzId == "UTC") return TimeZoneInfo.Utc; return Invites.Zone(e.TzId) ?? Zone; }
        public static DateTimeOffset ToUtc(DateTime wall, TimeZoneInfo z)
        {
            wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
            if (z.IsInvalidTime(wall)) wall = wall.AddHours(1);   // the hour that doesn't exist when clocks go forward
            return new DateTimeOffset(wall, z.GetUtcOffset(wall));
        }
        public static DateTime ToWall(DateTimeOffset t, TimeZoneInfo z) { return DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(t, z).DateTime, DateTimeKind.Unspecified); }
        public static string NewId() { return Guid.NewGuid().ToString("N").Substring(0, 12); }
        public static string NewUid() { return Guid.NewGuid().ToString("N") + "@hallow-email"; }

        // ---- IANA names for Windows zones (what goes in an .ics / to Google)
        [DllImport("icu.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        static extern int ucal_getTimeZoneIDForWindowsID(string winid, int len, string region, StringBuilder id, int idCapacity, ref int status);
        static readonly Dictionary<string, string> WinToIana = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "GMT Standard Time", "Europe/London" }, { "W. Europe Standard Time", "Europe/Berlin" }, { "Romance Standard Time", "Europe/Paris" }, { "Central European Standard Time", "Europe/Warsaw" },
            { "Central Europe Standard Time", "Europe/Prague" }, { "GTB Standard Time", "Europe/Athens" }, { "FLE Standard Time", "Europe/Helsinki" }, { "Eastern Standard Time", "America/New_York" },
            { "Central Standard Time", "America/Chicago" }, { "Mountain Standard Time", "America/Denver" }, { "Pacific Standard Time", "America/Los_Angeles" }, { "US Mountain Standard Time", "America/Phoenix" },
            { "Alaskan Standard Time", "America/Anchorage" }, { "Hawaiian Standard Time", "Pacific/Honolulu" }, { "AUS Eastern Standard Time", "Australia/Sydney" }, { "Tokyo Standard Time", "Asia/Tokyo" },
            { "China Standard Time", "Asia/Shanghai" }, { "India Standard Time", "Asia/Kolkata" }, { "Singapore Standard Time", "Asia/Singapore" }, { "New Zealand Standard Time", "Pacific/Auckland" },
            { "E. South America Standard Time", "America/Sao_Paulo" }, { "South Africa Standard Time", "Africa/Johannesburg" }, { "Russian Standard Time", "Europe/Moscow" }, { "Arabian Standard Time", "Asia/Dubai" },
            { "Korea Standard Time", "Asia/Seoul" }, { "W. Australia Standard Time", "Australia/Perth" }, { "Turkey Standard Time", "Europe/Istanbul" }, { "Egypt Standard Time", "Africa/Cairo" }, { "UTC", "Etc/UTC" } };
        public static string Iana(TimeZoneInfo z)
        {
            if (z == null) return null; if (z.Id == "UTC") return "UTC";
            try { var sb = new StringBuilder(64); int st = 0; int n = ucal_getTimeZoneIDForWindowsID(z.Id, -1, null, sb, sb.Capacity, ref st); if (st <= 0 && n > 0) return sb.ToString(0, n); } catch { }
            string v; return WinToIana.TryGetValue(z.Id, out v) ? v : z.Id;
        }
        public static string IanaOf(CalEvent e) { if (e.TzId == null) return Iana(Zone); var m = Regex.Match(e.TzId, @"[A-Za-z]+/[A-Za-z_+-]+(?:/[A-Za-z_+-]+)?$"); return m.Success ? m.Value : e.TzId == "UTC" ? "UTC" : Iana(Invites.Zone(e.TzId)); }

        // ---- the series: every appearance between two moments
        public static List<CalOcc> Expand(CalEvent master, IEnumerable<CalEvent> exceptions, DateTimeOffset from, DateTimeOffset to)
        {
            var r = new List<CalOcc>(); var z = ZoneOf(master); var dur = master.Duration;
            var ex = (exceptions ?? new CalEvent[0]).Where(e => e.RecurrenceId != null && !e.PendingDelete).ToList();
            var exKeys = new HashSet<string>(ex.Select(e => e.RecurrenceId));
            var skip = new HashSet<string>(master.ExDates ?? new List<string>());
            Func<DateTime, DateTimeOffset> utc = w => master.AllDay ? ToUtc(w, Zone) : ToUtc(w, z);
            if (!master.Repeats)
            {
                var s = utc(master.StartWall); var e = utc(master.EndWall);
                if (s < to && (e > from || s >= from)) r.Add(new CalOcc { Ev = master, Master = master, RecId = master.StartWall, Start = s, End = e });
                return r;
            }
            var toWall = ToWall(to, master.AllDay ? Zone : z).AddDays(1); var fromWall = ToWall(from, master.AllDay ? Zone : z).AddDays(-1) - dur;
            foreach (var w in Rrule.Starts(master.Rrule, master.StartWall, toWall, z))
            {
                if (w < fromWall) continue;
                var k = Wall(w); if (skip.Contains(k) || exKeys.Contains(k)) continue;
                var s = utc(w); var e = utc(w + dur);
                if (s < to && e > from) r.Add(new CalOcc { Ev = master, Master = master, RecId = w, Start = s, End = e });
            }
            foreach (var x in ex)
            {
                if (x.Cancelled && x.Status != null && master.Status != "CANCELLED") continue;   // a cancelled single meeting of the series
                var xz = ZoneOf(x); var s = x.AllDay ? ToUtc(x.StartWall, Zone) : ToUtc(x.StartWall, xz); var e = x.AllDay ? ToUtc(x.EndWall, Zone) : ToUtc(x.EndWall, xz);
                if (s < to && e > from) r.Add(new CalOcc { Ev = x, Master = master, RecId = ParseWall(x.RecurrenceId), Start = s, End = e });
            }
            return r.OrderBy(o => o.Start).ToList();
        }
        public static string Describe(CalEvent e) { return Rrule.Describe(e.Rrule, e.StartWall); }
    }

    // ---------------- RFC 5545 RRULE: DAILY / WEEKLY / MONTHLY / YEARLY, INTERVAL, COUNT, UNTIL, BYDAY (with ordinals), BYMONTHDAY, BYMONTH, BYSETPOS
    public static class Rrule
    {
        public class Parts { public string Freq; public int Interval = 1; public int? Count; public DateTime? Until; public List<Tuple<int, DayOfWeek>> ByDay = new List<Tuple<int, DayOfWeek>>(); public List<int> ByMonthDay = new List<int>(), ByMonth = new List<int>(), BySetPos = new List<int>(); }
        static readonly string[] Days = { "SU", "MO", "TU", "WE", "TH", "FR", "SA" };
        public static string Day(DayOfWeek d) { return Days[(int)d]; }
        public static Parts Parse(string rule, TimeZoneInfo z)
        {
            var p = new Parts();
            foreach (var kv in (rule ?? "").Replace("RRULE:", "").Split(';'))
            {
                var i = kv.IndexOf('='); if (i <= 0) continue; var k = kv.Substring(0, i).Trim().ToUpperInvariant(); var v = kv.Substring(i + 1).Trim();
                int n;
                if (k == "FREQ") p.Freq = v.ToUpperInvariant();
                else if (k == "INTERVAL" && int.TryParse(v, out n) && n > 0) p.Interval = n;
                else if (k == "COUNT" && int.TryParse(v, out n)) p.Count = n;
                else if (k == "UNTIL")
                {
                    DateTime d; var u = v.TrimEnd('Z', 'z');
                    if (DateTime.TryParseExact(u, new[] { "yyyyMMdd'T'HHmmss", "yyyyMMdd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                        p.Until = v.EndsWith("Z", StringComparison.OrdinalIgnoreCase) && z != null ? Cal.ToWall(new DateTimeOffset(d, TimeSpan.Zero), z) : u.Length == 8 ? d.AddDays(1).AddSeconds(-1) : d;
                }
                else if (k == "BYDAY") foreach (var x in v.Split(',')) { var m = Regex.Match(x.Trim().ToUpperInvariant(), @"^([+-]?\d{1,2})?(SU|MO|TU|WE|TH|FR|SA)$"); if (m.Success) p.ByDay.Add(Tuple.Create(m.Groups[1].Success && m.Groups[1].Value.Length > 0 ? int.Parse(m.Groups[1].Value) : 0, (DayOfWeek)Array.IndexOf(Days, m.Groups[2].Value))); }
                else if (k == "BYMONTHDAY") foreach (var x in v.Split(',')) { if (int.TryParse(x, out n) && n != 0) p.ByMonthDay.Add(n); }
                else if (k == "BYMONTH") foreach (var x in v.Split(',')) { if (int.TryParse(x, out n) && n >= 1 && n <= 12) p.ByMonth.Add(n); }
                else if (k == "BYSETPOS") foreach (var x in v.Split(',')) { if (int.TryParse(x, out n) && n != 0) p.BySetPos.Add(n); }
            }
            return p;
        }
        // the wall-clock starts of a series, in order, up to "until" (wall time)
        public static IEnumerable<DateTime> Starts(string rule, DateTime start, DateTime until, TimeZoneInfo z)
        {
            var p = Parse(rule, z); int made = 0; var tod = start.TimeOfDay;
            if (p.Freq == null) { yield return start; yield break; }
            var limit = p.Until.HasValue && p.Until.Value < until ? p.Until.Value : until;
            yield return start; made++;
            if (p.Count.HasValue && made >= p.Count.Value) yield break;
            for (int period = 0; period < 20000; period++)
            {
                var c = Candidates(p, start, period).Where(d => d > start).OrderBy(d => d).ToList();
                if (c.Count == 0) { if (PeriodStart(p, start, period) > limit) yield break; continue; }
                foreach (var d0 in c)
                {
                    var d = d0.Date + tod;
                    if (d > limit) yield break;
                    if (p.Until.HasValue && d > p.Until.Value) yield break;
                    yield return d; made++;
                    if (p.Count.HasValue && made >= p.Count.Value) yield break;
                }
            }
        }
        static DateTime PeriodStart(Parts p, DateTime s, int i)
        {
            switch (p.Freq) { case "DAILY": return s.Date.AddDays(i * p.Interval); case "WEEKLY": return WeekStart(s).AddDays(7 * i * p.Interval); case "MONTHLY": return new DateTime(s.Year, s.Month, 1).AddMonths(i * p.Interval); default: return new DateTime(s.Year, 1, 1).AddYears(i * p.Interval); }
        }
        static DateTime WeekStart(DateTime d) { int back = ((int)d.DayOfWeek + 6) % 7; return d.Date.AddDays(-back); }   // weeks start on Monday (WKST=MO)
        static IEnumerable<DateTime> Candidates(Parts p, DateTime s, int i)
        {
            var ps = PeriodStart(p, s, i); var l = new List<DateTime>();
            if (p.Freq == "DAILY") { if ((p.ByDay.Count == 0 || p.ByDay.Any(b => b.Item2 == ps.DayOfWeek)) && (p.ByMonth.Count == 0 || p.ByMonth.Contains(ps.Month)) && (p.ByMonthDay.Count == 0 || MonthDayHit(p, ps))) l.Add(ps); return l; }
            if (p.Freq == "WEEKLY")
            {
                var days = p.ByDay.Count > 0 ? p.ByDay.Select(b => b.Item2).ToList() : new List<DayOfWeek> { s.DayOfWeek };
                for (int d = 0; d < 7; d++) { var x = ps.AddDays(d); if (days.Contains(x.DayOfWeek) && (p.ByMonth.Count == 0 || p.ByMonth.Contains(x.Month))) l.Add(x); }
                return SetPos(p, l);
            }
            if (p.Freq == "MONTHLY") { if (p.ByMonth.Count == 0 || p.ByMonth.Contains(ps.Month)) l.AddRange(InMonth(p, ps.Year, ps.Month, s)); return SetPos(p, l); }
            if (p.Freq == "YEARLY")
            {
                var months = p.ByMonth.Count > 0 ? p.ByMonth : new List<int> { s.Month };
                if (p.ByMonth.Count == 0 && p.ByDay.Count > 0 && p.ByMonthDay.Count == 0 && p.ByDay.Any(b => b.Item1 != 0)) { /* nth weekday of the year: rare, treated as in DTSTART's month */ }
                foreach (var m in months) l.AddRange(InMonth(p, ps.Year, m, s));
                return SetPos(p, l);
            }
            return l;
        }
        static bool MonthDayHit(Parts p, DateTime d) { int dim = DateTime.DaysInMonth(d.Year, d.Month); return p.ByMonthDay.Any(n => n > 0 ? n == d.Day : dim + 1 + n == d.Day); }
        static List<DateTime> InMonth(Parts p, int y, int m, DateTime s)
        {
            var l = new List<DateTime>(); int dim = DateTime.DaysInMonth(y, m);
            if (p.ByMonthDay.Count > 0) { foreach (var n in p.ByMonthDay) { int day = n > 0 ? n : dim + 1 + n; if (day >= 1 && day <= dim) { var d = new DateTime(y, m, day); if (p.ByDay.Count == 0 || p.ByDay.Any(b => b.Item2 == d.DayOfWeek)) l.Add(d); } } return l; }
            if (p.ByDay.Count > 0)
            {
                foreach (var b in p.ByDay)
                {
                    var all = Enumerable.Range(1, dim).Select(d => new DateTime(y, m, d)).Where(d => d.DayOfWeek == b.Item2).ToList();
                    if (b.Item1 == 0) l.AddRange(all); else { int idx = b.Item1 > 0 ? b.Item1 - 1 : all.Count + b.Item1; if (idx >= 0 && idx < all.Count) l.Add(all[idx]); }
                }
                return l;
            }
            if (s.Day <= dim) l.Add(new DateTime(y, m, s.Day));   // the 31st: months without one are skipped (RFC 5545)
            return l;
        }
        static List<DateTime> SetPos(Parts p, List<DateTime> l)
        {
            if (p.BySetPos.Count == 0) return l;
            var o = l.Distinct().OrderBy(d => d).ToList(); var r = new List<DateTime>();
            foreach (var n in p.BySetPos) { int i = n > 0 ? n - 1 : o.Count + n; if (i >= 0 && i < o.Count) r.Add(o[i]); }
            return r;
        }
        static string Nth(int n) { return n == -1 ? "last" : n == 1 ? "1st" : n == 2 ? "2nd" : n == 3 ? "3rd" : n + "th"; }
        // plain words for the editor and the event card
        public static string Describe(string rule, DateTime start)
        {
            if (string.IsNullOrEmpty(rule)) return "Doesn't repeat";
            var p = Parse(rule, null); var ci = CultureInfo.InvariantCulture; string s;
            string every = p.Interval > 1 ? "Every " + p.Interval + " " : "Every ";
            switch (p.Freq)
            {
                case "DAILY": s = p.Interval > 1 ? every + "days" : "Every day"; if (p.ByDay.Count == 5 && !p.ByDay.Any(b => b.Item2 == DayOfWeek.Saturday || b.Item2 == DayOfWeek.Sunday)) s = "Every weekday"; break;
                case "WEEKLY":
                    var days = p.ByDay.Count > 0 ? p.ByDay.Select(b => b.Item2).ToList() : new List<DayOfWeek> { start.DayOfWeek };
                    if (days.Count == 5 && !days.Contains(DayOfWeek.Saturday) && !days.Contains(DayOfWeek.Sunday) && p.Interval == 1) { s = "Every weekday"; break; }
                    s = (p.Interval > 1 ? every + "weeks" : "Every week") + " on " + string.Join(", ", days.OrderBy(d => ((int)d + 6) % 7).Select(d => CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedDayName(d))); break;
                case "MONTHLY":
                    var m = p.Interval > 1 ? every + "months" : "Every month";
                    if (p.ByDay.Count == 1 && p.ByDay[0].Item1 != 0) s = m + " on the " + Nth(p.ByDay[0].Item1) + " " + ci.DateTimeFormat.GetDayName(p.ByDay[0].Item2);
                    else if (p.ByDay.Count > 0 && p.BySetPos.Count == 1) s = m + " on the " + Nth(p.BySetPos[0]) + " " + (p.ByDay.Count == 5 ? "weekday" : string.Join("/", p.ByDay.Select(b => ci.DateTimeFormat.GetAbbreviatedDayName(b.Item2))));
                    else s = m + " on day " + (p.ByMonthDay.Count > 0 ? string.Join(", ", p.ByMonthDay.Select(x => x == -1 ? "last" : x.ToString())) : start.Day.ToString());
                    break;
                case "YEARLY": s = (p.Interval > 1 ? every + "years" : "Every year") + " on " + start.ToString("d MMMM", ci); break;
                default: s = "Repeats"; break;
            }
            if (p.Count.HasValue) s += ", " + p.Count.Value + " times";
            else if (p.Until.HasValue) s += ", until " + p.Until.Value.ToString("d MMM yyyy", ci);
            return s;
        }
        public static string Build(string freq, int interval, IEnumerable<DayOfWeek> days, string monthMode, DateTime start, int? count, DateTime? until)
        {
            if (string.IsNullOrEmpty(freq)) return null;
            var sb = new StringBuilder("FREQ=" + freq);
            if (interval > 1) sb.Append(";INTERVAL=" + interval);
            if (freq == "WEEKLY" && days != null && days.Any()) sb.Append(";BYDAY=" + string.Join(",", days.Distinct().OrderBy(d => ((int)d + 6) % 7).Select(Day)));
            if (freq == "MONTHLY" && monthMode == "weekday") { int nth = (start.Day - 1) / 7 + 1; if (start.AddDays(7).Month != start.Month && nth >= 4) nth = -1; sb.Append(";BYDAY=" + nth + Day(start.DayOfWeek)); }
            if (count.HasValue) sb.Append(";COUNT=" + count.Value);
            else if (until.HasValue) sb.Append(";UNTIL=" + until.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "T235959");
            return sb.ToString();
        }
    }

    // ---------------- .ics in and out (RFC 5545)
    public static class CalIcs
    {
        static string Esc(string s) { return (s ?? "").Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r\n", "\n").Replace("\n", "\\n"); }
        static string Utc(DateTimeOffset t) { return t.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture); }
        static string W(DateTime d) { return d.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture); }
        static string D(DateTime d) { return d.ToString("yyyyMMdd", CultureInfo.InvariantCulture); }
        static string When(string name, CalEvent e, DateTime wall)
        {
            if (e.AllDay) return name + ";VALUE=DATE:" + D(wall);
            if (e.TzId == "UTC") return name + ":" + W(wall) + "Z";
            return name + ";TZID=" + Cal.IanaOf(e) + ":" + W(wall);
        }
        // the whole calendar object: one series (+ its exceptions), with the time zone it uses
        public static string ToIcs(CalEvent master, IEnumerable<CalEvent> exceptions, string method = null)
        {
            var sb = new StringBuilder(); Action<string> L = s => sb.Append(Invites.Fold(s)).Append("\r\n");
            L("BEGIN:VCALENDAR"); L("VERSION:2.0"); L("PRODID:-//Hallow//Hallow Email " + Program.Version + "//EN"); L("CALSCALE:GREGORIAN"); if (method != null) L("METHOD:" + method);
            var all = new[] { master }.Concat(exceptions ?? new CalEvent[0]).ToList();
            var done = new HashSet<string>();
            foreach (var e in all.Where(e => !e.AllDay && e.TzId != "UTC"))
            {
                var name = Cal.IanaOf(e); if (!done.Add(name)) continue;
                var z = e.TzId == null ? Cal.Zone : Invites.Zone(e.TzId); if (z != null) foreach (var l in Vtimezone(z, name)) L(l);
            }
            foreach (var e in all) Vevent(e, master, L);
            L("END:VCALENDAR");
            return sb.ToString();
        }
        static void Vevent(CalEvent e0, CalEvent master, Action<string> L)
        {
            var e = e0; if (e.TzId == null && !e.AllDay) { e = e0.Copy(); e.TzId = Cal.Iana(Cal.Zone); }
            L("BEGIN:VEVENT");
            L("UID:" + (master.Uid ?? e.Uid));
            L("DTSTAMP:" + Utc(DateTimeOffset.UtcNow));
            if (e.RecurrenceId != null) { var m = master.TzId == null && !master.AllDay ? new CalEvent { TzId = Cal.Iana(Cal.Zone) } : master; L(When("RECURRENCE-ID", new CalEvent { AllDay = master.AllDay, TzId = m.TzId }, Cal.ParseWall(e.RecurrenceId))); }
            L(When("DTSTART", e, e.StartWall)); L(When("DTEND", e, e.EndWall));
            if (e.RecurrenceId == null && e.Repeats)
            {
                L("RRULE:" + e.Rrule.Replace("RRULE:", ""));
                if (e.ExDates.Count > 0) L(e.AllDay ? "EXDATE;VALUE=DATE:" + string.Join(",", e.ExDates.Select(x => D(Cal.ParseWall(x)))) : e.TzId == "UTC" ? "EXDATE:" + string.Join(",", e.ExDates.Select(x => W(Cal.ParseWall(x)) + "Z")) : "EXDATE;TZID=" + Cal.IanaOf(e) + ":" + string.Join(",", e.ExDates.Select(x => W(Cal.ParseWall(x)))));
            }
            L("SUMMARY:" + Esc(e.Summary));
            if (!string.IsNullOrEmpty(e.Location)) L("LOCATION:" + Esc(e.Location));
            if (!string.IsNullOrEmpty(e.Description)) L("DESCRIPTION:" + Esc(e.Description));
            if (!string.IsNullOrEmpty(e.Status)) L("STATUS:" + e.Status);
            L("SEQUENCE:" + e.Sequence);
            if (!string.IsNullOrEmpty(e.Organizer)) L("ORGANIZER" + (string.IsNullOrWhiteSpace(e.OrganizerName) ? "" : ";CN=\"" + e.OrganizerName.Replace("\"", "") + "\"") + ":mailto:" + e.Organizer);
            foreach (var a in e.Attendees) L("ATTENDEE" + (string.IsNullOrWhiteSpace(a.Name) ? "" : ";CN=\"" + a.Name.Replace("\"", "") + "\"") + (a.Room ? ";CUTYPE=ROOM" : "") + (a.Optional ? ";ROLE=OPT-PARTICIPANT" : e.Invite ? ";ROLE=REQ-PARTICIPANT" : "") + ";PARTSTAT=" + (a.Status ?? "NEEDS-ACTION") + (e.Invite && (a.Status ?? "NEEDS-ACTION") == "NEEDS-ACTION" ? ";RSVP=TRUE" : "") + ":mailto:" + a.Email);   // 1.8: ROLE / CUTYPE / RSVP for meetings you send
            foreach (var r in e.Reminders) { L("BEGIN:VALARM"); L("ACTION:DISPLAY"); L("DESCRIPTION:" + Esc(e.Summary)); L("TRIGGER:" + (r == 0 ? "PT0S" : "-PT" + r + "M")); L("END:VALARM"); }
            if (!string.IsNullOrEmpty(e.MyStatus)) L("X-HALLOW-MYSTATUS:" + e.MyStatus);
            L("END:VEVENT");
        }
        // a VTIMEZONE from Windows' rules for the zone (the rule in force this year)
        public static IEnumerable<string> Vtimezone(TimeZoneInfo z, string tzid)
        {
            var l = new List<string> { "BEGIN:VTIMEZONE", "TZID:" + tzid };
            Func<TimeSpan, string> off = t => (t < TimeSpan.Zero ? "-" : "+") + Math.Abs(t.Hours).ToString("00") + Math.Abs(t.Minutes).ToString("00");
            var year = DateTime.Now.Year; var rule = z.GetAdjustmentRules().FirstOrDefault(r => r.DateStart.Year <= year && r.DateEnd.Year >= year && r.DaylightDelta != TimeSpan.Zero);
            var std = z.BaseUtcOffset;
            if (rule == null || rule.DaylightTransitionStart.IsFixedDateRule || rule.DaylightTransitionEnd.IsFixedDateRule)
            {
                var o = z.GetUtcOffset(DateTime.Now);
                l.AddRange(new[] { "BEGIN:STANDARD", "DTSTART:19700101T000000", "TZOFFSETFROM:" + off(o), "TZOFFSETTO:" + off(o), "END:STANDARD" });
            }
            else
            {
                var dst = std + rule.DaylightDelta;
                Func<TimeZoneInfo.TransitionTime, string> rr = t => "RRULE:FREQ=YEARLY;BYMONTH=" + t.Month + ";BYDAY=" + (t.Week == 5 ? "-1" : t.Week.ToString()) + Rrule.Day(t.DayOfWeek);
                Func<TimeZoneInfo.TransitionTime, string> st = t => { var d = new DateTime(1970, t.Month, 1); var all = Enumerable.Range(0, DateTime.DaysInMonth(1970, t.Month)).Select(i => d.AddDays(i)).Where(x => x.DayOfWeek == t.DayOfWeek).ToList(); var day = t.Week == 5 ? all.Last() : all[Math.Min(t.Week, all.Count) - 1]; return "DTSTART:" + W(day + t.TimeOfDay.TimeOfDay); };
                l.AddRange(new[] { "BEGIN:DAYLIGHT", st(rule.DaylightTransitionStart), rr(rule.DaylightTransitionStart), "TZOFFSETFROM:" + off(std), "TZOFFSETTO:" + off(dst), "END:DAYLIGHT" });
                l.AddRange(new[] { "BEGIN:STANDARD", st(rule.DaylightTransitionEnd), rr(rule.DaylightTransitionEnd), "TZOFFSETFROM:" + off(dst), "TZOFFSETTO:" + off(std), "END:STANDARD" });
            }
            l.Add("END:VTIMEZONE");
            return l;
        }

        // ---- reading: every VEVENT, grouped into series by UID (the master first)
        public static List<CalItem> Parse(string text)
        {
            var items = new List<CalItem>();
            var root = Invites.ParseIcs(text); var cal = root.Kids.FirstOrDefault(k => k.Name == "VCALENDAR"); if (cal == null) return items;
            var method = (cal.Val("METHOD") ?? "").Trim().ToUpperInvariant();
            foreach (var v in cal.Kids.Where(k => k.Name == "VEVENT"))
            {
                var e = Event(v, root); if (e == null) continue;
                var it = items.FirstOrDefault(i => i.Events[0].Uid == e.Uid);
                if (it == null) { it = new CalItem(); items.Add(it); }
                if (e.RecurrenceId == null) it.Events.Insert(0, e); else it.Events.Add(e);
            }
            foreach (var it in items) { var m = it.Master; if (method == "CANCEL" && m != null && m.RecurrenceId == null) m.Status = "CANCELLED"; }
            return items;
        }
        static CalEvent Event(IcsComp v, IcsComp root)
        {
            var e = new CalEvent { Id = Cal.NewId(), Uid = (v.Val("UID") ?? "").Trim(), Summary = Invites.Unescape(v.Val("SUMMARY")) ?? "", Location = Invites.Unescape(v.Val("LOCATION")), Description = Invites.Unescape(v.Val("DESCRIPTION")),
                Status = (v.Val("STATUS") ?? "").Trim().ToUpperInvariant(), Rrule = v.Val("RRULE") };
            if (e.Status == "") e.Status = null; if (e.Uid == "") e.Uid = Cal.NewUid();
            int seq; if (int.TryParse(v.Val("SEQUENCE"), out seq)) e.Sequence = seq;
            var ds = v.Get("DTSTART"); if (ds == null) return null;
            DateTime sw; string tz; bool allDay; if (!When(ds, root, out sw, out tz, out allDay)) return null;
            e.AllDay = allDay; e.TzId = tz; e.StartWall = sw;
            var de = v.Get("DTEND"); DateTime ew; string tz2; bool ad2;
            if (de != null && When(de, root, out ew, out tz2, out ad2)) e.EndWall = tz2 == tz || allDay ? ew : Cal.ToWall(Cal.ToUtc(ew, Zone(tz2)), Zone(tz));
            else { var du = Invites.Duration(v.Val("DURATION")); e.EndWall = sw + (du ?? (allDay ? TimeSpan.FromDays(1) : TimeSpan.Zero)); }
            var rid = v.Get("RECURRENCE-ID");
            if (rid != null) { DateTime rw; string rtz; bool rad; if (When(rid, root, out rw, out rtz, out rad)) e.RecurrenceId = Cal.Wall(rtz == tz || rad ? rw : Cal.ToWall(Cal.ToUtc(rw, Zone(rtz)), Zone(tz))); }
            foreach (var x in v.Props.Where(p => p.Name == "EXDATE"))
                foreach (var val in x.Value.Split(','))
                {
                    var one = new IcsProp { Name = "EXDATE", Value = val, Raw = x.Raw }; foreach (var kv in x.Params) one.Params[kv.Key] = kv.Value;
                    DateTime xw; string xtz; bool xad; if (When(one, root, out xw, out xtz, out xad)) e.ExDates.Add(Cal.Wall(xad || allDay ? xw.Date + sw.TimeOfDay : xtz == tz ? xw : Cal.ToWall(Cal.ToUtc(xw, Zone(xtz)), Zone(tz))));
                }
            var org = v.Get("ORGANIZER"); if (org != null) { e.Organizer = Mail(org.Value); e.OrganizerName = org.Param("CN"); }
            foreach (var a in v.Props.Where(p => p.Name == "ATTENDEE")) { var m = Mail(a.Value); if (m != null) e.Attendees.Add(new CalPerson { Email = m, Name = a.Param("CN"), Status = (a.Param("PARTSTAT") ?? "NEEDS-ACTION").ToUpperInvariant(), Optional = string.Equals(a.Param("ROLE"), "OPT-PARTICIPANT", StringComparison.OrdinalIgnoreCase), Room = string.Equals(a.Param("CUTYPE"), "ROOM", StringComparison.OrdinalIgnoreCase) }); }
            e.MyStatus = v.Val("X-HALLOW-MYSTATUS");
            foreach (var al in v.Kids.Where(k => k.Name == "VALARM"))
            {
                var t = (al.Val("TRIGGER") ?? "").Trim(); var neg = t.StartsWith("-"); var du = Invites.Duration(t.TrimStart('-', '+'));
                if (du.HasValue && (neg || du.Value == TimeSpan.Zero)) { var mins = (int)du.Value.TotalMinutes; if (!e.Reminders.Contains(mins)) e.Reminders.Add(mins); }
            }
            return e;
        }
        static string Mail(string v) { if (v == null) return null; var s = v.Trim(); if (s.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(7); return s.Contains("@") ? s.Trim().ToLowerInvariant() : null; }
        static TimeZoneInfo Zone(string tz) { return tz == null ? Cal.Zone : tz == "UTC" ? TimeZoneInfo.Utc : Invites.Zone(tz) ?? Cal.Zone; }
        // a DATE / DATE-TIME property -> wall time + the zone it's in (UTC for Z; a zone only the file knows becomes UTC)
        static bool When(IcsProp p, IcsComp root, out DateTime wall, out string tz, out bool allDay)
        {
            wall = DateTime.MinValue; tz = null; allDay = false; var v = (p.Value ?? "").Trim();
            if (string.Equals(p.Param("VALUE"), "DATE", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(v, @"^\d{8}$"))
            { allDay = true; return DateTime.TryParseExact(v.Substring(0, Math.Min(8, v.Length)), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out wall); }
            bool utc = v.EndsWith("Z", StringComparison.OrdinalIgnoreCase); if (utc) v = v.Substring(0, v.Length - 1);
            if (!DateTime.TryParseExact(v, new[] { "yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out wall)) return false;
            if (utc) { tz = "UTC"; return true; }
            var id = p.Param("TZID");
            if (id == null) return true;   // floating: your own zone
            if (Invites.Zone(id) != null) { tz = id.Trim().Trim('"'); return true; }
            var vtz = root.All("VTIMEZONE").FirstOrDefault(z => string.Equals((z.Val("TZID") ?? "").Trim(), id, StringComparison.OrdinalIgnoreCase));
            var off = vtz == null ? null : Invites.VtzOffset(vtz, wall);
            if (off.HasValue) { wall = new DateTimeOffset(wall, off.Value).UtcDateTime; tz = "UTC"; }
            return true;
        }

        // ---- Export / Import
        public static string Export(CalStore s, IEnumerable<string> calendarIds)
        {
            var ids = new HashSet<string>(calendarIds); var sb = new StringBuilder(); List<CalEvent> all; lock (s.Lock) all = s.Data.Events.Where(e => ids.Contains(e.CalendarId) && !e.PendingDelete).ToList();
            sb.Append("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Hallow//Hallow Email " + Program.Version + "//EN\r\nCALSCALE:GREGORIAN\r\n");
            foreach (var m in all.Where(e => e.MasterId == null))
            {
                var one = ToIcs(m, all.Where(x => x.MasterId == m.Id));
                var lines = one.Split(new[] { "\r\n" }, StringSplitOptions.None);
                foreach (var l in lines.Skip(1)) { if (l == "END:VCALENDAR" || l.StartsWith("VERSION:") || l.StartsWith("PRODID:") || l.StartsWith("CALSCALE:") || l.Length == 0) continue; sb.Append(l).Append("\r\n"); }
            }
            sb.Append("END:VCALENDAR\r\n");
            return sb.ToString();
        }
        public static int Import(CalStore s, string text, string calendarId)
        {
            int n = 0;
            foreach (var it in Parse(text)) { if (it.Master == null) continue; s.Upsert(calendarId, it, true); n++; }
            s.Save(); s.Fire();
            return n;
        }
    }

    // ---------------- the store: calendar.bin (encrypted like the mail cache)
    public class CalStore
    {
        public readonly object Lock = new object(); public CalData Data; readonly string path;
        public event Action Changed; public event Action Edited;   // Edited: something to send to a server
        public CalStore(string path)
        {
            this.path = path;
            try { var b = path == null ? null : Vault.ReadFile(path); Data = b == null ? null : Json.Read<CalData>(b); } catch { Data = null; }
            if (Data == null) Data = new CalData(); Data.Fix();
        }
        public void Save() { if (path == null || MailSettings.Frozen) return; byte[] b; lock (Lock) b = Json.Bytes(Data); try { Vault.WriteFile(path, b); } catch { } }
        public void Fire() { var c = Changed; if (c != null) c(); }
        void Touch(CalEvent e) { var cal = Calendar(e.CalendarId); e.Updated = DateTime.UtcNow.ToString("s"); if (cal != null && !cal.Local) { var m = e.MasterId == null ? e : Get(e.MasterId) ?? e; m.Dirty = true; e.Dirty = true; } }
        public void Done() { Save(); Fire(); var ed = Edited; if (ed != null) ed(); }

        public CalCalendar Calendar(string id) { lock (Lock) return Data.Calendars.FirstOrDefault(c => c.Id == id); }
        public List<CalCalendar> Calendars() { lock (Lock) return Data.Calendars.ToList(); }
        public CalEvent Get(string id) { lock (Lock) return Data.Events.FirstOrDefault(e => e.Id == id); }
        public List<CalEvent> ExceptionsOf(CalEvent m) { lock (Lock) return Data.Events.Where(e => e.MasterId == m.Id).ToList(); }
        public CalEvent ByUid(string uid, string calendarId = null) { lock (Lock) return Data.Events.FirstOrDefault(e => e.Uid == uid && e.MasterId == null && (calendarId == null || e.CalendarId == calendarId) && !e.PendingDelete); }
        public CalCalendar DefaultFor(string account)
        {
            lock (Lock) return Data.Calendars.FirstOrDefault(c => account != null && c.Account == account && !c.ReadOnly) ?? Data.Calendars.First(c => c.Id == "local");
        }

        // every appearance in a window, on the calendars you show
        public List<CalOcc> Between(DateTimeOffset from, DateTimeOffset to, bool includeHidden = false)
        {
            List<CalEvent> all; HashSet<string> shown;
            lock (Lock) { all = Data.Events.Where(e => !e.PendingDelete).ToList(); shown = new HashSet<string>(Data.Calendars.Where(c => includeHidden || !c.Hidden).Select(c => c.Id)); }
            var r = new List<CalOcc>();
            foreach (var m in all.Where(e => e.MasterId == null && shown.Contains(e.CalendarId)))
                r.AddRange(Cal.Expand(m, all.Where(x => x.MasterId == m.Id), from, to));
            return r.OrderBy(o => o.Start).ThenBy(o => o.Ev.Summary).ToList();
        }
        public List<CalOcc> Day(DateTime localDay) { return Between(Cal.ToUtc(localDay.Date, Cal.Zone), Cal.ToUtc(localDay.Date.AddDays(1), Cal.Zone)); }

        // ---- edits
        public CalEvent Add(CalEvent e)
        {
            if (e.Id == null) e.Id = Cal.NewId(); if (e.Uid == null) e.Uid = Cal.NewUid(); if (e.CalendarId == null) e.CalendarId = "local";
            e.Created = DateTime.UtcNow.ToString("s"); if (e.Status == null) e.Status = "CONFIRMED";
            lock (Lock) Data.Events.Add(e); Touch(e); Done(); return e;
        }
        public void Update(CalEvent e, bool bumpSequence = true)
        {
            lock (Lock) { if (bumpSequence && (e.Organizer == null || e.Attendees.Count == 0)) e.Sequence++; Touch(e); }
            Done();
        }
        public void Delete(CalEvent e)
        {
            var cal = Calendar(e.CalendarId);
            lock (Lock)
            {
                var m = e.MasterId == null ? e : null;
                if (m == null) { var master = Get(e.MasterId); if (master != null && e.RecurrenceId != null && !master.ExDates.Contains(e.RecurrenceId)) master.ExDates.Add(e.RecurrenceId); Data.Events.Remove(e); if (master != null) Touch(master); }
                else
                {
                    var kids = Data.Events.Where(x => x.MasterId == m.Id).ToList();
                    if (cal == null || cal.Local || m.RemoteId == null) { Data.Events.Remove(m); foreach (var k in kids) Data.Events.Remove(k); }
                    else { m.PendingDelete = true; m.Dirty = true; foreach (var k in kids) Data.Events.Remove(k); }
                }
            }
            Done();
        }
        // "Just this one": a changed copy for that day (or the day left out); "All events": the series itself
        public CalEvent EditOne(CalOcc o, Action<CalEvent> change)
        {
            CalEvent x;
            lock (Lock)
            {
                x = o.Ev.IsException ? o.Ev : Data.Events.FirstOrDefault(e => e.MasterId == o.Master.Id && e.RecurrenceId == Cal.Wall(o.RecId));
                if (x == null)
                {
                    x = o.Master.Copy(); x.Id = Cal.NewId(); x.MasterId = o.Master.Id; x.RecurrenceId = Cal.Wall(o.RecId); x.Rrule = null; x.ExDates = new List<string>(); x.RemoteId = null; x.ETag = null;
                    var w = o.RecId; x.StartWall = w; x.EndWall = w + o.Master.Duration;
                    Data.Events.Add(x);
                }
                change(x); Touch(x);
            }
            Done(); return x;
        }
        public void EditAll(CalOcc o, Action<CalEvent> change) { lock (Lock) { change(o.Master); if (o.Master.Organizer == null || o.Master.Attendees.Count == 0) o.Master.Sequence++; Touch(o.Master); } Done(); }
        public void DeleteOne(CalOcc o)
        {
            if (!o.Master.Repeats) { Delete(o.Master); return; }
            lock (Lock)
            {
                var k = Cal.Wall(o.RecId); if (!o.Master.ExDates.Contains(k)) o.Master.ExDates.Add(k);
                Data.Events.RemoveAll(e => e.MasterId == o.Master.Id && e.RecurrenceId == k); Touch(o.Master);
            }
            Done();
        }
        // drag in the views: move by whole minutes / days in your own zone; the event keeps its own zone
        public static void Shift(CalEvent e, TimeSpan startBy, TimeSpan endBy)
        {
            if (e.AllDay) { var s = e.StartWall.AddDays(Math.Round(startBy.TotalDays)); var en = e.EndWall.AddDays(Math.Round(endBy.TotalDays)); if (en <= s) en = s.AddDays(1); e.StartWall = s; e.EndWall = en; return; }
            var z = Cal.ZoneOf(e); var su = Cal.ToUtc(e.StartWall, z); var eu = Cal.ToUtc(e.EndWall, z);
            // shift in your own zone's clock (so "move to 10:00 tomorrow" lands at 10:00 here even across a DST change)
            var ls = Cal.ToWall(su, Cal.Zone) + startBy; var le = Cal.ToWall(eu, Cal.Zone) + endBy; if (le <= ls) le = ls.AddMinutes(15);
            e.StartWall = Cal.ToWall(Cal.ToUtc(ls, Cal.Zone), z); e.EndWall = Cal.ToWall(Cal.ToUtc(le, Cal.Zone), z);
        }

        // ---- from a server or an .ics: add or replace a series (fromSync: not an edit to send back)
        public CalEvent Upsert(string calendarId, CalItem it, bool asEdit)
        {
            var m0 = it.Master; if (m0 == null) return null;
            lock (Lock)
            {
                var cur = Data.Events.FirstOrDefault(e => e.MasterId == null && e.CalendarId == calendarId && ((it.RemoteId != null && e.RemoteId == it.RemoteId) || e.Uid == m0.Uid));
                var m = m0.Copy(); m.CalendarId = calendarId; m.MasterId = null; m.RemoteId = it.RemoteId ?? (cur == null ? null : cur.RemoteId); m.ETag = it.ETag ?? (cur == null ? null : cur.ETag);
                if (cur != null)
                {
                    m.Id = cur.Id; if (m.MyStatus == null) m.MyStatus = cur.MyStatus; if (m.Reminders.Count == 0 && it.ETag == null) m.Reminders = cur.Reminders;
                    Data.Events.RemoveAll(e => e.MasterId == cur.Id);
                }
                else if (m.Id == null) m.Id = Cal.NewId();
                m.Dirty = false; m.PendingDelete = false; m.Conflict = false; m.Theirs = null;
                if (cur != null) { cur.Become(m); m = cur; } else Data.Events.Add(m);
                foreach (var x0 in it.Events.Where(e => e != m0 && e.RecurrenceId != null)) { var x = x0.Copy(); x.Id = Cal.NewId(); x.MasterId = m.Id; x.CalendarId = calendarId; x.Dirty = false; Data.Events.Add(x); }
                if (asEdit) Touch(m);
                return m;
            }
        }
    }

    // ---------------- reminders (toasts) and the "starts in 10 min" heads-up
    public static class CalReminders
    {
        public class Due { public CalOcc Occ; public int Minutes; public bool Late; public string Key; }
        public const int HeadsUpMinutes = 10;
        // reminders whose time came in (from, to]; at start "from" is when Hallow Email last looked, so anything missed while it was
        // closed still shows (unless the event has already ended)
        public static List<Due> Check(CalStore s, DateTime fromLocal, DateTime toLocal)
        {
            var r = new List<Due>(); var z = Cal.Zone;
            var from = Cal.ToUtc(fromLocal, z); var to = Cal.ToUtc(toLocal, z);
            if (to - from > TimeSpan.FromDays(2)) from = to - TimeSpan.FromDays(2);
            HashSet<string> done; lock (s.Lock) done = new HashSet<string>(s.Data.RemindersDone);
            foreach (var o in s.Between(from - TimeSpan.FromHours(1), to + TimeSpan.FromDays(8)))
            {
                if (o.Ev.Cancelled || string.Equals(o.Ev.MyStatus, "DECLINED", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var m in o.Ev.Reminders.Distinct())
                {
                    var at = (o.AllDay ? Cal.ToUtc(o.Ev.StartWall, z) : o.Start) - TimeSpan.FromMinutes(m);
                    var key = o.Key + "|" + m;
                    if (at > from && at <= to && !done.Contains(key) && o.End > to) r.Add(new Due { Occ = o, Minutes = m, Late = to - at > TimeSpan.FromMinutes(2), Key = key });
                }
            }
            return r.GroupBy(d => d.Occ.Key).Select(g => g.OrderBy(d => d.Minutes).First()).ToList();
        }
        public static void MarkDone(CalStore s, IEnumerable<Due> l, DateTime nowLocal)
        {
            lock (s.Lock)
            {
                foreach (var d in l) if (!s.Data.RemindersDone.Contains(d.Key)) s.Data.RemindersDone.Add(d.Key);
                if (s.Data.RemindersDone.Count > 2000) s.Data.RemindersDone.RemoveRange(0, s.Data.RemindersDone.Count - 2000);
                s.Data.LastReminderCheck = Cal.Wall(nowLocal);
            }
            s.Save();
        }
        // the next meeting starting within 10 minutes (timed, not cancelled / declined)
        public static CalOcc HeadsUp(CalStore s, DateTime nowLocal)
        {
            var now = Cal.ToUtc(nowLocal, Cal.Zone);
            return s.Between(now, now + TimeSpan.FromMinutes(HeadsUpMinutes)).FirstOrDefault(o => !o.AllDay && !o.Ev.Cancelled && o.Start >= now && !string.Equals(o.Ev.MyStatus, "DECLINED", StringComparison.OrdinalIgnoreCase));
        }
        // Next up: the rest of today, then the next few events
        public static List<CalOcc> NextUp(CalStore s, DateTime nowLocal, int more = 3)
        {
            var now = Cal.ToUtc(nowLocal, Cal.Zone); var endOfDay = Cal.ToUtc(nowLocal.Date.AddDays(1), Cal.Zone);
            var all = s.Between(now - TimeSpan.FromHours(12), now + TimeSpan.FromDays(14)).Where(o => !o.Ev.Cancelled && (o.AllDay ? o.LocalEnd > nowLocal : o.End > now)).ToList();
            var today = all.Where(o => o.Start < endOfDay && (o.AllDay ? o.LocalStart.Date <= nowLocal.Date : true)).ToList();
            return today.Concat(all.Where(o => !today.Contains(o)).Take(more)).ToList();
        }
    }

    // ---------------- invites -> the calendar (1.3's Accept / Tentative / Decline, and the organiser's updates and cancellations)
    public static class CalInvites
    {
        public static Action<string> Noted;   // the app says it in the status line
        public static void Seen(string icsText) { try { var r = Incoming(Cal.Current, icsText); var n = Noted; if (r != null && n != null) n(r); } catch { } }
        public static CalEvent Answered(CalStore s, string icsText, string partstat, string account)
        {
            if (s == null || icsText == null) return null;
            var items = CalIcs.Parse(icsText); if (items.Count == 0 || items[0].Master == null) return null;
            var it = items[0]; var uid = it.Master.Uid;
            CalEvent cur; lock (s.Lock) cur = s.Data.Events.FirstOrDefault(e => e.Uid == uid && e.MasterId == null && !e.PendingDelete);
            if (partstat == "DECLINED") { if (cur != null) s.Delete(cur); return null; }
            if (cur != null) { cur.MyStatus = partstat; s.Update(cur, false); return cur; }
            var cal = s.DefaultFor(account);
            foreach (var e in it.Events) { e.MyStatus = partstat; if (e.Reminders.Count == 0) e.Reminders.Add(15); }
            it.RemoteId = null; it.ETag = null;
            var m = s.Upsert(cal.Id, it, true); s.Save(); s.Fire(); return m;
        }
        // mail with an invite arrived: if it's on the calendar, an update (same or newer SEQUENCE) or a cancellation changes it
        public static string Incoming(CalStore s, string icsText)
        {
            if (s == null || icsText == null) return null;
            var method = Regex.Match(icsText, @"(?m)^METHOD:\s*(\w+)", RegexOptions.IgnoreCase).Groups[1].Value.ToUpperInvariant();
            if (method == "REPLY") return Meetings.TakeReply(s, icsText);   // 1.8: an answer to a meeting you organised (Meetings180.cs)
            if (method != "REQUEST" && method != "CANCEL") return null;
            var items = CalIcs.Parse(icsText); if (items.Count == 0) return null;
            var it = items[0]; var m0 = it.Master; if (m0 == null) return null;
            CalEvent cur; lock (s.Lock) cur = s.Data.Events.FirstOrDefault(e => e.Uid == m0.Uid && e.MasterId == null && !e.PendingDelete);
            if (cur == null) return null;
            if (m0.RecurrenceId != null)   // one meeting of the series changed / cancelled
            {
                var o = new CalOcc { Master = cur, Ev = cur, RecId = Cal.ParseWall(m0.RecurrenceId) };
                CalEvent had; lock (s.Lock) had = s.Data.Events.FirstOrDefault(e => e.MasterId == cur.Id && e.RecurrenceId == m0.RecurrenceId);
                if ((method == "CANCEL" || m0.Cancelled) ? cur.ExDates.Contains(m0.RecurrenceId) && had == null : had != null && had.Start == m0.Start && had.End == m0.End && had.Summary == m0.Summary && had.Location == m0.Location) return null;
                if (method == "CANCEL" || m0.Cancelled) { s.DeleteOne(o); return "cancelled one meeting of \"" + cur.Summary + "\""; }
                s.EditOne(o, x => { x.StartWall = m0.StartWall; x.EndWall = m0.EndWall; x.TzId = m0.TzId; x.Summary = m0.Summary; x.Location = m0.Location; x.Sequence = m0.Sequence; });
                return "updated one meeting of \"" + cur.Summary + "\"";
            }
            if (m0.Sequence < cur.Sequence) return null;   // an older copy
            bool cancel = method == "CANCEL" || m0.Cancelled;
            if (m0.Sequence == cur.Sequence && (cancel ? cur.Cancelled : cur.Start == m0.Start && cur.End == m0.End && cur.Summary == m0.Summary && cur.Location == m0.Location && cur.TzId == m0.TzId && cur.Rrule == m0.Rrule && !cur.Cancelled)) return null;   // nothing new (the same mail seen again)
            if (method == "CANCEL" || m0.Cancelled) { lock (s.Lock) { cur.Status = "CANCELLED"; cur.Sequence = m0.Sequence; } s.Update(cur, false); return "\"" + cur.Summary + "\" was cancelled"; }
            lock (s.Lock)
            {
                cur.Summary = m0.Summary; cur.Location = m0.Location; cur.Description = m0.Description; cur.AllDay = m0.AllDay; cur.TzId = m0.TzId; cur.Start = m0.Start; cur.End = m0.End;
                cur.Rrule = m0.Rrule; cur.ExDates = m0.ExDates; cur.Sequence = m0.Sequence; cur.Status = m0.Status ?? "CONFIRMED"; cur.Attendees = m0.Attendees; cur.Organizer = m0.Organizer ?? cur.Organizer;
            }
            s.Update(cur, false);
            return "\"" + cur.Summary + "\" was updated by the organiser";
        }
    }

    // ---------------- search across events
    public static class CalSearch
    {
        public static List<CalOcc> Find(CalStore s, string q, DateTime nowLocal)
        {
            var words = (q ?? "").ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); if (words.Length == 0) return new List<CalOcc>();
            List<CalEvent> all; lock (s.Lock) all = s.Data.Events.Where(e => !e.PendingDelete).ToList();
            Func<CalEvent, bool> hit = e => { var t = ((e.Summary ?? "") + " " + (e.Location ?? "") + " " + (e.Description ?? "") + " " + (e.OrganizerName ?? "") + " " + (e.Organizer ?? "") + " " + string.Join(" ", e.Attendees.Select(a => a.Shown + " " + a.Email))).ToLowerInvariant(); return words.All(w => t.Contains(w)); };
            var from = Cal.ToUtc(nowLocal.AddYears(-1), Cal.Zone); var to = Cal.ToUtc(nowLocal.AddYears(2), Cal.Zone);
            var r = new List<CalOcc>();
            foreach (var m in all.Where(e => e.MasterId == null))
            {
                var kids = all.Where(x => x.MasterId == m.Id).ToList();
                var occ = Cal.Expand(m, kids, from, to).Where(o => hit(o.Ev)).ToList();
                if (m.Repeats && occ.Count > 3) { var now = Cal.ToUtc(nowLocal, Cal.Zone); occ = occ.Where(o => o.End >= now).Take(3).DefaultIfEmpty(occ.Last()).ToList(); }
                r.AddRange(occ);
            }
            return r.OrderBy(o => o.Start).ToList();
        }
    }
}
