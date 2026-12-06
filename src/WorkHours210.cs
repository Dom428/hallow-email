// Hallow Email 2.1 - working hours and timeboxing.
// Working hours: hours per weekday plus a time zone. With a Microsoft account that already allowed "MailboxSettings.ReadWrite"
// (automatic replies, server rules or the category list) they come from and go to Outlook's mailboxSettings.workingHours;
// otherwise they're kept on this PC. The week and day views shade the time outside them, and Find a time prefers them.
// Timeboxing: drag a task onto the calendar (or "Book time" on a task) to book time for it - the event remembers the task, and
// finishing the task offers to free the time. "Book focus time" books the next free stretch inside working hours.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace HallowEmail
{
    public static class WorkHours
    {
        // index = DayOfWeek (0 = Sunday); "" = not a working day, else "HH:mm-HH:mm"
        public static List<string> Default() { return new List<string> { "", "09:00-17:00", "09:00-17:00", "09:00-17:00", "09:00-17:00", "09:00-17:00", "" }; }
        public static List<string> Fix(List<string> l)
        {
            if (l == null || l.Count != 7) return Default();
            return l.Select(x => Parse(x) == null ? "" : Format(Parse(x))).ToList();
        }
        public static string FixZone(string z) { z = (z ?? "").Trim(); return z.Length == 0 || z.Length > 100 ? null : z; }
        public static int[] Parse(string s)
        {
            var m = Regex.Match(s ?? "", @"^\s*(\d{1,2}):(\d{2})\s*-\s*(\d{1,2}):(\d{2})\s*$"); if (!m.Success) return null;
            int a = int.Parse(m.Groups[1].Value) * 60 + int.Parse(m.Groups[2].Value), b = int.Parse(m.Groups[3].Value) * 60 + int.Parse(m.Groups[4].Value);
            if (int.Parse(m.Groups[2].Value) > 59 || int.Parse(m.Groups[4].Value) > 59 || a < 0 || b > 24 * 60 || b <= a) return null;
            return new[] { a, b };
        }
        public static string Format(int[] r) { return r == null ? "" : (r[0] / 60).ToString("00") + ":" + (r[0] % 60).ToString("00") + "-" + (r[1] / 60).ToString("00") + ":" + (r[1] % 60).ToString("00"); }
        public static string Hm(int mins) { return (mins / 60).ToString("00") + ":" + (mins % 60).ToString("00"); }

        public static MailSettings S;   // the app's settings (set by the Controller); null = 9 to 5 on weekdays, this PC's zone
        public static List<string> Days { get { return S == null ? Default() : Fix(S.WorkDays); } }
        public static TimeZoneInfo Zone { get { var z = S == null ? null : S.WorkZone; return z == null ? Cal.Zone : (Invites.Zone(z) ?? Cal.Zone); } }

        // the working minutes of a day, in the working-hours zone's own wall time
        public static int[] RangeOn(DayOfWeek d) { return Parse(Days[(int)d]); }
        // working time that falls on a local (calendar) day: minute ranges from the local midnight
        public static List<int[]> WorkOn(DateTime localDay)
        {
            var l = new List<int[]>(); var z = Zone; var local = Cal.Zone; localDay = localDay.Date;
            if (z.Id == local.Id) { var r = RangeOn(localDay.DayOfWeek); if (r != null) l.Add(r); return l; }
            var dayS = Cal.ToUtc(localDay, local); var dayE = Cal.ToUtc(localDay.AddDays(1), local);
            for (int k = -1; k <= 1; k++)
            {
                var wd = localDay.AddDays(k); var r = RangeOn(wd.DayOfWeek); if (r == null) continue;
                var s = Cal.ToUtc(wd.AddMinutes(r[0]), z); var e = Cal.ToUtc(wd.AddMinutes(r[1]), z);
                if (e <= dayS || s >= dayE) continue;
                if (s < dayS) s = dayS; if (e > dayE) e = dayE;
                l.Add(new[] { (int)Math.Round((s - dayS).TotalMinutes), (int)Math.Round((e - dayS).TotalMinutes) });
            }
            return l.OrderBy(x => x[0]).ToList();
        }
        // the rest of the day: what the week view shades
        public static List<double[]> OffRanges(DateTime localDay)
        {
            var off = new List<double[]>(); double at = 0;
            foreach (var r in WorkOn(localDay)) { if (r[0] > at) off.Add(new double[] { at, r[0] }); at = Math.Max(at, r[1]); }
            if (at < 24 * 60) off.Add(new double[] { at, 24 * 60 });
            return off;
        }
        public static bool Inside(DateTime localStart, DateTime localEnd)
        {
            if (localEnd.Date != localStart.Date && localEnd != localStart.Date.AddDays(1)) return false;
            var a = (localStart - localStart.Date).TotalMinutes; var b = (localEnd - localStart.Date).TotalMinutes;
            return WorkOn(localStart.Date).Any(r => r[0] <= a && b <= r[1]);
        }
        public static string Describe()
        {
            var d = Days; var names = CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames;
            var groups = new List<string>(); int i = 1;
            while (i <= 7)
            {
                var k = i % 7; if (d[k] == "") { i++; continue; }
                int j = i; while (j + 1 <= 7 && d[(j + 1) % 7] == d[k]) j++;
                groups.Add((j > i ? names[k] + "-" + names[j % 7] : names[k]) + " " + d[k].Replace("-", " - ")); i = j + 1;
            }
            return groups.Count == 0 ? "No working days set" : string.Join(", ", groups);
        }

        // ---- Outlook's working hours (Graph mailboxSettings) - only with a token that already has MailboxSettings.ReadWrite
        public static string GraphApiOverride;
        static string GraphApi { get { return (GraphApiOverride ?? "https://graph.microsoft.com/v1.0").TrimEnd('/'); } }
        public static Func<Account, string> TokenOverride;   // tests
        static readonly FeatureAuth[] Auths = { AutoReplyAuth.Auth, ServerRules.Auth, CategoryList.Auth };
        public static string Token(Account a)
        {
            if (TokenOverride != null) return TokenOverride(a);
            foreach (var f in Auths) if (f.For(a) != null && f.Granted(a)) return f.Token(a);
            return null;
        }
        public static Account OutlookAccount(Profile p)
        {
            lock (p) return p.Accounts.FirstOrDefault(a => a.Auth == OAuth.Microsoft.Id && (TokenOverride != null || Auths.Any(f => f.For(a) != null && f.Granted(a))));
        }
        static readonly string[] DayNames = { "sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday" };
        // Outlook -> here. Returns null when done, else why not
        public static string Pull(MailSettings s, Account a)
        {
            var tok = Token(a); if (tok == null) return "No permission for Outlook's mailbox settings yet.";
            var r = CalHttp.Send("GET", GraphApi + "/me/mailboxSettings/workingHours", "Bearer " + tok, null, null, "Accept", "application/json");
            if (!r.Ok) return CalHttp.Err(r, "Outlook");
            var days = CalHttp.A(r.Json, "daysOfWeek").Select(x => (x ?? "").ToString().ToLowerInvariant()).ToList();
            Func<string, int> t = x => { var m = Regex.Match(x ?? "", @"^(\d{1,2}):(\d{2})"); return m.Success ? int.Parse(m.Groups[1].Value) * 60 + int.Parse(m.Groups[2].Value) : -1; };
            int from = t(CalHttp.S(r.Json, "startTime")), to = t(CalHttp.S(r.Json, "endTime")); if (from < 0 || to <= from) return "Outlook's working hours didn't make sense.";
            var l = new List<string>(); for (int i = 0; i < 7; i++) l.Add(days.Contains(DayNames[i]) ? Format(new[] { from, to }) : "");
            var tz = r.Json.ContainsKey("timeZone") ? r.Json["timeZone"] as Dictionary<string, object> : null; var zn = tz == null ? null : CalHttp.S(tz, "name");
            s.WorkDays = l; s.WorkZone = zn != null && Invites.Zone(zn) != null ? zn : null; s.WorkFrom = "graph:" + a.Id; s.Save(); return null;
        }
        // here -> Outlook (Outlook has one start and end for all days: different hours per day stay on this PC)
        public static string Push(MailSettings s, Account a)
        {
            var d = Fix(s.WorkDays); var on = d.Where(x => x != "").Distinct().ToList();
            if (on.Count > 1) return "Outlook keeps one start and end time for every day, so different hours per day stay on this PC.";
            var tok = Token(a); if (tok == null) return "No permission for Outlook's mailbox settings yet.";
            var r0 = on.Count == 0 ? new[] { 9 * 60, 17 * 60 } : Parse(on[0]);
            var body = new Dictionary<string, object> { { "workingHours", new Dictionary<string, object> {
                { "daysOfWeek", Enumerable.Range(0, 7).Where(i => d[i] != "").Select(i => DayNames[i]).ToArray() },
                { "startTime", Hm(r0[0]) + ":00.0000000" }, { "endTime", Hm(Math.Min(r0[1], 24 * 60 - 1)) + ":00.0000000" },
                { "timeZone", new Dictionary<string, object> { { "name", s.WorkZone ?? Cal.Zone.Id } } } } } };
            var r = CalHttp.Send("PATCH", GraphApi + "/me/mailboxSettings", "Bearer " + tok, CalHttp.Json(body), "application/json", "Accept", "application/json");
            if (!r.Ok) return CalHttp.Err(r, "Outlook");
            s.WorkFrom = "graph:" + a.Id; s.Save(); return null;
        }

        // ---- Settings > Working hours
        public static FrameworkElement Items(MainWindow w)
        {
            var s = w.c.S; var sp = new StackPanel(); var d = Fix(s.WorkDays);
            var acc = OutlookAccount(w.c.P);
            sp.Children.Add(Ui.Muted("The calendar shades the time outside these hours, Find a time suggests times inside them, and Book focus time stays inside them. " + (s.WorkFrom != null && s.WorkFrom.StartsWith("graph:") ? "In step with Outlook's working hours." : "Kept on this PC."), 12, 10));
            var boxes = new List<Tuple<CheckBox, TextBox, TextBox>>(); var names = CultureInfo.InvariantCulture.DateTimeFormat.DayNames;
            var grid = new StackPanel();
            foreach (var i in new[] { 1, 2, 3, 4, 5, 6, 0 })
            {
                var r = Parse(d[i]); var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
                var on = new CheckBox { Content = names[i], IsChecked = r != null, Width = 120, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.R("Text") };
                var f = Ui.Field(r == null ? "09:00" : Hm(r[0]), 64); var t = Ui.Field(r == null ? "17:00" : Hm(r[1]), 64);
                System.Windows.Automation.AutomationProperties.SetName(f, names[i] + " from"); System.Windows.Automation.AutomationProperties.SetName(t, names[i] + " until");
                row.Children.Add(on); row.Children.Add(f); var dash = Ui.Muted(" to ", 12); dash.VerticalAlignment = VerticalAlignment.Center; dash.Margin = new Thickness(6, 0, 6, 0); row.Children.Add(dash); row.Children.Add(t);
                grid.Children.Add(row); boxes.Add(Tuple.Create(on, f, t));
            }
            sp.Children.Add(grid);
            var zr = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) }; var zl = Ui.Muted("Time zone", 12); zl.Width = 120; zl.VerticalAlignment = VerticalAlignment.Center; zr.Children.Add(zl);
            var zone = new ComboBox { Style = Ui.S("Combo"), Width = 280 }; System.Windows.Automation.AutomationProperties.SetName(zone, "Working hours time zone");
            zone.Items.Add(new ComboBoxItem { Content = "This PC's (" + Cal.Zone.DisplayName + ")", Tag = "", Style = Ui.S("ComboItem") }); zone.SelectedIndex = 0;
            if (!Snap.On) foreach (var z in TimeZoneInfo.GetSystemTimeZones()) { var it = new ComboBoxItem { Content = z.DisplayName, Tag = z.Id, Style = Ui.S("ComboItem") }; zone.Items.Add(it); if (z.Id == s.WorkZone) zone.SelectedItem = it; }
            zr.Children.Add(zone); sp.Children.Add(zr);
            var msg = Ui.Muted("", 11.5); msg.Margin = new Thickness(0, 6, 0, 0);
            var bar = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            Func<bool> collect = () =>
            {
                var l = new List<string> { "", "", "", "", "", "", "" }; var order = new[] { 1, 2, 3, 4, 5, 6, 0 };
                for (int k = 0; k < 7; k++)
                {
                    var b = boxes[k]; if (b.Item1.IsChecked != true) continue;
                    var r = Parse(b.Item2.Text.Trim() + "-" + b.Item3.Text.Trim()); if (r == null) { msg.Text = names[order[k]] + ": type the times like 09:00 and 17:30, the end after the start."; msg.Foreground = Ui.R("Red"); return false; }
                    l[order[k]] = Format(r);
                }
                s.WorkDays = l; var zt = (string)((ComboBoxItem)zone.SelectedItem).Tag; s.WorkZone = zt == "" ? null : zt; if (s.WorkFrom == null || !s.WorkFrom.StartsWith("graph:")) s.WorkFrom = null; s.Save(); return true;
            };
            var save = Ui.Btn("Save", () =>
            {
                if (!collect()) return;
                msg.Foreground = Ui.R("Muted"); msg.Text = "Saved: " + Describe() + ".";
                if (CalendarPage.Current != null && w.Page == "calendar") CalendarPage.Current.Refresh();
                if (acc != null && s.WorkFrom != null && s.WorkFrom.StartsWith("graph:") && !Snap.On)
                    Task.Factory.StartNew(() => Push(s, acc)).ContinueWith(t => { msg.Text = t.Result == null ? "Saved here and in Outlook: " + Describe() + "." : "Saved on this PC. " + t.Result; }, TaskScheduler.FromCurrentSynchronizationContext());
            }, true);
            save.Margin = new Thickness(0, 0, 8, 0); bar.Children.Add(save);
            if (acc != null)
            {
                bar.Children.Add(Ui.Ghost("Get from Outlook", () => { if (Snap.On) return; msg.Text = "Asking Outlook..."; Task.Factory.StartNew(() => Pull(s, acc)).ContinueWith(t => { if (t.Result != null) { msg.Text = t.Result; return; } w.Say("Working hours from Outlook: " + Describe() + "."); w.Show("settings"); }, TaskScheduler.FromCurrentSynchronizationContext()); }, "Use the working hours set in Outlook (" + acc.Email + ")"));
                bar.Children.Add(Ui.Ghost("Save to Outlook", () => { if (!collect() || Snap.On) return; msg.Text = "Saving to Outlook..."; Task.Factory.StartNew(() => Push(s, acc)).ContinueWith(t => { msg.Text = t.Result ?? "Saved here and in Outlook: " + Describe() + "."; }, TaskScheduler.FromCurrentSynchronizationContext()); }, "Outlook, Teams and people booking time with you see them too"));
            }
            else sp.Children.Add(Ui.Muted("With a Microsoft account that allowed mailbox settings (automatic replies, rules on the server or the category list), these stay in step with Outlook.", 11.5, 0));
            sp.Children.Add(bar); sp.Children.Add(msg);
            return sp;
        }
    }

    // ---------------- timeboxing: tasks onto the calendar, focus time
    public static class Timebox
    {
        public const string DragFormat = "HallowEmail.Task";
        public static int Minutes = 60;   // how long a booked task is (the event can be stretched afterwards)

        // the calendar new events go into (the last one used, if it can be written to)
        static CalCalendar Target(CalStore s) { var cal = s.Calendar(EventEditor.LastCalendar ?? "local"); if (cal == null || cal.ReadOnly) cal = s.Calendar("local"); return cal; }
        public static CalEvent Book(CalStore s, TaskItem t, DateTime start, int minutes)
        {
            var cal = Target(s); if (cal == null) return null;
            var e = new CalEvent { Summary = t.Shown, CalendarId = cal.Id, Reminders = new List<int> { 5 }, Description = "Time booked for a task in Hallow Email.", TaskId = t.Id };
            e.StartWall = start; e.EndWall = start.AddMinutes(minutes);
            return s.Add(e);
        }
        public static CalEvent Focus(CalStore s, DateTime start, int minutes)
        {
            var cal = Target(s); if (cal == null) return null;
            var e = new CalEvent { Summary = "Focus time", CalendarId = cal.Id, Reminders = new List<int> { 0 }, Description = "Booked with Hallow Email's Book focus time." };
            e.StartWall = start; e.EndWall = start.AddMinutes(minutes);
            return s.Add(e);
        }
        // future events booked for a task
        public static List<CalEvent> BookedFor(CalStore s, TaskItem t, DateTime now)
        {
            lock (s.Lock) return s.Data.Events.Where(e => e.TaskId == t.Id && !e.PendingDelete && e.MasterId == null && e.EndWall > now).ToList();
        }
        // the first free stretch of `minutes` at or after `from`, inside working hours, within `days` days (null = none)
        public static DateTime? FreeSlot(CalStore s, DateTime from, int minutes, int days)
        {
            var start = from.Date.AddMinutes(Math.Ceiling((from - from.Date).TotalMinutes / 15) * 15);
            var busy = s.Between(Cal.ToUtc(from.Date, Cal.Zone), Cal.ToUtc(from.Date.AddDays(days + 1), Cal.Zone))
                .Where(o => !o.AllDay && !o.Ev.Cancelled && o.Ev.MyStatus != "DECLINED").Select(o => Tuple.Create(o.LocalStart, o.LocalEnd)).ToList();
            for (int d = 0; d <= days; d++)
            {
                var day = from.Date.AddDays(d);
                foreach (var r in WorkHours.WorkOn(day))
                    for (var t = day.AddMinutes(r[0]); t.AddMinutes(minutes) <= day.AddMinutes(r[1]); t = t.AddMinutes(15))
                    {
                        if (t < start) continue; var e = t.AddMinutes(minutes);
                        if (!busy.Any(b => b.Item1 < e && b.Item2 > t)) return t;
                    }
            }
            return null;
        }

        // ---- the UI
        public static void Drop(DayPanel p, DateTime day, CalendarPage page, MainWindow w)
        {
            p.AllowDrop = true;
            p.DragOver += (o, e) => { e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
            p.Drop += (o, e) =>
            {
                var id = e.Data.GetData(DragFormat) as string; if (id == null || TaskStore.Current == null) return;
                var t = TaskStore.Current.All().FirstOrDefault(x => x.Id == id); if (t == null) return;
                var mins = Math.Floor(e.GetPosition(p).Y / p.HourH * 4) * 15; var at = day.AddMinutes(mins);
                var ev = Book(Cal.Current, t, at, Minutes);
                if (ev != null) w.Say("Booked " + CalUi.Hm(at) + " - " + CalUi.Hm(at.AddMinutes(Minutes)) + " for \"" + t.Shown + "\". Drag its edge to change how long.");
                page.Refresh(); e.Handled = true;
            };
        }
        public static void DragSource(FrameworkElement row, TaskItem t)
        {
            Point? down = null;
            row.PreviewMouseLeftButtonDown += (o, e) => down = e.GetPosition(row);
            row.PreviewMouseLeftButtonUp += (o, e) => down = null;
            row.PreviewMouseMove += (o, e) =>
            {
                if (down == null || e.LeftButton != MouseButtonState.Pressed) return;
                var p = e.GetPosition(row); if (Math.Abs(p.X - down.Value.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - down.Value.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                down = null; var data = new DataObject(DragFormat, t.Id); data.SetText(t.Shown);
                DragDrop.DoDragDrop(row, data, DragDropEffects.Copy);
            };
        }
        // the calendar's left side: today's tasks, ready to drag onto the week
        public static FrameworkElement Tasks(MainWindow w)
        {
            var s = TaskStore.Current; if (s == null) return null;
            var today = Cal.Now.Date; var l = s.All().Where(t => !t.Done && !s.Hidden(t) && t.DueDate != null && t.DueDate.Value.Date <= today).OrderBy(t => t.DueDate).ThenBy(t => t.Title).Take(8).ToList();
            if (l.Count == 0) return null;
            var sp = new StackPanel { Margin = new Thickness(0, 18, 8, 0) };
            sp.Children.Add(Ui.Caps("My Day")); sp.Children.Add(Ui.Muted("Drag a task onto the week to book time for it.", 11, 4));
            foreach (var t in l)
            {
                var tt = t; var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), Background = Brushes.Transparent, Cursor = Cursors.SizeAll, ToolTip = "Drag onto the calendar to book time, or right-click" };
                var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1.5), BorderBrush = Ui.R("Muted"), Margin = new Thickness(2, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }; row.Children.Add(dot);
                var x = Ui.T(t.Shown, 12.5); x.TextTrimming = TextTrimming.CharacterEllipsis; x.TextWrapping = TextWrapping.NoWrap; row.Children.Add(x);
                System.Windows.Automation.AutomationProperties.SetName(row, "Task: " + t.Shown);
                var m = new ContextMenu(); var bt = new MenuItem { Header = "Book time for it" }; bt.Click += (o, e) => BookAsk(w, tt); m.Items.Add(bt); row.ContextMenu = m;
                DragSource(row, t); sp.Children.Add(row);
            }
            return sp;
        }
        public static void BookAsk(MainWindow w, TaskItem t)
        {
            var s = Cal.Current; if (s == null) return;
            var at = FreeSlot(s, Cal.Now, Minutes, 7);
            if (at == null) { w.Say("No free hour inside your working hours in the next week."); return; }
            if (!Dialogs.Confirm(w, "Book time for \"" + t.Shown + "\"?", CalUi.DayWord(at.Value.Date, Cal.Now) + ", " + CalUi.Hm(at.Value) + " - " + CalUi.Hm(at.Value.AddMinutes(Minutes)) + " is the next free hour inside your working hours. The event goes into " + Target(s).Name + "; finishing the task offers to free the time.", "Book it", false)) return;
            Book(s, t, at.Value, Minutes); w.Say("Booked " + CalUi.Hm(at.Value) + " for \"" + t.Shown + "\".");
            if (CalendarPage.Current != null && w.Page == "calendar") CalendarPage.Current.Refresh();
        }
        public static void FocusAsk(MainWindow w) { var win = FocusWindow(w); if (win != null) win.ShowDialog(); }
        public static Window FocusWindow(MainWindow w)
        {
            var s = Cal.Current; if (s == null) return null;
            var win = Dialogs.Make("Hallow Email", 440, w); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = sp;
            sp.Children.Add(Ui.T("Book focus time", 15, true, null, 4));
            sp.Children.Add(Ui.Muted("Hallow Email finds the next free stretch inside your working hours (" + WorkHours.Describe() + ") and blocks it as \"Focus time\".", 12, 10));
            var len = new WrapPanel(); int pick = 90; var chips = new List<System.Windows.Controls.Primitives.ToggleButton>();
            foreach (var n in new[] { 30, 60, 90, 120 }) { var nn = n; var c = new System.Windows.Controls.Primitives.ToggleButton { Style = Ui.S("Chip"), Content = n < 60 ? n + " min" : (n / 60.0).ToString("0.#", CultureInfo.InvariantCulture) + (n == 60 ? " hour" : " hours"), IsChecked = n == pick, Margin = new Thickness(0, 0, 6, 0) }; chips.Add(c); c.Click += (o, e) => { pick = nn; foreach (var x in chips) x.IsChecked = x == c; }; len.Children.Add(c); }
            sp.Children.Add(len);
            var msg = Ui.Muted("", 11.5); msg.Margin = new Thickness(0, 8, 0, 0); sp.Children.Add(msg);
            var bar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            bar.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            var go = Ui.Btn("Find and book", () =>
            {
                var at = FreeSlot(s, Cal.Now, pick, 7);
                if (at == null) { msg.Text = "No free stretch that long inside your working hours in the next week."; msg.Foreground = Ui.R("Red"); return; }
                Focus(s, at.Value, pick); win.Close();
                w.Say("Focus time booked: " + CalUi.DayWord(at.Value.Date, Cal.Now) + ", " + CalUi.Hm(at.Value) + " - " + CalUi.Hm(at.Value.AddMinutes(pick)) + ".");
                if (CalendarPage.Current != null && w.Page == "calendar") { CalendarPage.Anchor = at.Value.Date; CalendarPage.Current.Refresh(); }
            }, true);
            go.Margin = new Thickness(0); bar.Children.Add(go); sp.Children.Add(bar);
            return win;
        }
        // a finished task: offer to free the time booked for it (from the Controller, on the UI thread)
        public static void Finished(MainWindow w, TaskItem t)
        {
            var s = Cal.Current; if (s == null || w == null) return;
            var l = BookedFor(s, t, Cal.Now); if (l.Count == 0) return;
            var first = l.OrderBy(e => e.StartWall).First();
            if (!Dialogs.Confirm(w, "Free up the time booked for \"" + t.Shown + "\"?", "It's done. " + (l.Count == 1 ? "The booking " + CalUi.DayWord(first.StartWall.Date, Cal.Now) + " at " + CalUi.Hm(first.StartWall) + " is" : "Its " + l.Count + " bookings are") + " taken off your calendar.", "Free the time", false)) return;
            foreach (var e in l) s.Delete(e);
            w.Say("Freed the time booked for \"" + t.Shown + "\".");
        }
    }
}
