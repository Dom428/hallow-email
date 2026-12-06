// Hallow Email 2.0 - the Today page: a greeting, then what today holds - meetings (with Join), tasks due or overdue,
// follow-ups that came back, deliveries arriving, unread mail from VIPs and snoozed mail coming back today - each with
// one-tap actions. It can be the home view (Settings > Look). Nothing shows while the lock screen is up.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace HallowEmail
{
    public static class TodayPage
    {
        public static Func<DateTime> Clock = () => Cal.Now;   // tests
        public static string Greeting(DateTime now, string name)
        {
            var g = now.Hour < 5 ? "Good evening" : now.Hour < 12 ? "Good morning" : now.Hour < 18 ? "Good afternoon" : "Good evening";
            var first = (name ?? "").Trim().Split(' ').FirstOrDefault();
            return g + (string.IsNullOrEmpty(first) || first.Contains("@") ? "" : ", " + first);
        }

        // what the page shows, as data (tests check this; the page draws it)
        public class Plan
        {
            public List<CalOcc> Meetings = new List<CalOcc>();
            public List<TaskItem> Tasks = new List<TaskItem>();
            public List<FollowUp> FollowUps = new List<FollowUp>();
            public List<SmartCard> Deliveries = new List<SmartCard>();
            public List<MailItem> Vip = new List<MailItem>();
            public List<Snooze> Snoozes = new List<Snooze>();
            public int Total { get { return Meetings.Count + Tasks.Count + FollowUps.Count + Deliveries.Count + Vip.Count + Snoozes.Count; } }
        }
        public static Plan Make(Controller c, DateTime now, List<MailItem> inbox)
        {
            var p = new Plan();
            var cal = Cal.Current;
            if (cal != null)
            {
                var nowU = Cal.ToUtc(now, Cal.Zone); var endU = Cal.ToUtc(now.Date.AddDays(1), Cal.Zone);
                p.Meetings = cal.Between(nowU - TimeSpan.FromHours(12), endU).Where(o => !o.Ev.Cancelled && (o.AllDay ? o.LocalStart.Date <= now.Date && o.LocalEnd > now : o.End > nowU && o.Start < endU)
                    && !string.Equals(o.Ev.MyStatus, "DECLINED", StringComparison.OrdinalIgnoreCase)).OrderBy(o => o.AllDay ? 0 : 1).ThenBy(o => o.Start).ToList();
            }
            if (TaskStore.Current != null) p.Tasks = TaskStore.Current.DueBy(now.Date);
            lock (c.P)
            {
                p.FollowUps = c.P.FollowUps.Where(f => f.IsDue || f.DueAt != DateTime.MinValue && f.DueAt.Date <= now.Date).OrderBy(f => f.DueAt).ToList();
                p.Snoozes = c.P.Snoozed.Where(s => { DateTime u; return DateTime.TryParse(s.Until, CultureInfo.InvariantCulture, DateTimeStyles.None, out u) && u.Date == now.Date && u > now; }).OrderBy(s => s.Until).ToList();
            }
            if (!SafeStart.On)
                p.Deliveries = SmartCards.Upcoming(c, now, 80).Where(s => { if (s.Kind != "parcel") return false; var at = SmartCards.StartOf(s); return at == null || at.Value.Date <= now.Date.AddDays(2); }).Take(5).ToList();
            if (Vips.Count(c.P) > 0)
                p.Vip = (inbox ?? new List<MailItem>()).Where(m => !m.Seen && !m.Screened && m.SpamWhy == null && Vips.Is(c.P, m.FromAddr)).OrderByDescending(m => m.When).Take(6).ToList();
            return p;
        }

        public static FrameworkElement Build(MainWindow w)
        {
            var c = w.c; var now = Clock();
            var sp = new StackPanel { Margin = new Thickness(32, 26, 32, 32), MaxWidth = 1120, HorizontalAlignment = HorizontalAlignment.Left };
            if (AppLock.Locked) { sp.Children.Add(Ui.Muted("Unlock Hallow Email to see today.", 12.5)); return sp; }   // the lock screen covers it anyway; nothing leaks behind it
            string name = c.P.Accounts.Where(a => a.Id != LocalFolders.Id).Select(a => a.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            var hi = Ui.T(Greeting(now, name), 24, true, null, 2); hi.FontFamily = Ui.Head; AutomationProperties.SetHeadingLevel(hi, AutomationHeadingLevel.Level1); sp.Children.Add(hi);
            var plan = Make(c, now, Vips.Count(c.P) > 0 ? w.View("inbox", "all") : null);
            sp.Children.Add(Ui.Muted(now.ToString("dddd d MMMM", CultureInfo.CurrentCulture) + "  -  " + Summary(plan), 12.5, 16));
            var acts = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
            var nw = Ui.Btn("New email", () => c.Compose(null), true, "Write an email (Ctrl+N)"); acts.Children.Add(nw);
            acts.Children.Add(Ui.Ghost("Open inbox", () => w.Show("inbox"), "Go to the inbox"));
            acts.Children.Add(Ui.Ghost("Calendar", () => w.Show("calendar"), "Open the calendar"));
            sp.Children.Add(acts);
            var cards = new WrapPanel(); sp.Children.Add(cards);
            Action again = () => w.Show("today");
            cards.Children.Add(Card("Meetings", "calendar", plan.Meetings.Count == 0 ? null : plan.Meetings.Take(6).Select(o => MeetingRow(w, o, now)), "No more meetings today."));
            cards.Children.Add(Card("Tasks", "list-check", plan.Tasks.Count == 0 ? null : plan.Tasks.Take(6).Select(t => TaskRow(w, t, now, again)), TaskStore.Current == null ? "Tasks aren't set up." : "Nothing due."));
            cards.Children.Add(Card("Follow-ups", "reply", plan.FollowUps.Count == 0 ? null : plan.FollowUps.Take(5).Select(f => FollowRow(w, f, now)), "Nobody to chase."));
            if (!SafeStart.On) cards.Children.Add(Card("Deliveries", "truck", plan.Deliveries.Count == 0 ? null : plan.Deliveries.Select(d => DeliveryRow(w, d, now)), "Nothing on the way."));
            if (Vips.Count(c.P) > 0) cards.Children.Add(Card("From your VIPs", "star", plan.Vip.Count == 0 ? null : plan.Vip.Select(m => MailRow(w, m)), "You're up to date."));
            cards.Children.Add(Card("Back today", "clock", plan.Snoozes.Count == 0 ? null : plan.Snoozes.Take(5).Select(s => SnoozeRow(w, s)), "No snoozed mail comes back today."));
            return sp;
        }
        public static string Summary(Plan p)
        {
            var bits = new List<string>();
            if (p.Meetings.Count > 0) bits.Add(p.Meetings.Count + (p.Meetings.Count == 1 ? " meeting" : " meetings"));
            if (p.Tasks.Count > 0) bits.Add(p.Tasks.Count + (p.Tasks.Count == 1 ? " task" : " tasks") + " due");
            if (p.Vip.Count > 0) bits.Add(p.Vip.Count + " from VIPs");
            return bits.Count == 0 ? "a clear day" : string.Join(", ", bits);
        }

        static Border Card(string title, string icon, IEnumerable<FrameworkElement> rows, string empty)
        {
            var sp = new StackPanel();
            var head = Icons.WithText(icon, title, 13, Ui.R("Text")); head.Margin = new Thickness(0, 0, 0, 8); sp.Children.Add(head);
            AutomationProperties.SetHeadingLevel(head, AutomationHeadingLevel.Level2); AutomationProperties.SetName(head, title);
            if (rows == null) sp.Children.Add(Ui.Muted(empty, 12));
            else foreach (var r in rows) sp.Children.Add(r);
            var card = Ui.Card(sp, 14); card.Width = 340; card.MinHeight = 120; card.Margin = new Thickness(0, 0, 12, 12); card.VerticalAlignment = VerticalAlignment.Top;
            AutomationProperties.SetName(card, title);
            return card;
        }
        static DockPanel Row(string when, Brush whenFg, string text, string tip, Action open)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var wt = Ui.T(when, 12, false, whenFg ?? Ui.R("Muted")); wt.Width = 64; wt.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(wt, Dock.Left); row.Children.Add(wt);
            row.Tag = new Tuple<string, Action>(text, open);
            return row;
        }
        static FrameworkElement Finish(DockPanel row)
        {
            var tg = (Tuple<string, Action>)row.Tag; row.Tag = null;
            var t = Ui.T(tg.Item1, 12.5, false, Ui.R("Text")); t.TextTrimming = TextTrimming.CharacterEllipsis; t.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(t);
            if (tg.Item2 != null)
            {
                row.Width = 304;   // the card inside its padding: the Ghost template lays its content out in a StackPanel, so without a width the text never trims
                var b = new Button { Style = Ui.S("Ghost"), Content = row, Padding = new Thickness(4, 1, 4, 1), HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(-4, 0, -4, 0) };
                b.Click += (s, e) => tg.Item2(); AutomationProperties.SetName(b, ((TextBlock)row.Children[0]).Text + ", " + tg.Item1); return b;
            }
            return row;
        }
        static FrameworkElement MeetingRow(MainWindow w, CalOcc o, DateTime now)
        {
            var nowU = Cal.ToUtc(now, Cal.Zone); bool ongoing = !o.AllDay && o.Start <= nowU;
            var row = Row(o.AllDay ? "All day" : ongoing ? "Now" : CalUi.Hm(o.LocalStart), ongoing ? Ui.R("AccentBrush") : null, string.IsNullOrEmpty(o.Ev.Summary) ? "(no title)" : o.Ev.Summary, null, () => { CalendarPage.Anchor = o.LocalStart.Date; w.Show("calendar"); });
            var j = OnlineMeetings.Of(o);
            var f = Finish(row);
            if (j == null) return f;
            var d = new DockPanel(); var jb = OnlineMeetings.Button(w, j, ongoing || (o.Start - nowU).TotalMinutes <= 15); jb.Padding = new Thickness(8, 1, 8, 1); jb.FontSize = 11.5; jb.Margin = new Thickness(6, 0, 0, 0); jb.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(jb, Dock.Right); d.Children.Add(jb); d.Children.Add(f); return d;
        }
        static FrameworkElement TaskRow(MainWindow w, TaskItem t, DateTime now, Action again)
        {
            bool late = t.DueDate.Value.Date < now.Date;
            var d = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
            var ck = TaskUi.Check(t, () => { TaskStore.Current.Complete(t, true); w.Say("Task done: " + t.Shown); again(); }, 14); ck.Margin = new Thickness(0, 0, 8, 0); ck.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(ck, Dock.Left);
            AutomationProperties.SetName(ck, "Done: " + t.Shown);
            d.Children.Add(ck);
            d.Children.Add(Finish(Row(late ? "Overdue" : "Today", late ? Ui.R("Red") : null, t.Shown, null, () => { TasksPage.SelectedId = t.Id; w.Show("tasks"); })));
            return d;
        }
        static FrameworkElement FollowRow(MainWindow w, FollowUp f, DateTime now)
        {
            var who = FollowUpUi.ShortTo(f.To);
            return Finish(Row(f.IsDue ? "No reply" : CalUi.Hm(f.DueAt), f.IsDue ? Ui.R("Amber") : null, (f.Kind == "self" ? "" : (string.IsNullOrEmpty(who) ? "" : who + ": ")) + (f.Subject ?? "(no subject)"), null, () => OpenKey(w, f.Key)));
        }
        static FrameworkElement DeliveryRow(MainWindow w, SmartCard s, DateTime now)
        {
            var at = SmartCards.StartOf(s);
            var when = at == null ? "On its way" : at.Value.Date == now.Date ? "Today" : at.Value.Date == now.Date.AddDays(1) ? "Tomorrow" : at.Value.ToString("ddd", CultureInfo.CurrentCulture);
            return Finish(Row(when, at != null && at.Value.Date == now.Date ? Ui.R("Green") : null, SmartCards.Heading(s), null, () => w.Show("trips")));
        }
        static FrameworkElement MailRow(MainWindow w, MailItem m)
        {
            return Finish(Row(m.When.Date == Clock().Date ? m.When.ToString("HH:mm") : m.When.ToString("d MMM"), null, (m.Sender ?? "") + ": " + (m.Subject ?? "(no subject)"), null, () => OpenKey(w, m.Key)));
        }
        static FrameworkElement SnoozeRow(MainWindow w, Snooze s)
        {
            DateTime u; DateTime.TryParse(s.Until, CultureInfo.InvariantCulture, DateTimeStyles.None, out u);
            return Finish(Row(u.ToString("HH:mm"), null, s.Subject ?? "(no subject)", null, () => w.Show("snoozed")));
        }
        static void OpenKey(MainWindow w, string key)
        {
            var m = key == null ? null : w.c.Store.Find(key);
            if (m == null) { w.Show("inbox"); return; }
            w.Show("inbox"); w.Open(m, null);
        }
    }
}
