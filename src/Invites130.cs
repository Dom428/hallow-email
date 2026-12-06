// Hallow Email 1.3 - calendar invites (iCalendar, RFC 5545 / iTIP, RFC 5546 / iMIP, RFC 6047).
// An invite (a text/calendar part or an .ics attachment) shows as a card above the mail: what, when in YOUR time zone (and the
// organiser's when it differs), where and who organises it. Accept / Tentative / Decline send the standard METHOD:REPLY email to the
// organiser (after you confirm); "Add to calendar" saves an .ics file and opens it with your calendar app.
// Time zones: Windows names ("Pacific Standard Time"), IANA names ("America/New_York", via Windows' own ICU), Outlook's display
// names, and the VTIMEZONE rules inside the file; times without a zone are taken as your local time.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using MimeKit;

namespace HallowEmail
{
    public class IcsProp
    {
        public string Name, Value, Raw; public Dictionary<string, string> Params = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Param(string k) { string v; return Params.TryGetValue(k, out v) ? v : null; }
    }
    public class IcsComp
    {
        public string Name; public List<IcsProp> Props = new List<IcsProp>(); public List<IcsComp> Kids = new List<IcsComp>(); public List<string> Lines = new List<string>();
        public IcsProp Get(string n) { return Props.FirstOrDefault(p => p.Name.Equals(n, StringComparison.OrdinalIgnoreCase)); }
        public string Val(string n) { var p = Get(n); return p == null ? null : p.Value; }
        public IEnumerable<IcsComp> All(string n) { foreach (var k in Kids) { if (k.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) yield return k; foreach (var x in k.All(n)) yield return x; } }
    }
    public class Attendee { public string Name, Email, PartStat, Role; public bool Rsvp; public string Shown { get { return string.IsNullOrWhiteSpace(Name) ? Email : Name; } } }

    public class Invite
    {
        public string Method, Uid, Summary, Location, Description, OrganizerName, OrganizerEmail, Status, Rrule, TzId; public int Sequence;
        public bool AllDay, Floating, ZoneUnknown; public DateTimeOffset? Start, End; public DateTime? DayStart, DayEnd;   // DayEnd is exclusive
        public DateTime? WallStart, WallEnd;   // the times as written in the file (the organiser's clock)
        public List<Attendee> Attendees = new List<Attendee>();
        public IcsComp Calendar, Event;
        public bool Cancelled { get { return string.Equals(Method, "CANCEL", StringComparison.OrdinalIgnoreCase) || string.Equals(Status, "CANCELLED", StringComparison.OrdinalIgnoreCase); } }
        public bool IsRequest { get { return string.Equals(Method, "REQUEST", StringComparison.OrdinalIgnoreCase) && !Cancelled; } }
        public bool IsReply { get { return string.Equals(Method, "REPLY", StringComparison.OrdinalIgnoreCase); } }
        public string Organizer { get { return string.IsNullOrWhiteSpace(OrganizerName) ? OrganizerEmail : OrganizerName + " <" + OrganizerEmail + ">"; } }
        public Attendee Me(IEnumerable<string> mine) { var s = new HashSet<string>(mine.Where(x => x != null), StringComparer.OrdinalIgnoreCase); return Attendees.FirstOrDefault(a => a.Email != null && s.Contains(a.Email)); }

        // "Thu 10 Dec 2026, 15:00 - 16:00" in the given zone (your own by default)
        public string WhenText(TimeZoneInfo tz = null)
        {
            tz = tz ?? Invites.LocalZone;
            if (AllDay && DayStart.HasValue)
            {
                var s = DayStart.Value; var e = DayEnd ?? s.AddDays(1); int days = Math.Max(1, (int)Math.Round((e - s).TotalDays));
                if (days == 1) return s.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture) + ", all day";
                var last = e.AddDays(-1);
                return s.ToString(s.Month == last.Month && s.Year == last.Year ? "ddd d" : s.Year == last.Year ? "ddd d MMM" : "ddd d MMM yyyy", CultureInfo.InvariantCulture) + " - " + last.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture) + " (" + days + " days)";
            }
            if (!Start.HasValue) return "Time not given";
            var a = TimeZoneInfo.ConvertTime(Start.Value, tz).DateTime;
            var r = a.ToString("ddd d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
            if (End.HasValue && End.Value > Start.Value)
            {
                var b = TimeZoneInfo.ConvertTime(End.Value, tz).DateTime;
                r += " - " + (b.Date == a.Date ? b.ToString("HH:mm", CultureInfo.InvariantCulture) : b.ToString("ddd d MMM, HH:mm", CultureInfo.InvariantCulture));
            }
            return r;
        }
        public static string ZoneName(TimeZoneInfo tz, DateTimeOffset at) { var d = TimeZoneInfo.ConvertTime(at, tz).DateTime; return tz.IsDaylightSavingTime(d) ? tz.DaylightName : tz.StandardName; }
        // the organiser's own clock, when it differs from yours ("09:00 - 10:00 their time, America/New_York")
        public string TheirTime(TimeZoneInfo tz = null)
        {
            tz = tz ?? Invites.LocalZone;
            if (AllDay || Floating || !Start.HasValue || !WallStart.HasValue || TzId == null) return null;
            var mine = TimeZoneInfo.ConvertTime(Start.Value, tz).DateTime;
            if (mine == WallStart.Value) return null;
            var r = WallStart.Value.ToString(WallStart.Value.Date == mine.Date ? "HH:mm" : "ddd d MMM, HH:mm", CultureInfo.InvariantCulture);
            if (WallEnd.HasValue && WallEnd.Value > WallStart.Value) r += " - " + WallEnd.Value.ToString(WallEnd.Value.Date == WallStart.Value.Date ? "HH:mm" : "ddd d MMM, HH:mm", CultureInfo.InvariantCulture);
            return r + " for the organiser (" + Invites.ShortZone(TzId) + ")";
        }
        public string Repeats { get { if (string.IsNullOrEmpty(Rrule)) return null; var f = Regex.Match(Rrule, "FREQ=([A-Z]+)", RegexOptions.IgnoreCase).Groups[1].Value.ToUpperInvariant(); return f == "DAILY" ? "Repeats every day" : f == "WEEKLY" ? "Repeats every week" : f == "MONTHLY" ? "Repeats every month" : f == "YEARLY" ? "Repeats every year" : "Repeats"; } }
    }

    public static class Invites
    {
        public static TimeZoneInfo LocalZone = TimeZoneInfo.Local;   // --snap and tests pin it
        public static string Dir { get { return Path.Combine(MailSettings.Dir, "invites"); } }

        // ---- finding the calendar in a message
        public static string CalendarText(MimePart part)
        {
            try
            {
                var mt = part.ContentType.MimeType.ToLowerInvariant(); var fn = (part.FileName ?? "").ToLowerInvariant();
                if (mt != "text/calendar" && mt != "application/ics" && !fn.EndsWith(".ics")) return null;
                string t; var tp = part as TextPart;
                if (tp != null) t = tp.Text; else using (var ms = new MemoryStream()) { part.Content.DecodeTo(ms); t = Encoding.UTF8.GetString(ms.ToArray()); }
                if (t == null || t.IndexOf("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase) < 0 || t.Length > 1024 * 1024) return null;
                // the Content-Type's method= wins when the file doesn't say
                var m = part.ContentType.Parameters.Contains("method") ? part.ContentType.Parameters["method"] : null;
                if (m != null && t.IndexOf("\nMETHOD:", StringComparison.OrdinalIgnoreCase) < 0) t = Regex.Replace(t, "BEGIN:VCALENDAR\r?\n", "BEGIN:VCALENDAR\r\nMETHOD:" + m.ToUpperInvariant() + "\r\n", RegexOptions.IgnoreCase);
                return t;
            }
            catch { return null; }
        }

        // ---- parsing
        public static IcsComp ParseIcs(string text)
        {
            var unfolded = Regex.Replace((text ?? "").Replace("\r\n", "\n").Replace("\r", "\n"), "\n[ \t]", "");
            var root = new IcsComp { Name = "ROOT" }; var stack = new Stack<IcsComp>(); stack.Push(root);
            foreach (var line in unfolded.Split('\n'))
            {
                if (line.Trim().Length == 0) continue;
                var p = Prop(line); if (p == null) continue;
                if (p.Name == "BEGIN") { var k = new IcsComp { Name = p.Value.Trim().ToUpperInvariant() }; foreach (var c in stack) if (c != root) c.Lines.Add(line); k.Lines.Add(line); stack.Peek().Kids.Add(k); stack.Push(k); continue; }
                foreach (var c in stack) if (c != root) c.Lines.Add(line);
                if (p.Name == "END") { if (stack.Count > 1 && stack.Peek().Name.Equals(p.Value.Trim(), StringComparison.OrdinalIgnoreCase)) stack.Pop(); continue; }
                stack.Peek().Props.Add(p);
            }
            return root;
        }
        static IcsProp Prop(string line)
        {
            int colon = -1; bool q = false;
            for (int i = 0; i < line.Length; i++) { if (line[i] == '"') q = !q; else if (line[i] == ':' && !q) { colon = i; break; } }
            if (colon <= 0) return null;
            var head = line.Substring(0, colon); var p = new IcsProp { Raw = line, Value = line.Substring(colon + 1) };
            var parts = new List<string>(); var sb = new StringBuilder(); q = false;
            foreach (var ch in head) { if (ch == '"') q = !q; if (ch == ';' && !q) { parts.Add(sb.ToString()); sb.Clear(); } else sb.Append(ch); }
            parts.Add(sb.ToString());
            p.Name = parts[0].Trim().ToUpperInvariant();
            foreach (var x in parts.Skip(1)) { var eq = x.IndexOf('='); if (eq > 0) p.Params[x.Substring(0, eq).Trim()] = x.Substring(eq + 1).Trim().Trim('"'); }
            return p;
        }
        public static string Unescape(string v) { if (v == null) return null; return Regex.Replace(v, @"\\([\\;,nN])", m => m.Groups[1].Value == "n" || m.Groups[1].Value == "N" ? "\n" : m.Groups[1].Value).Trim(); }
        static string MailOf(string v) { if (v == null) return null; var s = v.Trim(); if (s.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(7); s = s.Trim(); return s.Contains("@") ? s.ToLowerInvariant() : null; }

        public static Invite Parse(string text)
        {
            try
            {
                var root = ParseIcs(text); var cal = root.Kids.FirstOrDefault(k => k.Name == "VCALENDAR"); if (cal == null) return null;
                var ev = cal.Kids.Where(k => k.Name == "VEVENT").OrderBy(k => k.Get("RECURRENCE-ID") == null ? 0 : 1).FirstOrDefault(); if (ev == null) return null;
                var inv = new Invite { Calendar = cal, Event = ev, Method = (cal.Val("METHOD") ?? "PUBLISH").Trim().ToUpperInvariant(), Uid = (ev.Val("UID") ?? "").Trim(),
                    Summary = Unescape(ev.Val("SUMMARY")) ?? "(no title)", Location = Unescape(ev.Val("LOCATION")), Description = Unescape(ev.Val("DESCRIPTION")), Status = (ev.Val("STATUS") ?? "").Trim().ToUpperInvariant(), Rrule = ev.Val("RRULE") };
                int seq; if (int.TryParse(ev.Val("SEQUENCE"), out seq)) inv.Sequence = seq;
                if (string.IsNullOrWhiteSpace(inv.Summary)) inv.Summary = "(no title)";
                var org = ev.Get("ORGANIZER"); if (org != null) { inv.OrganizerEmail = MailOf(org.Value); inv.OrganizerName = org.Param("CN"); }
                foreach (var a in ev.Props.Where(x => x.Name == "ATTENDEE"))
                    inv.Attendees.Add(new Attendee { Email = MailOf(a.Value), Name = a.Param("CN"), PartStat = (a.Param("PARTSTAT") ?? "NEEDS-ACTION").ToUpperInvariant(), Role = a.Param("ROLE"), Rsvp = string.Equals(a.Param("RSVP"), "TRUE", StringComparison.OrdinalIgnoreCase) });
                var ds = ev.Get("DTSTART"); var de = ev.Get("DTEND");
                if (ds != null)
                {
                    bool day = string.Equals(ds.Param("VALUE"), "DATE", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(ds.Value.Trim(), @"^\d{8}$");
                    if (day)
                    {
                        inv.AllDay = true; inv.DayStart = Day(ds.Value);
                        if (de != null) inv.DayEnd = Day(de.Value); else { var du = Duration(ev.Val("DURATION")); inv.DayEnd = inv.DayStart.Value.Add(du ?? TimeSpan.FromDays(1)); }
                    }
                    else
                    {
                        DateTime wall; inv.Start = Time(ds, root, out wall, inv); inv.WallStart = wall;
                        if (de != null) { DateTime w2; inv.End = Time(de, root, out w2, null); inv.WallEnd = w2; }
                        else { var du = Duration(ev.Val("DURATION")); if (du.HasValue && inv.Start.HasValue) { inv.End = inv.Start.Value.Add(du.Value); inv.WallEnd = inv.WallStart.Value.Add(du.Value); } }
                    }
                }
                return inv;
            }
            catch { return null; }
        }
        static DateTime? Day(string v) { DateTime d; return DateTime.TryParseExact((v ?? "").Trim().Substring(0, Math.Min(8, (v ?? "").Trim().Length)), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : (DateTime?)null; }
        public static TimeSpan? Duration(string v)
        {
            if (string.IsNullOrWhiteSpace(v)) return null;
            var m = Regex.Match(v.Trim(), @"^([+-])?P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?$", RegexOptions.IgnoreCase); if (!m.Success) return null;
            Func<int, int> g = i => m.Groups[i].Success ? int.Parse(m.Groups[i].Value) : 0;
            var t = new TimeSpan(g(2) * 7 + g(3), g(4), g(5), g(6)); return m.Groups[1].Value == "-" ? -t : t;
        }
        // a DATE-TIME property -> the moment (UTC offset known), and the wall-clock time as written
        static DateTimeOffset? Time(IcsProp p, IcsComp root, out DateTime wall, Invite inv)
        {
            var v = p.Value.Trim(); wall = DateTime.MinValue;
            bool utc = v.EndsWith("Z", StringComparison.OrdinalIgnoreCase); if (utc) v = v.Substring(0, v.Length - 1);
            DateTime d; if (!DateTime.TryParseExact(v, new[] { "yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return null;
            wall = d;
            if (utc) { if (inv != null) inv.TzId = "UTC"; return new DateTimeOffset(d, TimeSpan.Zero); }
            var tzid = p.Param("TZID");
            if (tzid == null) { if (inv != null) inv.Floating = true; return new DateTimeOffset(d, LocalZone.GetUtcOffset(d)); }
            if (inv != null) inv.TzId = tzid;
            var tz = Zone(tzid);
            if (tz != null) return new DateTimeOffset(d, tz.GetUtcOffset(d));
            var vtz = root.All("VTIMEZONE").FirstOrDefault(z => string.Equals((z.Val("TZID") ?? "").Trim(), tzid, StringComparison.OrdinalIgnoreCase));
            var off = vtz == null ? null : VtzOffset(vtz, d);
            if (off.HasValue) return new DateTimeOffset(d, off.Value);
            if (inv != null) { inv.ZoneUnknown = true; inv.Floating = true; }
            return new DateTimeOffset(d, LocalZone.GetUtcOffset(d));
        }

        // ---- time zones
        [DllImport("icu.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        static extern int ucal_getWindowsTimeZoneID(string id, int len, StringBuilder winid, int winidCapacity, ref int status);
        static readonly Dictionary<string, string> IanaFallback = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "America/New_York", "Eastern Standard Time" }, { "America/Chicago", "Central Standard Time" }, { "America/Denver", "Mountain Standard Time" }, { "America/Phoenix", "US Mountain Standard Time" },
            { "America/Los_Angeles", "Pacific Standard Time" }, { "America/Anchorage", "Alaskan Standard Time" }, { "Pacific/Honolulu", "Hawaiian Standard Time" }, { "America/Toronto", "Eastern Standard Time" },
            { "America/Vancouver", "Pacific Standard Time" }, { "America/Sao_Paulo", "E. South America Standard Time" }, { "America/Mexico_City", "Central Standard Time (Mexico)" },
            { "Europe/London", "GMT Standard Time" }, { "Europe/Dublin", "GMT Standard Time" }, { "Europe/Lisbon", "GMT Standard Time" }, { "Europe/Paris", "Romance Standard Time" }, { "Europe/Brussels", "Romance Standard Time" },
            { "Europe/Madrid", "Romance Standard Time" }, { "Europe/Berlin", "W. Europe Standard Time" }, { "Europe/Amsterdam", "W. Europe Standard Time" }, { "Europe/Rome", "W. Europe Standard Time" },
            { "Europe/Stockholm", "W. Europe Standard Time" }, { "Europe/Zurich", "W. Europe Standard Time" }, { "Europe/Vienna", "W. Europe Standard Time" }, { "Europe/Warsaw", "Central European Standard Time" },
            { "Europe/Prague", "Central Europe Standard Time" }, { "Europe/Athens", "GTB Standard Time" }, { "Europe/Helsinki", "FLE Standard Time" }, { "Europe/Kiev", "FLE Standard Time" }, { "Europe/Istanbul", "Turkey Standard Time" },
            { "Europe/Moscow", "Russian Standard Time" }, { "Asia/Dubai", "Arabian Standard Time" }, { "Asia/Kolkata", "India Standard Time" }, { "Asia/Calcutta", "India Standard Time" }, { "Asia/Singapore", "Singapore Standard Time" },
            { "Asia/Shanghai", "China Standard Time" }, { "Asia/Hong_Kong", "China Standard Time" }, { "Asia/Tokyo", "Tokyo Standard Time" }, { "Asia/Seoul", "Korea Standard Time" },
            { "Australia/Sydney", "AUS Eastern Standard Time" }, { "Australia/Melbourne", "AUS Eastern Standard Time" }, { "Australia/Perth", "W. Australia Standard Time" }, { "Pacific/Auckland", "New Zealand Standard Time" },
            { "Africa/Johannesburg", "South Africa Standard Time" }, { "Africa/Lagos", "W. Central Africa Standard Time" }, { "Africa/Cairo", "Egypt Standard Time" }, { "Etc/UTC", "UTC" }, { "Etc/GMT", "UTC" }, { "UTC", "UTC" }, { "GMT", "UTC" } };
        public static bool UseIcu = true;   // tests check the built-in list too
        public static TimeZoneInfo Zone(string tzid)
        {
            if (string.IsNullOrWhiteSpace(tzid)) return null;
            var id = tzid.Trim().Trim('"');
            var m = Regex.Match(id, @"(?:^|/)((?:Africa|America|Antarctica|Asia|Atlantic|Australia|Europe|Indian|Pacific|Etc)/[A-Za-z0-9_+-]+(?:/[A-Za-z0-9_+-]+)?)$");   // "/mozilla.org/20050126_1/America/New_York"
            if (m.Success) id = m.Groups[1].Value;
            TimeZoneInfo tz;
            if (Try(id, out tz)) return tz;
            if (UseIcu)
                try { var sb = new StringBuilder(128); int st = 0; int n = ucal_getWindowsTimeZoneID(id, id.Length, sb, sb.Capacity, ref st); if (st <= 0 && n > 0 && Try(sb.ToString(0, n), out tz)) return tz; }
                catch { }   // no icu.dll (before Windows 10 1903): the built-in list below
            string w; if (IanaFallback.TryGetValue(id, out w) && Try(w, out tz)) return tz;
            // Outlook sometimes writes the display name: "(UTC-08:00) Pacific Time (US & Canada)"
            foreach (var z in TimeZoneInfo.GetSystemTimeZones()) if (string.Equals(z.DisplayName, id, StringComparison.OrdinalIgnoreCase) || string.Equals(z.StandardName, id, StringComparison.OrdinalIgnoreCase)) return z;
            return null;
        }
        static bool Try(string id, out TimeZoneInfo tz) { tz = null; try { tz = TimeZoneInfo.FindSystemTimeZoneById(id); return true; } catch { return false; } }
        public static string ShortZone(string tzid) { var m = Regex.Match(tzid ?? "", @"[A-Za-z]+/[A-Za-z_]+(?:/[A-Za-z_]+)?$"); return (m.Success ? m.Value : tzid ?? "").Replace('_', ' '); }
        // VTIMEZONE: the offset in force at a local time (STANDARD / DAYLIGHT with a yearly BYMONTH + BYDAY rule, or fixed onsets)
        public static TimeSpan? VtzOffset(IcsComp vtz, DateTime local)
        {
            DateTime best = DateTime.MinValue; TimeSpan? off = null;
            foreach (var o in vtz.Kids.Where(k => k.Name == "STANDARD" || k.Name == "DAYLIGHT"))
            {
                var to = Offset(o.Val("TZOFFSETTO")); if (!to.HasValue) continue;
                DateTime start; if (!DateTime.TryParseExact((o.Val("DTSTART") ?? "").Trim(), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out start)) continue;
                var onsets = new List<DateTime> { start };
                var rr = o.Val("RRULE");
                if (rr != null)
                {
                    var bm = Regex.Match(rr, @"BYMONTH=(\d+)", RegexOptions.IgnoreCase); var bd = Regex.Match(rr, @"BYDAY=([+-]?\d)?(SU|MO|TU|WE|TH|FR|SA)", RegexOptions.IgnoreCase);
                    if (bm.Success && bd.Success)
                        for (int y = Math.Max(start.Year, local.Year - 1); y <= local.Year; y++)
                        {
                            var n = bd.Groups[1].Success && bd.Groups[1].Value.Length > 0 ? int.Parse(bd.Groups[1].Value) : 1;
                            var dow = Array.IndexOf(new[] { "SU", "MO", "TU", "WE", "TH", "FR", "SA" }, bd.Groups[2].Value.ToUpperInvariant());
                            var d = NthDay(y, int.Parse(bm.Groups[1].Value), (DayOfWeek)dow, n); if (d.HasValue) onsets.Add(d.Value.Add(start.TimeOfDay));
                        }
                }
                foreach (var r in o.Props.Where(x => x.Name == "RDATE")) { DateTime rd; if (DateTime.TryParseExact(r.Value.Trim(), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out rd)) onsets.Add(rd); }
                foreach (var on in onsets) if (on <= local && on > best) { best = on; off = to; }
            }
            return off;
        }
        static DateTime? NthDay(int y, int month, DayOfWeek dow, int n)
        {
            if (month < 1 || month > 12) return null;
            if (n > 0) { var d = new DateTime(y, month, 1); while (d.DayOfWeek != dow) d = d.AddDays(1); d = d.AddDays(7 * (n - 1)); return d.Month == month ? d : (DateTime?)null; }
            var e = new DateTime(y, month, DateTime.DaysInMonth(y, month)); while (e.DayOfWeek != dow) e = e.AddDays(-1); e = e.AddDays(7 * (n + 1)); return e.Month == month ? e : (DateTime?)null;
        }
        static TimeSpan? Offset(string v)
        {
            var m = Regex.Match((v ?? "").Trim(), @"^([+-])(\d{2})(\d{2})(\d{2})?$"); if (!m.Success) return null;
            var t = new TimeSpan(int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0); return m.Groups[1].Value == "-" ? -t : t;
        }

        // ---- iTIP REPLY (RFC 5546 3.2.3): the same UID / SEQUENCE / RECURRENCE-ID, the organiser, and only your own ATTENDEE line
        public static readonly string[] Answers = { "ACCEPTED", "TENTATIVE", "DECLINED" };
        public static string Verb(string partstat) { switch (partstat) { case "ACCEPTED": return "Accepted"; case "TENTATIVE": return "Tentative"; case "DECLINED": return "Declined"; } return "Replied"; }
        public static string ReplyIcs(Invite inv, string partstat, string meEmail, string meName, DateTime nowUtc)
        {
            var sb = new StringBuilder(); Action<string> L = s => sb.Append(Fold(s)).Append("\r\n");
            L("BEGIN:VCALENDAR"); L("PRODID:-//Hallow//Hallow Email " + Program.Version + "//EN"); L("VERSION:2.0"); L("CALSCALE:GREGORIAN"); L("METHOD:REPLY");
            var tzids = new HashSet<string>(inv.Event.Props.Select(p => p.Param("TZID")).Where(x => x != null), StringComparer.OrdinalIgnoreCase);
            foreach (var z in inv.Calendar.Kids.Where(k => k.Name == "VTIMEZONE" && tzids.Contains((k.Val("TZID") ?? "").Trim()))) foreach (var l in z.Lines) L(l);
            L("BEGIN:VEVENT");
            L("UID:" + inv.Uid);
            foreach (var n in new[] { "RECURRENCE-ID", "DTSTART", "DTEND", "DURATION", "SUMMARY", "ORGANIZER" }) { var p = inv.Event.Get(n); if (p != null) L(p.Raw); }
            L("SEQUENCE:" + inv.Sequence);
            L("DTSTAMP:" + nowUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
            var cn = string.IsNullOrWhiteSpace(meName) ? "" : ";CN=\"" + meName.Replace("\"", "").Trim() + "\"";
            L("ATTENDEE;PARTSTAT=" + partstat + cn + ":mailto:" + meEmail);
            L("END:VEVENT"); L("END:VCALENDAR");
            return sb.ToString();
        }
        // RFC 5545 3.1: lines longer than 75 octets are folded (CRLF + a space)
        public static string Fold(string line)
        {
            var sb = new StringBuilder(); int n = 0;
            for (int i = 0; i < line.Length; i++)
            {
                var ch = line[i]; int len = char.IsHighSurrogate(ch) && i + 1 < line.Length ? 4 : Encoding.UTF8.GetByteCount(ch.ToString());
                if (n + len > 75) { sb.Append("\r\n "); n = 1; }
                sb.Append(ch); if (len == 4) { sb.Append(line[++i]); }
                n += len;
            }
            return sb.ToString();
        }
        public static MimeMessage ReplyMessage(Account a, string fromAddr, Invite inv, string partstat, string inReplyTo, DateTime nowUtc)
        {
            var m = new MimeMessage();
            m.From.Add(new MailboxAddress(a.Name ?? "", fromAddr)); m.To.Add(new MailboxAddress(inv.OrganizerName ?? "", inv.OrganizerEmail));
            m.Subject = Verb(partstat) + ": " + inv.Summary;
            if (!string.IsNullOrEmpty(inReplyTo)) { m.InReplyTo = inReplyTo; m.References.Add(inReplyTo); }
            var who = string.IsNullOrWhiteSpace(a.Name) ? fromAddr : a.Name;
            var text = new TextPart("plain") { Text = who + (partstat == "ACCEPTED" ? " has accepted" : partstat == "TENTATIVE" ? " might come to" : " has declined") + " this invitation:\r\n\r\n" + inv.Summary + "\r\n" + inv.WhenText() + (string.IsNullOrWhiteSpace(inv.Location) ? "" : "\r\n" + inv.Location) + "\r\n" };
            var ics = ReplyIcs(inv, partstat, fromAddr, a.Name, nowUtc);
            var cal = new TextPart("calendar") { Text = ics };
            cal.ContentType.Charset = "utf-8"; cal.ContentType.Parameters.Add("method", "REPLY");
            cal.ContentTransferEncoding = ics.Any(ch => ch > 127) ? ContentEncoding.QuotedPrintable : ContentEncoding.SevenBit;
            var alt = new MultipartAlternative(); alt.Add(text); alt.Add(cal);
            m.Body = alt;
            m.Headers.Add("X-Mailer", "Hallow Email " + Program.Version);
            return m;
        }
        // queue the reply (Outbox: retried if it fails) and remember the answer; returns an error or null
        public static string SendAnswer(Engine e, Account a, MailItem mail, Invite inv, string partstat)
        {
            if (a == null) return "The account is gone.";
            if (string.IsNullOrEmpty(inv.OrganizerEmail) || !Contacts.Valid(inv.OrganizerEmail)) return "This invite doesn't say who organises it, so there's nobody to answer.";
            var mine = new[] { a.Email }.Concat(a.SendAs ?? new List<string>()).ToList();
            var me = inv.Me(mine); var from = me != null ? mine.First(x => string.Equals(x, me.Email, StringComparison.OrdinalIgnoreCase)) : a.Email;
            var msg = ReplyMessage(a, from, inv, partstat, mail == null ? null : mail.MessageId, DateTime.UtcNow);
            e.Queue(a, msg, DateTime.Now, false);
            lock (e.P) e.P.InviteReplies[inv.Uid] = partstat;
            e.P.Save();
            try { if (inv.Calendar != null) CalInvites.Answered(Cal.Current, string.Join("\r\n", inv.Calendar.Lines), partstat, a.Id); } catch { }   // 1.4: accepted = on your calendar
            return null;
        }
        // ---- Add to calendar: an .ics (METHOD:PUBLISH - an event to keep, not a meeting request) saved and opened with your calendar app
        public static string CalendarFile(Invite inv)
        {
            var sb = new StringBuilder(); Action<string> L = s => sb.Append(Fold(s)).Append("\r\n");
            L("BEGIN:VCALENDAR"); L("PRODID:-//Hallow//Hallow Email " + Program.Version + "//EN"); L("VERSION:2.0"); L("METHOD:PUBLISH");
            foreach (var z in inv.Calendar.Kids.Where(k => k.Name == "VTIMEZONE")) foreach (var l in z.Lines) L(l);
            foreach (var l in inv.Event.Lines) if (!Regex.IsMatch(l, "^(ATTENDEE|ATTACH|X-MS-OLK-)", RegexOptions.IgnoreCase)) L(l);
            L("END:VCALENDAR");
            return sb.ToString();
        }
        public static string SaveForCalendar(Invite inv, out string path)
        {
            path = null;
            try
            {
                Directory.CreateDirectory(Dir);
                var name = Regex.Replace(inv.Summary ?? "event", @"[^\w\s-]", "").Trim(); if (name.Length == 0) name = "event"; if (name.Length > 60) name = name.Substring(0, 60);
                path = Path.Combine(Dir, name + ".ics"); for (int i = 2; File.Exists(path) && File.ReadAllText(path) != CalendarFile(inv); i++) path = Path.Combine(Dir, name + " (" + i + ").ics");
                File.WriteAllText(path, CalendarFile(inv), new UTF8Encoding(false));
                if (MailSettings.TestDir == null && MailSettings.OverrideDir == null && !Snap.On) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                return null;
            }
            catch (Exception ex) { return "Couldn't open it in your calendar: " + ex.Message; }
        }
    }

    // ---------------- the card above the mail
    public static class InviteCard
    {
        public static FrameworkElement Make(MainWindow w, MailItem m, Invite inv, Action refresh)
        {
            var c = w.c; var sp = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            string answered; lock (c.P) c.P.InviteReplies.TryGetValue(inv.Uid ?? "", out answered);
            var acc = c.P.Find(m.Account); var mine = acc == null ? new List<string>() : new[] { acc.Email }.Concat(acc.SendAs ?? new List<string>()).ToList();
            var me = inv.Me(mine);
            if (answered == null && me != null && me.PartStat != "NEEDS-ACTION" && inv.IsRequest) answered = me.PartStat;
            if (inv.Cancelled) { var pl = Ui.Pill("Cancelled", "Red", "RedBg"); DockPanel.SetDock(pl, Dock.Right); head.Children.Add(pl); }
            else if (answered != null && inv.IsRequest) { var pl = Ui.Pill("You: " + Invites.Verb(answered).ToLowerInvariant(), answered == "DECLINED" ? "Muted" : "Green", answered == "DECLINED" ? "PanelHi" : "GreenBg"); DockPanel.SetDock(pl, Dock.Right); head.Children.Add(pl); }
            var ic = Icons.Make("calendar", 13, Ui.R("AccentBrush")); ic.Margin = new Thickness(0, 0, 8, 0); ic.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(ic);
            var cap = Ui.Caps(inv.IsReply ? "Reply to your invitation" : inv.Cancelled ? "Event cancelled" : inv.IsRequest ? "Invitation" : "Calendar event"); cap.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(cap);
            sp.Children.Add(head);
            sp.Children.Add(new TextBlock { Text = inv.Summary, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6), TextDecorations = inv.Cancelled ? TextDecorations.Strikethrough : null });
            var grid = new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) }); grid.ColumnDefinitions.Add(new ColumnDefinition()); int row = 0;
            Action<string, string, string> line = (label, text, sub) =>
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var l = Ui.Muted(label, 12); l.Margin = new Thickness(0, 1, 8, 4); Grid.SetRow(l, row); grid.Children.Add(l);
                var v = new StackPanel { Margin = new Thickness(0, 0, 0, 4) }; v.Children.Add(Ui.T(text, 12.5, false, Ui.R("Text"))); if (sub != null) v.Children.Add(Ui.Muted(sub, 11.5));
                Grid.SetRow(v, row); Grid.SetColumn(v, 1); grid.Children.Add(v); row++;
            };
            var tz = Invites.LocalZone;
            string zoneNote = inv.AllDay ? null : inv.ZoneUnknown ? "Its time zone (" + inv.TzId + ") isn't known on this PC - shown as written" : inv.Floating ? "No time zone given - shown as written" : inv.Start.HasValue ? "Your time (" + Invite.ZoneName(tz, inv.Start.Value) + ")" : null;
            var their = inv.TheirTime(tz);
            line("When", inv.WhenText(tz), zoneNote + (their != null ? ". " + char.ToUpperInvariant(their[0]) + their.Substring(1) : "") + (inv.Repeats != null ? ". " + inv.Repeats : ""));
            line("Where", inv.Location, null);
            line("Organiser", inv.Organizer, null);
            if (inv.IsReply)
            {
                var who = inv.Attendees.FirstOrDefault(a => string.Equals(a.Email, m.FromAddr, StringComparison.OrdinalIgnoreCase)) ?? inv.Attendees.FirstOrDefault();
                if (who != null) line("Answer", who.Shown + (who.PartStat == "ACCEPTED" ? " is coming" : who.PartStat == "TENTATIVE" ? " might come" : who.PartStat == "DECLINED" ? " isn't coming" : " answered"), null);
            }
            else if (inv.Attendees.Count > 0)
            {
                var names = inv.Attendees.Where(a => a != me).Select(a => a.Shown).Take(4).ToList();
                line("Invited", inv.Attendees.Count + (inv.Attendees.Count == 1 ? " person" : " people") + (names.Count > 0 ? ": " + string.Join(", ", names) + (inv.Attendees.Count - (me == null ? 0 : 1) > names.Count ? "..." : "") : ""), null);
            }
            sp.Children.Add(grid);
            var btns = new WrapPanel { Margin = new Thickness(-2, 6, 0, 0) };
            if (inv.IsRequest && !string.IsNullOrEmpty(inv.OrganizerEmail) && !mine.Any(x => string.Equals(x, inv.OrganizerEmail, StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var ps in Invites.Answers)
                {
                    var p = ps; var label = p == "ACCEPTED" ? "Accept" : p == "TENTATIVE" ? "Tentative" : "Decline";
                    var b = p == "ACCEPTED" ? Ui.Btn(label, () => Answer(w, m, inv, p, refresh)) : Ui.Ghost(label, () => Answer(w, m, inv, p, refresh));
                    b.ToolTip = "Sends \"" + Invites.Verb(p) + ": " + inv.Summary + "\" to " + inv.OrganizerEmail + " (asks first)";
                    if (answered == p) b.FontWeight = FontWeights.SemiBold;
                    btns.Children.Add(b);
                }
            }
            if (!inv.Cancelled && !inv.IsReply) btns.Children.Add(Ui.Ghost("Add to calendar", () =>
            {
                string path; var err = Invites.SaveForCalendar(inv, out path);
                w.Say(err ?? "Saved " + Path.GetFileName(path) + " and opened it in your calendar app (kept in " + Invites.Dir + ")."); c.Log(err == null ? "invite saved for the calendar" : "invite save failed");
            }, "Saves an .ics file and opens it with your calendar app"));
            if (!inv.Cancelled && !inv.IsReply) { var jl = OnlineMeetings.Of(inv, null); if (jl != null) btns.Children.Add(OnlineMeetings.Button(w, jl, false)); }   // 1.9: Join the online meeting
            if (btns.Children.Count > 0) sp.Children.Add(btns);
            return new Border { Child = sp, Background = Ui.R("Bg"), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 6, 0, 6) };
        }
        static void Answer(MainWindow w, MailItem m, Invite inv, string partstat, Action refresh)
        {
            var c = w.c; var a = c.P.Find(m.Account);
            if (!Dialogs.Confirm(w, Invites.Verb(partstat) + " - send the answer?", "Hallow Email sends \"" + Invites.Verb(partstat) + ": " + inv.Summary + "\" to " + inv.Organizer + " from " + (a == null ? "your account" : a.Email) + ". It's the standard calendar reply, so their calendar updates by itself.", "Send answer", false)) return;
            var err = Invites.SendAnswer(c.E, a, m, inv, partstat);
            w.Say(err ?? "Sending your answer (" + Invites.Verb(partstat).ToLowerInvariant() + ") to " + inv.OrganizerEmail + ".");
            if (err == null && refresh != null) refresh();
        }
    }
}
