// Hallow Email 1.4 - the Calendar tab: Day / Week / Month / Agenda views with a mini month and your calendars on the left, drag to
// move or stretch events, the event editor ("just this one / all events" for repeating ones), conflicts to settle, the calendar
// sign-in per account, reminder toasts and the "Next up" card above the inbox list. Data and sync: Calendar140.cs, CalSync140.cs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace HallowEmail
{
    public static class CalUi
    {
        public static Color ColorOf(string hex) { try { return (Color)ColorConverter.ConvertFromString(hex ?? Cal.Colors[0]); } catch { return (Color)ColorConverter.ConvertFromString(Cal.Colors[0]); } }
        public static Brush Solid(string hex) { var b = new SolidColorBrush(ColorOf(hex)); b.Freeze(); return b; }
        public static Brush Tint(string hex, byte alpha = 0) { var c = ColorOf(hex); c.A = alpha > 0 ? alpha : (byte)(Program.Light ? 0x2E : 0x48); var b = new SolidColorBrush(c); b.Freeze(); return b; }
        public static string ColorFor(CalStore s, CalEvent e) { var c = s.Calendar(e.CalendarId); return c == null ? Cal.Colors[0] : c.Color ?? Cal.Colors[0]; }
        public static CultureInfo Ci { get { return CultureInfo.InvariantCulture; } }
        public static string Hm(DateTime d) { return d.ToString("HH:mm", Ci); }
        public static string Range(CalOcc o)
        {
            if (o.AllDay) { var days = (int)Math.Round((o.LocalEnd - o.LocalStart).TotalDays); return days > 1 ? "All day, " + o.LocalStart.ToString("d MMM", Ci) + " - " + o.LocalEnd.AddDays(-1).ToString("d MMM", Ci) : "All day"; }
            var s = o.LocalStart; var e = o.LocalEnd;
            return s.Date == e.Date || e == e.Date && e.AddDays(-1).Date == s.Date ? Hm(s) + " - " + Hm(e) : Hm(s) + " - " + e.ToString("ddd d MMM HH:mm", Ci);
        }
        public static string DayWord(DateTime d, DateTime now)
        {
            if (d.Date == now.Date) return "Today"; if (d.Date == now.Date.AddDays(1)) return "Tomorrow"; if (d.Date == now.Date.AddDays(-1)) return "Yesterday";
            return d.ToString(d.Year == now.Year ? "dddd d MMMM" : "dddd d MMMM yyyy", Ci);
        }
        public static DateTime WeekStart(DateTime d) { int back = ((int)d.DayOfWeek + 6) % 7; return d.Date.AddDays(-back); }
        public static string ZoneNote(CalEvent e)
        {
            if (e.AllDay || e.TzId == null) return null; var z = Cal.ZoneOf(e); if (z.Id == Cal.Zone.Id) return null;
            return "Set in " + (e.TzId == "UTC" ? "UTC" : Invites.ShortZone(Cal.IanaOf(e)));
        }
        // a quiet "dot + text" for small places
        public static FrameworkElement Dot(string hex, double size = 8) { return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Solid(hex), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) }; }
        public static bool IsMine(CalEvent e, IEnumerable<Account> accs)
        {
            return string.IsNullOrEmpty(e.Organizer) || accs.Any(a => string.Equals(a.Email, e.Organizer, StringComparison.OrdinalIgnoreCase) || (a.SendAs ?? new List<string>()).Any(x => string.Equals(x, e.Organizer, StringComparison.OrdinalIgnoreCase)));
        }
    }

    // the time grid of one day: event blocks laid out side by side where they overlap; hour lines and the "now" line drawn underneath
    public class DayPanel : Panel
    {
        public class Slot { public double Start, End; public int Col, Cols = 1; }
        public double HourH = 48; public double NowMinute = -1;
        public List<double[]> Off;   // 2.1: minutes outside working hours (shaded)
        public DayPanel() { Background = Brushes.Transparent; ClipToBounds = true; }
        protected override Size MeasureOverride(Size a)
        {
            var w = double.IsInfinity(a.Width) ? 120 : a.Width;
            foreach (UIElement ch in InternalChildren) ch.Measure(new Size(w, 24 * HourH));
            return new Size(double.IsInfinity(a.Width) ? 0 : a.Width, 24 * HourH);
        }
        protected override Size ArrangeOverride(Size f)
        {
            foreach (UIElement ch in InternalChildren)
            {
                var sl = (ch as FrameworkElement) == null ? null : ((FrameworkElement)ch).Tag as Slot;
                if (sl == null) { ch.Arrange(new Rect(0, 0, f.Width, f.Height)); continue; }
                var colW = (f.Width - 6) / Math.Max(1, sl.Cols); var y = sl.Start / 60 * HourH; var h = Math.Max(20, (sl.End - sl.Start) / 60 * HourH - 2);
                ch.Arrange(new Rect(2 + sl.Col * colW, y + 1, Math.Max(12, colW - 2), h));
            }
            return f;
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (Off != null) { var shade = Ui.R("PanelHi").Clone(); shade.Opacity = 0.55; shade.Freeze(); foreach (var r in Off) dc.DrawRectangle(shade, null, new Rect(0, r[0] / 60 * HourH, ActualWidth, Math.Max(0, (r[1] - r[0]) / 60 * HourH))); }   // 2.1
            var line = new Pen(Ui.R("LineDim"), 1); line.Freeze(); var half = new Pen(Ui.R("LineDim"), 0.5) { DashStyle = new DashStyle(new double[] { 2, 4 }, 0) }; half.Freeze();
            for (int h = 0; h < 24; h++) { dc.DrawLine(line, new Point(0, h * HourH + 0.5), new Point(ActualWidth, h * HourH + 0.5)); dc.DrawLine(half, new Point(0, h * HourH + HourH / 2 + 0.5), new Point(ActualWidth, h * HourH + HourH / 2 + 0.5)); }
            dc.DrawLine(line, new Point(0.5, 0), new Point(0.5, 24 * HourH));
            if (NowMinute >= 0) { var y = NowMinute / 60 * HourH; var p = new Pen(Ui.R("Red"), 2); p.Freeze(); dc.DrawLine(p, new Point(0, y), new Point(ActualWidth, y)); dc.DrawEllipse(Ui.R("Red"), null, new Point(3, y), 4, 4); }
        }
        // side-by-side columns for overlapping events (each cluster of overlaps shares its width)
        public static void Layout(List<Slot> l)
        {
            var sorted = l.OrderBy(x => x.Start).ThenByDescending(x => x.End - x.Start).ToList();
            var cluster = new List<Slot>(); var ends = new List<double>(); double clusterEnd = -1;
            Action close = () => { foreach (var x in cluster) x.Cols = ends.Count; cluster.Clear(); ends.Clear(); };
            foreach (var s in sorted)
            {
                if (s.Start >= clusterEnd && cluster.Count > 0) close();
                int col = ends.FindIndex(e => e <= s.Start); if (col < 0) { col = ends.Count; ends.Add(s.End); } else ends[col] = s.End;
                s.Col = col; cluster.Add(s); clusterEnd = Math.Max(clusterEnd, s.End);
            }
            if (cluster.Count > 0) close();
        }
    }

    public class CalendarPage
    {
        public static string Mode = "week"; public static DateTime? Anchor; public static string Query = ""; public static string SelectedKey; public static DateTime? MiniMonth;
        public static double? ScrollY; public static CalendarPage Current;
        public const double HourH = 48;
        readonly MainWindow w; readonly CalStore s; Grid root; TextBox search;
        DateTime Day { get { if (Anchor == null) Anchor = Cal.Now.Date; return Anchor.Value; } set { Anchor = value.Date; } }
        public CalendarPage(MainWindow w) { this.w = w; s = Cal.Current; Current = this; }
        public static FrameworkElement Build(MainWindow w) { var p = new CalendarPage(w); return p.Make(); }

        FrameworkElement Make()
        {
            root = new Grid();
            if (s == null) { root.Children.Add(Ui.Muted("The calendar isn't ready.", 12.5)); return root; }
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(236) });
            root.SizeChanged += (o, e) => { var narrow = e.NewSize.Width < 900; root.ColumnDefinitions[0].Width = new GridLength(narrow ? 0 : 236); };
            root.ColumnDefinitions.Add(new ColumnDefinition());
            Fill(); return root;
        }
        public void Refresh() { if (root == null || s == null) return; Fill(); }
        void Fill()
        {
            CalExtras.SyncBirthdays(s, w.c.P, w.c.S.BirthdaysOn);   // 1.8: the read-only Birthdays calendar follows your contacts
            var keepFocus = search != null && search.IsKeyboardFocusWithin; var caret = search == null ? 0 : search.CaretIndex;
            root.Children.Clear();
            var left = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = Left() };
            root.Children.Add(left);
            var right = new DockPanel(); Grid.SetColumn(right, 1);
            var head = Header(); DockPanel.SetDock(head, Dock.Top); right.Children.Add(head);
            var banner = Conflicts(); if (banner != null) { DockPanel.SetDock(banner, Dock.Top); right.Children.Add(banner); }
            FrameworkElement view;
            if (!string.IsNullOrWhiteSpace(Query)) view = Agenda(CalSearch.Find(s, Query, Cal.Now), true);
            else if (Mode == "month") view = Month();
            else if (Mode == "agenda") view = Agenda(s.Between(Cal.ToUtc(Day, Cal.Zone), Cal.ToUtc(Day.AddDays(60), Cal.Zone)), false);
            else view = Week(Mode == "day" ? 1 : 7);
            right.Children.Add(view);
            root.Children.Add(right);
            if (keepFocus) w.Dispatcher.BeginInvoke(new Action(() => { search.Focus(); search.CaretIndex = Math.Min(caret, search.Text.Length); }), DispatcherPriority.Input);
        }

        // ---------------- header: Today, < >, the title, the four views, search, New event, more
        FrameworkElement Header()
        {
            var head = new DockPanel { Margin = new Thickness(20, 16, 20, 10) };
            var rightSide = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var m in new[] { new[] { "day", "Day", "D" }, new[] { "week", "Week", "W" }, new[] { "month", "Month", "M" }, new[] { "agenda", "Agenda", "A" } })
            {
                var mm = m[0]; var pill = new SwitchToggle { Style = Ui.S("Pill"), Content = m[1], IsChecked = Mode == mm && string.IsNullOrWhiteSpace(Query), Margin = new Thickness(0, 0, 2, 0), ToolTip = m[1] + " (" + m[2] + ")" };
                pill.Click += (o, e) => { Mode = mm; Query = ""; Refresh(); }; rightSide.Children.Add(pill);
            }
            search = new TextBox { Text = Query, Style = Ui.S("Search"), Width = 170, Margin = new Thickness(10, 0, 4, 0), ToolTip = "Search every event: title, place, notes and people (Ctrl+F)" };
            var hint = new TextBlock { Text = "Search events", Foreground = Ui.R("Muted"), FontSize = 13, Margin = new Thickness(43, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Visibility = string.IsNullOrEmpty(Query) ? Visibility.Visible : Visibility.Collapsed };
            var mag = Icons.Make("magnifying-glass", 13, Ui.R("Muted")); mag.HorizontalAlignment = HorizontalAlignment.Left; mag.Margin = new Thickness(22, 0, 0, 0); mag.VerticalAlignment = VerticalAlignment.Center; mag.IsHitTestVisible = false;
            search.TextChanged += (o, e) => { hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Query = search.Text; Refresh(); };
            rightSide.Children.Add(new Grid { Children = { search, hint, mag } }); var sb = search; head.SizeChanged += (o, e) => { sb.Width = e.NewSize.Width < 760 ? 136 : 170; };   // 2.5: a narrow window keeps the week readable
            var more = Ui.IconBtn("More actions", null); more.Click += (o, e) => MoreMenu(more); rightSide.Children.Add(more);
            DockPanel.SetDock(rightSide, Dock.Right); head.Children.Add(rightSide);
            var nav = new DockPanel { VerticalAlignment = VerticalAlignment.Center, LastChildFill = true };
            var today = Ui.Btn("Today", () => { Day = Cal.Now.Date; MiniMonth = null; Query = ""; ScrollY = null; Refresh(); }, false, "Go to today (T)"); nav.Children.Add(today);
            nav.Children.Add(Ui.IconBtn("Previous", () => Move(-1), "Previous (Left arrow)"));
            nav.Children.Add(Ui.IconBtn("Next", () => Move(1), "Next (Right arrow)"));
            var title = Ui.T(Title(), 18, true); title.TextWrapping = TextWrapping.NoWrap; title.TextTrimming = TextTrimming.CharacterEllipsis; title.VerticalAlignment = VerticalAlignment.Center; title.Margin = new Thickness(12, 0, 12, 0);
            nav.Children.Add(title);
            head.Children.Add(nav);
            return head;
        }
        string Title()
        {
            if (!string.IsNullOrWhiteSpace(Query)) return "Search";
            var ci = CalUi.Ci; var d = Day;
            switch (Mode)
            {
                case "day": return d.ToString("dddd d MMMM yyyy", ci);
                case "month": return d.ToString("MMMM yyyy", ci);
                case "agenda": return "From " + d.ToString("d MMMM yyyy", ci);
                default: var a = CalUi.WeekStart(d); var b = a.AddDays(6); return a.Month == b.Month ? a.Day + " - " + b.ToString("d MMMM yyyy", ci) : a.Year == b.Year ? a.ToString("d MMM", ci) + " - " + b.ToString("d MMM yyyy", ci) : a.ToString("d MMM yyyy", ci) + " - " + b.ToString("d MMM yyyy", ci);
            }
        }
        public void Move(int dir)
        {
            switch (Mode) { case "day": Day = Day.AddDays(dir); break; case "month": Day = Day.AddMonths(dir); break; case "agenda": Day = Day.AddDays(7 * dir); break; default: Day = Day.AddDays(7 * dir); break; }
            MiniMonth = null; Refresh();
        }
        DateTime DefaultStart()
        {
            var now = Cal.Now; var d = Day;
            if (Mode == "week" && (now.Date < CalUi.WeekStart(d) || now.Date > CalUi.WeekStart(d).AddDays(6))) return CalUi.WeekStart(d).AddHours(9);
            if (d.Date != now.Date && Mode != "week") return d.Date.AddHours(9);
            var t = now.Date.AddHours(now.Hour + 1); return t;
        }
        void MoreMenu(Button anchor)
        {
            var m = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
            Action<string, Action> item = (t, a) => { var mi = new MenuItem { Header = t }; mi.Click += (o, e) => a(); m.Items.Add(mi); };
            item("Import .ics file...", ImportIcs);
            item("Export shown calendars as .ics...", ExportIcs);
            item("Print / Save as PDF...", () => CalExtras.PrintWindow(w, s, Mode, Day).ShowDialog());   // 1.8
            item("Book focus time...", () => Timebox.FocusAsk(w));   // 2.1
            item("Share a calendar...", () => CalShare.Pick(w));   // 2.1
            item("Working hours...", () => w.Show("settings"));   // 2.1
            item("Sync now", () => { if (CalSync.Current != null) { CalSync.Current.SyncNow(); w.Say("Syncing calendars..."); } });
            item("Calendar accounts...", () => w.Show("settings"));
            m.IsOpen = true;
        }
        void ImportIcs()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Calendar files (*.ics)|*.ics|All files|*.*", Title = "Import events" };
            if (dlg.ShowDialog(w) != true) return;
            try
            {
                var text = File.ReadAllText(dlg.FileName); var target = PickCalendar("Import into which calendar?"); if (target == null) return;
                var n = CalIcs.Import(s, text, target.Id); w.Say(n == 0 ? "No events in that file." : "Imported " + n + (n == 1 ? " event" : " events") + " into " + target.Name + ".");
                if (!target.Local) s.Done();
            }
            catch (Exception ex) { w.Say("Couldn't import it: " + ex.Message); }
        }
        void ExportIcs()
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "Calendar files (*.ics)|*.ics", FileName = "calendar.ics", Title = "Export events" };
            if (dlg.ShowDialog(w) != true) return;
            try { File.WriteAllText(dlg.FileName, CalIcs.Export(s, s.Calendars().Where(c => !c.Hidden).Select(c => c.Id)), new System.Text.UTF8Encoding(false)); w.Say("Saved " + Path.GetFileName(dlg.FileName) + "."); }
            catch (Exception ex) { w.Say("Couldn't save it: " + ex.Message); }
        }
        CalCalendar PickCalendar(string title)
        {
            var cals = s.Calendars().Where(c => !c.ReadOnly).ToList(); if (cals.Count == 1) return cals[0];
            var dw = Dialogs.Make("Hallow Email", 380, w); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; dw.Content = sp;
            sp.Children.Add(Ui.T(title, 15, true, null, 8)); CalCalendar pick = null;
            foreach (var c in cals) { var cc = c; var b = TemplatesPage.Row(); var dp = new DockPanel(); dp.Children.Add(CalUi.Dot(c.Color)); dp.Children.Add(Ui.T(c.Name + (c.Account == null ? "" : "  -  " + AccountName(c.Account)), 12.5)); b.Content = dp; b.Click += (o, e) => { pick = cc; dw.Close(); }; sp.Children.Add(b); }
            var cn = Ui.Btn("Cancel", () => dw.Close()); cn.HorizontalAlignment = HorizontalAlignment.Right; cn.Margin = new Thickness(0, 10, 0, 0); sp.Children.Add(cn);
            dw.ShowDialog(); return pick;
        }
        string AccountName(string id) { var a = w.c.P.Find(id); return a == null ? "" : a.Display; }

        // ---------------- left: mini month, calendars, accounts
        FrameworkElement Left()
        {
            var sp = new StackPanel { Margin = new Thickness(16, 18, 8, 16) };
            var add = Ui.Btn("New event", () => NewEvent(DefaultStart(), false), true, "New event (N)"); add.HorizontalAlignment = HorizontalAlignment.Stretch; add.Margin = new Thickness(0, 0, 8, 16); add.Padding = new Thickness(12, 8, 12, 8);
            sp.Children.Add(add);
            var ft = Ui.Ghost("Find a time", () => FindTimeUi.FromCalendar(w, this, Day), "See when people are free and pick a time that suits everyone"); ft.HorizontalAlignment = HorizontalAlignment.Left; ft.Margin = new Thickness(-8, -10, 0, 10); sp.Children.Add(ft);   // 1.7
            sp.Children.Add(Mini());
            var myDay = Timebox.Tasks(w); if (myDay != null) sp.Children.Add(myDay);   // 2.1: drag today's tasks onto the week
            sp.Children.Add(new Border { Height = 18 });
            sp.Children.Add(Ui.Caps("Calendars")); sp.Children.Add(new Border { Height = 6 });
            var cals = s.Calendars(); var accs = w.c.P.Accounts;
            foreach (var g in cals.GroupBy(c => c.Account ?? "").OrderBy(g => g.Key == "" ? 0 : 1))
            {
                if (g.Key != "") { var a = w.c.P.Find(g.Key); var cap = Ui.Muted(a == null ? "Account" : a.Display, 11.5); cap.Margin = new Thickness(2, 8, 0, 2); sp.Children.Add(cap); }
                foreach (var c in g.Where(x => !x.Shared)) sp.Children.Add(CalRow(c));
                if (g.Key != "")
                {
                    string kind = null; var st = Snap.On ? "Synced 14:25" : CalSync.State(s, g.Key, out kind);
                    if (st != null) { var t = Ui.Muted(st, 11); t.Margin = new Thickness(22, 0, 0, 2); if (kind == "error" || kind == "signin") t.Foreground = Ui.R("Red"); else if (kind == "offline") t.Foreground = Ui.R("Amber"); t.ToolTip = st; t.TextTrimming = TextTrimming.CharacterEllipsis; t.TextWrapping = TextWrapping.NoWrap; sp.Children.Add(t); }
                }
            }
            // 1.7: other people's calendars shared with you, from every account
            var shared = cals.Where(c => c.Shared).ToList();
            if (shared.Count > 0) { var cap = Ui.Muted("Shared with me", 11.5); cap.Margin = new Thickness(2, 10, 0, 2); sp.Children.Add(cap); foreach (var c in shared) sp.Children.Add(CalRow(c)); }
            var off = accs.Where(a => !a.CalendarOn).ToList();
            if (off.Count > 0)
            {
                sp.Children.Add(new Border { Height = 14 });
                sp.Children.Add(Ui.Caps("Add a calendar"));
                foreach (var a in off) { var aa = a; var b = Ui.Ghost("Turn on for " + a.Display, () => CalAccountWindow.Open(w, aa)); b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(-8, 4, 0, 0); b.ToolTip = "Show " + a.Email + "'s calendar here (asks for permission first)"; sp.Children.Add(b); }
            }
            return sp;
        }
        FrameworkElement CalRow(CalCalendar c)
        {
            var cc = c; var dp = new DockPanel { Margin = new Thickness(0, 2, 0, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var box = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(2), BorderBrush = CalUi.Solid(c.Color), Background = c.Hidden ? Brushes.Transparent : CalUi.Solid(c.Color), Margin = new Thickness(2, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
            if (!c.Hidden) box.Child = new System.Windows.Shapes.Path { Data = Icons.Get("check"), Fill = Brushes.White, Stretch = Stretch.Uniform, Width = 8, Height = 8 };
            dp.Children.Add(box);
            var name = Ui.T(c.Name + (c.Shared && !string.IsNullOrEmpty(c.Owner) && c.Owner != c.Name ? "  -  " + c.Owner : "") + (c.ReadOnly ? "  (read-only)" : ""), 12.5, false, Ui.R(c.Hidden ? "Muted" : "Text")); name.TextWrapping = TextWrapping.NoWrap; name.TextTrimming = TextTrimming.CharacterEllipsis; name.VerticalAlignment = VerticalAlignment.Center;
            dp.Children.Add(name);
            dp.ToolTip = (c.Hidden ? "Show " : "Hide ") + c.Name + " (right-click for its colour)";
            dp.MouseLeftButtonUp += (o, e) => { lock (s.Lock) cc.Hidden = !cc.Hidden; s.Save(); Refresh(); w.RefreshNextUp(); };
            var menu = new ContextMenu();
            for (int i = 0; i < Cal.Colors.Length; i++)
            {
                var hex = Cal.Colors[i]; var mi = new MenuItem { Header = Cal.ColorNames[i], Icon = CalUi.Dot(hex, 10), IsChecked = string.Equals(hex, c.Color, StringComparison.OrdinalIgnoreCase) };
                mi.Click += (o, e) => { lock (s.Lock) cc.Color = hex; s.Save(); Refresh(); }; menu.Items.Add(mi);
            }
            if (c.Local) { var rn = new MenuItem { Header = "Rename..." }; rn.Click += (o, e) => { var n = Dialogs.Ask(w, "Rename calendar", null, cc.Name); if (!string.IsNullOrWhiteSpace(n)) { lock (s.Lock) cc.Name = n.Trim(); s.Save(); Refresh(); } }; menu.Items.Add(rn); }
            if (!c.Shared) { menu.Items.Add(new Separator()); var sh = new MenuItem { Header = "Share..." }; sh.Click += (o, e) => CalShare.Open(w, cc); menu.Items.Add(sh); }   // 2.1
            dp.ContextMenu = menu;
            return dp;
        }
        FrameworkElement Mini()
        {
            var mm = MiniMonth ?? new DateTime(Day.Year, Day.Month, 1); var ci = CalUi.Ci; var now = Cal.Now.Date;
            var sp = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var nx = Ui.IconBtn("Next", () => { MiniMonth = mm.AddMonths(1); Refresh(); }, "Next month"); nx.Padding = new Thickness(6); DockPanel.SetDock(nx, Dock.Right); head.Children.Add(nx);
            var pv = Ui.IconBtn("Previous", () => { MiniMonth = mm.AddMonths(-1); Refresh(); }, "Previous month"); pv.Padding = new Thickness(6); DockPanel.SetDock(pv, Dock.Right); head.Children.Add(pv);
            var t = Ui.T(mm.ToString("MMMM yyyy", ci), 13, true); t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(4, 0, 0, 0); head.Children.Add(t);
            sp.Children.Add(head);
            var g = new UniformGrid { Columns = 7 };
            foreach (var d in new[] { "M", "T", "W", "T", "F", "S", "S" }) g.Children.Add(new TextBlock { Text = d, FontSize = 10.5, Foreground = Ui.R("Muted"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) });
            var first = CalUi.WeekStart(mm); var busy = new HashSet<DateTime>(s.Between(Cal.ToUtc(first, Cal.Zone), Cal.ToUtc(first.AddDays(42), Cal.Zone)).Where(o => !o.Ev.Cancelled).SelectMany(o => Enumerable.Range(0, Math.Max(1, (int)Math.Ceiling((o.LocalEnd.Date - o.LocalStart.Date).TotalDays) + (o.AllDay ? 0 : 1))).Select(i => o.LocalStart.Date.AddDays(i))));
            var ws = CalUi.WeekStart(Day);
            for (int i = 0; i < 42; i++)
            {
                var d = first.AddDays(i); var dd = d;
                bool inView = Mode == "week" && string.IsNullOrWhiteSpace(Query) ? d >= ws && d < ws.AddDays(7) : d == Day;
                var cell = new Grid { Height = 28, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = d.ToString("dddd d MMMM", ci) };
                var circle = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                if (d == now) circle.Background = Ui.R("AccentBrush"); else if (inView) circle.Background = Ui.R("PanelHi");
                cell.Children.Add(circle);
                cell.Children.Add(new TextBlock { Text = d.Day.ToString(), FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = d == now ? Ui.R("OnAccent") : d.Month != mm.Month ? Ui.R("Faint") : Ui.R("Text"), FontWeight = d == now ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, 0, 0, 2) });
                if (busy.Contains(d) && d != now) cell.Children.Add(new Border { Width = 4, Height = 4, CornerRadius = new CornerRadius(2), Background = Ui.R("Muted"), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 1) });
                cell.MouseLeftButtonUp += (o, e) => { Day = dd; MiniMonth = null; Query = ""; if (Mode == "agenda") { } ScrollY = null; Refresh(); };
                g.Children.Add(cell);
            }
            sp.Children.Add(g);
            return sp;
        }

        // ---------------- conflicts: changed here and on the server
        FrameworkElement Conflicts()
        {
            List<CalEvent> l; lock (s.Lock) l = s.Data.Events.Where(e => e.Conflict && e.MasterId == null).ToList();
            if (l.Count == 0) return null;
            var e0 = l[0]; CalItem theirs = null; try { theirs = e0.Theirs == null ? null : Json.Read<CalItem>(System.Text.Encoding.UTF8.GetBytes(e0.Theirs)); } catch { }
            var sp = new StackPanel();
            var top = new StackPanel { Orientation = Orientation.Horizontal }; var ic = Icons.Make("triangle-exclamation", 13, Ui.R("Amber")); ic.Margin = new Thickness(0, 0, 8, 0); ic.VerticalAlignment = VerticalAlignment.Center; top.Children.Add(ic);
            top.Children.Add(Ui.T("\"" + (e0.Summary ?? "") + "\" changed here and on the server since the last sync" + (l.Count > 1 ? " (and " + (l.Count - 1) + " more)" : ""), 12.5, true));
            sp.Children.Add(top);
            string mine = e0.PendingDelete ? "you deleted it" : e0.StartWall.ToString("ddd d MMM HH:mm", CalUi.Ci) + (e0.Summary != null ? ", \"" + e0.Summary + "\"" : "");
            string their = theirs == null || theirs.Master == null ? "it was deleted there" : theirs.Master.StartWall.ToString("ddd d MMM HH:mm", CalUi.Ci) + ", \"" + theirs.Master.Summary + "\"";
            var why = Ui.Muted("Yours: " + mine + ".   Theirs: " + their + ".", 12); why.Margin = new Thickness(21, 2, 0, 6); sp.Children.Add(why);
            var row = new WrapPanel { Margin = new Thickness(17, 0, 0, 0) };
            row.Children.Add(Ui.Btn("Keep mine", () => { CalSync.Resolve(s, e0, true); w.Say("Keeping your version - it goes to the server on the next sync."); }, true, "Your version replaces the server's"));
            row.Children.Add(Ui.Ghost("Keep theirs", () => { CalSync.Resolve(s, e0, false); w.Say("Took the server's version."); }, "The server's version replaces yours"));
            sp.Children.Add(row);
            return new Border { Background = Ui.R("AmberBg"), CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(20, 0, 20, 10), Child = sp };
        }

        // ---------------- an event block (week/day) / chip (month)
        Border Block(CalOcc o, bool compact)
        {
            var hex = CalUi.ColorFor(s, o.Master); var sel = SelectedKey == o.Key + "|" + Cal.Wall(o.RecId);
            var sp = new StackPanel();
            var title = new TextBlock { Text = string.IsNullOrEmpty(o.Ev.Summary) ? "(no title)" : o.Ev.Summary, FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.R("Text") };
            if (o.Ev.Cancelled) title.TextDecorations = TextDecorations.Strikethrough;
            if (compact) title.TextWrapping = TextWrapping.NoWrap; else title.TextWrapping = TextWrapping.Wrap;
            sp.Children.Add(title);
            if (!compact) { var t = Ui.Muted(CalUi.Range(o) + (string.IsNullOrEmpty(o.Ev.Location) ? "" : "  |  " + o.Ev.Location), 11); t.TextTrimming = TextTrimming.CharacterEllipsis; sp.Children.Add(t); }
            var cats = o.Ev.Categories ?? o.Master.Categories;   // 1.8: colour categories
            if (!compact && cats != null && cats.Count > 0 && (o.LocalEnd - o.LocalStart).TotalMinutes >= 90) { var cp = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) }; foreach (var cn in cats) cp.Children.Add(CategoryList.Pill(w.c.P, cn, true)); sp.Children.Add(cp); }
            var b = new Border { Background = CalUi.Tint(hex), BorderBrush = CalUi.Solid(hex), BorderThickness = new Thickness(3, 0, 0, 0), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 3, 4, 3), Child = sp, Cursor = Cursors.Hand, ClipToBounds = true };
            if (sel) { b.BorderThickness = new Thickness(3, 1.5, 1.5, 1.5); }
            if (o.Ev.Conflict || o.Master.Conflict) { b.BorderBrush = Ui.R("Amber"); b.BorderThickness = new Thickness(3, 1.5, 1.5, 1.5); }
            bool faded = o.Ev.Cancelled || string.Equals(o.Ev.MyStatus, "DECLINED", StringComparison.OrdinalIgnoreCase) || string.Equals(o.Ev.MyStatus, "TENTATIVE", StringComparison.OrdinalIgnoreCase) && false;
            if (faded) b.Opacity = 0.55;
            var tip = (o.Ev.Summary ?? "") + "\n" + CalUi.DayWord(o.LocalStart, Cal.Now) + ", " + CalUi.Range(o) + (string.IsNullOrEmpty(o.Ev.Location) ? "" : "\n" + o.Ev.Location) + (o.Master.Repeats ? "\n" + Cal.Describe(o.Master) : "") + (o.Ev.Cancelled ? "\nCancelled by the organiser" : "") + (o.Master.Dirty && !Local(o) ? "\nWaiting to sync" : "") + (ReadOnly(o) ? "\nRead-only calendar" : "");
            b.ToolTip = tip;
            return b;
        }
        bool Local(CalOcc o) { var c = s.Calendar(o.Master.CalendarId); return c == null || c.Local; }
        bool ReadOnly(CalOcc o) { var c = s.Calendar(o.Master.CalendarId); return c != null && c.ReadOnly; }

        // ---------------- week / day
        FrameworkElement Week(int days)
        {
            var first = days == 1 ? Day : CalUi.WeekStart(Day); var now = Cal.Now; var ci = CalUi.Ci;
            var occ = s.Between(Cal.ToUtc(first, Cal.Zone), Cal.ToUtc(first.AddDays(days), Cal.Zone));
            var outer = new DockPanel { Margin = new Thickness(12, 0, 12, 0) };
            Func<Grid> cols = () => { var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CalExtras.GutterWidth) }); for (int i = 0; i < days; i++) g.ColumnDefinitions.Add(new ColumnDefinition()); return g; };
            // day names
            var hdr = cols(); hdr.Margin = new Thickness(0, 0, 10, 0);
            for (int i = 0; i < days; i++)
            {
                var d = first.AddDays(i); var dd = d; var isToday = d == now.Date;
                var st = new StackPanel { HorizontalAlignment = days == 1 ? HorizontalAlignment.Left : HorizontalAlignment.Center, Margin = new Thickness(days == 1 ? 8 : 0, 0, 0, 6), Cursor = Cursors.Hand, Background = Brushes.Transparent };
                st.Children.Add(new TextBlock { Text = d.ToString("ddd", ci).ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Ui.R(isToday ? "AccentBrush" : "Muted"), HorizontalAlignment = HorizontalAlignment.Center });
                var num = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = isToday ? Ui.R("AccentBrush") : Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Center,
                    Child = new TextBlock { Text = d.Day.ToString(), FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Ui.R(isToday ? "OnAccent" : "Text"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                st.Children.Add(num);
                if (days == 7) { st.ToolTip = "Open " + d.ToString("dddd d MMMM", ci); st.MouseLeftButtonUp += (o, e) => { Day = dd; Mode = "day"; Refresh(); }; }
                Grid.SetColumn(st, i + 1); hdr.Children.Add(st);
            }
            var zh = CalExtras.ZoneHeader(first); if (zh != null) hdr.Children.Add(zh);   // 1.8: second time zone
            DockPanel.SetDock(hdr, Dock.Top); outer.Children.Add(hdr);
            // all-day strip
            var allDay = occ.Where(o => o.AllDay || (o.LocalEnd - o.LocalStart).TotalHours >= 24).ToList();
            var strip = cols(); strip.Margin = new Thickness(0, 0, 10, 4); strip.MinHeight = 8;
            var lab = Ui.Muted("all day", 10.5); lab.VerticalAlignment = VerticalAlignment.Top; lab.HorizontalAlignment = HorizontalAlignment.Right; lab.Margin = new Thickness(0, 4, 8, 0); if (allDay.Count > 0) strip.Children.Add(lab);
            for (int i = 0; i < days; i++)
            {
                var d = first.AddDays(i); var col = new StackPanel { Margin = new Thickness(2, 0, 2, 0) };
                foreach (var o in allDay.Where(o => o.LocalStart.Date <= d && (o.AllDay ? o.LocalEnd.Date > d : o.LocalEnd > d)))
                {
                    var b = Block(o, true); b.Margin = new Thickness(0, 0, 0, 2); Wire(b, o, null, 0); col.Children.Add(b);
                }
                Grid.SetColumn(col, i + 1); strip.Children.Add(col);
            }
            DockPanel.SetDock(strip, Dock.Top); outer.Children.Add(strip);
            var rule = new Border { Height = 1, Background = Ui.R("LineDim") }; DockPanel.SetDock(rule, Dock.Top); outer.Children.Add(rule);
            // the hours
            var grid = cols(); grid.Height = 24 * HourH + 8; grid.Margin = new Thickness(0, 8, 0, 0);
            var gutter = new Canvas();
            for (int h = 1; h < 24; h++) { var t = Ui.Muted(h.ToString("00") + ":00", 10.5); Canvas.SetTop(t, h * HourH - 8); Canvas.SetLeft(t, CalExtras.OwnLeft); gutter.Children.Add(t); }
            CalExtras.SecondLabels(gutter, first, HourH);
            grid.Children.Add(gutter);
            var panels = new List<DayPanel>();
            for (int i = 0; i < days; i++)
            {
                var d = first.AddDays(i); var dd = d;
                var p = new DayPanel { HourH = HourH, NowMinute = d == now.Date ? (now - now.Date).TotalMinutes : -1 };
                var slots = new List<Tuple<CalOcc, DayPanel.Slot>>();
                foreach (var o in occ.Where(o => !o.AllDay && (o.LocalEnd - o.LocalStart).TotalHours < 24 && o.LocalStart < d.AddDays(1) && o.LocalEnd > d))
                {
                    var st = Math.Max(0, (o.LocalStart - d).TotalMinutes); var en = Math.Min(24 * 60, (o.LocalEnd - d).TotalMinutes); if (en <= st) en = st + 15;
                    slots.Add(Tuple.Create(o, new DayPanel.Slot { Start = st, End = Math.Max(en, st + 20) }));
                }
                DayPanel.Layout(slots.Select(x => x.Item2).ToList());
                foreach (var x in slots) { var b = Block(x.Item1, x.Item2.End - x.Item2.Start < 40); b.Tag = x.Item2; Wire(b, x.Item1, panels, i); p.Children.Add(b); }
                p.MouseLeftButtonDown += (o, e) =>
                {
                    if (e.OriginalSource != p) return;
                    if (e.ClickCount == 2) { var y = e.GetPosition(p).Y; var mins = Math.Floor(y / HourH * 2) * 30; NewEvent(dd.AddMinutes(mins), false); e.Handled = true; }
                    else if (SelectedKey != null) { SelectedKey = null; Refresh(); }
                };
                p.ToolTip = null;
                p.Off = WorkHours.OffRanges(d); Timebox.Drop(p, dd, this, w);   // 2.1: working hours shaded, tasks dropped here get booked
                Grid.SetColumn(p, i + 1); grid.Children.Add(p); panels.Add(p);
            }
            var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Visible, Content = grid, Focusable = false };
            var y0 = ScrollY ?? Math.Max(0, ((first <= now.Date && now.Date < first.AddDays(days) ? now.Hour - 1.5 : 7.5)) * HourH);
            sv.ScrollToVerticalOffset(y0); sv.ScrollChanged += (o, e) => { if (sv.IsLoaded) ScrollY = sv.VerticalOffset; };
            outer.Children.Add(sv);
            return outer;
        }

        // drag to move (and to another day), drag the bottom edge to change the end; double-click opens the editor
        class Drag { public Point From; public bool Resize, Moved; public double H0; public int Col0; public TranslateTransform T; }
        void Wire(Border b, CalOcc o, List<DayPanel> panels, int col)
        {
            Drag dg = null; var ro = ReadOnly(o);
            b.MouseMove += (x, e) =>
            {
                if (dg == null) { if (!ro && panels != null) b.Cursor = e.GetPosition(b).Y > b.ActualHeight - 6 ? Cursors.SizeNS : Cursors.Hand; return; }
                if (!b.IsMouseCaptured) return;
                var host = panels == null ? null : (FrameworkElement)panels[0].Parent; if (host == null) return;
                var p = e.GetPosition(host); var dy = p.Y - dg.From.Y; var dx = p.X - dg.From.X;
                if (!dg.Moved && Math.Abs(dy) < 4 && Math.Abs(dx) < 4) return; dg.Moved = true;
                var mins = Math.Round(dy / HourH * 4) * 15; var colW = panels[0].ActualWidth;
                if (dg.Resize) b.Height = Math.Max(HourH / 4, dg.H0 + mins / 60 * HourH);
                else { int dc = Math.Max(-dg.Col0, Math.Min(panels.Count - 1 - dg.Col0, (int)Math.Round(dx / Math.Max(1, colW)))); dg.T.X = dc * colW; dg.T.Y = mins / 60 * HourH; }
            };
            b.MouseLeftButtonDown += (x, e) =>
            {
                e.Handled = true;
                if (e.ClickCount == 2) { dg = null; OpenEditor(o); return; }
                SelectedKey = o.Key + "|" + Cal.Wall(o.RecId);
                if (ro || panels == null || o.AllDay) return;
                var host = (FrameworkElement)panels[0].Parent;
                dg = new Drag { From = e.GetPosition(host), Resize = e.GetPosition(b).Y > b.ActualHeight - 6, H0 = b.ActualHeight, Col0 = col, T = new TranslateTransform() };
                b.RenderTransform = dg.T; b.CaptureMouse();
            };
            b.MouseLeftButtonUp += (x, e) =>
            {
                if (dg == null) { return; }
                var d = dg; dg = null; b.ReleaseMouseCapture(); e.Handled = true;
                if (!d.Moved) { Refresh(); return; }
                var host = (FrameworkElement)panels[0].Parent; var p = e.GetPosition(host);
                var mins = Math.Round((p.Y - d.From.Y) / HourH * 4) * 15; var colW = panels[0].ActualWidth;
                int dc = d.Resize ? 0 : Math.Max(-d.Col0, Math.Min(panels.Count - 1 - d.Col0, (int)Math.Round((p.X - d.From.X) / Math.Max(1, colW))));
                var by = TimeSpan.FromDays(dc) + TimeSpan.FromMinutes(mins);
                if (by == TimeSpan.Zero) { Refresh(); return; }
                if (d.Resize) ShiftOcc(o, TimeSpan.Zero, by); else ShiftOcc(o, by, by);
            };
            b.LostMouseCapture += (x, e) => { if (dg != null) { dg = null; Refresh(); } };
        }

        // move / stretch one appearance; a repeating event asks "just this one / all events"
        public void ShiftOcc(CalOcc o, TimeSpan startBy, TimeSpan endBy)
        {
            if (ReadOnly(o)) { w.Say("That calendar is read-only."); Refresh(); return; }
            if (o.Master.Repeats)
            {
                var scope = CalScope.Ask(w, "Change a repeating event", "Move just this one, or every event in the series?"); if (scope == null) { Refresh(); return; }
                if (scope == "one") s.EditOne(o, x => CalStore.Shift(x, startBy, endBy));
                else { var before = o.Master.StartWall; s.EditAll(o, m => CalStore.Shift(m, startBy, endBy)); EventEditor.ShiftKeys(s, o.Master, o.Master.StartWall - before); }
            }
            else { lock (s.Lock) CalStore.Shift(o.Ev, startBy, endBy); s.Update(o.Ev); }
            w.Say("Moved \"" + o.Ev.Summary + "\"" + (Local(o) ? "." : " - it syncs in a moment."));
        }

        // ---------------- month
        FrameworkElement Month()
        {
            var ci = CalUi.Ci; var now = Cal.Now.Date; var m1 = new DateTime(Day.Year, Day.Month, 1); var first = CalUi.WeekStart(m1);
            var occ = s.Between(Cal.ToUtc(first, Cal.Zone), Cal.ToUtc(first.AddDays(42), Cal.Zone));
            var outer = new DockPanel { Margin = new Thickness(20, 0, 20, 14) };
            var names = new UniformGrid { Columns = 7, Margin = new Thickness(0, 0, 0, 4) };
            foreach (var n in new[] { "MON", "TUE", "WED", "THU", "FRI", "SAT", "SUN" }) names.Children.Add(new TextBlock { Text = n, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Muted"), Margin = new Thickness(8, 0, 0, 0) });
            DockPanel.SetDock(names, Dock.Top); outer.Children.Add(names);
            var g = new UniformGrid { Columns = 7, Rows = 6 };
            for (int i = 0; i < 42; i++)
            {
                var d = first.AddDays(i); var dd = d;
                var cell = new DockPanel { Background = Brushes.Transparent };
                var top = new DockPanel { Margin = new Thickness(6, 4, 6, 2) };
                var num = new Border { Height = 22, MinWidth = 22, CornerRadius = new CornerRadius(11), Padding = new Thickness(5, 0, 5, 0), Background = d == now ? Ui.R("AccentBrush") : Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left,
                    Child = new TextBlock { Text = d.Day == 1 ? d.ToString("d MMM", ci) : d.Day.ToString(), FontSize = 12, FontWeight = d == now ? FontWeights.SemiBold : FontWeights.Normal, Foreground = d == now ? Ui.R("OnAccent") : d.Month == m1.Month ? Ui.R("Text") : Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center } };
                top.Children.Add(num); DockPanel.SetDock(top, Dock.Top); cell.Children.Add(top);
                var list = new StackPanel { Margin = new Thickness(4, 0, 4, 2) };
                var today = occ.Where(o => o.LocalStart.Date <= d && (o.AllDay ? o.LocalEnd.Date > d : o.LocalEnd > d && (o.LocalEnd.Date > d || o.LocalEnd > d.AddMinutes(1)))).OrderBy(o => o.AllDay ? 0 : 1).ThenBy(o => o.LocalStart).ToList();
                foreach (var o in today.Take(today.Count > 4 ? 3 : 4)) list.Children.Add(Chip(o, g, first));
                if (today.Count > 4)
                {
                    var more = new TextBlock { Text = "+" + (today.Count - 3) + " more", FontSize = 11, Foreground = Ui.R("Muted"), Margin = new Thickness(4, 1, 0, 0), Cursor = Cursors.Hand };
                    more.MouseLeftButtonUp += (o, e) => { Day = dd; Mode = "day"; Refresh(); e.Handled = true; }; list.Children.Add(more);
                }
                cell.Children.Add(list);
                cell.MouseLeftButtonDown += (o, e) => { if (e.ClickCount == 2) { NewEvent(dd.AddHours(9), false); e.Handled = true; } };
                var border = new Border { BorderBrush = Ui.R("LineDim"), BorderThickness = new Thickness(i % 7 == 0 ? 1 : 0, i < 7 ? 1 : 0, 1, 1), Child = cell, Background = d.Month == m1.Month ? Brushes.Transparent : Ui.R("Side"), ClipToBounds = true };
                g.Children.Add(border);
            }
            outer.Children.Add(g);
            return outer;
        }
        FrameworkElement Chip(CalOcc o, UniformGrid g, DateTime first)
        {
            var hex = CalUi.ColorFor(s, o.Master); FrameworkElement el;
            var title = string.IsNullOrEmpty(o.Ev.Summary) ? "(no title)" : o.Ev.Summary;
            if (o.AllDay || (o.LocalEnd - o.LocalStart).TotalHours >= 24)
            {
                var t = new TextBlock { Text = title, FontSize = 11.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.R("Text") };
                if (o.Ev.Cancelled) t.TextDecorations = TextDecorations.Strikethrough;
                el = new Border { Background = CalUi.Tint(hex), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 4, 2), Margin = new Thickness(0, 0, 0, 2), Child = t };
            }
            else
            {
                var dp = new DockPanel { Margin = new Thickness(2, 0, 0, 2), Background = Brushes.Transparent }; dp.Children.Add(CalUi.Dot(hex, 7));
                var tm = new TextBlock { Text = CalUi.Hm(o.LocalStart) + " ", FontSize = 11.5, Foreground = Ui.R("Muted") }; dp.Children.Add(tm);
                var t = new TextBlock { Text = title, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.R("Text") }; if (o.Ev.Cancelled) t.TextDecorations = TextDecorations.Strikethrough; dp.Children.Add(t);
                el = dp;
            }
            el.Cursor = Cursors.Hand; el.ToolTip = title + "\n" + CalUi.Range(o) + (string.IsNullOrEmpty(o.Ev.Location) ? "" : "\n" + o.Ev.Location);
            if (o.Ev.Cancelled || string.Equals(o.Ev.MyStatus, "DECLINED", StringComparison.OrdinalIgnoreCase)) el.Opacity = 0.55;
            // drag to another day
            Point? from = null; bool moved = false; var ro = ReadOnly(o);
            el.MouseLeftButtonDown += (x, e) => { e.Handled = true; if (e.ClickCount == 2) { from = null; OpenEditor(o); return; } if (ro) return; from = e.GetPosition(g); moved = false; el.CaptureMouse(); };
            el.MouseMove += (x, e) => { if (from == null || !el.IsMouseCaptured) return; var p = e.GetPosition(g); if (Math.Abs(p.X - from.Value.X) > 5 || Math.Abs(p.Y - from.Value.Y) > 5) { moved = true; el.Opacity = 0.6; } };
            el.MouseLeftButtonUp += (x, e) =>
            {
                if (from == null) return; var f = from.Value; from = null; el.ReleaseMouseCapture(); e.Handled = true; if (!moved) return;
                var p = e.GetPosition(g); int c0 = (int)(f.X / (g.ActualWidth / 7)), r0 = (int)(f.Y / (g.ActualHeight / 6)), c1 = (int)(p.X / (g.ActualWidth / 7)), r1 = (int)(p.Y / (g.ActualHeight / 6));
                c1 = Math.Max(0, Math.Min(6, c1)); r1 = Math.Max(0, Math.Min(5, r1));
                var days = (r1 * 7 + c1) - (r0 * 7 + c0); if (days == 0) { Refresh(); return; }
                ShiftOcc(o, TimeSpan.FromDays(days), TimeSpan.FromDays(days));
            };
            return el;
        }

        // ---------------- agenda (and search results)
        FrameworkElement Agenda(List<CalOcc> occ, bool searching)
        {
            var sp = new StackPanel { Margin = new Thickness(20, 4, 20, 20), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
            var now = Cal.Now;
            // 1.6: open tasks sit on their due day (overdue ones on today)
            var tasks = searching || TaskStore.Current == null ? new List<TaskItem>() : TaskStore.Current.All().Where(t => !t.Done && t.DueDate.HasValue && !TaskStore.Current.Hidden(t) && t.DueDate.Value.Date < Day.AddDays(60) && (t.DueDate.Value.Date >= Day || (Day <= now.Date && Day.AddDays(60) > now.Date))).ToList();
            Func<TaskItem, DateTime> tday = t => t.DueDate.Value.Date < now.Date && Day <= now.Date ? now.Date : t.DueDate.Value.Date;
            if (occ.Count == 0 && tasks.Count == 0) sp.Children.Add(Ui.Muted(searching ? "No events match \"" + Query + "\"." : "Nothing in the next 60 days.", 12.5));
            var days = occ.Select(o => o.LocalStart.Date).Concat(tasks.Select(tday)).Distinct().OrderBy(d => d).ToList();
            foreach (var day in days)
            {
                var dd = day; var g = occ.Where(o => o.LocalStart.Date == dd).ToList();
                var h = Ui.T(CalUi.DayWord(day, now), 13, true, Ui.R(day == now.Date ? "AccentBrush" : "Text")); h.Margin = new Thickness(0, 14, 0, 6); sp.Children.Add(h);
                foreach (var t in tasks.Where(x => tday(x) == dd).OrderBy(x => x.Title)) sp.Children.Add(TaskUi.AgendaRow(w, t));
                foreach (var o in g)
                {
                    var oo = o; var hex = CalUi.ColorFor(s, o.Master); var b = TemplatesPage.Row(); b.Padding = new Thickness(10, 8, 10, 8); b.Background = Ui.R("Panel");
                    var dp = new DockPanel();
                    var cal = s.Calendar(o.Master.CalendarId);
                    var calName = Ui.Muted(cal == null ? "" : cal.Name, 11.5); calName.VerticalAlignment = VerticalAlignment.Center; calName.Margin = new Thickness(12, 0, 0, 0); DockPanel.SetDock(calName, Dock.Right); dp.Children.Add(calName);
                    var when = Ui.T(o.AllDay ? "All day" : CalUi.Hm(o.LocalStart) + " - " + CalUi.Hm(o.LocalEnd), 12, false, Ui.R("Muted")); when.Width = 104; when.VerticalAlignment = VerticalAlignment.Center; dp.Children.Add(when);
                    var bar = new Border { Width = 4, CornerRadius = new CornerRadius(2), Background = CalUi.Solid(hex), Margin = new Thickness(0, 0, 10, 0) }; dp.Children.Add(bar);
                    var txt = new StackPanel();
                    var t = Ui.T(string.IsNullOrEmpty(o.Ev.Summary) ? "(no title)" : o.Ev.Summary, 13, true, Ui.R("Text")); t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; if (o.Ev.Cancelled) t.TextDecorations = TextDecorations.Strikethrough; txt.Children.Add(t);
                    var sub = new List<string>(); if (!string.IsNullOrEmpty(o.Ev.Location)) sub.Add(o.Ev.Location); if (o.Master.Repeats) sub.Add(Cal.Describe(o.Master)); if (o.Ev.Cancelled) sub.Add("Cancelled"); else if (o.Ev.MyStatus == "TENTATIVE") sub.Add("You said maybe"); else if (o.Ev.MyStatus == "DECLINED") sub.Add("You declined");
                    if (sub.Count > 0) { var st = Ui.Muted(string.Join("  |  ", sub), 11.5); st.TextWrapping = TextWrapping.NoWrap; st.TextTrimming = TextTrimming.CharacterEllipsis; txt.Children.Add(st); }
                    dp.Children.Add(txt); b.Content = dp;
                    b.Click += (x, e) => OpenEditor(oo);
                    if (o.Ev.Cancelled) b.Opacity = 0.6;
                    sp.Children.Add(b);
                }
            }
            return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        // ---------------- open / new
        public void OpenEditor(CalOcc o) { if (EventEditor.Open(w, s, o, null)) Refresh(); }
        // 1.7: from Find a time - the chosen time, and who it's with in the notes
        public void NewEventAt(DateTime start, DateTime end, string notes)
        {
            var cal = s.Calendar(EventEditor.LastCalendar ?? "local"); if (cal == null || cal.ReadOnly) cal = s.Calendar("local");
            var e = new CalEvent { Summary = "", CalendarId = cal.Id, Reminders = new List<int> { 15 }, Description = notes };
            e.StartWall = start; e.EndWall = end;
            if (EventEditor.Open(w, s, null, e)) Refresh();
        }
        public void NewEvent(DateTime start, bool allDay)
        {
            var cal = s.Calendar(EventEditor.LastCalendar ?? "local"); if (cal == null || cal.ReadOnly) cal = s.Calendar("local");
            var e = new CalEvent { Summary = "", AllDay = allDay, CalendarId = cal.Id, Reminders = new List<int> { allDay ? 0 : 15 } };
            e.StartWall = allDay ? start.Date : start; e.EndWall = allDay ? start.Date.AddDays(1) : start.AddHours(1);
            if (EventEditor.Open(w, s, null, e)) Refresh();
        }
        CalOcc SelectedOcc()
        {
            if (SelectedKey == null) return null; var d = Day;
            return s.Between(Cal.ToUtc(d.AddDays(-40), Cal.Zone), Cal.ToUtc(d.AddDays(45), Cal.Zone)).FirstOrDefault(o => o.Key + "|" + Cal.Wall(o.RecId) == SelectedKey);
        }

        // ---------------- keys: T today, arrows, D/W/M/A, N new, Ctrl+F search, Delete, Enter opens
        public bool Key(KeyEventArgs e)
        {
            var tb = e.OriginalSource as TextBox;
            if (tb != null) { if (tb == search && e.Key == System.Windows.Input.Key.Escape) { Query = ""; Refresh(); return true; } return false; }
            var mods = Keyboard.Modifiers;
            if (e.Key == System.Windows.Input.Key.F && mods == ModifierKeys.Control) { if (search != null) search.Focus(); return true; }
            if (mods != ModifierKeys.None) return false;
            switch (e.Key)
            {
                case System.Windows.Input.Key.T: Day = Cal.Now.Date; MiniMonth = null; ScrollY = null; Refresh(); return true;
                case System.Windows.Input.Key.Left: Move(-1); return true;
                case System.Windows.Input.Key.Right: Move(1); return true;
                case System.Windows.Input.Key.D: Mode = "day"; Query = ""; Refresh(); return true;
                case System.Windows.Input.Key.W: Mode = "week"; Query = ""; Refresh(); return true;
                case System.Windows.Input.Key.M: Mode = "month"; Query = ""; Refresh(); return true;
                case System.Windows.Input.Key.A: Mode = "agenda"; Query = ""; Refresh(); return true;
                case System.Windows.Input.Key.N: NewEvent(DefaultStart(), false); return true;
                case System.Windows.Input.Key.Enter: { var o = SelectedOcc(); if (o != null) OpenEditor(o); return o != null; }
                case System.Windows.Input.Key.Delete: { var o = SelectedOcc(); if (o == null) return false; if (EventEditor.DeleteOcc(w, s, o)) { SelectedKey = null; Refresh(); } return true; }
                case System.Windows.Input.Key.Escape: if (SelectedKey != null) { SelectedKey = null; Refresh(); return true; } return false;
            }
            return false;
        }
    }

    // ---------------- "Just this one / All events"
    public static class CalScope
    {
        public static Func<string> AutoAnswer;   // tests
        public static Window Make(string title, string text, Action<string> done, Window owner = null)
        {
            var w = Dialogs.Make("Hallow Email", 440, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; w.Content = sp;
            sp.Children.Add(Ui.T(title, 15, true, null, 6)); sp.Children.Add(Ui.Muted(text, 12.5, 4));
            string pick = null;
            var row = new WrapPanel { Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            row.Children.Add(Ui.Btn("Cancel", () => w.Close()));
            row.Children.Add(Ui.Btn("All events", () => { pick = "all"; w.Close(); }));
            var one = Ui.Btn("Just this one", () => { pick = "one"; w.Close(); }, true); one.Margin = new Thickness(0); row.Children.Add(one);
            sp.Children.Add(row);
            w.Closed += (o, e) => { if (done != null) done(pick); };
            return w;
        }
        public static string Ask(Window owner, string title, string text)
        {
            if (AutoAnswer != null) return AutoAnswer();
            string r = null; var w = Make(title, text, x => r = x, owner); w.ShowDialog(); return r;
        }
    }

    // ---------------- the event editor
    public static class EventEditor
    {
        public static string LastCalendar;
        public static Func<Window, bool> AutoSave;   // tests: fill the fields and press Save
        static readonly int[] ReminderMinutes = { -1, 0, 5, 10, 15, 30, 60, 120, 1440, 2880 };
        static string ReminderText(int m) { return m < 0 ? "No reminder" : m == 0 ? "At the start" : m < 60 ? m + " minutes before" : m < 1440 ? (m / 60) + (m == 60 ? " hour before" : " hours before") : (m / 1440) + (m == 1440 ? " day before" : " days before"); }
        public class Form
        {
            public TextBox Title, StartDate, StartTime, EndDate, EndTime, Location, Notes, EndsValue; public CheckBox AllDay; public ComboBox Zone, Repeat, Ends, Reminder, Calendar; public TextBlock Error;
            public List<CalPerson> People; public TextBox AddPeople; public Action AddPending, RedrawPeople;   // 1.8: attendees (Meetings180.cs)
            public List<string> Cats;   // 1.8: colour categories
            public CheckBox Online; public TextBox OnlineLink;   // 1.9: Add online meeting (Online190.cs)
            public bool Saved;
        }
        public static Form Last;   // tests: the open form

        public static bool Open(Window owner, CalStore s, CalOcc occ, CalEvent fresh)
        {
            Form f; var w = Make(owner, s, occ, fresh, out f);
            if (AutoSave != null) { AutoSave(w); return f.Saved; }
            w.ShowDialog(); return f.Saved;
        }
        public static Window Make(Window owner, CalStore s, CalOcc occ, CalEvent fresh, out Form f)
        {
            var isNew = occ == null; var ev = isNew ? fresh : occ.Ev; var master = isNew ? fresh : occ.Master; var ci = CalUi.Ci;
            var cal = s.Calendar(master.CalendarId); bool ro = cal != null && cal.ReadOnly;
            var win = Dialogs.Make("Hallow Email", 560, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            win.Content = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 820 };
            var form = new Form(); f = form; Last = form;
            sp.Children.Add(Ui.T(isNew ? "New event" : ro ? "Event (read-only calendar)" : "Edit event", 16, true, null, 10));
            // conflict and invite notes
            if (master.Conflict) { var n = Ui.Muted("This event changed here and on the server. Use Keep mine / Keep theirs above the calendar to settle it.", 12, 8); n.Foreground = Ui.R("Amber"); sp.Children.Add(n); }
            if (!string.IsNullOrEmpty(ev.Organizer))
            {
                var mine = Owner(owner) != null ? Owner(owner).c.P.Accounts : new List<Account>();
                if (!CalUi.IsMine(ev, mine))
                {
                    var who = string.IsNullOrWhiteSpace(ev.OrganizerName) ? ev.Organizer : ev.OrganizerName + " <" + ev.Organizer + ">";
                    var ans = ev.MyStatus == "ACCEPTED" ? "You accepted." : ev.MyStatus == "TENTATIVE" ? "You said maybe." : ev.MyStatus == "DECLINED" ? "You declined." : "";
                    sp.Children.Add(Ui.Muted("Organised by " + who + ". " + ans + " Changes you make here stay on your calendar - the organiser isn't told.", 12, 8));
                }
            }
            Func<string, UIElement, UIElement> labeled = (label, el) => { var g = new StackPanel { Margin = new Thickness(0, 0, 0, 10) }; g.Children.Add(Ui.Muted(label, 11.5, 4)); g.Children.Add(el); return g; };
            form.Title = Ui.Field(ev.Summary ?? ""); form.Title.FontSize = 14; sp.Children.Add(labeled("Title", form.Title));
            form.AllDay = Ui.Switch("All day", ev.AllDay, null); form.AllDay.Margin = new Thickness(0, 0, 0, 10); sp.Children.Add(form.AllDay);
            // times: what this appearance shows, in the event's own zone
            DateTime st = ev.StartWall, en = ev.EndWall;
            if (!isNew && !ev.IsException && master.Repeats) { st = occ.RecId; en = occ.RecId + master.Duration; }
            if (ev.AllDay) en = en.AddDays(-1);   // shown inclusive
            Func<string, double, TextBox> fld = (t, wd) => { var x = Ui.Field(t, wd); x.Margin = new Thickness(0, 0, 8, 0); return x; };
            form.StartDate = fld(st.ToString("yyyy-MM-dd", ci), 120); form.StartTime = fld(st.ToString("HH:mm", ci), 76);
            form.EndDate = fld(en.ToString("yyyy-MM-dd", ci), 120); form.EndTime = fld(en.ToString("HH:mm", ci), 76);
            form.StartDate.ToolTip = form.EndDate.ToolTip = "Date as 2026-12-24"; form.StartTime.ToolTip = form.EndTime.ToolTip = "Time as 09:30";
            var times = new WrapPanel();   // 1.8: in a narrow window Ends goes under Starts instead of off the edge
            var sRow = Ui.Row(form.StartDate, form.StartTime); var eRow = Ui.Row(form.EndDate, form.EndTime);
            var sl = labeled("Starts", sRow); var endsEl = labeled("Ends", eRow); ((FrameworkElement)sl).Margin = new Thickness(0, 0, 18, 10); times.Children.Add(sl); times.Children.Add(endsEl);
            sp.Children.Add(times);
            if (!ro) { var ftb = Ui.Ghost("Find a time...", () => FindTimeUi.FromEditor(win, form), "See when the people in \"With:\" (notes) are free and pick a time"); ftb.HorizontalAlignment = HorizontalAlignment.Left; ftb.Margin = new Thickness(-8, -6, 0, 8); sp.Children.Add(ftb); }   // 1.7
            // time zone
            form.Zone = new ComboBox { Style = Ui.S("Combo"), MinWidth = 300 };
            var initialZone = ev.TzId == null ? null : ev.TzId == "UTC" ? "UTC" : (Invites.Zone(ev.TzId) == null ? null : Invites.Zone(ev.TzId).Id);
            Action<string, string> zi = (label, tag) => { var it = new ComboBoxItem { Content = label, Tag = tag, Style = Ui.S("ComboItem") }; form.Zone.Items.Add(it); if (tag == initialZone) form.Zone.SelectedItem = it; };
            zi("Your time zone (" + Cal.Zone.StandardName + ")", null); zi("UTC", "UTC");
            foreach (var z in TimeZoneInfo.GetSystemTimeZones()) if (z.Id != "UTC" && z.Id != Cal.Zone.Id) zi(z.DisplayName, z.Id);
            if (form.Zone.SelectedItem == null) form.Zone.SelectedIndex = 0;
            var zoneBox = labeled("Time zone", form.Zone); sp.Children.Add(zoneBox);
            Action showTimes = () => { var v = form.AllDay.IsChecked == true ? Visibility.Collapsed : Visibility.Visible; form.StartTime.Visibility = v; form.EndTime.Visibility = v; zoneBox.Visibility = v; };
            form.AllDay.Click += (o, e) => showTimes(); showTimes();
            // repeat
            form.Repeat = new ComboBox { Style = Ui.S("Combo"), MinWidth = 300 };
            Func<DateTime, List<Tuple<string, string>>> choices = d =>
            {
                var l = new List<Tuple<string, string>> { Tuple.Create("Doesn't repeat", (string)null), Tuple.Create("Every day", "FREQ=DAILY"), Tuple.Create("Every weekday (Mon - Fri)", "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR"),
                    Tuple.Create("Every week on " + d.ToString("dddd", ci), "FREQ=WEEKLY;BYDAY=" + Rrule.Day(d.DayOfWeek)), Tuple.Create("Every 2 weeks on " + d.ToString("dddd", ci), "FREQ=WEEKLY;INTERVAL=2;BYDAY=" + Rrule.Day(d.DayOfWeek)),
                    Tuple.Create("Every month on day " + d.Day, "FREQ=MONTHLY;BYMONTHDAY=" + d.Day) };
                var wk = Rrule.Build("MONTHLY", 1, null, "weekday", d, null, null); l.Add(Tuple.Create(Rrule.Describe(wk, d), wk));
                l.Add(Tuple.Create("Every year on " + d.ToString("d MMMM", ci), "FREQ=YEARLY"));
                return l;
            };
            var baseRule = StripEnd(master.Rrule);
            var opts = choices(master.StartWall); bool found = baseRule == null || opts.Any(o => o.Item2 == baseRule);
            if (!found) opts.Add(Tuple.Create(Rrule.Describe(baseRule, master.StartWall), baseRule));
            foreach (var o in opts) { var it = new ComboBoxItem { Content = o.Item1, Tag = o.Item2, Style = Ui.S("ComboItem") }; form.Repeat.Items.Add(it); if (o.Item2 == baseRule) form.Repeat.SelectedItem = it; }
            if (form.Repeat.SelectedItem == null) form.Repeat.SelectedIndex = 0;
            form.Ends = new ComboBox { Style = Ui.S("Combo"), Width = 150, Margin = new Thickness(0, 0, 8, 0) };
            foreach (var o in new[] { new[] { "never", "Never ends" }, new[] { "until", "Until (date)" }, new[] { "count", "After (times)" } }) form.Ends.Items.Add(new ComboBoxItem { Content = o[1], Tag = o[0], Style = Ui.S("ComboItem") });
            var rp = Rrule.Parse(master.Rrule, Cal.ZoneOf(master));
            form.Ends.SelectedIndex = rp.Count.HasValue ? 2 : rp.Until.HasValue ? 1 : 0;
            form.EndsValue = Ui.Field(rp.Count.HasValue ? rp.Count.Value.ToString() : rp.Until.HasValue ? rp.Until.Value.ToString("yyyy-MM-dd", ci) : "", 120);
            var endsRow = Ui.Row(form.Ends, form.EndsValue);
            var repeatBox = new StackPanel(); repeatBox.Children.Add(form.Repeat); endsRow.Margin = new Thickness(0, 6, 0, 0); repeatBox.Children.Add(endsRow);
            Action showEnds = () => { var on = form.Repeat.SelectedItem != null && ((ComboBoxItem)form.Repeat.SelectedItem).Tag != null; endsRow.Visibility = on ? Visibility.Visible : Visibility.Collapsed; form.EndsValue.Visibility = on && form.Ends.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed; };
            form.Repeat.SelectionChanged += (o, e) => showEnds(); form.Ends.SelectionChanged += (o, e) => showEnds(); showEnds();
            var isOneOfSeries = !isNew && (master.Repeats || ev.IsException);
            sp.Children.Add(labeled(isOneOfSeries ? "Repeat (changes the whole series)" : "Repeat", repeatBox));
            // reminder + calendar
            form.Reminder = new ComboBox { Style = Ui.S("Combo"), Width = 200, Margin = new Thickness(0, 0, 12, 0) };
            var cur = ev.Reminders.Count == 0 ? -1 : ev.Reminders.Min();
            foreach (var m in ReminderMinutes.Concat(cur >= 0 && !ReminderMinutes.Contains(cur) ? new[] { cur } : new int[0])) { var it = new ComboBoxItem { Content = ReminderText(m), Tag = m, Style = Ui.S("ComboItem") }; form.Reminder.Items.Add(it); if (m == cur) form.Reminder.SelectedItem = it; }
            form.Calendar = new ComboBox { Style = Ui.S("Combo"), MinWidth = 220 };
            var accs = Owner(owner) != null ? Owner(owner).c.P : null;
            foreach (var c in s.Calendars().Where(c => !c.ReadOnly || c.Id == master.CalendarId))
            {
                var a = accs == null || c.Account == null ? null : accs.Find(c.Account);
                var it = new ComboBoxItem { Content = c.Name + (a != null ? "  -  " + a.Display : ""), Tag = c.Id, Style = Ui.S("ComboItem") }; form.Calendar.Items.Add(it); if (c.Id == master.CalendarId) form.Calendar.SelectedItem = it;
            }
            if (form.Calendar.SelectedItem == null && form.Calendar.Items.Count > 0) form.Calendar.SelectedIndex = 0;
            var rc = new WrapPanel(); rc.Children.Add(labeled("Reminder", form.Reminder)); rc.Children.Add(labeled("Calendar", form.Calendar)); sp.Children.Add(rc);
            form.Location = Ui.Field(ev.Location ?? ""); sp.Children.Add(labeled("Location", form.Location));
            { var pr = Owner(owner) == null ? null : Owner(owner).c.P; var cp = CategoryList.EventPicker(pr, ev, form, ro); if (cp != null) sp.Children.Add(labeled("Categories", cp)); }   // 1.8
            form.Notes = Ui.Field(ev.Description ?? ""); form.Notes.AcceptsReturn = true; form.Notes.TextWrapping = TextWrapping.Wrap; form.Notes.Height = 84; form.Notes.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; TemplatesPage.Multi(form.Notes);
            sp.Children.Add(labeled("Notes", form.Notes));
            { var op = OnlineMeetings.Panel(form, s, ev, ro); if (op != null) { var jl = OnlineMeetings.Of(ev); if (jl != null && !isNew) { var jr = new DockPanel(); var jb = OnlineMeetings.Button(win, jl, false); DockPanel.SetDock(jb, Dock.Right); jr.Children.Add(jb); jr.Children.Add(op); op = jr; } sp.Children.Add(op); } }   // 1.9: online meeting / Join
            var meetingLayer = new Canvas(); var mineNow = Owner(owner) == null || CalUi.IsMine(ev, Owner(owner).c.P.Accounts);   // 1.8: people on a meeting you organise (Meetings180.cs)
            if (mineNow && !(cal != null && cal.Shared)) sp.Children.Add(Meetings.Panel(win, form, ev, cal, Owner(owner) == null ? null : Owner(owner).c.P, ro, meetingLayer));
            else if (ev.Attendees.Count > 0) sp.Children.Add(Ui.Muted("People: " + string.Join(", ", ev.Attendees.Take(6).Select(x => x.Shown + (x.Status == "ACCEPTED" ? " (yes)" : x.Status == "DECLINED" ? " (no)" : x.Status == "TENTATIVE" ? " (maybe)" : ""))) + (ev.Attendees.Count > 6 ? " and " + (ev.Attendees.Count - 6) + " more" : ""), 11.5, 8));
            var zn = CalUi.ZoneNote(ev); if (zn != null && !isNew) { var occText = occ == null ? null : "Your time: " + CalUi.DayWord(occ.LocalStart, Cal.Now) + ", " + CalUi.Range(occ); sp.Children.Add(Ui.Muted(zn + (occText != null ? ". " + occText : ""), 11.5, 6)); }
            form.Error = Ui.Muted("", 12); form.Error.Foreground = Ui.R("Red"); sp.Children.Add(form.Error);
            // buttons
            var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            if (!isNew && !ro) { var del = Ui.Danger("Delete", () => { if (DeleteOcc(win, s, occ)) { form.Saved = true; win.Close(); } }); DockPanel.SetDock(del, Dock.Left); row.Children.Add(del); }
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            right.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            var save = Ui.Btn("Save event", () => { if (Save(win, s, occ, fresh, form)) { form.Saved = true; win.Close(); } }, true); save.Margin = new Thickness(0); save.IsEnabled = !ro;
            right.Children.Add(save); row.Children.Add(right);
            sp.Children.Add(row);
            win.Loaded += (o, e) => { form.Title.Focus(); form.Title.SelectAll(); };
            var scroll = (UIElement)win.Content; win.Content = null; win.Content = new Grid { Children = { scroll, meetingLayer } };   // the suggestions float above the form
            return win;
        }
        static MainWindow Owner(Window w) { return (w as MainWindow) ?? (w != null ? w.Owner as MainWindow : null); }
        static string StripEnd(string rule)
        {
            if (string.IsNullOrEmpty(rule)) return null;
            return string.Join(";", rule.Replace("RRULE:", "").Split(';').Where(p => !p.StartsWith("COUNT=", StringComparison.OrdinalIgnoreCase) && !p.StartsWith("UNTIL=", StringComparison.OrdinalIgnoreCase)));
        }
        public static bool Times(Form f, out DateTime s, out DateTime e) { bool ad = f.AllDay.IsChecked == true; e = DateTime.MinValue; return Parse(f.StartDate.Text, f.StartTime.Text, ad, out s) & Parse(f.EndDate.Text, f.EndTime.Text, ad, out e); }   // 1.8: rooms
        static bool Parse(string date, string time, bool allDay, out DateTime d)
        {
            d = DateTime.MinValue; DateTime day, t;
            if (!DateTime.TryParseExact((date ?? "").Trim(), new[] { "yyyy-MM-dd", "yyyy-M-d" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out day)) return false;
            if (allDay) { d = day; return true; }
            if (!DateTime.TryParseExact((time ?? "").Trim(), new[] { "HH:mm", "H:mm", "HHmm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return false;
            d = day + t.TimeOfDay; return true;
        }
        // read the form; null + an error when something's off
        static string Read(Form f, CalEvent into, out string rule)
        {
            rule = null; bool allDay = f.AllDay.IsChecked == true; DateTime s, e;
            if (!Parse(f.StartDate.Text, f.StartTime.Text, allDay, out s)) return "Write the start like 2026-12-24" + (allDay ? "" : " and 09:30") + ".";
            if (!Parse(f.EndDate.Text, f.EndTime.Text, allDay, out e)) return "Write the end like 2026-12-24" + (allDay ? "" : " and 10:30") + ".";
            if (allDay) e = e.AddDays(1);
            if (e <= s) return allDay ? "The last day can't be before the first." : "The end has to be after the start.";
            var baseRule = f.Repeat.SelectedItem == null ? null : (string)((ComboBoxItem)f.Repeat.SelectedItem).Tag;
            if (baseRule != null)
            {
                var mode = (string)((ComboBoxItem)f.Ends.SelectedItem).Tag; int n; DateTime u;
                if (mode == "count") { if (!int.TryParse(f.EndsValue.Text.Trim(), out n) || n < 1 || n > 9999) return "How many times? Write a number like 10."; baseRule += ";COUNT=" + n; }
                else if (mode == "until") { if (!DateTime.TryParseExact(f.EndsValue.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out u)) return "Write the last date like 2027-06-30."; if (u < s.Date) return "The series can't end before it starts."; baseRule += ";UNTIL=" + u.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "T235959"; }
            }
            rule = baseRule;
            into.Summary = f.Title.Text.Trim(); into.AllDay = allDay; into.StartWall = s; into.EndWall = e;
            into.Location = string.IsNullOrWhiteSpace(f.Location.Text) ? null : f.Location.Text.Trim(); into.Description = string.IsNullOrWhiteSpace(f.Notes.Text) ? null : f.Notes.Text.Trim();
            into.Categories = f.Cats == null || f.Cats.Count == 0 ? null : f.Cats.ToList();   // 1.8
            var rm = f.Reminder.SelectedItem == null ? -1 : (int)((ComboBoxItem)f.Reminder.SelectedItem).Tag; into.Reminders = rm < 0 ? new List<int>() : new List<int> { rm };
            into.TzId = allDay ? null : f.Zone.SelectedItem == null ? null : (string)((ComboBoxItem)f.Zone.SelectedItem).Tag;
            return null;
        }
        static bool Save(Window win, CalStore s, CalOcc occ, CalEvent fresh, Form f)
        {
            var v = new CalEvent(); string rule; var err = Read(f, v, out rule);
            if (err != null) { f.Error.Text = err; return false; }
            var calId = f.Calendar.SelectedItem == null ? "local" : (string)((ComboBoxItem)f.Calendar.SelectedItem).Tag; LastCalendar = calId;
            err = OnlineMeetings.Read(f, v, s, calId); if (err != null) { f.Error.Text = err; return false; }   // 1.9: a Teams / Meet request, or the pasted link (in the notes)
            // 1.8: meetings you organise - who it goes to, asked before anything is sent (Meetings180.cs)
            if (f.AddPending != null && f.AddPeople != null && !string.IsNullOrWhiteSpace(f.AddPeople.Text)) f.AddPending();
            var mwin = Owner(win); CalEvent mBefore = null, mAfter = new CalEvent { Summary = v.Summary, Location = v.Location, Description = v.Description, AllDay = v.AllDay, Start = v.Start, End = v.End, Rrule = rule };
            if (occ != null) { var tgt = occ.Ev.IsException ? occ.Ev : occ.Master; mBefore = tgt.Copy(); mAfter.Rrule = occ.Ev.IsException ? tgt.Rrule : rule; if (!occ.Ev.IsException && occ.Master.Repeats) { var d0 = v.StartWall - occ.RecId; mAfter.StartWall = tgt.StartWall + d0; mAfter.EndWall = mAfter.StartWall + (v.EndWall - v.StartWall); } }
            var mPlan = Meetings.Ask(win, mwin == null ? null : mwin.c.P, s, mBefore, mAfter, f.People, calId);
            if (mPlan == null) return false;
            if (occ == null)
            {
                if (f.People != null) fresh.Attendees = f.People.Select(Meetings.Copy).ToList();
                fresh.Categories = v.Categories; fresh.Summary = v.Summary; fresh.AllDay = v.AllDay; fresh.Start = v.Start; fresh.End = v.End; fresh.Location = v.Location; fresh.Description = v.Description; fresh.OnlineUrl = v.OnlineUrl; fresh.OnlineProvider = v.OnlineProvider; fresh.OnlineRequest = v.OnlineRequest; fresh.Reminders = v.Reminders; fresh.TzId = v.TzId; fresh.Rrule = rule; fresh.CalendarId = calId;
                s.Add(fresh); Say(win, "Added \"" + Name(fresh) + "\"."); if (mwin != null) Meetings.Done(win, mwin.c, s, fresh, mPlan); return true;
            }
            var ev = occ.Ev; var m = occ.Master;
            var initialZone = ev.TzId == null ? null : ev.TzId == "UTC" ? "UTC" : (Invites.Zone(ev.TzId) == null ? null : Invites.Zone(ev.TzId).Id);
            if (v.TzId == initialZone) v.TzId = ev.TzId;   // keep the zone's own name (e.g. Europe/Berlin from Google) when it wasn't changed
            Action<CalEvent> content = x => { x.Summary = v.Summary; x.Location = v.Location; x.Description = v.Description; if (v.OnlineRequest != null) x.OnlineRequest = v.OnlineRequest; if (v.OnlineUrl != null) { x.OnlineUrl = v.OnlineUrl; x.OnlineProvider = v.OnlineProvider; } x.Reminders = v.Reminders; x.Categories = v.Categories; if (f.People != null) x.Attendees = f.People.Select(Meetings.Copy).ToList(); };
            bool moveCal = calId != m.CalendarId;
            if (m.Repeats || ev.IsException)
            {
                bool ruleChanged = StripEnd(rule) != StripEnd(m.Rrule) || (rule ?? "") != (m.Rrule ?? "");
                string scope = ruleChanged || moveCal ? "all" : CalScope.Ask(win, "Change a repeating event", "Change just this one, or every event in the series?");
                if (scope == null) return false;
                if (scope == "one") s.EditOne(occ, x => { content(x); x.AllDay = v.AllDay; x.TzId = v.TzId; x.Start = v.Start; x.End = v.End; });
                else
                {
                    var shown = ev.IsException ? ev.StartWall : occ.RecId; var before = m.StartWall;
                    s.EditAll(occ, x => { content(x); x.AllDay = v.AllDay; x.TzId = v.TzId; var d = v.StartWall - shown; x.StartWall = x.StartWall + d; x.EndWall = x.StartWall + (v.EndWall - v.StartWall); x.Rrule = rule; });
                    ShiftKeys(s, m, m.StartWall - before);
                }
            }
            else
            {
                lock (s.Lock) { content(ev); ev.AllDay = v.AllDay; ev.TzId = v.TzId; ev.Start = v.Start; ev.End = v.End; ev.Rrule = rule; }
                s.Update(ev);
            }
            if (moveCal) MoveTo(s, m, calId);
            Say(win, "Saved \"" + Name(v) + "\"."); if (mwin != null) Meetings.Done(win, mwin.c, s, s.Get(m.Id) ?? m, mPlan); return true;
        }
        static string Name(CalEvent e) { return string.IsNullOrEmpty(e.Summary) ? "(no title)" : e.Summary; }
        static void Say(Window win, string t) { var mw = (win.Owner as MainWindow) ?? (Application.Current == null ? null : Application.Current.MainWindow as MainWindow); if (mw != null) mw.Say(t); }
        // the series moved: the days left out and the changed single meetings move with it
        public static void ShiftKeys(CalStore s, CalEvent m, TimeSpan by)
        {
            if (by == TimeSpan.Zero) return;
            lock (s.Lock)
            {
                m.ExDates = m.ExDates.Select(x => Cal.Wall(Cal.ParseWall(x) + by)).ToList(); m.RemoteExDates = new List<string>();
                foreach (var k in s.Data.Events.Where(k => k.MasterId == m.Id)) k.RecurrenceId = Cal.Wall(Cal.ParseWall(k.RecurrenceId) + by);
            }
            s.Save();
        }
        // to another calendar: a server calendar can't take an event from another, so it's a new copy there and a delete here
        public static void MoveTo(CalStore s, CalEvent m, string calId)
        {
            var from = s.Calendar(m.CalendarId);
            if (from == null || from.Local || m.RemoteId == null) { lock (s.Lock) { m.CalendarId = calId; m.RemoteId = null; m.ETag = null; m.Version = null; foreach (var k in s.Data.Events.Where(k => k.MasterId == m.Id)) { k.CalendarId = calId; k.RemoteId = null; } } s.Update(m, false); return; }
            var copy = m.Copy(); copy.Id = null; copy.Uid = Cal.NewUid(); copy.CalendarId = calId; copy.RemoteId = null; copy.ETag = null; copy.Version = null; copy.Dirty = false; copy.RemoteExDates = new List<string>();
            var kids = s.ExceptionsOf(m);
            s.Add(copy);
            lock (s.Lock) foreach (var k in kids) { var kc = k.Copy(); kc.Id = Cal.NewId(); kc.MasterId = copy.Id; kc.CalendarId = calId; kc.RemoteId = null; kc.Uid = copy.Uid; s.Data.Events.Add(kc); }
            s.Delete(m);
        }
        public static bool DeleteOcc(Window owner, CalStore s, CalOcc o)
        {
            var cal = s.Calendar(o.Master.CalendarId); if (cal != null && cal.ReadOnly) return false;
            var ctl = Owner(owner) == null ? null : Owner(owner).c; bool myMeeting = ctl != null && Meetings.Organising(o.Master) && CalUi.IsMine(o.Master, ctl.P.Accounts);   // 1.8: tell the people (asks first)
            if (myMeeting && !o.Master.Repeats && !o.Ev.IsException) { if (!Meetings.AskCancel(owner, ctl, s, o.Master)) return false; s.Delete(o.Master); Say(owner, "Deleted \"" + Name(o.Ev) + "\"."); return true; }
            var note = !string.IsNullOrEmpty(o.Ev.Organizer) && o.Ev.Attendees.Count > 0 ? " It's only taken off your calendar - nobody is told. To say no to a meeting, answer the invite in its email." : "";
            if (o.Master.Repeats || o.Ev.IsException)
            {
                var scope = CalScope.Ask(owner, "Delete a repeating event", "Delete just this one, or every event in the series?" + note); if (scope == null) return false;
                if (scope == "one") { if (o.Ev.IsException) s.Delete(o.Ev); else s.DeleteOne(o); } else { if (myMeeting && !Meetings.AskCancel(owner, ctl, s, o.Master)) return false; s.Delete(o.Master); }
            }
            else
            {
                if (!Dialogs.Confirm(owner, "Delete \"" + Name(o.Ev) + "\"?", (cal == null || cal.Local ? "It's removed from this PC." : "It's removed from " + cal.Name + " on the server too.") + note, "Delete", true)) return false;
                s.Delete(o.Master);
            }
            Say(owner, "Deleted \"" + Name(o.Ev) + "\"."); return true;
        }
    }

    // ---------------- reminder toasts (while Hallow Email runs; missed ones show at start)
    public static class CalToast
    {
        static readonly List<Window> open = new List<Window>();
        public static FrameworkElement Body(CalReminders.Due d, Action openIt, Action snooze, Action dismiss)
        {
            var o = d.Occ; var now = Cal.Now; var sp = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var x = Ui.IconBtn("Dismiss", dismiss); x.Padding = new Thickness(6); x.Margin = new Thickness(0, -6, -8, 0); DockPanel.SetDock(x, Dock.Right); head.Children.Add(x);
            var ic = Icons.Make("bell", 13, Ui.R("AccentBrush")); ic.Margin = new Thickness(0, 0, 8, 0); ic.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(ic);
            var mins = (int)Math.Round((o.Start - Cal.ToUtc(now, Cal.Zone)).TotalMinutes);
            string when = o.AllDay ? (o.LocalStart.Date == now.Date ? "Today" : CalUi.DayWord(o.LocalStart, now)) : mins > 1 ? "Starts in " + (mins >= 120 ? (mins / 60) + " hours" : mins + " min") : mins >= -1 ? "Starting now" : "Started " + (-mins) + " min ago";
            var cap = Ui.Caps(when + (d.Late ? " - missed while closed" : "")); cap.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(cap);
            sp.Children.Add(head);
            var t = Ui.T(string.IsNullOrEmpty(o.Ev.Summary) ? "(no title)" : o.Ev.Summary, 14.5, true); t.Margin = new Thickness(0, 0, 0, 2); sp.Children.Add(t);
            sp.Children.Add(Ui.Muted(CalUi.DayWord(o.LocalStart, now) + ", " + CalUi.Range(o) + (string.IsNullOrEmpty(o.Ev.Location) ? "" : "\n" + o.Ev.Location), 12, 10));
            var row = new WrapPanel();
            var jl = OnlineMeetings.Of(o);   // 1.9: Join the online meeting
            if (jl != null) { row.Children.Add(OnlineMeetings.Button(null, jl, true)); row.Children.Add(Ui.Ghost("Open", openIt)); } else row.Children.Add(Ui.Btn("Open", openIt, true));
            row.Children.Add(Ui.Ghost("Snooze 5 min", snooze)); row.Children.Add(Ui.Ghost("Dismiss", dismiss));
            sp.Children.Add(row);
            var stripe = new Border { Width = 4, CornerRadius = new CornerRadius(2), Background = CalUi.Solid(Cal.Current == null ? null : CalUi.ColorFor(Cal.Current, o.Master)), Margin = new Thickness(0, 0, 12, 0) };
            var dp = new DockPanel(); DockPanel.SetDock(stripe, Dock.Left); dp.Children.Add(stripe); dp.Children.Add(sp);
            return new Border { Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 12, 14, 12), Child = dp,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.35 } };
        }
        public static void Show(Controller c, CalReminders.Due d)
        {
            Window w = null; Action close = () => { if (w != null) { w.Close(); } };
            Action openIt = () => { close(); CalendarPage.Anchor = d.Occ.LocalStart.Date; c.ShowMain("calendar"); if (CalendarPage.Current != null) CalendarPage.Current.OpenEditor(d.Occ); };
            Action snooze = () => { close(); var t = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) }; t.Tick += (s, e) => { t.Stop(); Show(c, d); }; t.Start(); };
            w = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true, ShowActivated = false, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, Width = 360, SizeToContent = SizeToContent.Height, Title = "Hallow Email reminder" };
            Ui.Restyle(w); w.Background = Brushes.Transparent; w.FontSize = 12.5;
            w.Content = new Border { Padding = new Thickness(10), Child = Body(d, openIt, snooze, close) };
            w.Loaded += (s, e) => Place();
            w.Closed += (s, e) => { open.Remove(w); Place(); };
            open.Add(w); w.Show(); c.Log("reminder shown");
        }
        static void Place()
        {
            var wa = SystemParameters.WorkArea; double y = wa.Bottom - 8;
            foreach (var w in open.ToList()) { y -= w.ActualHeight; w.Left = wa.Right - w.Width - 8; w.Top = y; }
        }
    }

    // ---------------- turning the calendar on for an account (and the permission it needs)
    public static class CalAccountWindow
    {
        public static Func<Account, string> AutoGrant;   // tests
        public static void Open(MainWindow owner, Account a) { var w = Make(owner, owner.c, a); w.ShowDialog(); }
        public static Window Make(Window owner, Controller c, Account a)
        {
            var w = Dialogs.Make("Hallow Email", 560, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; w.Content = sp;
            sp.Children.Add(Ui.T("Calendar for " + a.Email, 16, true, null, 8));
            var p = CalAuth.For(a); var status = Ui.Muted("", 12); status.Margin = new Thickness(0, 10, 0, 0);
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            CancellationTokenSource cts = null;
            if (a.CalendarOn)
            {
                string kind; var st = Snap.On ? "Synced 14:25" : (Cal.Current == null ? null : CalSync.State(Cal.Current, a.Id, out kind));
                sp.Children.Add(Ui.Muted("The calendar is on" + (st != null ? " - " + st : "") + ". Its events show in the Calendar tab and sync both ways.", 12.5, 4));
                row.Children.Add(Ui.Danger("Turn off calendar", () =>
                {
                    if (!Dialogs.Confirm(w, "Turn off the calendar for " + a.Email + "?", "Its calendars leave Hallow Email (they stay on the server). Changes not sent yet move to \"On this PC\"." + (p != null ? " The calendar permission is forgotten on this PC." : ""), "Turn off", true)) return;
                    TurnOff(c, a); w.Close();
                }));
                row.Children.Add(Ui.Btn("Sync now", () => { if (CalSync.Current != null) CalSync.Current.SyncNow(); w.Close(); }, true));
            }
            else if (p != null)
            {
                var gname = p == CalAuth.Google ? "Google Calendar" : "Outlook calendar";
                sp.Children.Add(Ui.T("Hallow Email needs one more permission to show your " + gname + ":", 12.5, false, Ui.R("Text"), 6));
                var perm = new Border { Background = Ui.R("PanelHi"), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 8),
                    Child = Ui.T((p == CalAuth.Google ? "See, edit, share and delete your calendars" : "Read and write your calendars (Calendars.ReadWrite)") + "\n" + p.Scope.Split(' ')[0], 12, true, Ui.R("Text")) };
                sp.Children.Add(perm);
                sp.Children.Add(Ui.Muted("Why: so your events show here and changes you make go back to " + (p == CalAuth.Google ? "Google" : "Microsoft") + ". It's asked for separately, in your own browser - your mail sign-in doesn't change, and nothing else is read. You can take it back any time (here, or in your " + (p == CalAuth.Google ? "Google" : "Microsoft") + " account's security settings).", 12, 8));
                sp.Children.Add(Ui.Muted("Before you start (once): " + p.ConsoleHelp, 11.5, 4));
                row.Children.Add(Ui.Btn("Cancel", () => { if (cts != null) cts.Cancel(); w.Close(); }));
                row.Children.Add(Ui.Btn("Allow calendar access", () =>
                {
                    if (AutoGrant != null) { Done(c, a, AutoGrant(a), status, w); return; }
                    cts = new CancellationTokenSource(); status.Text = "Waiting for your browser... (sign in as " + a.Email + " and allow the calendar)"; status.Foreground = Ui.R("Muted");
                    var tok = cts.Token;
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        string err; try { err = CalAuth.Grant(a, u => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u) { UseShellExecute = true }); } catch { } }, tok); } catch (Exception ex) { err = ex.Message; }
                        w.Dispatcher.BeginInvoke(new Action(() => Done(c, a, err, status, w)));
                    });
                }, true));
            }
            else
            {
                sp.Children.Add(Ui.Muted("This account uses an app password, so its calendar comes over CalDAV (iCloud, Fastmail, Yahoo and most mail hosts have it). Hallow Email uses the same app password you saved for mail." + (a.Preset == "gmail" ? " Gmail's calendar needs Google sign-in: change the account to \"Sign in with Google\" (Edit) first." : a.Preset == "outlook" ? " Outlook.com calendars need Microsoft sign-in: change the account to \"Sign in with Microsoft\" (Edit) first." : ""), 12.5, 10));
                var url = Ui.Field(string.IsNullOrWhiteSpace(a.CalDavUrl) ? CalDavProvider.UrlFor(a) : a.CalDavUrl); var user = Ui.Field(string.IsNullOrWhiteSpace(a.CalUser) ? (a.UserName ?? a.Email) : a.CalUser);
                sp.Children.Add(Ui.Muted("Calendar (CalDAV) address", 11.5, 4)); sp.Children.Add(url);
                sp.Children.Add(Ui.Muted("User name", 11.5, 4)); ((FrameworkElement)sp.Children[sp.Children.Count - 1]).Margin = new Thickness(0, 10, 0, 4); sp.Children.Add(user);
                row.Children.Add(Ui.Btn("Cancel", () => w.Close()));
                row.Children.Add(Ui.Btn("Test and turn on", () =>
                {
                    var test = new Account { Id = a.Id, Email = a.Email, Preset = a.Preset, UserName = a.UserName, CalDavUrl = url.Text.Trim(), CalUser = user.Text.Trim() };
                    status.Text = "Checking..."; status.Foreground = Ui.R("Muted");
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        string err = null; int n = 0;
                        try { n = new CalDavProvider(test).Discover().Count; if (n == 0) err = "The server answered, but has no calendars for this user."; } catch (Exception ex) { err = ex.Message; }
                        w.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (err == null) { a.CalDavUrl = test.CalDavUrl == CalDavProvider.UrlFor(new Account { Email = a.Email, Preset = a.Preset }) ? null : test.CalDavUrl; a.CalUser = test.CalUser == (a.UserName ?? a.Email) ? null : test.CalUser; }
                            Done(c, a, err, status, w);
                        }));
                    });
                }, true));
            }
            sp.Children.Add(status); sp.Children.Add(row);
            w.Closed += (o, e) => { if (cts != null) cts.Cancel(); };
            return w;
        }
        static void Done(Controller c, Account a, string err, TextBlock status, Window w)
        {
            if (err != null) { status.Text = err; status.Foreground = Ui.R("Red"); return; }
            a.CalendarOn = true; c.P.Save(); c.Log("calendar turned on");
            if (CalSync.Current != null) CalSync.Current.SyncNow();
            if (c.Main != null) { c.Main.Say("Calendar turned on for " + a.Email + " - fetching events..."); }
            w.Close();
        }
        public static void TurnOff(Controller c, Account a)
        {
            a.CalendarOn = false; c.P.Save(); if (CalAuth.For(a) != null) CalAuth.Forget(a);
            var s = Cal.Current; if (s != null) { foreach (var cal in s.Calendars().Where(x => x.Account == a.Id)) CalSync.DropCalendar(s, cal); s.Save(); s.Fire(); }
            c.Log("calendar turned off");
        }
    }

    // ---------------- "Next up" above the inbox list, and the "starts in 10 min" heads-up
    public static class CalNextUp
    {
        public static bool Collapsed;
        public static FrameworkElement Make(MainWindow w)
        {
            var s = Cal.Current;
            if (s == null) { var only = TaskUi.NextUp(w); return only == null ? null : new Border { Background = Ui.R("Panel"), CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 0, 10, 10), Margin = new Thickness(0, 4, 0, 6), Child = only }; }   // 1.6: tasks without a calendar
            var now = Cal.Now; var list = CalReminders.NextUp(s, now, 2); var soon = CalReminders.HeadsUp(s, now);
            var sp = new StackPanel();
            var head = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var open = Ui.Ghost("Calendar", () => w.Show("calendar"), "Open the calendar"); open.Padding = new Thickness(6, 2, 6, 2); open.FontSize = 11.5; DockPanel.SetDock(open, Dock.Right); head.Children.Add(open);
            var cap = Ui.Caps("Next up" + (Collapsed && list.Count > 0 ? "  -  " + list.Count + (list.Count == 1 ? " event" : " events") : "")); cap.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(cap);
            head.MouseLeftButtonUp += (o, e) => { Collapsed = !Collapsed; w.RefreshNextUp(); };
            head.ToolTip = Collapsed ? "Show" : "Hide";
            sp.Children.Add(head);
            if (soon != null)
            {
                var mins = Math.Max(0, (int)Math.Ceiling((soon.Start - Cal.ToUtc(now, Cal.Zone)).TotalMinutes));
                var b = new DockPanel();
                var go = Ui.Btn("Open", () => { CalendarPage.Anchor = soon.LocalStart.Date; w.Show("calendar"); if (CalendarPage.Current != null) CalendarPage.Current.OpenEditor(soon); }); go.Margin = new Thickness(8, 0, 0, 0); go.Padding = new Thickness(10, 3, 10, 3); DockPanel.SetDock(go, Dock.Right); b.Children.Add(go);
                var sj = OnlineMeetings.Of(soon); if (sj != null) { var jb = OnlineMeetings.Button(w, sj, true); jb.Margin = new Thickness(8, 0, 0, 0); jb.Padding = new Thickness(10, 3, 10, 3); DockPanel.SetDock(jb, Dock.Right); b.Children.Add(jb); go.Style = Ui.S("Ghost"); }   // 1.9: Join first
                var ic = Icons.Make("clock", 12, Ui.R("Amber")); ic.Margin = new Thickness(0, 0, 8, 0); ic.VerticalAlignment = VerticalAlignment.Center; b.Children.Add(ic);
                var t = Ui.T("\"" + soon.Ev.Summary + "\" " + (mins <= 0 ? "starts now" : "starts in " + mins + " min") + (string.IsNullOrEmpty(soon.Ev.Location) ? "" : " - " + soon.Ev.Location), 12, true); t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; t.TextWrapping = TextWrapping.NoWrap; b.Children.Add(t);
                sp.Children.Add(new Border { Background = Ui.R("AmberBg"), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 6, 6, 6), Margin = new Thickness(0, 6, 0, 2), Child = b });
            }
            if (!Collapsed)
            {
                if (list.Count == 0) { var m = Ui.Muted("Nothing coming up.", 12); m.Margin = new Thickness(0, 4, 0, 0); sp.Children.Add(m); }
                foreach (var o in list.Take(4))
                {
                    var oo = o; var hex = CalUi.ColorFor(s, o.Master); var row = new DockPanel { Margin = new Thickness(0, 5, 0, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand };
                    bool ongoing = !o.AllDay && o.Start <= Cal.ToUtc(now, Cal.Zone);
                    var when = Ui.T(o.AllDay ? (o.LocalStart.Date <= now.Date ? "All day" : o.LocalStart.ToString("ddd", CalUi.Ci)) : ongoing ? "Now" : o.LocalStart.Date == now.Date ? CalUi.Hm(o.LocalStart) : o.LocalStart.ToString("ddd HH:mm", CalUi.Ci), 12, ongoing, Ui.R(ongoing ? "AccentBrush" : "Muted"));
                    when.Width = 70; when.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(when);
                    var rj = OnlineMeetings.Of(o); if (rj != null) { var jb = OnlineMeetings.Button(w, rj, false); jb.Padding = new Thickness(6, 1, 6, 1); jb.FontSize = 11.5; jb.Margin = new Thickness(6, 0, 0, 0); DockPanel.SetDock(jb, Dock.Right); row.Children.Add(jb); }   // 1.9
                    row.Children.Add(CalUi.Dot(hex));
                    var t = Ui.T(string.IsNullOrEmpty(o.Ev.Summary) ? "(no title)" : o.Ev.Summary, 12.5, false, Ui.R("Text")); t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; t.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(t);
                    row.ToolTip = CalUi.DayWord(o.LocalStart, now) + ", " + CalUi.Range(o) + (string.IsNullOrEmpty(o.Ev.Location) ? "" : "\n" + o.Ev.Location);
                    row.MouseLeftButtonUp += (x, e) => { CalendarPage.Anchor = oo.LocalStart.Date; w.Show("calendar"); };
                    sp.Children.Add(row);
                }
                var tn = TaskUi.NextUp(w); if (tn != null) sp.Children.Add(tn);   // 1.6: and the tasks due
            }
            return new Border { Background = Ui.R("Panel"), CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 8, 10, 10), Margin = new Thickness(0, 4, 0, 6), Child = sp };
        }
    }

    // the app's side of the calendar: the store, the sync, reminders every 15 s (catching up on the ones missed while closed)
    public class CalHost
    {
        readonly Controller c; readonly DispatcherTimer t; int n;
        public readonly List<CalReminders.Due> Shown = new List<CalReminders.Due>(); readonly List<CalReminders.Due> held = new List<CalReminders.Due>();
        public CalHost(Controller c, Dispatcher ui)
        {
            this.c = c;
            var s = new CalStore(Path.Combine(MailSettings.Dir, "calendar.bin")); Cal.Current = s;
            s.Changed += () => ui.BeginInvoke(new Action(() => { if (c.Main != null) c.Main.CalendarChanged(); }));
            CalInvites.Noted = text => ui.BeginInvoke(new Action(() => c.Say("Calendar: " + text)));
            var sync = new CalSync(s, () => { lock (c.P) return c.P.Accounts.ToList(); }, c.Log); CalSync.Current = sync; if (!SafeStart.On) sync.Start();   // 2.0: not in Safe mode
            t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) }; t.Tick += (o, e) => Tick(); t.Start();
            ui.BeginInvoke(new Action(Tick), DispatcherPriority.ApplicationIdle);
        }
        public void Tick()
        {
            var s = Cal.Current; if (s == null) return; var now = Cal.Now; string l; lock (s.Lock) l = s.Data.LastReminderCheck;
            var last = l == null ? now.AddMinutes(-1) : Cal.ParseWall(l); if (last > now) last = now.AddMinutes(-1);
            var due = CalReminders.Check(s, last, now);
            if (due.Count > 0) CalReminders.MarkDone(s, due, now); else { lock (s.Lock) s.Data.LastReminderCheck = Cal.Wall(now); if (++n % 20 == 0) s.Save(); }
            held.AddRange(due);
            if (held.Count > 0 && (c.S.NotifyDuringGames || MailSettings.TestDir != null || !Games.Running(c.S.ExtraGames))) { foreach (var d in held) Show(d); held.Clear(); }   // a game running: the toast waits until it ends
            if (n % 4 == 0 && c.Main != null) c.Main.RefreshNextUp();
        }
        void Show(CalReminders.Due d)
        {
            lock (Shown) Shown.Add(d); c.Log("reminder" + (d.Late ? " (missed while closed)" : ""));
            if (MailSettings.Headless || c.SnapMode) return;
            if (AppLock.Locked) { c.Notify("Reminder", "", false); return; }   // 1.9: nothing about the event while locked
            CalToast.Show(c, d);
        }
        public void Stop() { t.Stop(); if (CalSync.Current != null) CalSync.Current.Stop(); if (Cal.Current != null) Cal.Current.Save(); }
    }

    // the main window's calendar hooks
    public partial class MainWindow
    {
        Border nextUpHost; DispatcherTimer calTimer;
        public void RefreshNextUp()
        {
            if (nextUpHost == null || Page != "inbox") return;
            nextUpHost.Child = CalNextUp.Make(this);
        }
        public Border NextUpHost() { nextUpHost = new Border(); nextUpHost.Child = CalNextUp.Make(this); return nextUpHost; }
        // the calendar changed (an edit, a sync): redraw what shows it, at most every 300 ms
        public void CalendarChanged()
        {
            if (calTimer == null) { calTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) }; calTimer.Tick += (s, e) => { calTimer.Stop(); if (Page == "calendar" && CalendarPage.Current != null) CalendarPage.Current.Refresh(); else RefreshNextUp(); }; }
            calTimer.Stop(); calTimer.Start();
        }
        public bool CalendarKey(KeyEventArgs e) { return Page == "calendar" && CalendarPage.Current != null && CalendarPage.Current.Key(e); }
    }
}
