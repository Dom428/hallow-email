// Hallow Email 1.6 - the Tasks view (next to Calendar), flagging a message as a task, tasks in the calendar's agenda and in "Next up",
// the reminder note, and the app's side of it (TaskHost: the store, the sync, reminders every 15 s - held while a game runs).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace HallowEmail
{
    public static class TaskUi
    {
        public static TaskStore S { get { return TaskStore.Current; } }
        static DateTime Today { get { return Cal.Now.Date; } }
        public static DateTime? DueFor(string word)
        {
            var t = Today;
            switch ((word ?? "").Trim().ToLowerInvariant())
            {
                case "today": return t;
                case "tomorrow": return t.AddDays(1);
                case "week": case "this week": { var fri = t.AddDays(((int)DayOfWeek.Friday - (int)t.DayOfWeek + 7) % 7); return fri; }
                case "next week": { var mon = t.AddDays(((int)DayOfWeek.Monday - (int)t.DayOfWeek + 7) % 7); if (mon == t) mon = t.AddDays(7); return mon; }
                case "none": case "": return null;
            }
            DateTime d; return DateTime.TryParse(word, out d) ? d.Date : (DateTime?)t;
        }
        // flag a message as a task (or move its task to another day)
        public static TaskItem FromMail(Controller c, MailItem m, string due, DateTime? reminder)
        {
            var s = S; if (s == null || m == null) return null;
            var t = s.ForMail(m.MessageId, m.Key);
            var d = due == null ? (reminder != null ? reminder.Value.Date : (DateTime?)null) : DueFor(due);
            if (t != null) { t.DueDate = d; if (reminder != null) t.ReminderAt = reminder; t.Done = false; t.Completed = null; s.Update(t); c.Log("task moved"); return t; }
            var l = s.DefaultFor(m.Account);
            t = new TaskItem { ListId = l.Id, Title = string.IsNullOrWhiteSpace(m.Subject) ? "Follow up with " + (m.Sender ?? m.FromAddr) : m.Subject, DueDate = d, ReminderAt = reminder,
                MailAccount = m.Account, MailKey = m.Key, MailId = m.MessageId, MailSubject = m.Subject, MailFrom = m.Sender ?? m.FromAddr };
            s.Add(t); c.Log("task from mail"); return t;
        }
        public static string Due(TaskItem t)
        {
            if (t.DueDate == null) return null; var d = t.DueDate.Value; var now = Today;
            if (d == now) return "Today"; if (d == now.AddDays(1)) return "Tomorrow"; if (d == now.AddDays(-1)) return "Yesterday";
            if (d < now) return "Overdue - " + d.ToString("ddd d MMM"); if ((d - now).TotalDays < 7) return d.ToString("dddd");
            return d.Year == now.Year ? d.ToString("ddd d MMM") : d.ToString("d MMM yyyy");
        }
        // the list's pill for a message that is a task
        public static Tuple<string, string, string> Pill(MailItem m)
        {
            var s = S; if (s == null) return null; var t = s.ForMail(m.MessageId, m.Key); if (t == null) return null;
            if (t.Done) return Tuple.Create("Task done", "Green", "GreenBg");
            var d = Due(t); bool late = t.DueDate != null && t.DueDate.Value < Today;
            return Tuple.Create("Task" + (d != null ? " - " + d : ""), late ? "Red" : "AccentBrush", late ? "RedBg" : "PanelHi");
        }
        // "Flag as task" in the reader's More menu and the list's right-click menu
        public static void FillFlag(MenuItem mi, MainWindow w, MailItem m, Action after)
        {
            var c = w.c; var t = S == null ? null : S.ForMail(m.MessageId, m.Key);
            Action<string, Action> add = (h, a) => { var x = new MenuItem { Header = h }; x.Click += (o, e) => { a(); w.MailChanged(); if (after != null) after(); }; mi.Items.Add(x); };
            var today = Today;
            add("Today", () => { FromMail(c, m, "today", null); w.Say("Task added for today."); });
            add("Tomorrow", () => { FromMail(c, m, "tomorrow", null); w.Say("Task added for tomorrow."); });
            add("This week (" + DueFor("week").Value.ToString("ddd") + ")", () => { FromMail(c, m, "week", null); w.Say("Task added for this week."); });
            add("Next week", () => { FromMail(c, m, "next week", null); w.Say("Task added for next week."); });
            add("No date", () => { FromMail(c, m, "none", null); w.Say("Task added."); });
            add("Pick a date and reminder...", () => { var at = Dialogs.PickTime(w, "Remind me about this email", "It becomes a task due that day, with a reminder note at that time."); if (at != null) { FromMail(c, m, at.Value.ToString("yyyy-MM-dd"), at); w.Say("Task added - reminder " + at.Value.ToString("ddd d MMM HH:mm") + "."); } });
            if (t != null)
            {
                mi.Items.Add(new Separator());
                add(t.Done ? "Mark the task not done" : "Mark the task complete", () => { S.Complete(t, !t.Done); w.Say(t.Done ? "Task done." : "Task open again."); });
                add("Open the task", () => { TasksPage.SelectedId = t.Id; w.Show("tasks"); });
                add("Remove the task", () => { var copy = S.Delete(t); w.Say("Task removed."); w.Undoable("Task removed.", () => S.Restore(copy)); });
            }
        }
        public static FeatureSpec Spec(Controller c)
        {
            return new FeatureSpec
            {
                Name = "Tasks", Button = "Tasks...", Thing = "your tasks", Auth = TaskAuth.Auth,
                GooglePerm = "Create, edit, organize and delete all your tasks (Google Tasks)", MicrosoftPerm = "Read and write your tasks (Microsoft To Do, Tasks.ReadWrite)",
                PasswordText = "This account uses an app password, so its task lists come over CalDAV (iCloud Reminders, Fastmail and Nextcloud have them). Hallow Email uses the same app password you saved for mail.",
                DavLabel = "Tasks (CalDAV) address",
                IsOn = a => a.TasksOn, SetOn = (a, on) => a.TasksOn = on,
                DavUrl = a => CalDavProvider.UrlFor(a), DavUser = a => string.IsNullOrWhiteSpace(a.CalUser) ? (a.UserName ?? a.Email) : a.CalUser,
                SetDav = (a, u, n) => { if (!a.CalendarOn) { a.CalDavUrl = u == CalDavProvider.UrlFor(new Account { Email = a.Email, Preset = a.Preset }) ? null : u; a.CalUser = n == (a.UserName ?? a.Email) ? null : n; } },
                Test = (a, u, n) => { var l = new CalDavTaskProvider(a, u, n).Discover(); return l.Count == 0 ? "The server answered, but has no task lists for this user." : null; },
                State = a => { string k; return S == null ? null : TaskSync.State(S, a.Id, out k); },
                SyncNow = () => { if (TaskSync.Current != null) TaskSync.Current.SyncNow(); },
                TurnOff = (cc, a) => { a.TasksOn = false; cc.P.Save(); TaskAuth.Auth.Forget(a); var s = S; if (s != null) { foreach (var l in s.Lists().Where(x => x.Account == a.Id)) TaskSync.DropList(s, l); s.Save(); s.Fire(); } cc.Log("tasks turned off"); }
            };
        }
        // a task row (the Tasks view, the agenda, Next up)
        public static Border Check(TaskItem t, Action toggle, double size = 18)
        {
            var b = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), BorderThickness = new Thickness(1.6), BorderBrush = Ui.R(t.Done ? "Green" : "Muted"), Background = t.Done ? Ui.R("Green") : Brushes.Transparent, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, ToolTip = t.Done ? "Mark not done" : "Mark complete" };
            if (t.Done) b.Child = new System.Windows.Shapes.Path { Data = Icons.Get("check"), Fill = Ui.R("OnAccent"), Stretch = Stretch.Uniform, Width = size * 0.5, Height = size * 0.5 };
            System.Windows.Automation.AutomationProperties.SetName(b, (t.Done ? "Done: " : "Not done: ") + t.Shown);
            b.MouseLeftButtonUp += (o, e) => { e.Handled = true; toggle(); };
            return b;
        }
        // the calendar's agenda: the day's open tasks
        public static FrameworkElement AgendaRow(MainWindow w, TaskItem t)
        {
            var b = TemplatesPage.Row(); b.Padding = new Thickness(10, 8, 10, 8); b.Background = Ui.R("Panel");
            var dp = new DockPanel(); var l = S.List(t.ListId);
            var ln = Ui.Muted(l == null ? "" : l.Name, 11.5); ln.VerticalAlignment = VerticalAlignment.Center; ln.Margin = new Thickness(12, 0, 0, 0); DockPanel.SetDock(ln, Dock.Right); dp.Children.Add(ln);
            var when = Ui.T("Task", 12, false, Ui.R("Muted")); when.Width = 104; when.VerticalAlignment = VerticalAlignment.Center; dp.Children.Add(when);
            var ck = Check(t, () => { S.Complete(t, !t.Done); }, 16); ck.Margin = new Thickness(0, 0, 10, 0); dp.Children.Add(ck);
            var tt = Ui.T(t.Shown, 13, true, Ui.R("Text")); tt.TextWrapping = TextWrapping.NoWrap; tt.TextTrimming = TextTrimming.CharacterEllipsis; tt.VerticalAlignment = VerticalAlignment.Center; if (t.Done) tt.TextDecorations = TextDecorations.Strikethrough; dp.Children.Add(tt);
            b.Content = dp; b.Click += (o, e) => { TasksPage.SelectedId = t.Id; w.Show("tasks"); };
            return b;
        }
        // "Next up": a Tasks section under the events (overdue and today's)
        public static FrameworkElement NextUp(MainWindow w)
        {
            var s = S; if (s == null) return null; var due = s.DueBy(Today); if (due.Count == 0) return null;
            var sp = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            var head = new DockPanel(); var open = Ui.Ghost("Tasks", () => w.Show("tasks"), "Open Tasks"); open.Padding = new Thickness(6, 2, 6, 2); open.FontSize = 11.5; DockPanel.SetDock(open, Dock.Right); head.Children.Add(open);
            var cap = Ui.Caps("Tasks  -  " + due.Count + " due"); cap.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(cap); sp.Children.Add(head);
            foreach (var t in due.Take(3))
            {
                var tt = t; var row = new DockPanel { Margin = new Thickness(0, 5, 0, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand };
                bool late = t.DueDate.Value < Today;
                var when = Ui.T(late ? "Overdue" : "Today", 12, late, Ui.R(late ? "Red" : "Muted")); when.Width = 70; when.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(when);
                var ck = Check(t, () => { s.Complete(tt, true); w.Say("Task done: " + tt.Shown); }, 14); ck.Margin = new Thickness(0, 0, 8, 0); row.Children.Add(ck);
                var x = Ui.T(t.Shown, 12.5, false, Ui.R("Text")); x.TextWrapping = TextWrapping.NoWrap; x.TextTrimming = TextTrimming.CharacterEllipsis; x.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(x);
                row.MouseLeftButtonUp += (o, e) => { TasksPage.SelectedId = tt.Id; w.Show("tasks"); };
                sp.Children.Add(row);
            }
            return sp;
        }
    }

    // ---------------- the Tasks view: smart lists and your lists on the left, the tasks, and the open task on the right
    public class TasksPage
    {
        public static string ListKey = "myday", SelectedId; public static bool ShowDone; public static TasksPage Current;
        readonly MainWindow w; readonly TaskStore s; Grid root; TextBox addBox;
        public TasksPage(MainWindow w) { this.w = w; s = TaskStore.Current; Current = this; }
        public static FrameworkElement Build(MainWindow w) { return new TasksPage(w).Make(); }
        static readonly string[][] Smart = { new[] { "myday", "My Day", "sun" }, new[] { "planned", "Planned", "calendar" }, new[] { "important", "Important", "star" }, new[] { "flagged", "Flagged email", "envelope" }, new[] { "all", "All tasks", "list-check" } };
        FrameworkElement Make()
        {
            root = new Grid();
            if (s == null) { root.Children.Add(Ui.Muted("Tasks aren't ready.", 12.5)); return root; }
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 320 });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 300 });
            root.SizeChanged += (o, e) => { var narrow = e.NewSize.Width < 900; root.ColumnDefinitions[0].Width = new GridLength(narrow ? 0 : 220); };
            Fill(); return root;
        }
        public void Refresh() { if (root != null && s != null) Fill(); }
        void Fill()
        {
            var keep = addBox != null && addBox.IsKeyboardFocusWithin;
            root.Children.Clear();
            root.Children.Add(new ScrollViewer { Content = Left(), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var mid = Middle(); Grid.SetColumn(mid, 1); root.Children.Add(mid);
            var right = new Border { Background = Ui.R("Panel"), Child = Detail() }; Grid.SetColumn(right, 2); root.Children.Add(right);
            if (keep) w.Dispatcher.BeginInvoke(new Action(() => addBox.Focus()), DispatcherPriority.Input);
        }
        List<TaskItem> Shown(string key)
        {
            var all = s.All().Where(t => !s.Hidden(t)).ToList(); var today = Cal.Now.Date;
            IEnumerable<TaskItem> r;
            switch (key)
            {
                case "myday": r = all.Where(t => t.DueDate != null && t.DueDate.Value <= today); break;
                case "planned": r = all.Where(t => t.DueDate != null); break;
                case "important": r = all.Where(t => t.Important); break;
                case "flagged": r = all.Where(t => t.MailId != null || t.MailKey != null); break;
                case "all": r = all; break;
                default: r = all.Where(t => t.ListId == key); break;
            }
            return r.OrderBy(t => t.Done).ThenBy(t => t.DueDate ?? DateTime.MaxValue).ThenByDescending(t => t.Important).ThenBy(t => t.Created).ToList();
        }
        FrameworkElement Left()
        {
            var sp = new StackPanel { Margin = new Thickness(12, 18, 8, 16) };
            foreach (var k in Smart)
            {
                var kk = k[0]; int n = Shown(kk).Count(t => !t.Done);
                sp.Children.Add(Nav(kk, k[1], k[2] == "sun" ? "clock" : k[2], n));
            }
            sp.Children.Add(new Border { Height = 14 });
            foreach (var g in s.Lists().GroupBy(l => l.Account ?? "").OrderBy(g => g.Key == "" ? 0 : 1))
            {
                var a = g.Key == "" ? null : w.c.P.Find(g.Key);
                var cap = Ui.Muted(a == null ? "On this PC" : a.Display, 11.5); cap.Margin = new Thickness(8, 8, 0, 2); sp.Children.Add(cap);
                foreach (var l in g) { var ll = l; var b = Nav(l.Id, l.Name + (l.ReadOnly ? " (read-only)" : ""), "list-check", Shown(l.Id).Count(t => !t.Done)); if (l.Local && l.Id != "local") { var m = new ContextMenu(); var rn = new MenuItem { Header = "Rename list..." }; rn.Click += (o, e) => { var nn = Dialogs.Ask(w, "Rename list", null, ll.Name); if (!string.IsNullOrWhiteSpace(nn)) { lock (s.Lock) ll.Name = nn.Trim(); s.Done(); Refresh(); } }; m.Items.Add(rn); b.ContextMenu = m; } sp.Children.Add(b); }
                if (g.Key != "")
                {
                    string kind; var st = Snap.On ? "Synced 14:25" : TaskSync.State(s, g.Key, out kind);
                    if (st != null) { var t = Ui.Muted(st, 11); t.Margin = new Thickness(20, 0, 0, 2); t.TextTrimming = TextTrimming.CharacterEllipsis; t.ToolTip = st; sp.Children.Add(t); }
                }
            }
            var nl = Ui.Ghost("New list", () => { var n = Dialogs.Ask(w, "New list", "A task list on this PC.", ""); if (string.IsNullOrWhiteSpace(n)) return; var l = s.AddList(n); ListKey = l.Id; Refresh(); }); nl.HorizontalAlignment = HorizontalAlignment.Left; nl.Margin = new Thickness(-2, 8, 0, 0); sp.Children.Add(nl);
            var off = w.c.P.Accounts.Where(a => !a.TasksOn).ToList();
            if (off.Count > 0)
            {
                sp.Children.Add(new Border { Height = 12 }); sp.Children.Add(Ui.Caps("Sync tasks"));
                foreach (var a in off) { var aa = a; var b = Ui.Ghost("Turn on for " + a.Display, () => { FeatureWindow.Open(w, aa, TaskUi.Spec(w.c)); Refresh(); }); b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(-8, 4, 0, 0); b.ToolTip = "Sync " + a.Email + "'s tasks (asks for permission first)"; sp.Children.Add(b); }
            }
            return sp;
        }
        Button Nav(string key, string label, string icon, int n)
        {
            var dp = new DockPanel();
            if (n > 0) { var c = new TextBlock { Text = n.ToString(), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.R(key == ListKey ? "Text" : "Muted"), VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(c, Dock.Right); dp.Children.Add(c); }
            var it = Icons.WithText(icon, label, 13, Ui.R(key == ListKey ? "Text" : "Muted")); ((TextBlock)((StackPanel)it).Children[1]).TextTrimming = TextTrimming.CharacterEllipsis; ((FrameworkElement)((StackPanel)it).Children[0]).Margin = new Thickness(0, 0, 10, 0); dp.Children.Add(it);
            var b = new Button { Style = Ui.S("Nav"), Content = dp, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 6, 10, 6), Tag = key == ListKey ? "on" : null };
            b.Click += (o, e) => { ListKey = key; Refresh(); };
            return b;
        }
        string Title() { var sm = Smart.FirstOrDefault(x => x[0] == ListKey); if (sm != null) return sm[1]; var l = s.List(ListKey); return l == null ? "Tasks" : l.Name; }
        FrameworkElement Middle()
        {
            var dp = new DockPanel();
            var top = new StackPanel { Margin = new Thickness(20, 16, 20, 8) };
            var head = new DockPanel();
            var more = Ui.IconBtn("More actions", null); more.Click += (o, e) =>
            {
                var m = new ContextMenu { PlacementTarget = more };
                var sd = new MenuItem { Header = "Show completed tasks", IsCheckable = true, IsChecked = ShowDone }; sd.Click += (x, y) => { ShowDone = !ShowDone; Refresh(); }; m.Items.Add(sd);
                var sn = new MenuItem { Header = "Sync now" }; sn.Click += (x, y) => { if (TaskSync.Current != null) { TaskSync.Current.SyncNow(); w.Say("Syncing tasks..."); } }; m.Items.Add(sn);
                var ac = new MenuItem { Header = "Task accounts..." }; ac.Click += (x, y) => w.Show("settings"); m.Items.Add(ac);
                m.IsOpen = true;
            };
            DockPanel.SetDock(more, Dock.Right); head.Children.Add(more);
            var title = Ui.T(Title(), 18, true); title.TextTrimming = TextTrimming.CharacterEllipsis; title.TextWrapping = TextWrapping.NoWrap; title.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(title);
            top.Children.Add(head);
            if (ListKey == "myday") top.Children.Add(Ui.Muted(Cal.Now.ToString("dddd d MMMM") + " - due today and overdue", 12, 0));
            // add a task: type and press Enter (into the list you're in, or "On this PC")
            addBox = new TextBox { Style = Ui.S("Search"), Margin = new Thickness(0, 12, 0, 4) }; System.Windows.Automation.AutomationProperties.SetName(addBox, "Add a task");
            var plus = Icons.Make("plus", 13, Ui.R("AccentBrush")); plus.HorizontalAlignment = HorizontalAlignment.Left; plus.Margin = new Thickness(12, 12, 0, 4); plus.VerticalAlignment = VerticalAlignment.Center; plus.IsHitTestVisible = false;
            var hint = new TextBlock { Text = "Add a task - press Enter", Foreground = Ui.R("Muted"), FontSize = 13, Margin = new Thickness(34, 12, 0, 4), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            addBox.TextChanged += (o, e) => hint.Visibility = addBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            addBox.KeyDown += (o, e) => { if (e.Key == System.Windows.Input.Key.Enter && addBox.Text.Trim().Length > 0) { Add(addBox.Text.Trim()); addBox.Text = ""; e.Handled = true; } };
            top.Children.Add(new Grid { Children = { addBox, hint, plus } });
            var conf = s.All().Where(t => t.Conflict).ToList();
            if (conf.Count > 0) top.Children.Add(new Border { Background = Ui.R("AmberBg"), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 6, 0, 0), Child = Ui.T(conf.Count + (conf.Count == 1 ? " task was" : " tasks were") + " changed here and on the server - open it to pick which to keep.", 12, false, Ui.R("Text")) });
            DockPanel.SetDock(top, Dock.Top); dp.Children.Add(top);
            var list = new StackPanel { Margin = new Thickness(12, 0, 12, 16) };
            var items = Shown(ListKey); var open = items.Where(t => !t.Done).ToList(); var done = items.Where(t => t.Done).ToList();
            if (open.Count == 0) { var m = Ui.Muted(ListKey == "myday" ? "Nothing due today. Flag an email or add a task above." : "No tasks here yet.", 12.5); m.Margin = new Thickness(8, 8, 0, 0); list.Children.Add(m); }
            foreach (var t in open) list.Children.Add(Row(t));
            if (done.Count > 0)
            {
                var cap = new Button { Style = Ui.S("Head"), Content = Icons.WithText(ShowDone ? "chevron-down" : "chevron-right", "Completed  " + done.Count, 12, Ui.R("Muted")), Margin = new Thickness(4, 12, 0, 4), HorizontalAlignment = HorizontalAlignment.Left };
                cap.Click += (o, e) => { ShowDone = !ShowDone; Refresh(); }; list.Children.Add(cap);
                if (ShowDone) foreach (var t in done.Take(100)) list.Children.Add(Row(t));
            }
            dp.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            return dp;
        }
        void Add(string title)
        {
            var l = s.List(ListKey); if (l == null || l.ReadOnly) l = s.DefaultFor(null);
            var t = new TaskItem { ListId = l.Id, Title = title };
            if (ListKey == "myday") t.DueDate = Cal.Now.Date; if (ListKey == "important") t.Important = true; if (ListKey == "planned") t.DueDate = Cal.Now.Date;
            s.Add(t); SelectedId = t.Id; Refresh();
        }
        FrameworkElement Row(TaskItem t)
        {
            var tt = t; bool sel = t.Id == SelectedId;
            var dp = new DockPanel { Margin = new Thickness(10, 8, 10, 8) };
            var ck = TaskUi.Check(t, () => { var copy = s.Complete(tt, !tt.Done); w.Say(tt.Done ? "Done: " + tt.Shown : copy != null ? "Done - it's back on " + TaskUi.Due(tt) + "." : "Open again: " + tt.Shown); Refresh(); });
            ck.Margin = new Thickness(0, 0, 12, 0); dp.Children.Add(ck);
            var star = Ui.IconBtn(t.Important ? "Remove star" : "Star", () => { tt.Important = !tt.Important; s.Update(tt); Refresh(); }, t.Important ? "Not important" : "Mark important"); star.Padding = new Thickness(6); star.Margin = new Thickness(6, -6, -6, -6); star.Foreground = Ui.R(t.Important ? "Amber" : "Faint"); DockPanel.SetDock(star, Dock.Right); dp.Children.Add(star);
            var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = Ui.T(t.Shown, 13, false, Ui.R(t.Done ? "Muted" : "Text")); title.TextTrimming = TextTrimming.CharacterEllipsis; title.TextWrapping = TextWrapping.NoWrap; if (t.Done) title.TextDecorations = TextDecorations.Strikethrough; txt.Children.Add(title);
            var sub = new List<string>(); var l = s.List(t.ListId); if (l != null && (ListKey.Length < 9 || Smart.Any(x => x[0] == ListKey))) sub.Add(l.Name);
            if (t.Steps.Count > 0) sub.Add(t.Steps.Count(x => x.Done) + " of " + t.Steps.Count);
            var due = TaskUi.Due(t); if (due != null) sub.Add(due); if (!string.IsNullOrEmpty(t.Repeat)) sub.Add(TaskRepeat.Describe(t.Repeat)); if (t.ReminderAt != null && !t.Done) sub.Add("Reminder " + t.ReminderAt.Value.ToString("HH:mm"));
            if (t.MailId != null || t.MailKey != null) sub.Add("Email"); if (t.Conflict) sub.Add("Changed in two places"); else if (t.Dirty) sub.Add("Waiting to sync");
            if (sub.Count > 0) { var st = Ui.Muted(string.Join("  |  ", sub), 11.5); st.TextTrimming = TextTrimming.CharacterEllipsis; st.TextWrapping = TextWrapping.NoWrap; if (t.DueDate != null && t.DueDate.Value < Cal.Now.Date && !t.Done || t.Conflict) st.Foreground = Ui.R(t.Conflict ? "Amber" : "Red"); txt.Children.Add(st); }
            dp.Children.Add(txt);
            var row = new Border { Child = dp, Background = sel ? Ui.R("RowSel") : Brushes.Transparent, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 1, 0, 1), Cursor = Cursors.Hand };
            row.MouseEnter += (o, e) => { if (tt.Id != SelectedId) row.Background = Ui.R("RowHover"); };
            row.MouseLeave += (o, e) => { row.Background = tt.Id == SelectedId ? Ui.R("RowSel") : Brushes.Transparent; };
            row.MouseLeftButtonUp += (o, e) => { SelectedId = tt.Id; Refresh(); };
            var menu = new ContextMenu();
            Action<string, Action> add = (h, a) => { var mi = new MenuItem { Header = h }; mi.Click += (o, e) => a(); menu.Items.Add(mi); };
            add(t.Done ? "Mark not done" : "Mark complete", () => { s.Complete(tt, !tt.Done); Refresh(); });
            add("Due today", () => { tt.DueDate = Cal.Now.Date; s.Update(tt); Refresh(); });
            add("Due tomorrow", () => { tt.DueDate = Cal.Now.Date.AddDays(1); s.Update(tt); Refresh(); });
            if (!t.Done && Cal.Current != null) add("Book time on the calendar...", () => Timebox.BookAsk(w, tt));   // 2.1: timeboxing
            add("Delete task", () => Delete(tt));
            row.ContextMenu = menu;
            return row;
        }
        void Delete(TaskItem t)
        {
            var copy = s.Delete(t); if (SelectedId == t.Id) SelectedId = null; Refresh();
            w.Undoable("Deleted \"" + t.Shown + "\".", () => { s.Restore(copy); SelectedId = copy.Id; Refresh(); });
        }
        // the open task
        FrameworkElement Detail()
        {
            var t = SelectedId == null ? null : s.Get(SelectedId);
            if (t == null || t.PendingDelete)
            {
                var e = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(20) };
                var ic = Icons.Make("list-check", 38, Ui.R("Faint")); ic.Margin = new Thickness(0, 0, 0, 10); e.Children.Add(ic);
                e.Children.Add(new TextBlock { Text = "Pick a task to see its steps and notes", Foreground = Ui.R("Muted"), HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
                return e;
            }
            var l = s.List(t.ListId); bool ro = l != null && l.ReadOnly;
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 22) };
            if (t.Conflict)
            {
                var theirs = t.Theirs == null ? null : Json.Read<TaskItem>(System.Text.Encoding.UTF8.GetBytes(t.Theirs));
                var cb = new StackPanel(); cb.Children.Add(Ui.T("Changed here and on the server", 12.5, true, Ui.R("Text"), 4));
                cb.Children.Add(Ui.Muted(theirs == null ? (ro ? "This list is read-only, so your change can't go up." : "It was deleted on the server.") : "The server has: \"" + theirs.Shown + "\"" + (theirs.Due != null ? ", due " + theirs.Due : "") + (theirs.Done ? ", done" : "") + ".", 12, 6));
                var r = new WrapPanel(); r.Children.Add(Ui.Btn("Keep mine", () => { TaskSync.Resolve(s, t, true); Refresh(); })); r.Children.Add(Ui.Ghost("Keep theirs", () => { TaskSync.Resolve(s, t, false); Refresh(); })); cb.Children.Add(r);
                sp.Children.Add(new Border { Background = Ui.R("AmberBg"), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 12), Child = cb });
            }
            var head = new DockPanel();
            var ck = TaskUi.Check(t, () => { s.Complete(t, !t.Done); Refresh(); }, 22); ck.Margin = new Thickness(0, 4, 12, 0); ck.VerticalAlignment = VerticalAlignment.Top; head.Children.Add(ck);
            var title = new TextBox { Text = t.Title ?? "", FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Ui.R("Text"), CaretBrush = Ui.R("AccentBrush"), IsReadOnly = ro };
            System.Windows.Automation.AutomationProperties.SetName(title, "Task title");
            title.LostKeyboardFocus += (o, e) => { if (title.Text != (t.Title ?? "") && title.Text.Trim().Length > 0) { t.Title = title.Text.Trim(); s.Update(t); Refresh(); } };
            head.Children.Add(title); sp.Children.Add(head);
            // steps
            var steps = new StackPanel { Margin = new Thickness(34, 8, 0, 4) };
            foreach (var st in t.Steps.ToList())
            {
                var ss = st; var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var x = Ui.IconBtn("Remove", () => { t.Steps.Remove(ss); s.Update(t); Refresh(); }, "Remove step"); x.Padding = new Thickness(4); x.Margin = new Thickness(4, -4, -4, -4); DockPanel.SetDock(x, Dock.Right); if (!ro) row.Children.Add(x);
                var cb = new SwitchBox { IsChecked = st.Done, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), IsEnabled = !ro }; cb.Click += (o, e) => { ss.Done = cb.IsChecked == true; s.Update(t); Refresh(); }; row.Children.Add(cb);
                var stt = Ui.T(st.Title, 12.5, false, Ui.R(st.Done ? "Muted" : "Text")); if (st.Done) stt.TextDecorations = TextDecorations.Strikethrough; stt.VerticalAlignment = VerticalAlignment.Center; stt.TextTrimming = TextTrimming.CharacterEllipsis; row.Children.Add(stt);
                steps.Children.Add(row);
            }
            if (!ro)
            {
                var nb = new TextBox { Style = Ui.S("Field"), Margin = new Thickness(0, 4, 0, 0) }; System.Windows.Automation.AutomationProperties.SetName(nb, "Add a step");
                var nh = new TextBlock { Text = "+ Add a step", Foreground = Ui.R("Muted"), FontSize = 12.5, Margin = new Thickness(10, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
                nb.TextChanged += (o, e) => nh.Visibility = nb.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                nb.KeyDown += (o, e) => { if (e.Key == System.Windows.Input.Key.Enter && nb.Text.Trim().Length > 0) { t.Steps.Add(new TaskStep { Title = nb.Text.Trim() }); s.Update(t); Refresh(); } };
                steps.Children.Add(new Grid { Children = { nb, nh } });
            }
            sp.Children.Add(steps);
            // when
            sp.Children.Add(Cap("Due"));
            var due = new WrapPanel();
            foreach (var o in new[] { new[] { "today", "Today" }, new[] { "tomorrow", "Tomorrow" }, new[] { "next week", "Next week" }, new[] { "none", "No date" } })
            {
                var oo = o; var d = TaskUi.DueFor(o[0]); var chip = new SwitchToggle { Style = Ui.S("Chip"), Content = o[1], IsChecked = t.DueDate == d, Margin = new Thickness(0, 0, 6, 6), IsEnabled = !ro };
                chip.Click += (x, e) => { t.DueDate = TaskUi.DueFor(oo[0]); s.Update(t); Refresh(); }; due.Children.Add(chip);
            }
            var pick = Ui.Ghost(t.DueDate != null && !new[] { "today", "tomorrow", "next week" }.Any(x => TaskUi.DueFor(x) == t.DueDate) ? t.DueDate.Value.ToString("ddd d MMM") : "Pick a date...", () =>
            {
                var v = Dialogs.Ask(w, "Due date", "Write it like 2026-12-24.", (t.DueDate ?? Cal.Now.Date).ToString("yyyy-MM-dd")); DateTime d;
                if (v != null && DateTime.TryParseExact(v.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d)) { t.DueDate = d; s.Update(t); Refresh(); }
            }); pick.IsEnabled = !ro; due.Children.Add(pick);
            sp.Children.Add(due);
            sp.Children.Add(Cap("Reminder"));
            var rem = new WrapPanel();
            rem.Children.Add(Ui.Ghost(t.ReminderAt == null ? "Remind me..." : t.ReminderAt.Value.ToString("ddd d MMM, HH:mm"), () => { var at = Dialogs.PickTime(w, "Remind me", "A note pops up at that time (while Hallow Email runs; missed ones show when it starts)."); if (at != null) { t.ReminderAt = at; if (t.DueDate == null) t.DueDate = at.Value.Date; s.Update(t); Refresh(); } }));
            if (t.ReminderAt != null) rem.Children.Add(Ui.Ghost("No reminder", () => { t.ReminderAt = null; s.Update(t); Refresh(); }));
            sp.Children.Add(rem);
            sp.Children.Add(Cap("Repeat"));
            var rep = new ComboBox { Style = Ui.S("Combo"), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 200, IsEnabled = !ro };
            foreach (var o in TaskRepeat.Choices) { var it = new ComboBoxItem { Content = o[1], Tag = o[0], Style = Ui.S("ComboItem") }; rep.Items.Add(it); if (o[0] == t.Repeat) rep.SelectedItem = it; }
            if (rep.SelectedItem == null && t.Repeat != null) { var it = new ComboBoxItem { Content = TaskRepeat.Describe(t.Repeat), Tag = t.Repeat, Style = Ui.S("ComboItem") }; rep.Items.Add(it); rep.SelectedItem = it; }
            if (rep.SelectedItem == null) rep.SelectedIndex = 0;
            rep.SelectionChanged += (o, e) => { t.Repeat = (string)((ComboBoxItem)rep.SelectedItem).Tag; if (t.Repeat != null && t.DueDate == null) t.DueDate = Cal.Now.Date; s.Update(t); Refresh(); };
            sp.Children.Add(rep);
            if (l != null && l.Kind == "google" && (t.ReminderAt != null || t.Repeat != null)) sp.Children.Add(Ui.Muted("Google Tasks keeps no reminder or repeat - those stay on this PC.", 11, 0));
            sp.Children.Add(Cap("List"));
            var lists = new ComboBox { Style = Ui.S("Combo"), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 200 };
            foreach (var x in s.Lists().Where(x => !x.ReadOnly || x.Id == t.ListId)) { var a = x.Account == null ? null : w.c.P.Find(x.Account); var it = new ComboBoxItem { Content = x.Name + (a != null ? "  (" + a.Display + ")" : ""), Tag = x.Id, Style = Ui.S("ComboItem") }; lists.Items.Add(it); if (x.Id == t.ListId) lists.SelectedItem = it; }
            lists.SelectionChanged += (o, e) => { var id = (string)((ComboBoxItem)lists.SelectedItem).Tag; if (id == t.ListId) return; var n = s.MoveTo(t, id); SelectedId = n.Id; Refresh(); };
            sp.Children.Add(lists);
            // the email it came from
            if (t.MailKey != null || t.MailId != null)
            {
                sp.Children.Add(Cap("From an email"));
                var mb = Ui.Ghost((t.MailSubject ?? "(no subject)") + (t.MailFrom != null ? " - " + t.MailFrom : ""), () => OpenMail(t)); mb.HorizontalAlignment = HorizontalAlignment.Left; mb.Margin = new Thickness(-10, 0, 0, 0); mb.ToolTip = "Open the email";
                mb.Content = Icons.WithText("envelope-open", (t.MailSubject ?? "(no subject)") + (t.MailFrom != null ? " - " + t.MailFrom : ""), 12.5, Ui.R("Text"));
                sp.Children.Add(mb);
            }
            sp.Children.Add(Cap("Notes"));
            var notes = Ui.Field(t.Notes ?? ""); notes.AcceptsReturn = true; notes.TextWrapping = TextWrapping.Wrap; notes.MinHeight = 80; TemplatesPage.Multi(notes); notes.IsReadOnly = ro; System.Windows.Automation.AutomationProperties.SetName(notes, "Notes");
            notes.LostKeyboardFocus += (o, e) => { var v = notes.Text.Trim().Length == 0 ? null : notes.Text; if (v != t.Notes) { t.Notes = v; s.Update(t); } };
            sp.Children.Add(notes);
            var foot = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
            var del = Ui.Danger("Delete task", () => Delete(t)); del.IsEnabled = !ro; DockPanel.SetDock(del, Dock.Right); foot.Children.Add(del);
            DateTime cr; var made = DateTime.TryParse(t.Created, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out cr) ? "Made " + cr.ToLocalTime().ToString("d MMM yyyy") : "";
            var info = Ui.Muted(made + (t.Done && t.Completed != null ? "  |  done" : "") + (l != null ? "  |  " + l.Name : ""), 11.5); info.VerticalAlignment = VerticalAlignment.Center; info.TextTrimming = TextTrimming.CharacterEllipsis; foot.Children.Add(info);
            sp.Children.Add(foot);
            return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }
        static TextBlock Cap(string t) { var c = Ui.Caps(t); c.Margin = new Thickness(0, 14, 0, 6); return c; }
        void OpenMail(TaskItem t)
        {
            var m = (t.MailKey == null ? null : w.c.Store.Find(t.MailKey)) ?? w.c.Store.All().FirstOrDefault(i => t.MailId != null && i.MessageId == t.MailId);
            if (m == null) { w.Say("That email isn't in the mail on this PC any more."); return; }
            WindowsUi.PopOut(w, m, null);
        }
        public bool Key(KeyEventArgs e)
        {
            if (e.OriginalSource is TextBox) return false;
            if (e.Key == System.Windows.Input.Key.N && Keyboard.Modifiers == ModifierKeys.None) { if (addBox != null) addBox.Focus(); return true; }
            var t = SelectedId == null ? null : s.Get(SelectedId);
            if (t != null && e.Key == System.Windows.Input.Key.Delete) { Delete(t); return true; }
            if (t != null && e.Key == System.Windows.Input.Key.Space) { s.Complete(t, !t.Done); Refresh(); return true; }
            return false;
        }
    }

    // ---------------- the reminder note
    public static class TaskToast
    {
        static readonly List<Window> open = new List<Window>();
        public static FrameworkElement Body(TaskItem t, Action openIt, Action done, Action snooze, Action dismiss)
        {
            var sp = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var x = Ui.IconBtn("Dismiss", dismiss); x.Padding = new Thickness(6); x.Margin = new Thickness(0, -6, -8, 0); DockPanel.SetDock(x, Dock.Right); head.Children.Add(x);
            var ic = Icons.Make("list-check", 13, Ui.R("AccentBrush")); ic.Margin = new Thickness(0, 0, 8, 0); ic.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(ic);
            var cap = Ui.Caps("Task reminder"); cap.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(cap); sp.Children.Add(head);
            var tt = Ui.T(t.Shown, 14.5, true); tt.Margin = new Thickness(0, 0, 0, 2); tt.TextWrapping = TextWrapping.Wrap; sp.Children.Add(tt);
            var due = TaskUi.Due(t); sp.Children.Add(Ui.Muted((due != null ? "Due " + due.ToLowerInvariant() : "No due date") + (t.MailSubject != null ? "\nFrom the email \"" + t.MailSubject + "\"" : ""), 12, 10));
            var row = new WrapPanel(); row.Children.Add(Ui.Btn("Done", done, true)); row.Children.Add(Ui.Ghost("Open", openIt)); row.Children.Add(Ui.Ghost("Snooze 5 min", snooze)); sp.Children.Add(row);
            return new Border { Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 12, 14, 12), Child = sp,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.35 } };
        }
        public static void Show(Controller c, TaskItem t)
        {
            Window w = null; Action close = () => { if (w != null) w.Close(); };
            Action openIt = () => { close(); TasksPage.SelectedId = t.Id; c.ShowMain("tasks"); };
            Action done = () => { close(); if (TaskStore.Current != null) TaskStore.Current.Complete(t, true); };
            Action snooze = () => { close(); var tm = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) }; tm.Tick += (s, e) => { tm.Stop(); Show(c, t); }; tm.Start(); };
            w = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true, ShowActivated = false, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, Width = 360, SizeToContent = SizeToContent.Height, Title = "Hallow Email task" };
            Ui.Restyle(w); w.Background = Brushes.Transparent; w.FontSize = 12.5;
            w.Content = new Border { Padding = new Thickness(10), Child = Body(t, openIt, done, snooze, close) };
            w.Loaded += (s, e) => Place(); w.Closed += (s, e) => { open.Remove(w); Place(); };
            open.Add(w); w.Show(); c.Log("task reminder shown");
        }
        static void Place() { var wa = SystemParameters.WorkArea; double y = wa.Bottom - 8; foreach (var w in open.ToList()) { y -= w.ActualHeight; w.Left = wa.Right - w.Width - 8; w.Top = y; } }
    }

    // ---------------- the app's side: the store, the sync, reminders every 15 s (held while a game runs)
    public class TaskHost
    {
        readonly Controller c; readonly DispatcherTimer t; readonly List<TaskItem> held = new List<TaskItem>();
        public readonly List<string> Shown = new List<string>();
        public TaskHost(Controller c, Dispatcher ui, string path = null)
        {
            this.c = c;
            var s = new TaskStore(path ?? Path.Combine(MailSettings.Dir, "tasks.bin")); TaskStore.Current = s;
            s.Changed += () => ui.BeginInvoke(new Action(() => { if (c.Main != null) c.Main.TasksChanged(); }));
            var sync = new TaskSync(s, () => { lock (c.P) return c.P.Accounts.ToList(); }, c.Log); TaskSync.Current = sync; if (!SafeStart.On) sync.Start();   // 2.0: not in Safe mode
            t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) }; t.Tick += (o, e) => Tick(); t.Start();
            ui.BeginInvoke(new Action(Tick), DispatcherPriority.ApplicationIdle);
        }
        public void Tick()
        {
            var s = TaskStore.Current; if (s == null) return;
            var due = s.RemindersDue(Cal.Now);
            foreach (var x in due) { s.ReminderShown(x); held.Add(x); }
            if (held.Count > 0 && (c.S.NotifyDuringGames || MailSettings.TestDir != null || !Games.Running(c.S.ExtraGames)))
            {
                foreach (var x in held) { lock (Shown) Shown.Add(x.Id); c.Log("task reminder"); if (!MailSettings.Headless && !c.SnapMode) { if (AppLock.Locked) c.Notify("Reminder", "", false); else TaskToast.Show(c, x); } }   // 1.9: nothing about the task while locked
                held.Clear();
            }
        }
        public void Stop() { t.Stop(); if (TaskSync.Current != null) TaskSync.Current.Stop(); if (TaskStore.Current != null) TaskStore.Current.Save(); }
    }

    public partial class MainWindow
    {
        DispatcherTimer taskTimer;
        public void TasksChanged()
        {
            if (taskTimer == null) { taskTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) }; taskTimer.Tick += (s, e) => { taskTimer.Stop(); if (Page == "tasks" && TasksPage.Current != null) TasksPage.Current.Refresh(); else if (Page == "calendar" && CalendarPage.Current != null) CalendarPage.Current.Refresh(); else { RefreshNextUp(); MailChanged(); } }; }
            taskTimer.Stop(); taskTimer.Start();
        }
    }
}
