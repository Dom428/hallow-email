// Hallow Email 1.4 - the calendar's --snap pictures: a MADE-UP week (example.com people, invented meetings), never a real calendar.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace HallowEmail
{
    public static class CalSnap
    {
        public static CalStore Store()
        {
            var s = new CalStore(null); var d = s.Data;
            d.Calendars[0].Color = Cal.Colors[0];
            d.Calendars.Add(new CalCalendar { Id = "c-personal", Account = "acc1", Kind = "google", Name = "Personal", Color = Cal.Colors[1], RemoteId = "primary" });
            d.Calendars.Add(new CalCalendar { Id = "c-work", Account = "acc2", Kind = "caldav", Name = "Work", Color = Cal.Colors[2], RemoteId = "https://dav.northwind.example/cal/work/" });
            d.Calendars.Add(new CalCalendar { Id = "c-hol", Account = "acc2", Kind = "caldav", Name = "Team holidays", Color = Cal.Colors[3], RemoteId = "https://dav.northwind.example/cal/holidays/", ReadOnly = true });
            var mon = new DateTime(2026, 11, 16);
            Func<string, string, DateTime, double, CalEvent> ev = (cal, title, start, hours) =>
            {
                var e = new CalEvent { Id = Cal.NewId(), Uid = Cal.NewUid(), CalendarId = cal, Summary = title, Status = "CONFIRMED", Reminders = new List<int> { 15 } };
                e.StartWall = start; e.EndWall = start.AddHours(hours); d.Events.Add(e); return e;
            };
            Func<string, string, DateTime, int, CalEvent> day = (cal, title, start, days) => { var e = ev(cal, title, start.Date, 0); e.AllDay = true; e.EndWall = start.Date.AddDays(days); e.Reminders = new List<int>(); return e; };
            var standup = ev("c-work", "Team standup", mon.AddHours(9.5), 0.25); standup.Rrule = "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR"; standup.Location = "Room 2 / video call"; standup.Reminders = new List<int> { 5 };
            var lunch = ev("c-personal", "Lunch with Sam", mon.AddDays(1).AddHours(12.5), 1); lunch.Location = "Lakeside Cafe";
            var q4 = ev("c-work", "Q4 planning", mon.AddDays(2).AddHours(14), 1.5); q4.Organizer = "casey@northwind.example"; q4.OrganizerName = "Casey Morgan"; q4.MyStatus = "ACCEPTED";
            q4.Attendees.Add(new CalPerson { Email = "alex@northwind.example", Name = "Alex Rivera", Status = "ACCEPTED" }); q4.Attendees.Add(new CalPerson { Email = "priya@northwind.example", Name = "Priya Shah", Status = "ACCEPTED" });
            ev("c-work", "Design review", mon.AddDays(2).AddHours(15), 1).Location = "Studio";
            var climb = ev("c-personal", "Climbing", mon.AddDays(3).AddHours(18), 1.5); climb.Rrule = "FREQ=WEEKLY;BYDAY=TH"; climb.Location = "Boulder Hall";
            var vendor = ev("c-work", "Vendor call", mon.AddDays(3).AddHours(11), 0.5); vendor.Status = "CANCELLED"; vendor.Organizer = "sales@supplier.example";
            var one = ev("c-work", "1:1 with Casey", mon.AddDays(4).AddHours(14) + TimeSpan.FromMinutes(38), 0.5); one.Location = "Casey's office";
            ev("local", "Dentist", mon.AddDays(4).AddHours(16.5), 0.75).Location = "Elm Street Dental";
            var bday = day("c-personal", "Mum's birthday", mon.AddDays(4), 1); bday.Rrule = "FREQ=YEARLY"; bday.Reminders = new List<int> { 0 };
            ev("c-personal", "Saturday hike", mon.AddDays(5).AddHours(8.5), 4.5).Location = "Lake car park";
            ev("local", "Sunday lunch at Mum's", mon.AddDays(6).AddHours(13), 2);
            ev("c-work", "Focus time", mon.AddHours(10), 2);
            ev("c-work", "Budget review", mon.AddDays(1).AddHours(15), 1);
            ev("c-personal", "Gym", mon.AddDays(2).AddHours(7), 1);
            day("c-hol", "Team offsite", mon.AddDays(7), 2);
            day("c-hol", "Thanksgiving (US office closed)", mon.AddDays(10), 1);
            var q1 = ev("c-work", "Q1 roadmap review", new DateTime(2026, 11, 24, 10, 0, 0), 1); q1.TzId = "America/New_York"; q1.Organizer = "casey@northwind.example"; q1.OrganizerName = "Casey Morgan"; q1.MyStatus = "ACCEPTED"; q1.Location = "Video call";
            ev("local", "Car service", new DateTime(2026, 12, 1, 8, 0, 0), 1);
            ev("c-personal", "Book club", new DateTime(2026, 12, 3, 19, 30, 0), 2).Location = "Riley's";
            ev("c-personal", "Concert", new DateTime(2026, 11, 28, 20, 0, 0), 2.5);
            day("c-personal", "Weekend away", new DateTime(2026, 12, 5), 2);
            ev("c-work", "Release planning", new DateTime(2026, 11, 2, 11, 0, 0), 1);
            ev("c-work", "All hands", new DateTime(2026, 11, 5, 16, 0, 0), 1);
            ev("c-personal", "Parents evening", new DateTime(2026, 11, 11, 18, 0, 0), 1);
            // this week's Wednesday standup moved
            var moved = standup.Copy(); moved.Id = Cal.NewId(); moved.MasterId = standup.Id; moved.RecurrenceId = Cal.Wall(mon.AddDays(2).AddHours(9.5)); moved.Rrule = null; moved.StartWall = mon.AddDays(2).AddHours(10); moved.EndWall = moved.StartWall.AddMinutes(15); d.Events.Add(moved);
            return s;
        }

        public static void Shots(Controller c, MainWindow w, Func<string, string> F)
        {
            var s = Cal.Current; Action<string> shot = n => Snap.Save(w, F(n), 1360, 840);
            CalendarPage.Anchor = SnapShots.Now.Date; CalendarPage.ScrollY = 8 * CalendarPage.HourH; CalendarPage.Query = "";
            CalendarPage.Mode = "week"; w.Show("calendar"); shot("calendar-week"); Snap.Save(w, F("calendar-week-narrow"), 1000, 640);
            CalendarPage.Mode = "day"; w.Show("calendar"); shot("calendar-day");
            CalendarPage.Mode = "month"; w.Show("calendar"); shot("calendar-month");
            CalendarPage.Mode = "agenda"; w.Show("calendar"); shot("calendar-agenda");
            CalendarPage.Query = "lunch"; w.Show("calendar"); shot("calendar-search"); CalendarPage.Query = "";
            // a conflict to settle
            var lunch = s.Data.Events.First(e => e.Summary == "Lunch with Sam"); var theirs = lunch.Copy(); theirs.StartWall = theirs.StartWall.AddHours(1); theirs.EndWall = theirs.EndWall.AddHours(1);
            var it = new CalItem { RemoteId = "x", ETag = "\"2\"" }; it.Events.Add(theirs);
            lunch.Conflict = true; lunch.Theirs = System.Text.Encoding.UTF8.GetString(Json.Bytes(it));
            CalendarPage.Mode = "week"; w.Show("calendar"); shot("calendar-conflict"); lunch.Conflict = false; lunch.Theirs = null;
            // the editor, the "this one / all" question, the permission dialogs, a reminder
            var now = Cal.ToUtc(SnapShots.Now, Cal.Zone);
            var occ = s.Between(now - TimeSpan.FromDays(5), now + TimeSpan.FromDays(3)); var standup = occ.First(o => o.Ev.Summary == "Team standup" && o.LocalStart.Date == SnapShots.Now.Date);
            EventEditor.Form ff; Snap.Save(EventEditor.Make(w, s, standup, null, out ff), F("dialog-event"), 560, 0);
            var fresh = new CalEvent { CalendarId = "c-personal", Summary = "", Reminders = new List<int> { 15 } }; fresh.StartWall = SnapShots.Now.Date.AddHours(16); fresh.EndWall = fresh.StartWall.AddHours(1);
            Snap.Save(EventEditor.Make(w, s, null, fresh, out ff), F("dialog-event-new"), 560, 0);
            var q1 = s.Between(now, now + TimeSpan.FromDays(6)).First(o => o.Ev.Summary == "Q1 roadmap review");
            Snap.Save(EventEditor.Make(w, s, q1, null, out ff), F("dialog-event-invite"), 560, 0);
            Snap.Save(CalScope.Make("Change a repeating event", "Move just this one, or every event in the series?", null), F("dialog-repeat-scope"), 440, 0);
            var g = new Account { Id = "snapg", Email = "alex.rivera@example.com", Auth = "oauth-google", OAuthClientId = "1234-example.apps.googleusercontent.com", Preset = "gmail" };
            Snap.Save(CalAccountWindow.Make(null, c, g), F("dialog-calendar-google"), 560, 0);
            var m = new Account { Id = "snapm", Email = "alex@contoso-example.com", Auth = "oauth-microsoft", OAuthClientId = "00000000-0000-0000-0000-000000000000", Preset = "outlook" };
            Snap.Save(CalAccountWindow.Make(null, c, m), F("dialog-calendar-microsoft"), 560, 0);
            var dav = new Account { Id = "snapd", Email = "alex@fastmail-example.com", Preset = "fastmail", UserName = "alex@fastmail-example.com" };
            Snap.Save(CalAccountWindow.Make(null, c, dav), F("dialog-calendar-caldav"), 560, 0);
            var oneOcc = occ.First(o => o.Ev.Summary == "1:1 with Casey");
            var tw = new Window(); Ui.Restyle(tw); tw.FontSize = 12.5;
            tw.Content = new Border { Background = Ui.R("Side"), Padding = new Thickness(28), Child = CalToast.Body(new CalReminders.Due { Occ = oneOcc, Minutes = 10 }, null, null, null) };
            Snap.Save(tw, F("toast-reminder"), 420, 0);
            CalendarPage.Mode = "week";
        }
    }
}
