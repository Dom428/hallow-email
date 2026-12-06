// Hallow Email 1.7 - Find a time and shared calendars. "Find a time" asks each person's free/busy from the calendar service the
// account already uses - Microsoft Graph getSchedule, Google Calendar freeBusy or the CalDAV server's schedule outbox (RFC 6638) -
// shows it as a grid (one row per person, half-hour cells through the working day) and suggests the first times everyone is free.
// Picking a time fills in the event's start and end and adds "With: ..." to its notes (Hallow Email's calendar sync doesn't send
// invitations - you invite them from the event's own calendar app or by email). No extra permission: free/busy is covered by the
// calendar access you already granted (Calendars.ReadWrite / .../auth/calendar / your CalDAV password).
// Shared calendars: calendars someone else shared with you are marked when they're discovered (Graph: another owner; Google: not
// your own; CalDAV: another principal owns it) and listed under "Shared with me", read-only where you can only read them.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Xml;

namespace HallowEmail
{
    public class BusyTime { public DateTime Start, End; public string Status = "busy"; }   // UTC; busy, tentative, oof
    public class Availability { public string Who; public List<BusyTime> Busy = new List<BusyTime>(); public string Error; }
    public class SlotPick { public DateTime Start, End; public int BusyCount; public List<string> Busy = new List<string>(); }   // local wall time

    public static class FreeBusy
    {
        public static Func<Account, Func<string>> TokenFor = a => () => CalAuth.Token(a);   // tests: fixed tokens
        public static Func<Account, string> PasswordFor = a => Secrets.Get("pw:" + a.Id);
        public static string GraphApi { get { return (GraphCalProvider.ApiOverride ?? "https://graph.microsoft.com/v1.0").TrimEnd('/'); } }
        public static string GoogleApi { get { return (GoogleCalProvider.ApiOverride ?? "https://www.googleapis.com/calendar/v3").TrimEnd('/'); } }
        static string Iso(DateTime utc) { return utc.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture); }
        static DateTime Utc(string s)
        {
            DateTimeOffset o; if (s != null && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out o)) return o.UtcDateTime;
            return DateTime.MinValue;
        }
        // everyone's busy times between two UTC moments, asked through this account's calendar service
        public static List<Availability> Query(Account a, List<string> people, DateTime fromUtc, DateTime toUtc)
        {
            people = people.Select(p => p.Trim()).Where(p => p.Contains("@")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (people.Count == 0) return new List<Availability>();
            var k = CalAuth.Kind(a);
            return k == "graph" ? Graph(a, people, fromUtc, toUtc) : k == "google" ? Google(a, people, fromUtc, toUtc) : CalDav(a, people, fromUtc, toUtc);
        }

        // Microsoft Graph: POST /me/calendar/getSchedule (Calendars.ReadWrite covers it)
        public static List<Availability> Graph(Account a, List<string> people, DateTime fromUtc, DateTime toUtc)
        {
            var body = new Dictionary<string, object> { { "schedules", people }, { "startTime", new Dictionary<string, object> { { "dateTime", Iso(fromUtc) }, { "timeZone", "UTC" } } },
                { "endTime", new Dictionary<string, object> { { "dateTime", Iso(toUtc) }, { "timeZone", "UTC" } } }, { "availabilityViewInterval", 30 } };
            var r = CalHttp.Send("POST", GraphApi + "/me/calendar/getSchedule", "Bearer " + TokenFor(a)(), CalHttp.Json(body), "application/json", "Prefer", "outlook.timezone=\"UTC\"", "Accept", "application/json");
            if (r.Status == 401) throw new CalAuthException("Microsoft didn't accept the calendar sign-in. Settings > Accounts > Calendar... to sign in again.");
            if (!r.Ok) throw new Exception(CalHttp.Err(r, "Microsoft"));
            var l = new List<Availability>();
            foreach (var x in CalHttp.A(r.Json, "value"))
            {
                var av = new Availability { Who = CalHttp.S(x, "scheduleId") };
                var err = CalHttp.O(x, "error"); if (err != null) { av.Error = CalHttp.S(err, "message") ?? "not shared"; l.Add(av); continue; }
                foreach (var it in CalHttp.A(x, "scheduleItems"))
                {
                    var st = (CalHttp.S(it, "status") ?? "busy").ToLowerInvariant(); if (st == "free") continue;
                    av.Busy.Add(new BusyTime { Start = Utc(CalHttp.S(CalHttp.O(it, "start"), "dateTime")), End = Utc(CalHttp.S(CalHttp.O(it, "end"), "dateTime")), Status = st == "tentative" ? "tentative" : st == "oof" ? "oof" : "busy" });
                }
                l.Add(av);
            }
            return l;
        }

        // Google Calendar: POST /freeBusy (the calendar scope covers it); people outside your organisation show as "not shared"
        public static List<Availability> Google(Account a, List<string> people, DateTime fromUtc, DateTime toUtc)
        {
            var body = new Dictionary<string, object> { { "timeMin", Iso(fromUtc) + "Z" }, { "timeMax", Iso(toUtc) + "Z" }, { "items", people.Select(p => new Dictionary<string, object> { { "id", p } }).ToList() } };
            var r = CalHttp.Send("POST", GoogleApi + "/freeBusy", "Bearer " + TokenFor(a)(), CalHttp.Json(body), "application/json", "Accept", "application/json");
            if (r.Status == 401) throw new CalAuthException("Google didn't accept the calendar sign-in. Settings > Accounts > Calendar... to sign in again.");
            if (!r.Ok) throw new Exception(CalHttp.Err(r, "Google Calendar"));
            var cals = CalHttp.O(r.Json, "calendars"); var l = new List<Availability>();
            foreach (var p in people)
            {
                var av = new Availability { Who = p };
                var c = cals == null ? null : cals.Where(kv => kv.Key.Equals(p, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Value as Dictionary<string, object>).FirstOrDefault();
                if (c == null) { av.Error = "not shared"; l.Add(av); continue; }
                var errs = CalHttp.A(c, "errors"); if (errs.Count > 0) { av.Error = CalHttp.S(errs[0], "reason") ?? "not shared"; l.Add(av); continue; }
                foreach (var b in CalHttp.A(c, "busy")) av.Busy.Add(new BusyTime { Start = Utc(CalHttp.S(b, "start")), End = Utc(CalHttp.S(b, "end")) });
                l.Add(av);
            }
            return l;
        }

        // CalDAV scheduling (RFC 6638): a VFREEBUSY request POSTed to your schedule outbox; the server answers for each person it knows
        public static List<Availability> CalDav(Account a, List<string> people, DateTime fromUtc, DateTime toUtc)
        {
            var auth = CalHttp.Basic(string.IsNullOrWhiteSpace(a.CalUser) ? (a.UserName ?? a.Email) : a.CalUser, PasswordFor(a));
            var start = CalDavProvider.UrlFor(a); const string ns = "xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\"";
            Func<string, string> prop = inner => "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind " + ns + "><d:prop>" + inner + "</d:prop></d:propfind>";
            var r = CalHttp.Send("PROPFIND", start, auth, prop("<d:current-user-principal/>"), "application/xml; charset=utf-8", "Depth", "0");
            if (r.Status == 401) throw new CalAuthException("The calendar server didn't accept the sign-in.");
            string principal = start; var me = CalDavProvider.Multi(r.Body, start).FirstOrDefault(); XmlElement e;
            if (me != null && me.Props.TryGetValue("current-user-principal", out e) && Href(e) != null) principal = CalDavProvider.Abs(start, Href(e));
            var r2 = CalHttp.Send("PROPFIND", principal, auth, prop("<c:schedule-outbox-URL/>"), "application/xml; charset=utf-8", "Depth", "0");
            var pr = CalDavProvider.Multi(r2.Body, principal).FirstOrDefault(); string outbox = null;
            if (pr != null && pr.Props.TryGetValue("schedule-outbox-URL", out e) && Href(e) != null) outbox = CalDavProvider.Abs(principal, Href(e));
            if (outbox == null) throw new Exception("This calendar server doesn't share free/busy times (no scheduling outbox).");
            var sb = new StringBuilder();
            sb.Append("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Hallow//Hallow Email 1.7//EN\r\nMETHOD:REQUEST\r\nBEGIN:VFREEBUSY\r\n");
            sb.Append("UID:" + Guid.NewGuid().ToString("N") + "\r\nDTSTAMP:" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "\r\n");
            sb.Append("DTSTART:" + fromUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "\r\nDTEND:" + toUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "\r\n");
            sb.Append("ORGANIZER:mailto:" + a.Email + "\r\n"); foreach (var p in people) sb.Append("ATTENDEE:mailto:" + p + "\r\n");
            sb.Append("END:VFREEBUSY\r\nEND:VCALENDAR\r\n");
            var r3 = CalHttp.Send("POST", outbox, auth, sb.ToString(), "text/calendar; charset=utf-8", "Originator", "mailto:" + a.Email, "Recipient", string.Join(", ", people.Select(p => "mailto:" + p)));
            if (r3.Status == 401) throw new CalAuthException("The calendar server didn't accept the sign-in.");
            if (!r3.Ok) throw new Exception(CalHttp.Err(r3, "The calendar server"));
            return ParseScheduleResponse(r3.Body, people);
        }
        static string Href(XmlElement e) { var h = e.GetElementsByTagName("href", "DAV:").OfType<XmlElement>().FirstOrDefault(); return h == null ? null : h.InnerText.Trim(); }
        public static List<Availability> ParseScheduleResponse(string xml, List<string> people)
        {
            var got = new Dictionary<string, Availability>(StringComparer.OrdinalIgnoreCase); var doc = new XmlDocument();
            try { using (var xr = XmlReader.Create(new StringReader(xml ?? ""), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null })) doc.Load(xr); } catch { }
            const string C = "urn:ietf:params:xml:ns:caldav";
            foreach (XmlElement r in doc.GetElementsByTagName("response", C))
            {
                var rc = r.GetElementsByTagName("recipient", C).OfType<XmlElement>().FirstOrDefault(); if (rc == null) continue;
                var who = Regex.Replace(rc.InnerText.Trim(), "^mailto:", "", RegexOptions.IgnoreCase);
                var av = new Availability { Who = who };
                var st = r.GetElementsByTagName("request-status", C).OfType<XmlElement>().FirstOrDefault();
                if (st != null && !st.InnerText.Trim().StartsWith("2.")) av.Error = "not shared";
                var data = r.GetElementsByTagName("calendar-data", C).OfType<XmlElement>().FirstOrDefault();
                if (data != null && av.Error == null) av.Busy = ParseFreeBusy(data.InnerText);
                got[who] = av;
            }
            return people.Select(p => { Availability av; return got.TryGetValue(p, out av) ? av : new Availability { Who = p, Error = "not shared" }; }).ToList();
        }
        // FREEBUSY;FBTYPE=BUSY-TENTATIVE:20261207T090000Z/20261207T100000Z,20261207T130000Z/PT1H
        public static List<BusyTime> ParseFreeBusy(string ics)
        {
            var l = new List<BusyTime>(); var text = Regex.Replace(ics ?? "", "\r?\n[ \t]", "");
            foreach (var line in text.Split('\n').Select(x => x.TrimEnd('\r')))
            {
                if (!line.StartsWith("FREEBUSY", StringComparison.OrdinalIgnoreCase)) continue;
                var i = line.IndexOf(':'); if (i < 0) continue;
                var pars = line.Substring(0, i).ToUpperInvariant(); var type = Regex.Match(pars, "FBTYPE=([A-Z-]+)").Groups[1].Value; if (type == "") type = "BUSY";
                if (type == "FREE") continue;
                foreach (var per in line.Substring(i + 1).Split(','))
                {
                    var two = per.Trim().Split('/'); if (two.Length != 2) continue;
                    DateTime s; if (!DateTime.TryParseExact(two[0], "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out s)) continue;
                    DateTime en;
                    if (two[1].StartsWith("P")) { try { en = s + XmlConvert.ToTimeSpan(two[1]); } catch { continue; } }
                    else if (!DateTime.TryParseExact(two[1], "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out en)) continue;
                    l.Add(new BusyTime { Start = s, End = en, Status = type == "BUSY-TENTATIVE" ? "tentative" : type == "BUSY-UNAVAILABLE" ? "oof" : "busy" });
                }
            }
            return l;
        }

        // ---- suggested times: weekdays, inside working hours, every half hour; everyone free first, then the fewest busy
        public static int DayStart = 9, DayEnd = 17;
        public static Func<DateTime, List<int[]>> Work;   // 2.1: your working hours for a day (minute ranges); null = weekdays DayStart to DayEnd
        public static bool IsBusy(Availability av, DateTime wallStart, DateTime wallEnd)
        {
            var s = Cal.ToUtc(wallStart, Cal.Zone).UtcDateTime; var e = Cal.ToUtc(wallEnd, Cal.Zone).UtcDateTime;
            return av.Busy.Any(b => b.Start < e && b.End > s);
        }
        public static string StatusAt(Availability av, DateTime wallStart, DateTime wallEnd)
        {
            if (av.Error != null) return "unknown";
            var s = Cal.ToUtc(wallStart, Cal.Zone).UtcDateTime; var e = Cal.ToUtc(wallEnd, Cal.Zone).UtcDateTime;
            var hits = av.Busy.Where(b => b.Start < e && b.End > s).ToList();
            return hits.Count == 0 ? "free" : hits.Any(h => h.Status == "busy" || h.Status == "oof") ? "busy" : "tentative";
        }
        public static List<SlotPick> Suggest(List<Availability> people, DateTime fromDay, int days, TimeSpan length, DateTime notBefore, int max = 6)
        {
            var all = new List<SlotPick>(); var known = people.Where(p => p.Error == null).ToList();
            for (int d = 0; d < days; d++)
            {
                var day = fromDay.Date.AddDays(d);
                var ranges = Work != null ? Work(day) : day.DayOfWeek == DayOfWeek.Saturday || day.DayOfWeek == DayOfWeek.Sunday ? new List<int[]>() : new List<int[]> { new[] { DayStart * 60, DayEnd * 60 } };
                foreach (var r in ranges)
                for (var t = day.AddMinutes(r[0]); t + length <= day.AddMinutes(r[1]); t = t.AddMinutes(30))
                {
                    if (t < notBefore) continue;
                    var busy = known.Where(p => IsBusy(p, t, t + length)).Select(p => p.Who).ToList();
                    all.Add(new SlotPick { Start = t, End = t + length, BusyCount = busy.Count, Busy = busy });
                }
            }
            var best = all.Where(x => x.BusyCount == 0).Take(max).ToList();
            if (best.Count == 0 && known.Count > 1) best = all.Where(x => x.BusyCount < known.Count).OrderBy(x => x.BusyCount).ThenBy(x => x.Start).Take(Math.Min(3, max)).ToList();
            return best;
        }
    }

    // ---------------- the "Find a time" window
    public static class FindTime
    {
        public static List<Availability> SnapData;   // --snap: made-up answers
        public static string SnapPeople = "sam.lee@example.com, priya@example.com";
        public static Func<Window, bool> AutoPick;   // tests: drive the window
        public class View { public TextBox People; public ComboBox Account, Length; public TextBox WeekOf; public TextBlock Status; public StackPanel Results; public List<Availability> Data; public List<SlotPick> Slots; public DateTime Day; public Button Invite; }
        public static View Last;

        // pick: called with the chosen start and end (local) and the people
        public static Window Make(MainWindow w, string people, DateTime? around, Action<DateTime, DateTime, List<string>> pick)
        {
            var c = w.c; var win = Dialogs.Make("Hallow Email", 760, w);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            win.Content = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 860 };
            var v = new View(); Last = v;
            sp.Children.Add(Ui.T("Find a time", 16, true, null, 4));
            sp.Children.Add(Ui.Muted("Hallow Email asks each person's calendar when they're busy (only busy / free - never what the events are) and suggests times that suit everyone. People outside your organisation may not share it.", 12, 12));
            Func<string, UIElement, StackPanel> labeled = (label, el) => { var g = new StackPanel { Margin = new Thickness(0, 0, 12, 10) }; g.Children.Add(Ui.Muted(label, 11.5, 4)); g.Children.Add(el); return g; };
            v.People = Ui.Field(people ?? ""); System.Windows.Automation.AutomationProperties.SetName(v.People, "People"); v.People.ToolTip = "Email addresses, separated by commas";
            sp.Children.Add(labeled("People (email addresses, separated by commas)", v.People));
            var accs = c.P.Accounts.Where(a => a.CalendarOn).ToList();
            v.Account = new ComboBox { Style = Ui.S("Combo"), MinWidth = 220 };
            foreach (var a in accs) v.Account.Items.Add(new ComboBoxItem { Content = a.Display + "  -  " + a.Email, Tag = a.Id, Style = Ui.S("ComboItem") });
            if (v.Account.Items.Count > 0) v.Account.SelectedIndex = 0;
            v.Length = new ComboBox { Style = Ui.S("Combo"), Width = 130 };
            foreach (var m in new[] { 30, 60, 90, 120 }) v.Length.Items.Add(new ComboBoxItem { Content = m < 60 ? m + " minutes" : m == 60 ? "1 hour" : (m / 60.0).ToString("0.#", CultureInfo.InvariantCulture) + " hours", Tag = m, Style = Ui.S("ComboItem") });
            v.Length.SelectedIndex = 1;
            var monday = (around ?? Cal.Now).Date; while (monday.DayOfWeek != DayOfWeek.Monday) monday = monday.AddDays(-1);
            if ((around ?? Cal.Now).DayOfWeek == DayOfWeek.Saturday || (around ?? Cal.Now).DayOfWeek == DayOfWeek.Sunday) monday = monday.AddDays(7);
            v.WeekOf = Ui.Field(monday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), 120); v.WeekOf.ToolTip = "The Monday of the week, like 2026-12-07";
            var opts = new WrapPanel();
            opts.Children.Add(labeled("Ask through", v.Account)); opts.Children.Add(labeled("How long", v.Length)); opts.Children.Add(labeled("Week of", v.WeekOf));
            var look = Ui.Btn("Look up", null, true); look.VerticalAlignment = VerticalAlignment.Bottom; look.Margin = new Thickness(0, 0, 0, 10); opts.Children.Add(look);
            sp.Children.Add(opts);
            if (accs.Count == 0) { var n = Ui.Muted("Turn on the calendar for an account first (Settings > Accounts > Calendar...) - free/busy comes from there.", 12, 8); n.Foreground = Ui.R("Amber"); sp.Children.Add(n); look.IsEnabled = false; }
            v.Status = Ui.Muted("", 12, 6); sp.Children.Add(v.Status);
            v.Results = new StackPanel(); sp.Children.Add(v.Results);
            var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            row.Children.Add(Ui.Btn("Close", () => win.Close()));
            // 1.8: straight to an invitation at the best time (the event opens; saving it asks before anything is sent)
            var inv = Ui.Btn("Send invite...", () => { if (v.Slots == null || v.Slots.Count == 0) return; var best = v.Slots[0]; var ppl = Who(v.People.Text); win.Close(); Meetings.InviteFrom(w, best.Start, best.End, ppl); }, false, "A meeting at the best time with these people - you check it before it's sent");
            inv.IsEnabled = false; v.Invite = inv; row.Children.Add(inv); sp.Children.Add(row);
            Action<SlotPick> choose = s => { pick(s.Start, s.End, Who(v.People.Text)); win.Close(); };
            look.Click += (o, e) => Lookup(c, v, choose);
            return win;
        }
        public static void Open(MainWindow w, string people, DateTime? around, Action<DateTime, DateTime, List<string>> pick)
        {
            var win = Make(w, people, around, pick);
            if (AutoPick != null) { AutoPick(win); return; }
            win.ShowDialog();
        }
        public static List<string> Who(string text) { return (text ?? "").Split(',', ';', ' ', '\n').Select(x => x.Trim().Trim('<', '>')).Where(x => x.Contains("@")).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); }
        static DateTime WeekStart(View v) { DateTime d; return DateTime.TryParseExact((v.WeekOf.Text ?? "").Trim(), new[] { "yyyy-MM-dd", "yyyy-M-d" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d.Date : Cal.Now.Date; }
        static int Minutes(View v) { return v.Length.SelectedItem == null ? 60 : (int)((ComboBoxItem)v.Length.SelectedItem).Tag; }
        public static void Lookup(Controller c, View v, Action<SlotPick> choose)
        {
            var people = Who(v.People.Text);
            if (people.Count == 0) { v.Status.Text = "Type at least one email address."; v.Status.Foreground = Ui.R("Red"); return; }
            var acc = v.Account.SelectedItem == null ? null : c.P.Find((string)((ComboBoxItem)v.Account.SelectedItem).Tag);
            if (acc == null && !Snap.On) return;
            var from = WeekStart(v); var me = acc == null ? null : acc.Email;
            var ask = people.ToList(); if (me != null && !ask.Contains(me, StringComparer.OrdinalIgnoreCase)) ask.Insert(0, me);   // your own calendar too
            v.Status.Text = "Asking for free/busy times..."; v.Status.Foreground = Ui.R("Muted"); v.Results.Children.Clear();
            Action<List<Availability>, string> done = (data, err) =>
            {
                if (err != null) { v.Status.Text = err; v.Status.Foreground = Ui.R("Red"); return; }
                v.Data = data; v.Day = from; while (v.Day.DayOfWeek == DayOfWeek.Saturday || v.Day.DayOfWeek == DayOfWeek.Sunday) v.Day = v.Day.AddDays(1);
                var notBefore = Snap.On ? DateTime.MinValue : Cal.Now;
                v.Slots = FreeBusy.Suggest(data, from, 7, TimeSpan.FromMinutes(Minutes(v)), notBefore); if (v.Invite != null) v.Invite.IsEnabled = v.Slots.Count > 0;   // 1.8
                var unknown = data.Where(d => d.Error != null).Select(d => d.Who).ToList();
                v.Status.Text = (v.Slots.Count == 0 ? "No time that week suits everyone - try another week or a shorter meeting." : v.Slots.All(s => s.BusyCount == 0) ? "Times when everyone's free:" : "Nobody's free at the same time - these suit the most people:")
                    + (unknown.Count > 0 ? "  (" + string.Join(", ", unknown) + (unknown.Count == 1 ? " doesn't" : " don't") + " share free/busy times with you.)" : "");
                v.Status.Foreground = Ui.R(v.Slots.Count == 0 ? "Amber" : "Text");
                Draw(v, choose);
            };
            if (Snap.On && SnapData != null) { done(SnapData, null); return; }
            var till = from.AddDays(7);
            Task.Factory.StartNew(() => FreeBusy.Query(acc, ask, Cal.ToUtc(from, Cal.Zone).UtcDateTime, Cal.ToUtc(till, Cal.Zone).UtcDateTime)).ContinueWith(t =>
            {
                if (t.Exception != null) done(null, "Couldn't get free/busy times: " + t.Exception.InnerException.Message); else done(t.Result, null);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        static readonly int GridFrom = 8, GridTo = 18;   // the grid shows 08:00 - 18:00, half an hour a cell
        static void Draw(View v, Action<SlotPick> choose)
        {
            v.Results.Children.Clear(); var ci = CalUi.Ci;
            // suggested times first (they're what you came for)
            var sug = new WrapPanel { Margin = new Thickness(-4, 0, 0, 10) };
            foreach (var s0 in v.Slots)
            {
                var s = s0; var b = Ui.Btn(s.Start.ToString("ddd d MMM", ci) + "  " + s.Start.ToString("HH:mm", ci) + " - " + s.End.ToString("HH:mm", ci), () => choose(s), s == v.Slots[0] && s.BusyCount == 0);
                b.Margin = new Thickness(4, 0, 4, 6); b.ToolTip = s.BusyCount == 0 ? "Everyone's free - use this time" : "Busy then: " + string.Join(", ", s.Busy);
                sug.Children.Add(b);
            }
            v.Results.Children.Add(sug);
            // day chips
            var days = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) }; var from = WeekStart(v);
            for (int d = 0; d < 7; d++)
            {
                var day = from.AddDays(d); if (day.DayOfWeek == DayOfWeek.Saturday || day.DayOfWeek == DayOfWeek.Sunday) continue;
                var dd = day; var chip = new ToggleButton { Style = Ui.S("Chip"), Content = day.ToString("ddd d", ci), IsChecked = day == v.Day, Margin = new Thickness(0, 0, 6, 0) };
                chip.Click += (o, e) => { v.Day = dd; Draw(v, choose); }; days.Children.Add(chip);
            }
            v.Results.Children.Add(days);
            // the grid: a row per person, a column per half hour
            int cells = (GridTo - GridFrom) * 2; var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            for (int i = 0; i < cells; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 10 });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int h = GridFrom; h < GridTo; h += 2) { var t = Ui.Muted(h.ToString("00") + ":00", 10.5); t.Margin = new Thickness(1, 0, 0, 3); Grid.SetColumn(t, 1 + (h - GridFrom) * 2); Grid.SetColumnSpan(t, 4); g.Children.Add(t); }
            var people = v.Data ?? new List<Availability>(); int r = 1;
            Action<string, Func<DateTime, DateTime, string>> addRow = (name, status) =>
            {
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });
                var n = Ui.T(name, 12, false, Ui.R("Text")); n.TextTrimming = TextTrimming.CharacterEllipsis; n.TextWrapping = TextWrapping.NoWrap; n.VerticalAlignment = VerticalAlignment.Center; n.ToolTip = name; n.Margin = new Thickness(0, 0, 8, 0);
                Grid.SetRow(n, r); g.Children.Add(n);
                for (int i = 0; i < cells; i++)
                {
                    var s = v.Day.AddHours(GridFrom).AddMinutes(30 * i); var st = status(s, s.AddMinutes(30));
                    var cell = new Border { Margin = new Thickness(0.5, 2, 0.5, 2), CornerRadius = new CornerRadius(2), ToolTip = name + ", " + s.ToString("HH:mm", ci) + ": " + Word(st) };
                    cell.Background = Ui.R(Swatch(st)); cell.Opacity = Strength(st);
                    if (FreeBusy.Work != null ? !FreeBusy.Work(s.Date).Any(wr => wr[0] <= (s - s.Date).TotalMinutes && (s - s.Date).TotalMinutes < wr[1]) : s.Hour < FreeBusy.DayStart || s.Hour >= FreeBusy.DayEnd) cell.Opacity *= 0.55;   // outside working hours
                    Grid.SetRow(cell, r); Grid.SetColumn(cell, 1 + i); g.Children.Add(cell);
                }
                r++;
            };
            foreach (var p0 in people) { var p = p0; addRow(p.Who, (s, e) => FreeBusy.StatusAt(p, s, e)); }
            addRow("Everyone", (s, e) => { var k = people.Where(p => p.Error == null).ToList(); return k.Count == 0 ? "unknown" : k.Any(p => FreeBusy.StatusAt(p, s, e) == "busy") ? "busy" : k.Any(p => FreeBusy.StatusAt(p, s, e) == "tentative") ? "tentative" : "free"; });
            // the suggested times on this day, outlined (ones that don't overlap an outline already drawn)
            var drawn = new List<SlotPick>();
            foreach (var s in v.Slots.Where(x => x.Start.Date == v.Day))
            {
                if (drawn.Any(d => d.Start < s.End && d.End > s.Start)) continue; drawn.Add(s);
                int c0 = (int)((s.Start - v.Day.AddHours(GridFrom)).TotalMinutes / 30), n = (int)((s.End - s.Start).TotalMinutes / 30);
                if (c0 < 0 || c0 + n > cells) continue;
                var o = new Border { BorderBrush = Ui.R("Green"), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(4), IsHitTestVisible = false };
                Grid.SetRow(o, 1); Grid.SetRowSpan(o, r - 1); Grid.SetColumn(o, 1 + c0); Grid.SetColumnSpan(o, n); g.Children.Add(o);
            }
            v.Results.Children.Add(new Border { Child = g, Background = Ui.R("Panel"), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10) });
            var key = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var k in new[] { new[] { "free", "Free" }, new[] { "tentative", "Maybe" }, new[] { "busy", "Busy" }, new[] { "unknown", "Not shared" }, new[] { "suggested", "Suggested" } })
            {
                var sw = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
                if (k[0] == "suggested") { sw.BorderBrush = Ui.R("Green"); sw.BorderThickness = new Thickness(2); } else { sw.Background = Ui.R(Swatch(k[0])); sw.Opacity = Strength(k[0]); }
                var t = Ui.Muted(k[1], 11); t.Margin = new Thickness(0, 0, 14, 0); t.VerticalAlignment = VerticalAlignment.Center;
                key.Children.Add(sw); key.Children.Add(t);
            }
            v.Results.Children.Add(key);
        }
        static string Swatch(string st) { return st == "busy" ? "Red" : st == "tentative" ? "Amber" : st == "unknown" ? "Muted" : "Green"; }
        static double Strength(string st) { return st == "busy" ? 0.85 : st == "tentative" ? 0.75 : st == "unknown" ? 0.22 : 0.3; }
        static string Word(string st) { return st == "busy" ? "busy" : st == "tentative" ? "maybe busy" : st == "unknown" ? "not shared" : "free"; }
        // "With: ..." for the event's notes
        public static string WithLine(List<string> people) { return people.Count == 0 ? null : "With: " + string.Join(", ", people); }
        public static string AddWith(string notes, List<string> people)
        {
            var w = WithLine(people); if (w == null) return notes;
            var lines = (notes ?? "").Replace("\r\n", "\n").Split('\n').Where(l => !l.StartsWith("With: ")).ToList();
            var rest = string.Join("\n", lines).Trim();
            return rest.Length == 0 ? w : w + "\n" + rest;
        }

        public static DateTime SnapFill()
        {
            var d = Cal.Now.Date; while (d.DayOfWeek != DayOfWeek.Monday) d = d.AddDays(1);
            Func<int, double, double, BusyTime> b = (day, h1, h2) => new BusyTime { Start = Cal.ToUtc(d.AddDays(day).AddHours(h1), Cal.Zone).UtcDateTime, End = Cal.ToUtc(d.AddDays(day).AddHours(h2), Cal.Zone).UtcDateTime };
            SnapData = new List<Availability> {
                new Availability { Who = "alex.rivera@example.com", Busy = { b(0, 9, 10), b(0, 13, 14.5), b(1, 11, 12) } },
                new Availability { Who = "sam.lee@example.com", Busy = { b(0, 10, 11.5), b(0, 15, 16), new BusyTime { Start = b(1, 9, 10).Start, End = b(1, 9, 10).End, Status = "tentative" } } },
                new Availability { Who = "priya@example.com", Busy = { b(0, 8.5, 9.5), b(0, 14, 15) } },
                new Availability { Who = "jordan@partner.example", Error = "not shared" } };
            SnapPeople = "sam.lee@example.com, priya@example.com, jordan@partner.example";
            return d;
        }
    }

    // ---------------- calendar page / event editor hooks
    public static class FindTimeUi
    {
        // from the calendar page: pick a time, then a new event opens with it
        public static void FromCalendar(MainWindow w, CalendarPage page, DateTime around)
        {
            FindTime.Open(w, Snap.On ? FindTime.SnapPeople : "", around, (s, e, people) => page.NewEventAt(s, e, FindTime.AddWith(null, people)));
        }
        // from the event editor: fill the start / end fields
        public static void FromEditor(Window owner, EventEditor.Form f)
        {
            var w = (owner as MainWindow) ?? (owner != null ? owner.Owner as MainWindow : null); if (w == null) return;
            DateTime d; DateTime? around = DateTime.TryParseExact((f.StartDate.Text ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : (DateTime?)null;
            var who = FindTime.Who(string.Join(",", (f.Notes.Text ?? "").Replace("\r\n", "\n").Split('\n').Where(l => l.StartsWith("With: ")).Select(l => l.Substring(6))));
            if (f.People != null) who = f.People.Where(x => !x.Room).Select(x => x.Email).Concat(who).Distinct(StringComparer.OrdinalIgnoreCase).ToList();   // 1.8: the meeting's people
            FindTime.Open(w, string.Join(", ", who), around, (s, e, people) =>
            {
                var ci = CultureInfo.InvariantCulture; f.AllDay.IsChecked = false;
                f.StartDate.Text = s.ToString("yyyy-MM-dd", ci); f.StartTime.Text = s.ToString("HH:mm", ci); f.EndDate.Text = e.ToString("yyyy-MM-dd", ci); f.EndTime.Text = e.ToString("HH:mm", ci);
                f.StartTime.Visibility = f.EndTime.Visibility = Visibility.Visible;
                if (f.People != null) { foreach (var pp in people) if (!f.People.Any(x => string.Equals(x.Email, pp, StringComparison.OrdinalIgnoreCase))) f.People.Add(new CalPerson { Email = pp.ToLowerInvariant(), Status = "NEEDS-ACTION" }); if (f.RedrawPeople != null) f.RedrawPeople(); }   // 1.8
                else f.Notes.Text = FindTime.AddWith(f.Notes.Text, people);
            });
        }
    }
}
