// Hallow Email 1.4 tests: the calendar - repeating events (RRULE + exceptions), time zones and daylight saving, .ics in and out,
// edits ("just this one / all events"), reminders and catching up, invites on the calendar, search, and two-way sync with a fake
// CalDAV server and fake Google Calendar / Microsoft Graph endpoints on 127.0.0.1 (tests\FakeCal140.cs). Made-up data only.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MimeKit;

namespace HallowEmail.Tests
{
    public static partial class Run
    {
        static CalEvent Ev140(CalStore s, string title, DateTime start, double hours, string cal = "local", Action<CalEvent> f = null)
        {
            var e = new CalEvent { Summary = title, CalendarId = cal }; e.StartWall = start; e.EndWall = start.AddHours(hours);
            if (f != null) f(e); return s.Add(e);
        }
        static List<DateTime> Starts140(string rule, DateTime start, int max = 50) { return Rrule.Starts(rule, start, start.AddYears(6), Invites.LocalZone).Take(max).ToList(); }
        static string D140(IEnumerable<DateTime> l) { return string.Join(",", l.Select(d => d.ToString("yyyy-MM-dd HH:mm"))); }

        public static void Tests140()
        {
            var keepZone = Invites.LocalZone; var keepClock = Cal.Clock; var keepCur = Cal.Current;
            Invites.LocalZone = London; var now = new DateTime(2026, 12, 7, 9, 0, 0); Cal.Clock = () => now;
            try
            {
                foreach (var t in new Action[] { RruleTests140, ZoneTests140, IcsTests140, StoreTests140, () => ReminderTests140(ref now), InviteTests140, SearchTests140, CalDavTests140, GoogleTests140, GraphTests140, AuthTests140, EngineTests140 })
                {
                    try { t(); } catch (Exception e) { Ok(false, "1.4 " + t.Method.Name + " threw " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace); }
                }
            }
            finally { Invites.LocalZone = keepZone; Cal.Clock = keepClock; Cal.Current = keepCur; }
        }

        // ---------------- repeating events
        static void RruleTests140()
        {
            var mon = new DateTime(2026, 12, 7, 9, 0, 0);
            Eq("2026-12-07 09:00,2026-12-09 09:00,2026-12-11 09:00,2026-12-14 09:00,2026-12-16 09:00", D140(Starts140("FREQ=WEEKLY;BYDAY=MO,WE,FR;COUNT=5", mon)), "1.4 rrule: weekly on Mon/Wed/Fri, 5 times");
            Eq("2027-01-31 10:00,2027-03-31 10:00,2027-05-31 10:00", D140(Starts140("FREQ=MONTHLY;COUNT=3", new DateTime(2027, 1, 31, 10, 0, 0))), "1.4 rrule: monthly on the 31st skips months without one");
            Eq("2026-12-25 12:00,2027-01-29 12:00,2027-02-26 12:00", D140(Starts140("FREQ=MONTHLY;BYDAY=-1FR;COUNT=3", new DateTime(2026, 12, 25, 12, 0, 0))), "1.4 rrule: the last Friday of the month");
            Eq("2026-12-08 18:00,2027-01-12 18:00,2027-02-09 18:00", D140(Starts140("FREQ=MONTHLY;BYDAY=2TU;COUNT=3", new DateTime(2026, 12, 8, 18, 0, 0))), "1.4 rrule: the 2nd Tuesday");
            Eq("2028-02-29 00:00,2032-02-29 00:00", D140(Starts140("FREQ=YEARLY;COUNT=2", new DateTime(2028, 2, 29))), "1.4 rrule: yearly on 29 February only in leap years");
            Eq("2026-12-07 09:00,2026-12-21 09:00,2027-01-04 09:00", D140(Starts140("FREQ=WEEKLY;INTERVAL=2;COUNT=3", mon)), "1.4 rrule: every 2 weeks");
            Eq("2026-12-07 09:00,2026-12-08 09:00,2026-12-09 09:00", D140(Starts140("FREQ=DAILY;UNTIL=20261209T090000", mon)), "1.4 rrule: UNTIL is inclusive");
            Eq("2026-12-11 09:00,2026-12-14 09:00", D140(Starts140("FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR", new DateTime(2026, 12, 11, 9, 0, 0)).Take(2)), "1.4 rrule: daily on weekdays skips the weekend");
            Eq("2026-12-31 17:00,2027-01-29 17:00,2027-02-26 17:00", D140(Starts140("FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1;COUNT=3", new DateTime(2026, 12, 31, 17, 0, 0))), "1.4 rrule: the last weekday of the month (BYSETPOS)");
            Eq("2026-12-07 09:00,2026-12-08 09:00", D140(Starts140("FREQ=DAILY;UNTIL=20261208", mon)), "1.4 rrule: a date-only UNTIL includes that day");
            Eq("Every week on Mon, Wed, Fri, 5 times", Rrule.Describe("FREQ=WEEKLY;BYDAY=MO,WE,FR;COUNT=5", mon), "1.4 rrule: described in words");
            Eq("Every weekday", Rrule.Describe("FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR", mon), "1.4 rrule: every weekday");
            Eq("Every month on the last Friday", Rrule.Describe("FREQ=MONTHLY;BYDAY=-1FR", mon), "1.4 rrule: last Friday in words");
            Eq("Every 2 weeks on Mon, until 31 Mar 2027", Rrule.Describe("FREQ=WEEKLY;INTERVAL=2;BYDAY=MO;UNTIL=20270331T235959", mon), "1.4 rrule: interval and end in words");
            Eq("FREQ=MONTHLY;BYDAY=-1FR", Rrule.Build("MONTHLY", 1, null, "weekday", new DateTime(2026, 12, 25), null, null), "1.4 rrule: \"the last Friday\" built from a date in the last week");
            Eq("FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,TH;COUNT=4", Rrule.Build("WEEKLY", 2, new[] { DayOfWeek.Thursday, DayOfWeek.Monday }, null, mon, 4, null), "1.4 rrule: weekly rule built, Monday first");
        }

        // ---------------- time zones and daylight saving
        static void ZoneTests140()
        {
            var s = new CalStore(null);
            var weekly = Ev140(s, "Swim", new DateTime(2026, 3, 23, 9, 0, 0), 1, "local", e => e.Rrule = "FREQ=WEEKLY;COUNT=3");
            var occ = s.Between(Cal.ToUtc(new DateTime(2026, 3, 20), London), Cal.ToUtc(new DateTime(2026, 4, 10), London));
            Eq("09:00 UTC, 08:00 UTC, 08:00 UTC", string.Join(", ", occ.Select(o => o.Start.UtcDateTime.ToString("HH:mm") + " UTC")), "1.4 zones: a weekly 09:00 stays 09:00 on the clock across the change to summer time");
            Ok(occ.All(o => o.LocalStart.Hour == 9), "1.4 zones: and shows at 09:00 every week");
            Eq(new DateTime(2026, 3, 29, 1, 0, 0), Cal.ToUtc(new DateTime(2026, 3, 29, 1, 30, 0), London).UtcDateTime.AddMinutes(-30), "1.4 zones: 01:30 on the morning the clocks go forward (doesn't exist) becomes 02:30");
            var ny = Ev140(s, "NY call", new DateTime(2026, 11, 24, 10, 0, 0), 1, "local", e => e.TzId = "America/New_York");
            var o1 = s.Day(new DateTime(2026, 11, 24)).First(o => o.Ev == ny);
            Eq("15:00", o1.LocalStart.ToString("HH:mm"), "1.4 zones: 10:00 in New York shows at 15:00 in London");
            var u = Ev140(s, "UTC thing", new DateTime(2026, 7, 1, 12, 0, 0), 1, "local", e => e.TzId = "UTC");
            Eq("13:00", s.Day(new DateTime(2026, 7, 1)).First(o => o.Ev == u).LocalStart.ToString("HH:mm"), "1.4 zones: 12:00 UTC in summer shows at 13:00 in London");
            var nyWeekly = Ev140(s, "NY weekly", new DateTime(2026, 3, 2, 10, 0, 0), 1, "local", e => { e.TzId = "Eastern Standard Time"; e.Rrule = "FREQ=WEEKLY;COUNT=5"; });
            var nyo = s.Between(Cal.ToUtc(new DateTime(2026, 3, 1), London), Cal.ToUtc(new DateTime(2026, 4, 1), London)).Where(o => o.Ev == nyWeekly).Select(o => o.LocalStart.ToString("HH:mm")).ToList();
            Eq("15:00,14:00,14:00,14:00,15:00", string.Join(",", nyo), "1.4 zones: a New York meeting moves an hour for London in the weeks the two countries change clocks on different dates");
            var allDay = Ev140(s, "Holiday", new DateTime(2026, 8, 3), 0, "local", e => { e.AllDay = true; e.EndWall = new DateTime(2026, 8, 5); });
            Eq(2, s.Between(Cal.ToUtc(new DateTime(2026, 8, 1), London), Cal.ToUtc(new DateTime(2026, 8, 10), London)).Where(o => o.Ev == allDay).Select(o => (int)(o.LocalEnd - o.LocalStart).TotalDays).FirstOrDefault(), "1.4 zones: an all-day event keeps its days");
            // moving by drag works in your own clock even across the change
            var mv = Ev140(s, "Move me", new DateTime(2026, 3, 28, 10, 0, 0), 1);
            CalStore.Shift(mv, TimeSpan.FromDays(1), TimeSpan.FromDays(1)); Eq("2026-03-29T10:00:00", mv.Start, "1.4 zones: dragging to the next day keeps 10:00 across the clock change");
            CalStore.Shift(ny, TimeSpan.FromHours(1), TimeSpan.FromHours(1)); Eq("2026-11-24T11:00:00", ny.Start, "1.4 zones: an event in another zone moves by the same hour in its own zone");
        }

        // ---------------- .ics
        static void IcsTests140()
        {
            var s = new CalStore(null);
            var m = Ev140(s, "Book club; \"North\", with notes", new DateTime(2026, 12, 3, 19, 30, 0), 2, "local", e => { e.Rrule = "FREQ=MONTHLY;BYDAY=1TH"; e.Location = "Riley's, flat 2"; e.Description = "Bring: snacks\nRead chapters 1-4"; e.Reminders = new List<int> { 30 }; e.TzId = "Europe/London"; e.Attendees.Add(new CalPerson { Email = "riley@example.org", Name = "Riley", Status = "ACCEPTED" }); });
            var occ = s.Between(Cal.ToUtc(new DateTime(2027, 1, 1), London), Cal.ToUtc(new DateTime(2027, 3, 1), London));
            s.EditOne(occ[0], x => { x.StartWall = x.StartWall.AddHours(1); x.EndWall = x.EndWall.AddHours(1); x.Summary = "Book club (late)"; });
            s.DeleteOne(occ[1]);
            var ics = CalIcs.ToIcs(m, s.ExceptionsOf(m));
            Ok(ics.Contains("RRULE:FREQ=MONTHLY;BYDAY=1TH") && ics.Contains("EXDATE;TZID=Europe/London:20270204T193000") && ics.Contains("RECURRENCE-ID;TZID=Europe/London:20270107T193000"), "1.4 ics: the rule, the day left out and the changed meeting are written");
            Ok(ics.Contains("BEGIN:VTIMEZONE") && ics.Contains("TZID:Europe/London") && ics.Contains("BYMONTH=3;BYDAY=-1SU") && ics.Contains("BYMONTH=10;BYDAY=-1SU"), "1.4 ics: a VTIMEZONE with London's rules");
            Ok(ics.Contains("SUMMARY:Book club\\; \"North\"\\, with notes") && ics.Contains("TRIGGER:-PT30M") && ics.Contains("ATTENDEE;CN=\"Riley\";PARTSTAT=ACCEPTED:mailto:riley@example.org"), "1.4 ics: escaped text, the reminder and people");
            var back = CalIcs.Parse(ics);
            Eq(1, back.Count, "1.4 ics: read back as one series"); var bm = back[0].Master;
            Ok(bm.Summary == m.Summary && bm.Location == m.Location && bm.Description == m.Description && bm.Rrule == m.Rrule && bm.Start == m.Start && bm.TzId == "Europe/London", "1.4 ics: the series reads back the same");
            Ok(bm.ExDates.SequenceEqual(new[] { "2027-02-04T19:30:00" }) && bm.Reminders.SequenceEqual(new[] { 30 }) && bm.Attendees.Count == 1, "1.4 ics: day left out, reminder and people read back");
            var bx = back[0].Events.FirstOrDefault(e => e.RecurrenceId != null);
            Ok(bx != null && bx.RecurrenceId == "2027-01-07T19:30:00" && bx.Start == "2027-01-07T20:30:00" && bx.Summary == "Book club (late)", "1.4 ics: the changed meeting reads back");
            // a zone only the file knows ("Office Time", +1 / +2) becomes UTC; floating and all-day
            var odd = Ics("PUBLISH", "UID:o1@example.org\r\nDTSTART;TZID=Office Time:20260715T100000\r\nDTEND;TZID=Office Time:20260715T110000\r\nSUMMARY:Odd zone\r\n", OfficeZone);
            var oe = CalIcs.Parse(odd)[0].Master; Ok(oe.TzId == "UTC" && oe.Start == "2026-07-15T08:00:00" && oe.End == "2026-07-15T09:00:00", "1.4 ics: a zone only described in the file is turned into UTC (" + oe.Start + ")");
            var fl = CalIcs.Parse(Ics(null, "UID:f1@example.org\r\nDTSTART:20261210T090000\r\nDURATION:PT45M\r\nSUMMARY:Floating\r\n"))[0].Master;
            Ok(fl.TzId == null && fl.Start == "2026-12-10T09:00:00" && fl.End == "2026-12-10T09:45:00", "1.4 ics: a floating time with a DURATION");
            var ad = CalIcs.Parse(Ics(null, "UID:a1@example.org\r\nDTSTART;VALUE=DATE:20261224\r\nDTEND;VALUE=DATE:20261227\r\nSUMMARY:Christmas\r\n"))[0].Master;
            Ok(ad.AllDay && ad.Start == "2026-12-24T00:00:00" && ad.End == "2026-12-27T00:00:00", "1.4 ics: an all-day event over three days");
            var cancel = CalIcs.Parse(Ics("CANCEL", "UID:c1@example.org\r\nDTSTART:20261210T090000Z\r\nSUMMARY:Gone\r\n"))[0].Master;
            Ok(cancel.Cancelled && cancel.TzId == "UTC", "1.4 ics: METHOD:CANCEL marks the event cancelled");
            // export / import
            var s2 = new CalStore(null);
            Ev140(s, "Dentist", new DateTime(2026, 12, 9, 16, 30, 0), 0.75);
            var all = CalIcs.Export(s, new[] { "local" });
            Ok(all.StartsWith("BEGIN:VCALENDAR") && all.TrimEnd().EndsWith("END:VCALENDAR") && Regex140(all, "BEGIN:VCALENDAR") == 1 && Regex140(all, "BEGIN:VEVENT") == 3, "1.4 ics: export writes one calendar with every event");
            var n = CalIcs.Import(s2, all, "local");
            Eq(s.Data.Events.Count(e => e.MasterId == null), n, "1.4 ics: import reads every series back");
            Eq(s.Data.Events.Count, s2.Data.Events.Count, "1.4 ics: with its changed meetings");
            Eq(n, CalIcs.Import(s2, all, "local"), "1.4 ics: importing the same file again..."); Eq(s.Data.Events.Count, s2.Data.Events.Count, "1.4 ics: ...replaces instead of doubling (same UID)");
        }
        static string Dump140(FakeWeb w) { lock (w.Log) return " [" + string.Join(" | ", w.Log.Select(r => r.Method + " " + r.Path + r.Query + " IM=" + r.H("If-Match") + " " + (r.Body.Length > 200 ? r.Body.Substring(0, 200) : r.Body))) + "]"; }
        static int Regex140(string s, string what) { int n = 0, i = 0; while ((i = s.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; } return n; }

        // ---------------- edits: one, all, delete, the offline queue flags
        static void StoreTests140()
        {
            var path = Path.Combine(Out, "cal140", "calendar.bin"); Directory.CreateDirectory(Path.GetDirectoryName(path));
            var s = new CalStore(path);
            s.Data.Calendars.Add(new CalCalendar { Id = "r1", Account = "a1", Kind = "caldav", Name = "Remote", RemoteId = "http://x/" });
            var l = Ev140(s, "Local", new DateTime(2026, 12, 8, 10, 0, 0), 1);
            Ok(!l.Dirty && l.Uid.EndsWith("@hallow-email") && l.Status == "CONFIRMED", "1.4 store: an event on this PC has nothing to send");
            var r = Ev140(s, "Remote", new DateTime(2026, 12, 8, 12, 0, 0), 1, "r1");
            Ok(r.Dirty, "1.4 store: an event on a server calendar waits to be sent (Dirty)");
            var series = Ev140(s, "Standup", new DateTime(2026, 12, 7, 9, 30, 0), 0.25, "local", e => e.Rrule = "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR");
            var week = s.Between(Cal.ToUtc(new DateTime(2026, 12, 7), London), Cal.ToUtc(new DateTime(2026, 12, 12), London)).Where(o => o.Master == series).ToList();
            Eq(5, week.Count, "1.4 store: five standups in the week");
            var x = s.EditOne(week[2], e => { e.StartWall = e.StartWall.AddMinutes(30); e.EndWall = e.EndWall.AddMinutes(30); });
            var week2 = s.Between(Cal.ToUtc(new DateTime(2026, 12, 7), London), Cal.ToUtc(new DateTime(2026, 12, 12), London)).Where(o => o.Master == series).ToList();
            Ok(x.MasterId == series.Id && x.RecurrenceId == "2026-12-09T09:30:00" && week2.Count == 5 && week2[2].LocalStart.ToString("HH:mm") == "10:00" && week2[1].LocalStart.ToString("HH:mm") == "09:30", "1.4 store: \"just this one\" moves only Wednesday");
            s.EditAll(week2[0], e => e.Summary = "Daily standup");
            Ok(series.Summary == "Daily standup" && series.Sequence == 1, "1.4 store: \"all events\" changes the series (and its SEQUENCE)");
            s.DeleteOne(week2[3]);
            var week3 = s.Between(Cal.ToUtc(new DateTime(2026, 12, 7), London), Cal.ToUtc(new DateTime(2026, 12, 12), London)).Where(o => o.Master == series).ToList();
            Ok(week3.Count == 4 && series.ExDates.Contains("2026-12-10T09:30:00"), "1.4 store: deleting one meeting leaves that day out");
            s.Delete(x); Ok(series.ExDates.Contains("2026-12-09T09:30:00") && s.Get(x.Id) == null, "1.4 store: deleting a changed meeting leaves its day out too");
            r.RemoteId = "http://x/r.ics"; r.Dirty = false; s.Delete(r);
            Ok(s.Get(r.Id) != null && r.PendingDelete && r.Dirty && s.Day(new DateTime(2026, 12, 8)).All(o => o.Ev != r), "1.4 store: deleting a synced event hides it until the server has been told");
            s.Delete(l); Ok(s.Get(l.Id) == null, "1.4 store: deleting a local event removes it");
            s.Save();
            Ok(!Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("standup"), "1.4 store: calendar.bin is encrypted");
            var again = new CalStore(path);
            Ok(again.Data.Events.Count == s.Data.Events.Count && again.Get(series.Id).Summary == "Daily standup" && again.Data.Calendars.Any(c => c.Id == "local" && c.Name == "On this PC"), "1.4 store: read back after a restart, with \"On this PC\"");
            var hidden = new CalStore(null); var hc = new CalCalendar { Id = "h", Name = "Hidden", Hidden = true }; hidden.Data.Calendars.Add(hc); Ev140(hidden, "Secret", new DateTime(2026, 12, 8, 9, 0, 0), 1, "h");
            Ok(hidden.Day(new DateTime(2026, 12, 8)).Count == 0 && hidden.Between(Cal.ToUtc(new DateTime(2026, 12, 8), London), Cal.ToUtc(new DateTime(2026, 12, 9), London), true).Count == 1, "1.4 store: hidden calendars don't show");
        }

        // ---------------- reminders and the heads-up
        static void ReminderTests140(ref DateTime now)
        {
            var s = new CalStore(null);
            var a = Ev140(s, "Dentist", new DateTime(2026, 12, 7, 10, 0, 0), 1, "local", e => e.Reminders = new List<int> { 15 });
            var due = CalReminders.Check(s, new DateTime(2026, 12, 7, 9, 40, 0), new DateTime(2026, 12, 7, 9, 45, 0));
            Ok(due.Count == 1 && due[0].Occ.Ev == a && due[0].Minutes == 15 && !due[0].Late, "1.4 reminders: due 15 minutes before");
            CalReminders.MarkDone(s, due, new DateTime(2026, 12, 7, 9, 45, 0));
            Eq(0, CalReminders.Check(s, new DateTime(2026, 12, 7, 9, 40, 0), new DateTime(2026, 12, 7, 9, 46, 0)).Count, "1.4 reminders: shown once only");
            // closed overnight: the meeting at 09:00 still running at 09:20 is caught up (late); yesterday's isn't
            Ev140(s, "Yesterday", new DateTime(2026, 12, 6, 15, 0, 0), 1, "local", e => e.Reminders = new List<int> { 10 });
            var running = Ev140(s, "Running", new DateTime(2026, 12, 8, 9, 0, 0), 1, "local", e => e.Reminders = new List<int> { 10 });
            var later = Ev140(s, "Later", new DateTime(2026, 12, 8, 11, 0, 0), 1, "local", e => e.Reminders = new List<int> { 10 });
            var declined = Ev140(s, "Declined", new DateTime(2026, 12, 8, 9, 10, 0), 1, "local", e => { e.Reminders = new List<int> { 5 }; e.MyStatus = "DECLINED"; });
            var cancelled = Ev140(s, "Cancelled", new DateTime(2026, 12, 8, 9, 10, 0), 1, "local", e => { e.Reminders = new List<int> { 5 }; e.Status = "CANCELLED"; });
            var catchUp = CalReminders.Check(s, new DateTime(2026, 12, 7, 18, 0, 0), new DateTime(2026, 12, 8, 9, 20, 0));
            Ok(catchUp.Count == 1 && catchUp[0].Occ.Ev == running && catchUp[0].Late, "1.4 reminders: at start, a missed reminder for a meeting still going shows (marked late)");
            Ok(!catchUp.Any(d => d.Occ.Ev == later || d.Occ.Ev == declined || d.Occ.Ev == cancelled), "1.4 reminders: not early, not declined, not cancelled");
            Eq(0, CalReminders.Check(s, new DateTime(2026, 11, 1), new DateTime(2026, 12, 6, 15, 30, 0)).Count(d => d.Occ.Ev.Summary == "Dentist"), "1.4 reminders: catch-up looks back two days at most");
            var series = Ev140(s, "Standup", new DateTime(2026, 12, 7, 9, 30, 0), 0.25, "local", e => { e.Rrule = "FREQ=DAILY"; e.Reminders = new List<int> { 5, 1 }; });
            var two = CalReminders.Check(s, new DateTime(2026, 12, 9, 9, 20, 0), new DateTime(2026, 12, 9, 9, 29, 30));
            Ok(two.Count(d => d.Occ.Master == series) == 1 && two.First(d => d.Occ.Master == series).Minutes == 1, "1.4 reminders: one toast per meeting even with two reminders");
            var allDay = Ev140(s, "Birthday", new DateTime(2026, 12, 10), 0, "local", e => { e.AllDay = true; e.EndWall = new DateTime(2026, 12, 11); e.Reminders = new List<int> { 0 }; });
            Ok(CalReminders.Check(s, new DateTime(2026, 12, 9, 23, 59, 0), new DateTime(2026, 12, 10, 0, 1, 0)).Any(d => d.Occ.Ev == allDay), "1.4 reminders: an all-day reminder at midnight of the day");
            // heads-up and next up
            Ok(CalReminders.HeadsUp(s, new DateTime(2026, 12, 8, 10, 52, 0)) != null && CalReminders.HeadsUp(s, new DateTime(2026, 12, 8, 10, 52, 0)).Ev == later, "1.4 heads-up: a meeting in 8 minutes");
            Ok(CalReminders.HeadsUp(s, new DateTime(2026, 12, 8, 10, 40, 0)) == null, "1.4 heads-up: nothing 20 minutes before");
            var next = CalReminders.NextUp(s, new DateTime(2026, 12, 8, 9, 20, 0), 2);
            Ok(next.Count > 0 && next[0].Ev == running && next.Any(o => o.Ev == later) && !next.Any(o => o.Ev.Cancelled), "1.4 next up: what's on now first, then later today (" + string.Join(", ", next.Select(o => o.Ev.Summary)) + ")");
            Ok(next.Any(o => o.Ev == allDay) || next.Any(o => o.Master == series && o.LocalStart.Date == new DateTime(2026, 12, 9)), "1.4 next up: then the next ones after today");
            now = new DateTime(2026, 12, 7, 9, 0, 0);
        }

        // ---------------- invites on the calendar
        static void InviteTests140()
        {
            var s = new CalStore(null); s.Data.Calendars.Add(new CalCalendar { Id = "w", Account = "acc-w", Kind = "caldav", Name = "Work", RemoteId = "http://x/" });
            var req = Ics("REQUEST", NyEvent);
            var e = CalInvites.Answered(s, req, "ACCEPTED", "acc-w");
            Ok(e != null && e.CalendarId == "w" && e.MyStatus == "ACCEPTED" && e.Uid == "inv-123@example.org" && e.TzId == "America/New_York" && e.Rrule == "FREQ=WEEKLY;COUNT=4" && e.Reminders.SequenceEqual(new[] { 15 }), "1.4 invites: Accept puts it on that account's calendar (in its own zone, repeating, 15-minute reminder)");
            Ok(e.Dirty, "1.4 invites: and it's queued for the account's server");
            Eq(4, s.Between(Cal.ToUtc(new DateTime(2026, 12, 1), London), Cal.ToUtc(new DateTime(2027, 1, 31), London)).Count(o => o.Master == e), "1.4 invites: four meetings");
            var other = CalInvites.Answered(s, req.Replace("inv-123", "inv-777"), "TENTATIVE", "nobody");
            Ok(other.CalendarId == "local" && other.MyStatus == "TENTATIVE", "1.4 invites: an account without a calendar uses \"On this PC\"");
            CalInvites.Answered(s, req, "TENTATIVE", "acc-w"); Ok(s.Data.Events.Count(x => x.Uid == "inv-123@example.org") == 1 && e.MyStatus == "TENTATIVE", "1.4 invites: answering again changes the answer, not a second copy");
            // the organiser moves it (SEQUENCE 3), then cancels it
            var moved = Ics("REQUEST", NyEvent.Replace("SEQUENCE:2", "SEQUENCE:3").Replace("T090000", "T110000").Replace("T100000", "T120000"));
            var said = CalInvites.Incoming(s, moved);
            Ok(said != null && e.Start == "2026-12-10T11:00:00" && e.Sequence == 3 && e.MyStatus == "TENTATIVE", "1.4 invites: the organiser's update moves it (" + said + ")");
            Ok(CalInvites.Incoming(s, moved) == null, "1.4 invites: the same update seen again changes nothing");
            Ok(CalInvites.Incoming(s, req) == null && e.Start == "2026-12-10T11:00:00", "1.4 invites: an older copy is ignored");
            var one = Ics("CANCEL", "UID:inv-123@example.org\r\nSEQUENCE:4\r\nRECURRENCE-ID;TZID=America/New_York:20261217T110000\r\nDTSTART;TZID=America/New_York:20261217T110000\r\nSUMMARY:Planning\r\n");
            CalInvites.Incoming(s, one);
            Ok(e.ExDates.Contains("2026-12-17T11:00:00") && !e.Cancelled, "1.4 invites: one meeting of the series cancelled");
            var cancel = Ics("CANCEL", NyEvent.Replace("SEQUENCE:2", "SEQUENCE:5"));
            Ok(CalInvites.Incoming(s, cancel) != null && e.Cancelled, "1.4 invites: the organiser cancels: marked cancelled, not deleted");
            Ok(CalInvites.Incoming(s, Ics("REQUEST", NyEvent.Replace("inv-123", "unknown-1"))) == null, "1.4 invites: an invite you haven't answered doesn't touch the calendar");
            CalInvites.Answered(s, req.Replace("inv-123", "inv-777"), "DECLINED", "nobody");
            Ok(s.ByUid("inv-777@example.org") == null, "1.4 invites: Decline takes it off the calendar");
            // the mail path: Worker.Fill sees an update for an event that's on the calendar
            Cal.Current = s; string noted = null; var keep = CalInvites.Noted; CalInvites.Noted = t => noted = t;
            var reopened = Ics("REQUEST", NyEvent.Replace("SEQUENCE:2", "SEQUENCE:6").Replace("SUMMARY:Planning\\, Q1", "SUMMARY:Planning\\, Q1 (new room)"));
            var it = Item("Jordan", "jordan@example.org", "Updated invitation"); Worker.Fill(it, new BodyView { Text = "updated", Calendar = reopened });
            Ok(it.HasInvite && e.Summary == "Planning, Q1 (new room)" && !e.Cancelled && noted != null && noted.Contains("updated"), "1.4 invites: an updated invite arriving by mail updates the calendar and says so");
            CalInvites.Noted = keep;
        }

        static void SearchTests140()
        {
            var s = new CalStore(null);
            Ev140(s, "Lunch with Sam", new DateTime(2026, 12, 8, 12, 30, 0), 1, "local", e => e.Location = "Lakeside Cafe");
            Ev140(s, "Planning", new DateTime(2026, 12, 9, 14, 0, 0), 1, "local", e => e.Attendees.Add(new CalPerson { Email = "priya@example.org", Name = "Priya Shah" }));
            Ev140(s, "Yoga", new DateTime(2026, 1, 5, 18, 0, 0), 1, "local", e => e.Rrule = "FREQ=WEEKLY");
            Eq("Lunch with Sam", string.Join(",", CalSearch.Find(s, "lakeside", Cal.Now).Select(o => o.Ev.Summary)), "1.4 search: by place");
            Eq("Planning", string.Join(",", CalSearch.Find(s, "priya", Cal.Now).Select(o => o.Ev.Summary)), "1.4 search: by person");
            var yoga = CalSearch.Find(s, "yoga", Cal.Now);
            Ok(yoga.Count == 3 && yoga.All(o => o.LocalStart >= Cal.Now), "1.4 search: a repeating event shows its next three, not every week");
            Eq(0, CalSearch.Find(s, "lunch yoga", Cal.Now).Count, "1.4 search: every word has to match");
        }

        // ---------------- CalDAV against the stand-in
        static Account DavAcc140(FakeCalDav f) { var a = new Account { Id = "dav1", Email = f.User, Preset = "custom", UserName = f.User, CalendarOn = true, CalDavUrl = f.Url }; Secrets.Set("pw:dav1", f.Pass); return a; }
        static void CalDavTests140()
        {
            var f = new FakeCalDav();
            try
            {
                f.Put("/cal/alex/home/", "dentist.ics", Ics(null, "UID:dentist-1@example.test\r\nDTSTART;TZID=Europe/London:20261209T163000\r\nDTEND;TZID=Europe/London:20261209T171500\r\nSUMMARY:Dentist\r\nLOCATION:Elm Street\r\n"));
                f.Put("/cal/alex/home/", "gym.ics", Ics(null, "UID:gym-1@example.test\r\nDTSTART:20261207T070000Z\r\nDTEND:20261207T080000Z\r\nRRULE:FREQ=WEEKLY;BYDAY=MO,WE\r\nSUMMARY:Gym\r\n") .Replace("END:VCALENDAR", "BEGIN:VEVENT\r\nUID:gym-1@example.test\r\nRECURRENCE-ID:20261209T070000Z\r\nDTSTART:20261209T080000Z\r\nDTEND:20261209T090000Z\r\nSUMMARY:Gym (late)\r\nEND:VEVENT\r\nEND:VCALENDAR"));
                f.Put("/cal/alex/shared/", "club.ics", Ics(null, "UID:club-1@example.test\r\nDTSTART;VALUE=DATE:20261212\r\nSUMMARY:Club day\r\n"));
                var s = new CalStore(null); var a = DavAcc140(f); var p = new CalDavProvider(a);
                Eq(f.Url, CalDavProvider.UrlFor(a), "1.4 caldav: the address set for the account");
                Eq("https://caldav.icloud.com/", CalDavProvider.UrlFor(new Account { Email = "x@icloud.com", Preset = "icloud" }), "1.4 caldav: iCloud's address");
                Eq("https://caldav.fastmail.com/", CalDavProvider.UrlFor(new Account { Email = "x@fastmail.com", Preset = "custom" }), "1.4 caldav: Fastmail's address from the email");
                Eq("https://example.org/.well-known/caldav", CalDavProvider.UrlFor(new Account { Email = "x@example.org", Preset = "custom" }), "1.4 caldav: otherwise the domain's well-known address");
                CalSync.SyncAccount(s, a, p);
                var cals = s.Calendars().Where(c => c.Account == "dav1").ToList();
                Ok(cals.Count == 2 && cals.Any(c => c.Name == "Home" && !c.ReadOnly && c.Color == "#3DBE8B") && cals.Any(c => c.Name == "Club (shared)" && c.ReadOnly) && !cals.Any(c => c.Name == "Tasks"), "1.4 caldav: found the calendars (principal -> home -> calendars), not the task list, read-only noted");
                var home = cals.First(c => c.Name == "Home");
                var dent = s.Data.Events.FirstOrDefault(e => e.Uid == "dentist-1@example.test");
                Ok(dent != null && dent.CalendarId == home.Id && dent.RemoteId == f.Url + "cal/alex/home/dentist.ics" && dent.ETag != null && !dent.Dirty, "1.4 caldav: events pulled with their address and ETag");
                var gym = s.Data.Events.First(e => e.Uid == "gym-1@example.test" && e.MasterId == null);
                Ok(s.ExceptionsOf(gym).Count == 1 && s.ExceptionsOf(gym)[0].Summary == "Gym (late)", "1.4 caldav: a series with its changed meeting");
                Ok(s.Data.Events.Any(e => e.Summary == "Club day" && e.AllDay), "1.4 caldav: the shared calendar's events too");
                // nothing changed: one PROPFIND per calendar, no REPORT
                f.W.Clear(); CalSync.SyncAccount(s, a, p);
                Eq(0, f.W.Count("REPORT"), "1.4 caldav: an unchanged calendar (same ctag) isn't downloaded again");
                // made here -> PUT (If-None-Match: *)
                var lunch = Ev140(s, "Lunch", new DateTime(2026, 12, 10, 12, 0, 0), 1, home.Id);
                f.W.Clear(); CalSync.SyncAccount(s, a, p);
                var put = f.W.Log.FirstOrDefault(r => r.Method == "PUT");
                Ok(put != null && put.H("If-None-Match") == "*" && put.Body.Contains("SUMMARY:Lunch") && put.Path.EndsWith(".ics"), "1.4 caldav: a new event is PUT (If-None-Match: *)");
                Ok(!lunch.Dirty && lunch.RemoteId != null && lunch.ETag != null || s.Data.Events.Any(e => e.Uid == lunch.Uid && !e.Dirty && e.ETag != null), "1.4 caldav: then it's no longer waiting, with the server's ETag");
                lunch = s.Data.Events.First(e => e.Uid == lunch.Uid && e.MasterId == null);
                // changed here -> PUT with If-Match
                lock (s.Lock) lunch.Location = "Cafe"; s.Update(lunch); var et = lunch.ETag;
                f.W.Clear(); CalSync.SyncAccount(s, a, p);
                put = f.W.Log.FirstOrDefault(r => r.Method == "PUT");
                Ok(put != null && put.H("If-Match") == et && f.Find(lunch.RemoteId.Replace(f.Url, "/")).Ics.Contains("LOCATION:Cafe"), "1.4 caldav: a change is PUT with If-Match");
                // changed on the server -> pulled
                var dHref = "/cal/alex/home/dentist.ics"; f.Put("/cal/alex/home/", "dentist.ics", f.Find(dHref).Ics.Replace("T163000", "T170000").Replace("T171500", "T174500"));
                CalSync.SyncAccount(s, a, p);
                dent = s.Data.Events.First(e => e.Uid == "dentist-1@example.test");
                Eq("2026-12-09T17:00:00", dent.Start, "1.4 caldav: a change on the server comes down");
                // both changed -> conflict, keep mine -> sent with the server's new ETag
                f.Put("/cal/alex/home/", "dentist.ics", f.Find(dHref).Ics.Replace("SUMMARY:Dentist", "SUMMARY:Dentist (moved by phone)"));
                lock (s.Lock) dent.Summary = "Dentist - bring forms"; s.Update(dent);
                CalSync.SyncAccount(s, a, p);
                Ok(dent.Conflict && dent.Theirs != null && dent.Summary == "Dentist - bring forms", "1.4 caldav: changed here and there = a conflict, nothing overwritten");
                Ok(f.Find(dHref).Ics.Contains("moved by phone"), "1.4 caldav: the server copy is untouched while it waits");
                CalSync.Resolve(s, dent, true); CalSync.SyncAccount(s, a, p);
                dent = s.Data.Events.First(e => e.Uid == "dentist-1@example.test");
                Ok(!dent.Conflict && !dent.Dirty && f.Find(dHref).Ics.Contains("bring forms"), "1.4 caldav: Keep mine sends yours");
                f.Put("/cal/alex/home/", "dentist.ics", f.Find(dHref).Ics.Replace("bring forms", "server wins"));
                lock (s.Lock) dent.Location = "Room 3"; s.Update(dent); CalSync.SyncAccount(s, a, p);
                CalSync.Resolve(s, dent, false);
                dent = s.Data.Events.First(e => e.Uid == "dentist-1@example.test");
                Ok(!dent.Conflict && !dent.Dirty && dent.Summary.Contains("server wins") && dent.Location == "Elm Street", "1.4 caldav: Keep theirs takes the server's copy");
                // 412 while sending (it changed between our look and our send)
                lock (s.Lock) dent.Location = "Room 9"; s.Update(dent); f.ConflictOnNextPut = true;
                CalSync.Push(s, p, home);
                Ok(dent.Conflict && dent.Theirs != null, "1.4 caldav: a 412 on PUT becomes a conflict");
                CalSync.Resolve(s, dent, true); CalSync.SyncAccount(s, a, p);
                Ok(f.Find(dHref).Ics.Contains("Room 9"), "1.4 caldav: and keeping mine after that works");
                // deleted on the server -> gone here; deleted here -> DELETE
                lock (f.W) f.Cols["/cal/alex/home/"].Remove(dHref); f.CTag++;
                CalSync.SyncAccount(s, a, p);
                Ok(!s.Data.Events.Any(e => e.Uid == "dentist-1@example.test"), "1.4 caldav: deleted on the server = gone here");
                s.Delete(lunch); f.W.Clear(); CalSync.SyncAccount(s, a, p);
                Ok(f.W.Count("DELETE") == 1 && f.W.Log.First(r => r.Method == "DELETE").H("If-Match") != null && !s.Data.Events.Any(e => e.Uid == lunch.Uid), "1.4 caldav: deleted here = DELETE (If-Match), then gone" + Dump140(f.W));
                // one meeting of the series moved here -> the whole object with its RECURRENCE-ID
                var gymOcc = s.Between(Cal.ToUtc(new DateTime(2026, 12, 14), London), Cal.ToUtc(new DateTime(2026, 12, 15), London)).First(o => o.Master.Uid == "gym-1@example.test");
                s.EditOne(gymOcc, x => x.Summary = "Gym with Sam"); CalSync.SyncAccount(s, a, p);
                Ok(f.Find("/cal/alex/home/gym.ics").Ics.Contains("RECURRENCE-ID") && f.Find("/cal/alex/home/gym.ics").Ics.Contains("SUMMARY:Gym with Sam") && f.Find("/cal/alex/home/gym.ics").Ics.Contains("Gym (late)"), "1.4 caldav: a changed meeting goes up inside its series");
                // wrong password
                Secrets.Set("pw:dav1", "wrong"); var bad = new CalDavProvider(a); string msg = null; try { bad.Discover(); } catch (CalAuthException ex) { msg = ex.Message; }
                Ok(msg != null && msg.Contains("didn't accept"), "1.4 caldav: a wrong password says so");
                Secrets.Set("pw:dav1", f.Pass);
                // read-only calendar: an edit there isn't sent
                var club = s.Data.Events.First(e => e.Summary == "Club day"); lock (s.Lock) club.Summary = "Club day!"; s.Update(club);
                f.W.Clear(); CalSync.SyncAccount(s, a, p);
                Ok(f.W.Count("PUT") == 0 && club.Conflict, "1.4 caldav: an edit on a read-only calendar isn't sent (shown as a conflict to undo)");
            }
            finally { f.W.Stop(); Secrets.Set("pw:dav1", null); }
        }

        // ---------------- Google Calendar against the stand-in
        static Dictionary<string, object> GEv140(string id, string uid, string summary, string start, string end, string tz, params string[] rec)
        {
            var d = new Dictionary<string, object> { { "id", id }, { "iCalUID", uid }, { "summary", summary }, { "start", new Dictionary<string, object> { { "dateTime", start }, { "timeZone", tz } } }, { "end", new Dictionary<string, object> { { "dateTime", end }, { "timeZone", tz } } },
                { "reminders", new Dictionary<string, object> { { "useDefault", false }, { "overrides", new object[] { new Dictionary<string, object> { { "method", "popup" }, { "minutes", 20 } } } } } } };
            if (rec.Length > 0) d["recurrence"] = rec; return d;
        }
        static void GoogleTests140()
        {
            var f = new FakeGoogleCal();
            try
            {
                var cal = "alex@example.test";
                f.Add(cal, GEv140("g1", "g1@google.example", "Team sync", "2026-12-07T10:00:00+01:00", "2026-12-07T10:30:00+01:00", "Europe/Berlin", "RRULE:FREQ=WEEKLY;BYDAY=MO"));
                f.Add(cal, new Dictionary<string, object> { { "id", "g1_20261214T090000Z" }, { "iCalUID", "g1@google.example" }, { "recurringEventId", "g1" }, { "summary", "Team sync (moved)" }, { "originalStartTime", new Dictionary<string, object> { { "dateTime", "2026-12-14T10:00:00+01:00" }, { "timeZone", "Europe/Berlin" } } },
                    { "start", new Dictionary<string, object> { { "dateTime", "2026-12-14T11:00:00+01:00" }, { "timeZone", "Europe/Berlin" } } }, { "end", new Dictionary<string, object> { { "dateTime", "2026-12-14T11:30:00+01:00" }, { "timeZone", "Europe/Berlin" } } } });
                f.Add(cal, new Dictionary<string, object> { { "id", "g1_20261221T090000Z" }, { "iCalUID", "g1@google.example" }, { "recurringEventId", "g1" }, { "status", "cancelled" }, { "originalStartTime", new Dictionary<string, object> { { "dateTime", "2026-12-21T10:00:00+01:00" }, { "timeZone", "Europe/Berlin" } } } });
                f.Add(cal, new Dictionary<string, object> { { "id", "g2" }, { "iCalUID", "g2@google.example" }, { "summary", "Christmas" }, { "start", new Dictionary<string, object> { { "date", "2026-12-25" } } }, { "end", new Dictionary<string, object> { { "date", "2026-12-26" } } },
                    { "attendees", new object[] { new Dictionary<string, object> { { "email", "alex@example.test" }, { "self", true }, { "responseStatus", "accepted" } } } }, { "organizer", new Dictionary<string, object> { { "email", "mum@example.net" }, { "displayName", "Mum" } } } });
                f.Add(cal, GEv140("g3", "g3@google.example", "Dentist", "2026-12-09T16:30:00Z", "2026-12-09T17:15:00Z", "Europe/London"));
                GoogleCalProvider.ApiOverride = f.Url.TrimEnd('/');
                var s = new CalStore(null); var a = new Account { Id = "g", Email = cal, Auth = "oauth-google", CalendarOn = true }; var p = new GoogleCalProvider(a, () => f.Token);
                CalSync.SyncAccount(s, a, p);
                var cals = s.Calendars().Where(c => c.Account == "g").ToList();
                Ok(cals.Count == 2 && cals.Any(c => c.Name == "Alex" && !c.ReadOnly && c.Color == "#4F8EF7") && cals.Any(c => c.Name == "Holidays" && c.ReadOnly), "1.4 google: calendar list (your name for it, colour, read-only ones)");
                var main = cals.First(c => c.Name == "Alex");
                Ok(f.W.Count("GET", "pageToken=") >= 1, "1.4 google: paged through the events");
                var sync = s.Data.Events.First(e => e.RemoteId == "g1");
                Ok(sync.TzId == "Europe/Berlin" && sync.Start == "2026-12-07T10:00:00" && sync.Rrule == "FREQ=WEEKLY;BYDAY=MO" && sync.Reminders.SequenceEqual(new[] { 20 }), "1.4 google: a series in its own zone with its reminder");
                Ok(sync.ExDates.Contains("2026-12-21T10:00:00"), "1.4 google: a cancelled meeting of the series = a day left out");
                var ex = s.ExceptionsOf(sync).FirstOrDefault();
                Ok(ex != null && ex.RecurrenceId == "2026-12-14T10:00:00" && ex.Start == "2026-12-14T11:00:00" && ex.Summary == "Team sync (moved)", "1.4 google: a moved meeting of the series");
                var xmas = s.Data.Events.First(e => e.RemoteId == "g2");
                Ok(xmas.AllDay && xmas.Start == "2026-12-25T00:00:00" && xmas.MyStatus == "ACCEPTED" && xmas.Organizer == "mum@example.net", "1.4 google: all-day, with your answer and the organiser");
                Ok(main.SyncToken != null, "1.4 google: keeps the sync token");
                // only changes come down next time
                var g3 = f.Get("g3"); g3.J["summary"] = "Dentist (moved)"; f.Touch(g3);
                f.W.Clear(); CalSync.SyncAccount(s, a, p);
                Ok(f.W.Log.Any(r => r.Query.Contains("syncToken=")) && s.Data.Events.First(e => e.RemoteId == "g3").Summary == "Dentist (moved)", "1.4 google: the next sync asks only for changes (syncToken)");
                // token too old -> start over
                f.ExpireToken = true; f.W.Clear(); CalSync.SyncAccount(s, a, p);
                Ok(f.W.Log.Any(r => r.Query.Contains("syncToken=")) && f.W.Log.Count(r => r.Path.EndsWith("/events") && !r.Query.Contains("syncToken=") && !r.Query.Contains("iCalUID")) >= 1 && s.Data.Events.Any(e => e.RemoteId == "g1"), "1.4 google: an expired sync token (410) starts a full sync");
                // made here -> POST with its UID
                var lunch = Ev140(s, "Lunch", new DateTime(2026, 12, 10, 12, 0, 0), 1, main.Id, e => e.Reminders = new List<int> { 10 });
                f.W.Clear(); CalSync.SyncAccount(s, a, p);
                var post = f.W.Log.FirstOrDefault(r => r.Method == "POST");
                Ok(post != null && post.Body.Contains("\"iCalUID\":\"" + lunch.Uid + "\"") && post.Body.Contains("\"timeZone\":\"Europe/London\"") && post.Body.Contains("\"minutes\":10"), "1.4 google: a new event is inserted with its UID, zone and reminder");
                lunch = s.Data.Events.First(e => e.Uid == lunch.Uid);
                Ok(lunch.RemoteId != null && lunch.RemoteId.StartsWith("gev") && !lunch.Dirty, "1.4 google: and gets Google's id");
                // changed here -> PATCH with If-Match; a server change in between -> 412 -> conflict
                lock (s.Lock) lunch.Summary = "Lunch with Sam"; s.Update(lunch);
                f.W.Clear(); CalSync.SyncAccount(s, a, p);
                var patch = f.W.Log.FirstOrDefault(r => r.Method == "PATCH");
                Ok(patch != null && patch.H("If-Match") != null && (string)f.Get(lunch.RemoteId).J["summary"] == "Lunch with Sam", "1.4 google: a change is PATCHed with If-Match" + Dump140(f.W) + " dirty=" + lunch.Dirty + " conflict=" + lunch.Conflict + " ver=" + lunch.Version + " in=" + s.Data.Events.Contains(lunch) + " cal=" + lunch.CalendarId + "/" + main.Id + " srv=" + f.Get(lunch.RemoteId ?? "").J["etag"]);
                lunch = s.Data.Events.First(e => e.Uid == lunch.Uid);
                var srv = f.Get(lunch.RemoteId); srv.J["location"] = "Cafe"; f.Touch(srv);
                lock (s.Lock) lunch.Summary = "Lunch with Sam and Riley"; s.Update(lunch);
                CalSync.Push(s, p, main);
                Ok(lunch.Conflict && (string)f.Get(lunch.RemoteId).J["summary"] == "Lunch with Sam", "1.4 google: changed there since = 412 = a conflict, nothing overwritten");
                CalSync.Resolve(s, lunch, true); CalSync.SyncAccount(s, a, p);
                Ok((string)f.Get(lunch.RemoteId).J["summary"] == "Lunch with Sam and Riley", "1.4 google: Keep mine sends yours");
                // one meeting of the series changed here -> PATCH the instance id
                var occ = s.Between(Cal.ToUtc(new DateTime(2026, 12, 28), London), Cal.ToUtc(new DateTime(2026, 12, 29), London)).First(o => o.Master.RemoteId == "g1");
                s.EditOne(occ, x => x.Summary = "Team sync (short)");
                f.W.Clear(); CalSync.SyncAccount(s, a, p);
                Ok(f.W.Log.Any(r => r.Method == "PATCH" && r.Path.EndsWith("/events/g1_20261228T090000Z")) && f.Get("g1_20261228T090000Z") != null, "1.4 google: one changed meeting goes to its instance (id_yyyyMMddTHHmmssZ)");
                // a day left out here -> EXDATE in the series' recurrence
                var occ2 = s.Between(Cal.ToUtc(new DateTime(2027, 1, 4), London), Cal.ToUtc(new DateTime(2027, 1, 5), London)).First(o => o.Master.RemoteId == "g1");
                s.DeleteOne(occ2); f.W.Clear(); CalSync.SyncAccount(s, a, p);
                var rec = ((System.Collections.IEnumerable)f.Get("g1").J["recurrence"]).Cast<object>().Select(o => o.ToString()).ToList();
                Ok(rec.Any(r => r.StartsWith("EXDATE;TZID=Europe/Berlin:") && r.Contains("20270104T100000")), "1.4 google: a deleted meeting goes up as an EXDATE (" + string.Join(" ", rec) + ")" + Dump140(f.W));
                // deleted here
                s.Delete(s.Data.Events.First(e => e.RemoteId == "g3")); CalSync.SyncAccount(s, a, p);
                Ok((string)f.Get("g3").J["status"] == "cancelled" && !s.Data.Events.Any(e => e.RemoteId == "g3"), "1.4 google: deleted here = deleted there");
                // deleted there
                var g2 = f.Get("g2"); g2.J["status"] = "cancelled"; f.Touch(g2); CalSync.SyncAccount(s, a, p);
                Ok(!s.Data.Events.Any(e => e.RemoteId == "g2"), "1.4 google: deleted there = gone here");
                // a bad token
                var badp = new GoogleCalProvider(a, () => "expired"); string msg = null; try { badp.Discover(); } catch (CalAuthException e2) { msg = e2.Message; }
                Ok(msg != null && msg.Contains("Calendar..."), "1.4 google: a refused token asks you to sign in to the calendar again");
            }
            finally { GoogleCalProvider.ApiOverride = null; f.W.Stop(); }
        }

        // ---------------- Microsoft Graph against the stand-in
        static void GraphTests140()
        {
            var f = new FakeGraphCal();
            try
            {
                Func<string, Dictionary<string, object>> t = x => new Dictionary<string, object> { { "dateTime", x }, { "timeZone", "UTC" } };
                var standup = f.Add("cal-main", new Dictionary<string, object> { { "subject", "Standup" }, { "start", t("2026-12-07T09:30:00.0000000") }, { "end", t("2026-12-07T09:45:00.0000000") }, { "originalStartTimeZone", "GMT Standard Time" },
                    { "isReminderOn", true }, { "reminderMinutesBeforeStart", 5 }, { "body", new Dictionary<string, object> { { "contentType", "html" }, { "content", "<p>Daily <b>standup</b></p>" } } },
                    { "recurrence", new Dictionary<string, object> { { "pattern", new Dictionary<string, object> { { "type", "weekly" }, { "interval", 1 }, { "daysOfWeek", new[] { "monday", "wednesday" } } } }, { "range", new Dictionary<string, object> { { "type", "endDate" }, { "startDate", "2026-12-07" }, { "endDate", "2027-01-31" } } } } } });
                f.Add("cal-main", new Dictionary<string, object> { { "subject", "Review" }, { "start", t("2026-12-08T14:00:00.0000000") }, { "end", t("2026-12-08T15:00:00.0000000") }, { "originalStartTimeZone", "Pacific Standard Time" }, { "location", new Dictionary<string, object> { { "displayName", "Room 1" } } },
                    { "organizer", new Dictionary<string, object> { { "emailAddress", new Dictionary<string, object> { { "name", "Casey" }, { "address", "casey@example.org" } } } } }, { "responseStatus", new Dictionary<string, object> { { "response", "tentativelyAccepted" } } } });
                f.Add("cal-main", new Dictionary<string, object> { { "subject", "Holiday" }, { "isAllDay", true }, { "start", t("2026-12-24T00:00:00.0000000") }, { "end", t("2026-12-27T00:00:00.0000000") } });
                var sid = (string)standup["id"];
                ((List<object>)(standup["exceptionOccurrences"] = new List<object> { new Dictionary<string, object> { { "id", "inst-" + sid + "-20261209" }, { "type", "exception" }, { "subject", "Standup (later)" }, { "originalStart", "2026-12-09T09:30:00Z" }, { "start", t("2026-12-09T10:00:00.0000000") }, { "end", t("2026-12-09T10:15:00.0000000") }, { "@odata.etag", "W/\"x1\"" } } })).ToString();
                standup["cancelledOccurrences"] = new List<object> { "OID." + sid + ".2026-12-14" };
                GraphCalProvider.ApiOverride = f.Url.TrimEnd('/');
                var s = new CalStore(null); var a = new Account { Id = "m", Email = "alex@contoso.example", Auth = "oauth-microsoft", CalendarOn = true }; var p = new GraphCalProvider(a, () => f.Token);
                CalSync.SyncAccount(s, a, p);
                var cals = s.Calendars().Where(c => c.Account == "m").ToList();
                Ok(cals.Count == 2 && cals.Any(c => c.Name == "Calendar" && c.Color == "#E5484D" && !c.ReadOnly) && cals.Any(c => c.Name == "Birthdays" && c.ReadOnly && c.Color != null), "1.4 graph: calendars (colour, read-only)");
                Ok(f.W.Log.Any(r => r.Query.Contains("$skip=")) && f.W.Log.All(r => r.H("Prefer") == "outlook.timezone=\"UTC\""), "1.4 graph: paged with @odata.nextLink, times asked in UTC");
                var m = s.Data.Events.First(e => e.RemoteId == sid);
                Ok(m.Rrule == "FREQ=WEEKLY;BYDAY=MO,WE;UNTIL=20270131T235959" && m.TzId == "GMT Standard Time" && m.Start == "2026-12-07T09:30:00" && m.Reminders.SequenceEqual(new[] { 5 }) && m.Description == "Daily standup", "1.4 graph: the pattern becomes an RRULE; zone, reminder and text body");
                Ok(m.ExDates.Contains("2026-12-14T09:30:00") && m.RemoteExDates.Contains("2026-12-14T09:30:00"), "1.4 graph: a cancelled meeting = a day left out");
                var ex = s.ExceptionsOf(m).FirstOrDefault(); Ok(ex != null && ex.RecurrenceId == "2026-12-09T09:30:00" && ex.Start == "2026-12-09T10:00:00", "1.4 graph: a moved meeting from exceptionOccurrences");
                var rv = s.Data.Events.First(e => e.Summary == "Review");
                Ok(rv.TzId == "Pacific Standard Time" && rv.Start == "2026-12-08T06:00:00" && rv.MyStatus == "TENTATIVE" && rv.Organizer == "casey@example.org" && rv.Location == "Room 1", "1.4 graph: a meeting in its organiser's zone, with your answer");
                var hol = s.Data.Events.First(e => e.Summary == "Holiday"); Ok(hol.AllDay && hol.Start == "2026-12-24T00:00:00" && hol.End == "2026-12-27T00:00:00", "1.4 graph: all-day");
                // new here -> POST with the pattern
                var main = cals.First(c => c.Name == "Calendar");
                var club = Ev140(s, "Book club", new DateTime(2026, 12, 3, 19, 30, 0), 2, main.Id, e => { e.Rrule = "FREQ=MONTHLY;BYDAY=1TH;COUNT=6"; e.Reminders = new List<int> { 30 }; });
                f.W.Clear(); CalSync.SyncAccount(s, a, p);
                var post = f.W.Log.FirstOrDefault(r => r.Method == "POST");
                Ok(post != null && post.Path == "/me/calendars/cal-main/events" && post.Body.Contains("\"type\":\"relativeMonthly\"") && post.Body.Contains("\"index\":\"first\"") && post.Body.Contains("\"daysOfWeek\":[\"thursday\"]") && post.Body.Contains("\"numberOfOccurrences\":6") && post.Body.Contains("\"reminderMinutesBeforeStart\":30"), "1.4 graph: a new series is posted with its pattern");
                club = s.Data.Events.First(e => e.Uid == club.Uid || e.Summary == "Book club");
                Ok(club.RemoteId != null && club.RemoteId.StartsWith("AAMk") && !club.Dirty, "1.4 graph: and gets its id");
                // a day left out -> find that meeting (instances) and delete it
                var occ = s.Between(Cal.ToUtc(new DateTime(2027, 1, 1), London), Cal.ToUtc(new DateTime(2027, 1, 31), London)).First(o => o.Master == club || o.Master.Summary == "Book club");
                s.DeleteOne(occ); f.W.Clear(); CalSync.SyncAccount(s, a, p);
                Ok(f.W.Log.Any(r => r.Path.EndsWith("/instances")) && f.W.Log.Any(r => r.Method == "DELETE" && r.Path.Contains("inst-")), "1.4 graph: a deleted meeting of a series is found (instances) and deleted");
                club = s.Data.Events.First(e => e.Summary == "Book club" && e.MasterId == null);
                Ok(club.ExDates.Contains("2027-01-07T19:30:00") && club.RemoteExDates.Contains("2027-01-07T19:30:00") && !club.Dirty, "1.4 graph: and comes back as known to the server");
                // changed here -> PATCH If-Match; 412 -> conflict
                lock (s.Lock) club.Location = "Riley's"; s.Update(club);
                f.W.Clear(); CalSync.SyncAccount(s, a, p);
                Ok(f.W.Log.Any(r => r.Method == "PATCH" && r.H("If-Match") != null && r.Body.Contains("Riley")), "1.4 graph: a change is PATCHed with If-Match");
                club = s.Data.Events.First(e => e.Summary == "Book club" && e.MasterId == null);
                f.Touch(f.Events[club.RemoteId]); lock (s.Lock) club.Location = "Library"; s.Update(club); CalSync.Push(s, p, main);
                Ok(club.Conflict, "1.4 graph: changed there in between = 412 = conflict");
                CalSync.Resolve(s, club, false);
                club = s.Data.Events.First(e => e.Summary == "Book club" && e.MasterId == null);
                Ok(!club.Conflict && club.Location == "Riley's", "1.4 graph: Keep theirs");
                // deleted here
                s.Delete(hol); CalSync.SyncAccount(s, a, p);
                Ok(!f.Events.Values.Any(e => (string)e["subject"] == "Holiday") && !s.Data.Events.Any(e => e.Summary == "Holiday"), "1.4 graph: deleted here = deleted there");
                // RRULE <-> pattern round trips
                foreach (var r in new[] { "FREQ=DAILY;INTERVAL=2;COUNT=5", "FREQ=WEEKLY;BYDAY=TU,TH;UNTIL=20270630T235959", "FREQ=MONTHLY;BYMONTHDAY=15", "FREQ=MONTHLY;BYDAY=-1FR", "FREQ=YEARLY;BYMONTH=3;BYMONTHDAY=8" })
                {
                    var e = new CalEvent { Rrule = r }; e.StartWall = new DateTime(2026, 12, 8, 9, 0, 0); e.EndWall = e.StartWall.AddHours(1);
                    var js = new System.Web.Script.Serialization.JavaScriptSerializer(); var pat = js.Deserialize<Dictionary<string, object>>(js.Serialize(GraphCalProvider.FromRrule(e)));
                    var back = GraphCalProvider.ToRrule(pat, e.StartWall);
                    Ok(Rrule.Starts(back, e.StartWall, e.StartWall.AddYears(2), London).Take(8).SequenceEqual(Rrule.Starts(r, e.StartWall, e.StartWall.AddYears(2), London).Take(8)), "1.4 graph: " + r + " survives the trip through Graph's pattern (" + back + ")");
                }
            }
            finally { GraphCalProvider.ApiOverride = null; f.W.Stop(); }
        }

        // ---------------- the calendar sign-in (its own token, its own scope)
        static void AuthTests140()
        {
            var g = new Account { Id = "oa1", Email = "alex@example.test", Auth = "oauth-google", OAuthClientId = "client-1" };
            var m = new Account { Id = "oa2", Email = "alex@contoso.example", Auth = "oauth-microsoft", OAuthClientId = "client-2" };
            var d = new Account { Id = "oa3", Email = "alex@example.org", Auth = "password" };
            Ok(CalAuth.Kind(g) == "google" && CalAuth.Kind(m) == "graph" && CalAuth.Kind(d) == "caldav", "1.4 auth: Google, Microsoft and CalDAV by how the account signs in");
            Ok(!CalAuth.Granted(g) && CalAuth.Granted(d), "1.4 auth: nothing granted until you allow it (password accounts need nothing more)");
            var u = OAuth.AuthorizeUrl(CalAuth.Google, "client-1", "http://127.0.0.1:5000/", "st", "ch", g.Email);
            Ok(u.StartsWith("https://accounts.google.com/") && u.Contains("scope=" + Uri.EscapeDataString("https://www.googleapis.com/auth/calendar")) && !u.Contains("mail.google.com") && u.Contains("access_type=offline"), "1.4 auth: Google's calendar sign-in asks only for the calendar (and a lasting token)");
            var um = OAuth.AuthorizeUrl(CalAuth.Microsoft, "client-2", "http://127.0.0.1:5000/", "st", "ch", m.Email);
            Ok(um.Contains(Uri.EscapeDataString("https://graph.microsoft.com/Calendars.ReadWrite")) && !um.Contains("IMAP"), "1.4 auth: Microsoft's asks for Calendars.ReadWrite only");
            string msg = null; try { CalAuth.Token(g); } catch (CalAuthException e) { msg = e.Message; }
            Ok(msg != null && msg.Contains("Calendar..."), "1.4 auth: without the permission, sync says where to allow it");
            var tok = new FakeHttp(); var bodies = new List<string>();
            tok.Answer = (meth, path, auth, body) => { lock (bodies) bodies.Add(body); return Tuple.Create(200, "{\"access_token\":\"cal-access-9\",\"expires_in\":3600,\"refresh_token\":\"crt-rotated\"}"); };
            OAuth.TokenOverride = tok.Url;
            try
            {
                Secrets.Set("crt:oa2", "crt-first"); Secrets.Set("rt:oa2", "mail-token");
                Eq("cal-access-9", CalAuth.Token(m), "1.4 auth: the calendar token comes from its own refresh token");
                Ok(bodies.Last().Contains("refresh_token=crt-first") && bodies.Last().Contains("scope=" + Uri.EscapeDataString("https://graph.microsoft.com/Calendars.ReadWrite offline_access")), "1.4 auth: Microsoft's refresh names the calendar scope");
                Ok(Secrets.Get("crt:oa2") == "crt-rotated" && Secrets.Get("rt:oa2") == "mail-token", "1.4 auth: a rotated calendar token is saved; the mail token is untouched");
                Secrets.Set("crt:oa1", "crt-g"); CalAuth.Token(g); Ok(!bodies.Last().Contains("scope="), "1.4 auth: Google's refresh doesn't need the scope");
                Secrets.RemoveAccount("oa2"); Ok(!Secrets.Has("crt:oa2"), "1.4 auth: removing the account forgets the calendar permission too");
                CalAuth.Forget(g); Ok(!Secrets.Has("crt:oa1"), "1.4 auth: turning the calendar off forgets it");
            }
            finally { OAuth.TokenOverride = null; tok.Stop(); Secrets.Set("crt:oa1", null); Secrets.Set("crt:oa2", null); Secrets.Set("rt:oa2", null); }
        }

        // ---------------- the engine: offline queue, accounts going away, status
        static void EngineTests140()
        {
            var f = new FakeCalDav();
            try
            {
                var s = new CalStore(null); var a = DavAcc140(f); var accounts = new List<Account> { a };
                var sync = new CalSync(s, () => accounts.ToList(), null);
                sync.RunOnce(); string kind; var st = CalSync.State(s, "dav1", out kind);
                Ok(kind == "ok" && st.StartsWith("Synced"), "1.4 sync: status per account (" + st + ")");
                var home = s.Calendars().First(c => c.Name == "Home");
                f.W.Down = true;
                var e = Ev140(s, "Offline lunch", new DateTime(2026, 12, 11, 12, 0, 0), 1, home.Id);
                sync.RunOnce(); CalSync.State(s, "dav1", out kind);
                Ok(kind == "offline" && e.Dirty && s.Get(e.Id) != null, "1.4 sync: offline: the change waits (queued), the event stays");
                lock (s.Lock) e.Location = "Park"; s.Update(e);
                f.W.Down = false; sync.RunOnce(); CalSync.State(s, "dav1", out kind);
                var up = f.Cols["/cal/alex/home/"].Values.FirstOrDefault(o => o.Ics.Contains("Offline lunch"));
                Ok(kind == "ok" && up != null && up.Ics.Contains("LOCATION:Park") && !s.Data.Events.First(x => x.Uid == e.Uid).Dirty, "1.4 sync: back online: the queued change goes up");
                // Kick (an edit) runs a sync a moment later on the background thread
                sync.EditDelay = TimeSpan.FromMilliseconds(100); sync.Start();
                var later = Ev140(s, "Kicked", new DateTime(2026, 12, 12, 12, 0, 0), 1, home.Id);
                Ok(Until(() => f.Cols["/cal/alex/home/"].Values.Any(o => o.Ics.Contains("Kicked")), 8000), "1.4 sync: an edit is sent a moment later by itself");
                sync.Stop();
                // the account goes: its calendars go, an unsent change moves to "On this PC"
                var pending = Ev140(s, "Unsent", new DateTime(2026, 12, 13, 12, 0, 0), 1, home.Id);
                accounts.Clear(); sync.RunOnce();
                Ok(!s.Calendars().Any(c => c.Account == "dav1") && !s.Data.Events.Any(x => x.Summary == "Offline lunch"), "1.4 sync: a removed account's calendars leave");
                Ok(s.Data.Events.Any(x => x.Summary == "Unsent" && x.CalendarId == "local" && !x.Dirty), "1.4 sync: but its unsent event is kept on this PC");
                Ok(sync.Factory(new Account { Auth = "oauth-google" }) is GoogleCalProvider && sync.Factory(new Account { Auth = "oauth-microsoft" }) is GraphCalProvider && sync.Factory(new Account { Auth = "password", Email = "x@example.org" }) is CalDavProvider, "1.4 sync: the right provider per account");
            }
            finally { f.W.Stop(); Secrets.Set("pw:dav1", null); }
        }
    }
}
