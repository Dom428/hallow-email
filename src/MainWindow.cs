// Hallow Email main window: the folder list on the left (unified Inbox, Screener, Starred, Snoozed, Sent, Drafts, Spam, each account's
// folders, the Unsubscribe finder, masked addresses, Settings), the message list (People / Newsletters / Receipts / Notifications,
// search, conversations, bulk actions, suggestions) and the reader (Reader.cs). Full pages are in Pages.cs.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace HallowEmail
{
    public partial class MainWindow : Window
    {
        public readonly Controller c;
        public string Page = "inbox"; public string Tab = "people"; public string Query = "";
        public readonly HashSet<string> Selected = new HashSet<string>(); public string Current;   // thread keys / the open message key
        Border content; TextBlock sayText; Button updateBtn; DispatcherTimer sayTimer, refreshTimer; Border undoBar; TextBlock undoText; string undoId; DateTime undoUntil;
        public LazyList listBox; TextBlock emptyText; public Reader Reader; TextBox search;   // 2.0: a virtualising list (Speed200.cs)
        public const int MaxRows = 250000;   // 2.0: was the newest 400
        public bool Exiting;
        public static readonly string[][] Pages = {
            new[] { "today", "Today", "sun" }, new[] { "inbox", "Inbox", "inbox" }, new[] { "calendar", "Calendar", "calendar" }, new[] { "tasks", "Tasks", "list-check" }, new[] { "screener", "Screener", "user-clock" }, new[] { "starred", "Starred", "star" }, new[] { "vip", "VIPs", "crown" }, new[] { "snoozed", "Snoozed", "clock" },
            new[] { "waiting", "Waiting for reply", "reply" },   // 1.5
            new[] { "sent", "Sent", "paper-plane" }, new[] { "drafts", "Drafts", "file" }, new[] { "attachments", "Attachments", "paperclip" }, new[] { "spam", "Spam", "ban" }, new[] { "outbox", "Outbox", "hourglass-half" },
            new[] { "scheduled", "Scheduled", "arrows-rotate" }, new[] { "trips", "Deliveries & trips", "truck" } };   // 1.9
        public static readonly string[][] Tools = { new[] { "unsubscribe", "Unsubscribe finder", "bell-slash" }, new[] { "masked", "Your addresses", "user-secret" }, new[] { "rules", "Rules", "list-check" }, new[] { "contacts", "Contacts", "users" }, new[] { "templates", "Templates", "file" }, new[] { "settings", "Settings", "gear" } };
        // 2.5 (Graphite): the app's sections are icons in a bar on the left (Rail.cs), Settings at its bottom; everything that is mail (folders,
        // views, saved searches, the mail tools) belongs to Mail and stays a list with names beside the bar
        public static readonly string[][] Sections = { new[] { "today", "Today", "house" }, new[] { "inbox", "Mail", "envelope" }, new[] { "calendar", "Calendar", "calendar-days" }, new[] { "tasks", "Tasks", "list-check" }, new[] { "contacts", "Contacts", "users" }, new[] { "settings", "Settings", "gear" } };
        public static string SectionOf(string page) { return page != "inbox" && Sections.Any(x => x[0] == page) ? page : "inbox"; }
        public static string PageId(string s)
        {
            var v = (s ?? "").Trim().ToLowerInvariant();
            if (Sorter.Categories.Contains(v)) return v;
            if (v == "accounts") return "settings"; if (v == "junk") return "spam"; if (v == "unsub") return "unsubscribe"; if (v == "addresses") return "masked"; if (v == "people" || v == "addressbook") return "contacts"; if (v == "todo" || v == "todos" || v == "task") return "tasks";   // 1.6
            if (v == "home" || v == "day") return "today";   // 2.0
            if (v == "vips") return "vip"; if (v == "deliveries" || v == "travel" || v == "trip" || v == "parcels") return "trips"; if (v == "schedule" || v == "repeating") return "scheduled";   // 1.9
            if (v.StartsWith("search:")) return v;   // 1.6: a saved search
            return Pages.Any(p => p[0] == v) || Tools.Any(p => p[0] == v) ? v : null;
        }

        public MainWindow(Controller controller)
        {
            c = controller;
            Ui.Dress(this, "Hallow Email", 1360);
            SizeToContent = SizeToContent.Manual; Height = 840; MinWidth = 1000; MinHeight = 600;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Rebuild();
            Closed += (s, e) => { if (Reader != null) Reader.Dispose(); c.MainClosed(); };
            KeyDown += OnKey;
            StateChanged += (s, e) => { if (WindowState == WindowState.Minimized) AppLock.Minimised(); };   // 1.9
            refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) }; refreshTimer.Tick += (s, e) => { refreshTimer.Stop(); RefreshList(); BuildSide(); };
        }
        public new void Show(string page)
        {
            var p = PageId(page) ?? page;
            if (Sorter.Categories.Contains(p)) { Tab = p; p = "inbox"; }
            Page = p; Selected.Clear(); BuildPage();
        }
        void OnKey(object s, KeyEventArgs e)
        {
            if (AppLock.Locked) return;   // 1.9: nothing while locked (the lock screen's own buttons answer Enter)
            if (e.Key == Key.F6 && (Keyboard.Modifiers == ModifierKeys.None || Keyboard.Modifiers == ModifierKeys.Shift)) { A11y.NextPane(this, Keyboard.Modifiers == ModifierKeys.Shift); e.Handled = true; return; }   // 2.0: between the panes
            if (A11y.SizeKey(this, e)) { e.Handled = true; return; }   // 2.0: Ctrl+Plus / Minus / 0
            if ((e.Key == Key.OemQuestion || e.Key == Key.Oem2) && Keyboard.Modifiers == ModifierKeys.Shift && !(e.OriginalSource is TextBoxBase) && !(e.OriginalSource is PasswordBox)) { if (Dialogs.AutoAnswer == null) A11y.ShortcutWindow(this).ShowDialog(); e.Handled = true; return; }   // 2.0: "?" - the shortcut sheet
            if (FocusReader.Key(this, e)) { e.Handled = true; return; }   // 1.9: focus reading
            if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control) { if (c.S.LockOn) AppLock.Lock("Ctrl+L"); else Say("The lock is off - turn it on in Settings > Privacy."); e.Handled = true; return; }   // 1.9
            if (e.Key == Key.F11 && Keyboard.Modifiers == ModifierKeys.None && Reader != null && Reader.Item != null && Reader.Body != null) { FocusReader.Open(this, Reader.Item, Reader.Body); e.Handled = true; return; }
            if (CalendarKey(e)) { e.Handled = true; return; }   // 1.4
            if (Page == "tasks") { if (TasksPage.Current != null && TasksPage.Current.Key(e)) e.Handled = true; return; }   // 1.6
            if (e.OriginalSource is TextBox) return;
            if (Page == "calendar") return;
            var it = CurrentItem();
            if (it != null && CategoryList.Key(this, e, it)) { e.Handled = true; return; }   // 1.8: category shortcuts (Ctrl+F2..F12)
            if (it != null && QuickSteps.Key(this, e, it, OpenConv(it))) { e.Handled = true; return; }   // 1.6: Ctrl+Shift+1..9
            if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control) { c.Compose(null); e.Handled = true; }
            else if (it != null && e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Shift) { PopOutCurrent(); e.Handled = true; }   // 1.6: in its own window
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && search != null) { search.Focus(); e.Handled = true; }
            else if (it != null && e.Key == Key.E) { Act(() => c.E.Archive(it)); e.Handled = true; }
            else if (it != null && e.Key == Key.Delete) { Act(() => c.E.Trash(it)); e.Handled = true; }
            else if (it != null && e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.Control) { ComposeWindow.Reply(c, it, false); e.Handled = true; }
            // 1.5: P pin / unpin, M mute / unmute, Ctrl+S save as .eml, Ctrl+P print
            else if (it != null && e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.None) { PinConv(OpenConv(it)); e.Handled = true; }
            else if (it != null && e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.None) { MuteConv(OpenConv(it)); e.Handled = true; }
            else if (it != null && e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control && Reader != null && Reader.Body != null) { SavePrint.SaveEml(this, it, Reader.Body); e.Handled = true; }
            else if (it != null && e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.Control && Reader != null && Reader.Body != null) { SavePrint.Print(this, it, Reader.Body); e.Handled = true; }
        }
        List<MailItem> OpenConv(MailItem it) { return Reader != null && Reader.Item != null && Reader.Item.Key == it.Key ? Reader.Conversation : new List<MailItem> { it }; }
        // 1.5: pin / unpin, mute / unmute a conversation (the reader's More menu, the list, the keys)
        public void PinConv(List<MailItem> conv)
        {
            var on = c.E.TogglePin(conv); Say(on ? "Pinned - it stays at the top of the inbox." : "Unpinned."); MailChanged();
            var cur = CurrentItem(); if (Reader != null && cur != null) Reader.Show(cur, conv);
        }
        public void MuteConv(List<MailItem> conv)
        {
            if (c.E.IsMuted(conv)) { c.E.Unmute(conv); Say("Unmuted - new replies come to your inbox again."); var cur = CurrentItem(); if (Reader != null && cur != null) Reader.Show(cur, conv); MailChanged(); return; }
            var n = c.E.Mute(conv); Say("Muted - new replies skip your inbox and don't notify you." + (n > 0 ? " Archived " + n + " from the inbox." : "") + " Unmute it from the More menu.");
            Current = null; MailChanged();
        }
        public void Act(Func<string> f) { var err = f(); if (err != null) Say(err); else { Current = null; MailChanged(); } }

        // ---------------- the frame
        DockPanel side; Rail rail; Grid body; Border autoHost;
        public void Rebuild()
        {
            Ui.Restyle(this);
            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Rail.W) }); root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
            root.ColumnDefinitions.Add(new ColumnDefinition());
            ImageSource app = null; try { app = Ui.AppIcon(); } catch { }
            rail = new Rail(app, "Hallow Email " + Program.Version); railPane = rail; System.Windows.Automation.AutomationProperties.SetName(rail, "Sections");
            foreach (var x in Sections) { var id = x[0]; var b = new RailButton(x[1], x[2], x[1]) { Tag = id }; b.Click += (s, e) => { Show(id); }; (id == "settings" ? rail.End : rail.Pages).Children.Add(b); }
            root.Children.Add(rail);
            side = new DockPanel { Background = Ui.R("Side"), LastChildFill = true };
            var sideBox = new Border { Child = side, BorderBrush = Ui.R("BarLine"), BorderThickness = new Thickness(0, 0, 1, 0) }; Grid.SetColumn(sideBox, 1); root.Children.Add(sideBox);
            var right = new DockPanel(); Grid.SetColumn(right, 2);
            // the slim status line (no rule above it, no fill)
            var bar = new DockPanel { Height = 28 };
            sayText = new TextBlock { FontSize = 11.5, Foreground = Ui.R("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 16, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            bar.Children.Add(sayText);
            DockPanel.SetDock(bar, Dock.Bottom); right.Children.Add(bar);
            // the Undo send bar
            undoText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
            var undoRow = new DockPanel { Margin = new Thickness(16, 6, 12, 6) };
            var undoBtn = Ui.Btn("Undo", () => DoUndo()); undoBtn.Margin = new Thickness(0); DockPanel.SetDock(undoBtn, Dock.Right); undoRow.Children.Add(undoBtn);
            var ui = Icons.Make("paper-plane", 13, Ui.R("AccentBrush")); ui.Margin = new Thickness(0, 0, 10, 0); ui.VerticalAlignment = VerticalAlignment.Center; undoRow.Children.Add(ui); undoRow.Children.Add(undoText);
            undoBar = new Border { Background = Ui.R("PanelHi"), Child = undoRow, Visibility = undoId == null ? Visibility.Collapsed : Visibility.Visible };
            DockPanel.SetDock(undoBar, Dock.Top); right.Children.Add(undoBar);
            var cb = CleanupBar(); DockPanel.SetDock(cb, Dock.Top); right.Children.Add(cb);   // 1.5: Undo a clean-up for 10 minutes
            var ab = ActionUndoBar(); DockPanel.SetDock(ab, Dock.Top); right.Children.Add(ab);   // 1.6: Undo a deleted task and the like
            autoHost = new Border { Padding = new Thickness(16, 10, 16, 0), Visibility = Visibility.Collapsed }; DockPanel.SetDock(autoHost, Dock.Top); right.Children.Add(autoHost);   // 1.6: "Automatic replies are on"
            var safe = SafeStart.Banner(this); if (safe != null) { var sh = new Border { Padding = new Thickness(16, 12, 16, 0), Child = safe }; DockPanel.SetDock(sh, Dock.Top); right.Children.Add(sh); }   // 2.0: Safe mode
            welcomeHost = new Border { Padding = new Thickness(16, 12, 16, 0), Visibility = Visibility.Collapsed }; DockPanel.SetDock(welcomeHost, Dock.Top); right.Children.Add(welcomeHost);   // 2.0: What's new in 2.0
            live = new TextBlock { Width = 0, Height = 0, Opacity = 0, IsHitTestVisible = false }; System.Windows.Automation.AutomationProperties.SetLiveSetting(live, System.Windows.Automation.AutomationLiveSetting.Polite); System.Windows.Automation.AutomationProperties.SetName(live, "Announcements"); DockPanel.SetDock(live, Dock.Top); right.Children.Add(live);
            content = new Border(); right.Children.Add(content);
            root.Children.Add(right);
            Content = root;
            A11y.ApplyScale(root, c.S);   // 2.0: text size
            System.Windows.Automation.AutomationProperties.SetName(sayText, "Status");
            BuildSide(); BuildPage(); A11y.Name(root);   // 2.0: the bars around the page too (Undo, updates)
            FocusReader.AfterRebuild(this); AppLock.Cover(this);   // 1.9: focus reading stays; the lock screen covers everything while locked
        }

        static int Unread(IEnumerable<MailItem> l) { return l.Count(i => !i.Seen); }
        public void BuildSide()
        {
            side.Children.Clear();
            var head = new StackPanel { Margin = new Thickness(12, 16, 12, 12) };
            // the one main action of the window
            var compose = Ui.Btn("New email", () => c.Compose(null), true, "New email (Ctrl+N)"); compose.HorizontalAlignment = HorizontalAlignment.Stretch; compose.Margin = new Thickness(0); compose.Padding = new Thickness(12, 9, 12, 9);
            head.Children.Add(compose);
            DockPanel.SetDock(head, Dock.Top); side.Children.Add(head);
            var foot = new StackPanel { Margin = new Thickness(8, 6, 8, 10) };
            updateBtn = Ui.Btn("Update", () => c.InstallUpdate()); updateBtn.Visibility = c.PendingUpdate == null ? Visibility.Collapsed : Visibility.Visible; updateBtn.HorizontalAlignment = HorizontalAlignment.Left; updateBtn.Margin = new Thickness(8, 0, 0, 8);
            if (c.PendingUpdate != null) updateBtn.Content = "Update to v" + Updater.Ver(c.PendingUpdate.Version);
            foot.Children.Add(updateBtn);
            // the version (Settings is at the bottom of the bar)
            var ver = Ui.Muted("v" + Program.Version, 11, 0); ver.VerticalAlignment = VerticalAlignment.Center; ver.Margin = new Thickness(12, 0, 8, 0); ver.ToolTip = "Your mail stays on this PC"; foot.Children.Add(ver);
            DockPanel.SetDock(foot, Dock.Bottom); side.Children.Add(foot);
            var sp = new StackPanel();
            var all = c.Store.All();
            int unreadAll = Unread(View("inbox", "all", all)), due = TaskStore.Current == null ? 0 : TaskStore.Current.DueBy(TaskStore.Today).Count;
            foreach (var b in rail.Pages.Children.OfType<RailButton>().Concat(rail.End.Children.OfType<RailButton>()))
            {
                var id = (string)b.Tag; int n = id == "inbox" ? unreadAll : id == "tasks" ? due : 0;
                b.IsChecked = SectionOf(Page) == id; b.Badge = RailButton.Count(n);
                b.ToolTip = id == "inbox" && n > 0 ? "Mail - " + n + " unread" : id == "tasks" && n > 0 ? "Tasks - " + n + " due" : (string)b.Content;
            }
            foreach (var p in Pages)
            {
                if (p[0] != "inbox" && Sections.Any(x => x[0] == p[0])) continue;   // 2.5: in the bar on the left
                if (p[0] == "screener" && !c.S.Screener && !all.Any(i => i.Screened)) continue;
                if (p[0] == "outbox" && c.P.Outbox.Count == 0) continue;
                if (p[0] == "vip" && Vips.Count(c.P) == 0 && Page != "vip") continue;   // 1.9: shown once you have VIPs
                if (p[0] == "scheduled" && Repeats.Count(c.P) == 0 && !c.P.Outbox.Any(q => !q.Undoable) && Page != "scheduled") continue;   // 1.9: shown while something is scheduled
                int n = p[0] == "inbox" ? unreadAll : p[0] == "screener" ? View("screener", null, all).Count : p[0] == "spam" ? Unread(View("spam", null, all)) : p[0] == "outbox" ? c.P.Outbox.Count : p[0] == "snoozed" ? c.P.Snoozed.Count : p[0] == "waiting" ? c.E.WaitingCount() : p[0] == "vip" ? Unread(View("vip", null, all)) : p[0] == "scheduled" ? Repeats.Count(c.P) + c.P.Outbox.Count(q => !q.Undoable) : 0;
                sp.Children.Add(NavBtn(p[0], p[1], p[2], n));
            }
            foreach (var a in c.P.Accounts)
            {
                var st = c.E.State(a.Id);
                var cap = new DockPanel { Margin = new Thickness(20, 16, 16, 4) };
                var dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = Ui.R(st.StartsWith("error") ? "Red" : st == "off" ? "Faint" : st == "idle" || st == "synced" ? "Green" : "Amber"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), ToolTip = StateText(st) };
                if (Snap.On) dot.Background = Ui.R("Green");
                cap.Children.Add(dot); cap.Children.Add(Ui.Caps(a.Display, 11));
                sp.Children.Add(cap);
                var idx = c.Store.Index(a.Id);
                List<FolderInfo> folders; Dictionary<string, int> unread; lock (c.Store.Lock) { folders = idx.Folders.ToList(); unread = UnreadByFolder(idx); }   // 2.0: one pass, not one per folder
                foreach (var f in folders.OrderBy(f => RoleOrder(f.Role)).ThenBy(f => f.Name))
                {
                    if (f.Role == "all" || ProtonBridge.IsContainer(a, f)) continue;   // 2.2: Bridge's "Folders" / "Labels" holders
                    if (SharedBoxes.IsShared(c.P, a.Id, f.Name)) continue;   // 1.8: shared mailboxes are listed under their own caption below
                    var key = "folder:" + a.Id + "|" + f.Name; int n; unread.TryGetValue(f.Name ?? "", out n);
                    var b = NavBtn(key, ProtonBridge.Name(a, f), ProtonBridge.IsLabel(a, f) ? "tag" : RoleIcon(f.Role), f.Role == "sent" || f.Role == "drafts" || f.Role == "trash" ? 0 : n); b.Padding = new Thickness(22, 6, 12, 6);
                    sp.Children.Add(b);
                }
            }
            SharedSide(sp);   // 1.8
            LocalFolders.Side(this, sp, NavBtn);   // 1.8: folders On this PC
            SavedSearchSide(sp);   // 1.6
            var tools = new StackPanel { Margin = new Thickness(0, 16, 0, 8) };
            tools.Children.Add(new TextBlock { Text = "TOOLS", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Muted"), Margin = new Thickness(20, 0, 0, 4) });
            foreach (var t in Tools) if (!Sections.Any(x => x[0] == t[0])) tools.Children.Add(NavBtn(t[0], t[1], t[2], 0));   // Contacts and Settings are in the bar
            sp.Children.Add(tools);
            var items = sp.Children.Cast<UIElement>().ToList(); sp.Children.Clear();
            var col = LazyColumn.Make(items); System.Windows.Automation.AutomationProperties.SetName(col, "Folders"); sidePane = col;   // 2.0: a virtualising folder list
            side.Children.Add(col);
            A11y.Name(side);   // 2.0: names and focus rings for the whole side (folders, account, Settings, update)
        }
        public FrameworkElement railPane, sidePane;   // 2.0: F6 moves between the folder list, the message list and the reader
        static Dictionary<string, int> UnreadByFolder(MailIndex idx) { var d = new Dictionary<string, int>(); foreach (var i in idx.Items) if (!i.Seen) { int n; d.TryGetValue(i.Folder ?? "", out n); d[i.Folder ?? ""] = n + 1; } return d; }
        // 1.8: shared and delegate mailboxes, each under its own caption beneath the account it's reached through
        void SharedSide(StackPanel sp)
        {
            foreach (var a in c.P.Accounts)
            {
                var boxes = SharedBoxes.Of(c.P, a.Id); if (boxes.Count == 0) continue;
                var idx = c.Store.Index(a.Id); List<FolderInfo> folders; lock (c.Store.Lock) folders = idx.Folders.ToList();
                foreach (var b in boxes)
                {
                    var mine = folders.Where(f => { var bx = SharedBoxes.BoxOf(c.P, a.Id, f.Name); return bx != null && bx.Address == b.Address && bx.Prefix == b.Prefix; }).OrderBy(f => f.Name).ToList();
                    var cap = new DockPanel { Margin = new Thickness(20, 16, 16, 4), ToolTip = "Shared with you, reached through " + a.Display };
                    cap.Children.Add(Ui.Caps((string.IsNullOrEmpty(b.Name) ? b.Address ?? b.Prefix : b.Name) + " (shared)", 11)); sp.Children.Add(cap);
                    if (mine.Count == 0) { var t = Ui.Muted("Nothing here yet - it appears after the next check.", 11.5); t.Margin = new Thickness(30, 0, 12, 4); t.TextWrapping = TextWrapping.Wrap; sp.Children.Add(t); }
                    foreach (var f in mine)
                    {
                        var key = "folder:" + a.Id + "|" + f.Name; int n; lock (c.Store.Lock) n = idx.Items.Count(i => i.Folder == f.Name && !i.Seen);
                        var nb = NavBtn(key, string.Equals(f.Short, "INBOX", StringComparison.OrdinalIgnoreCase) ? "Inbox" : f.Short, "folder", n); nb.Padding = new Thickness(22, 6, 12, 6); sp.Children.Add(nb);
                    }
                }
            }
        }
        // 1.8: "Search the server" - finds mail that isn't on this PC yet and adds it to the cache
        void SearchServer(string q)
        {
            if (string.IsNullOrWhiteSpace(q)) return; SearchOps.Remember(c.P, q); c.P.Save();
            Say("Searching the mail servers...");
            System.Threading.Tasks.Task.Run(() => { int found; var err = ServerSearch.Run(c, q, out found); return Tuple.Create(err, found); }).ContinueWith(t =>
            {
                if (t.Exception != null) { Say("Couldn't search the servers: " + t.Exception.InnerException.Message); return; }
                var r = t.Result; Say((r.Item2 == 0 ? "Nothing new on the servers." : "Found " + r.Item2 + " more on the servers - they're in the list now.") + (r.Item1 == null ? "" : " Some accounts couldn't search: " + r.Item1.Replace('\n', ' ')));
                RefreshList();
            }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
        }
        public static string StateText(string st)
        {
            if (st == null) return "";
            if (st.StartsWith("error")) return "Not connected: " + st.Substring(6).Trim();
            switch (st) { case "idle": return "Connected - new mail arrives at once"; case "synced": return "Connected"; case "syncing": return "Checking for mail..."; case "connecting": return "Connecting..."; case "off": return "Off"; }
            return st;
        }
        static int RoleOrder(string r) { switch (r) { case "inbox": return 0; case "drafts": return 1; case "sent": return 2; case "archive": return 3; case "junk": return 4; case "trash": return 5; default: return 9; } }
        static string RoleIcon(string r) { switch (r) { case "inbox": return "inbox"; case "sent": return "paper-plane"; case "drafts": return "file"; case "junk": return "ban"; case "trash": return "trash"; case "archive": return "box-archive"; default: return "folder"; } }
        Button NavBtn(string id, string label, string icon, int count)
        {
            var dp = new DockPanel();
            // unread counts: plain numbers (semibold), not the accent - the accent is for the one main action and the selection
            if (count > 0) { var n = new TextBlock { Text = count > 999 ? "999+" : count.ToString(), FontSize = 11.5, Foreground = Ui.R(id == Page ? "Text" : "Muted"), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold }; DockPanel.SetDock(n, Dock.Right); dp.Children.Add(n); }
            var it = Icons.WithText(icon, label, 13, Ui.R(id == Page ? "Text" : "Muted")); ((TextBlock)((StackPanel)it).Children[1]).TextTrimming = TextTrimming.CharacterEllipsis; ((FrameworkElement)((StackPanel)it).Children[0]).Margin = new Thickness(0, 0, 10, 0);
            dp.Children.Add(it);
            var b = new Button { Style = Ui.S("Nav"), Content = dp, Margin = new Thickness(8, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 7, 12, 7) };
            if (id == Page) b.Foreground = Ui.R("Text");
            b.Tag = id == Page ? "on" : null;
            b.Click += (s, e) => Show(id);
            return b;
        }

        // ---------------- which mail a view shows
        public List<MailItem> View(string page, string tab, List<MailItem> all = null)
        {
            all = all ?? c.Store.All();
            var folders = new Dictionary<string, FolderInfo>();
            foreach (var a in c.P.Accounts) { var idx = c.Store.Index(a.Id); lock (c.Store.Lock) foreach (var f in idx.Folders) folders[a.Id + "|" + f.Name] = f; }
            Func<MailItem, string> role = i => { FolderInfo f; return folders.TryGetValue(i.Account + "|" + i.Folder, out f) ? f.Role : null; };
            IEnumerable<MailItem> r;
            switch (page)
            {
                case "inbox":
                    var due = c.E.DueKeys(all);   // 1.5: follow-ups that came back (no reply yet) sit in the inbox wherever the message is
                    r = all.Where(i => (role(i) == "inbox" && !i.Screened && !c.E.IsSnoozed(i)) || due.Contains(i.Key)); if (tab != null && tab != "all") r = r.Where(i => (i.Category ?? "people") == tab || due.Contains(i.Key)); break;
                case "waiting": { var keys = new HashSet<string>(c.E.FollowUpsList().Select(f => c.E.ItemOf(f, all)).Where(i => i != null).Select(i => i.Key)); r = all.Where(i => keys.Contains(i.Key)); break; }
                case "screener": r = all.Where(i => i.Screened && role(i) == "inbox"); break;
                case "starred": r = all.Where(i => i.Flagged && role(i) != "trash"); break;
                case "vip": r = all.Where(i => Vips.Is(c.P, i.FromAddr) && role(i) != "trash" && role(i) != "junk" && role(i) != "sent" && role(i) != "drafts" && !i.Screened); break;   // 1.9
                case "snoozed": r = all.Where(i => c.E.IsSnoozed(i)); break;
                case "sent": r = all.Where(i => role(i) == "sent"); break;
                case "drafts": r = all.Where(i => role(i) == "drafts"); break;
                case "spam": r = all.Where(i => role(i) == "junk"); break;
                default:
                    if (page != null && page.StartsWith("folder:")) { var k = page.Substring(7); r = all.Where(i => i.Account + "|" + i.Folder == k && !c.E.IsSnoozed(i)); }
                    else if (page != null && page.StartsWith("search:")) { var ss = SearchOf(c.P, page); r = ss == null ? new List<MailItem>() : SavedSearches.Run(c.P, c.Store, ss); }   // 1.6
                    else r = new MailItem[0];
                    break;
            }
            return page != null && page.StartsWith("folder:") ? r.ToList() : GmailLabels.Dedupe(r.ToList(), role);   // 1.7: a Gmail message in several labels shows once
        }
        bool IsMailPage { get { return Pages.Any(p => p[0] == Page && p[0] != "today" && p[0] != "outbox" && p[0] != "calendar" && p[0] != "tasks" && p[0] != "attachments" && p[0] != "scheduled" && p[0] != "trips") || Page.StartsWith("folder:") || Page.StartsWith("search:") || Page == "search"; } }

        public void BuildPage()
        {
            BuildSide();
            if (welcomeHost != null) { var wc = Welcome.Card(this); var dc = DueUi.Card(this); if (dc != null && wc != null) { var both = new StackPanel(); dc.Margin = new Thickness(0, 0, 0, 8); both.Children.Add(dc); both.Children.Add(wc); welcomeHost.Child = both; } else welcomeHost.Child = dc ?? wc; welcomeHost.Visibility = dc == null && wc == null ? Visibility.Collapsed : Visibility.Visible; A11y.Name(welcomeHost); }   // 2.0; 2.1: the Send later while closed cards (Due210.cs)
            if (Reader != null) { Reader.Dispose(); Reader = null; }
            if (autoHost != null) { var bn = AutoReplies.Banner(this); autoHost.Child = bn; autoHost.Visibility = bn == null ? Visibility.Collapsed : Visibility.Visible; }   // 1.6
            if (Page.StartsWith("search:") && SearchOf(c.P, Page) == null) Page = "inbox";
            if (!IsMailPage) { listBox = null; content.Child = A11y.Wrap(PageBuilder.Build(this, Page)); A11y.Name(content.Child); StartClock.Usable(c); return; }
            var left = new DockPanel();
            var top = new StackPanel { Margin = new Thickness(16, 16, 16, 6) };
            var title = new DockPanel();
            var syncBtn = Ui.IconBtn("Check for mail now", () => { c.E.SyncNow(); Say("Checking for mail..."); }); syncBtn.Margin = new Thickness(0); DockPanel.SetDock(syncBtn, Dock.Right); title.Children.Add(syncBtn);
            var tt0 = Ui.T(PageTitle(), 18, true); tt0.TextWrapping = TextWrapping.NoWrap; tt0.TextTrimming = TextTrimming.CharacterEllipsis; tt0.VerticalAlignment = VerticalAlignment.Center; title.Children.Add(tt0);
            top.Children.Add(title);
            search = new TextBox { Text = Query, Style = Ui.S("Search"), Margin = new Thickness(0, 12, 0, 8), ToolTip = "Search every account's cached mail (Ctrl+F). Try from:anna, subject:invoice, has:attachment, is:unread, label:work" };
            search.TextChanged += (s, e) => { Query = search.Text; RefreshList(); };
            var mag = Icons.Make("magnifying-glass", 13, Ui.R("Muted")); mag.HorizontalAlignment = HorizontalAlignment.Left; mag.Margin = new Thickness(12, 12, 0, 0); mag.VerticalAlignment = VerticalAlignment.Center; mag.IsHitTestVisible = false;
            var hint = new TextBlock { Text = "Search all mail", Foreground = Ui.R("Muted"), FontSize = 13, Margin = new Thickness(34, 12, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Visibility = string.IsNullOrEmpty(Query) ? Visibility.Visible : Visibility.Collapsed };
            top.Children.Add(new Grid { Children = { search, hint, mag, SearchBuilder.Button(this, search) } });   // 1.8: search options + recent searches
            search.Padding = new Thickness(search.Padding.Left, search.Padding.Top, 40, search.Padding.Bottom);
            search.KeyDown += (s, e) => { if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(search.Text)) { SearchOps.Remember(c.P, search.Text); c.P.Save(); } };
            search.TextChanged += (s, e) => { hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; };
            // 1.6: keep a search as a folder
            var saveRow = new WrapPanel { Margin = new Thickness(0, -4, 0, 6), Visibility = string.IsNullOrWhiteSpace(Query) || Page.StartsWith("search:") ? Visibility.Collapsed : Visibility.Visible };
            var saveBtn = Ui.Ghost("Save search", () => SaveSearch(), "Keep this search in the folder list, with its unread count"); saveBtn.Padding = new Thickness(6, 2, 6, 2); saveBtn.FontSize = 11.5; saveRow.Children.Add(saveBtn); top.Children.Add(saveRow);
            if (c.S.ServerSearch) { var srvBtn = Ui.Ghost("Search the server", () => SearchServer(search.Text), "Also look on the mail servers (IMAP SEARCH, Gmail search, Outlook search) for mail that isn't on this PC yet"); srvBtn.Padding = new Thickness(6, 2, 6, 2); srvBtn.FontSize = 11.5; saveRow.Children.Add(srvBtn); }   // 1.8
            search.TextChanged += (s, e) => { saveRow.Visibility = string.IsNullOrWhiteSpace(search.Text) || Page.StartsWith("search:") ? Visibility.Collapsed : Visibility.Visible; };
            var sso = SearchOf(c.P, Page);
            if (sso != null)
            {
                var sr = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var eb = Ui.Ghost("Edit", () => EditSearch(sso), "Change what this saved search looks for"); eb.Padding = new Thickness(6, 2, 6, 2); eb.FontSize = 11.5; DockPanel.SetDock(eb, Dock.Right); sr.Children.Add(eb);
                var qt = Ui.Muted("Saved search: " + sso.Query, 11.5, 0); qt.VerticalAlignment = VerticalAlignment.Center; qt.TextTrimming = TextTrimming.CharacterEllipsis; qt.TextWrapping = TextWrapping.NoWrap; sr.Children.Add(qt);
                top.Children.Add(sr);
            }
            if (Page == "inbox")
            {
                var tabs = new WrapPanel { Margin = new Thickness(-2, 0, 0, 2) };
                var all = View("inbox", "all");
                foreach (var t in Sorter.Categories.Concat(new[] { "all" }))
                {
                    var tt = t; int n = t == "all" ? Unread(all) : Unread(all.Where(i => (i.Category ?? "people") == t));
                    var chip = new SwitchToggle { Style = Ui.S("Pill"), Content = (t == "all" ? "All" : Sorter.Title(t)) + (n > 0 ? "  " + n : ""), IsChecked = Tab == t, Margin = new Thickness(0, 0, 2, 4), ToolTip = n > 0 ? n + " unread" : null };
                    chip.Click += (s, e) => { Tab = tt; Selected.Clear(); BuildPage(); };
                    tabs.Children.Add(chip);
                }
                top.Children.Add(tabs);
                var fsw = FocusSort.Switch(this); if (fsw != null) top.Children.Add(fsw);   // 1.9
            }
            if (Page == "vip") top.Children.Add(Vips.PageHint(this));   // 1.9
            if (Page == "inbox" && !SafeStart.On && (Cal.Current != null || TaskStore.Current != null)) top.Children.Add(NextUpHost());   // 1.4: today's and the next events (1.6: and tasks)
            if (Page == "screener") top.Children.Add(Ui.Muted("First-time senders wait here until you say yes. Yes = their mail goes to your inbox from now on; No = it's archived without bothering you. Turn the Screener on or off in Settings.", 11.5, 4));
            if (Page == "waiting")
            {
                top.Children.Add(Ui.Muted("Mail you're waiting on. If nobody answers in time, it comes back to the top of your inbox with \"No reply yet\". A reply clears it. Set it when you write (\"Remind me if no reply\") or from any message's More menu.", 11.5, 4));
                var miss = FollowUpUi.Missing(this, View("waiting", null)); if (miss != null) { miss.Margin = new Thickness(0, 2, 0, 4); top.Children.Add(miss); }
            }
            if (Page == "spam") top.Children.Add(Ui.Muted("Mail the spam filter or your provider moved to Junk. Nothing here is deleted by Hallow Email. \"Not spam\" moves it back and teaches the filter.", 11.5, 4));
            DockPanel.SetDock(top, Dock.Top); left.Children.Add(top);
            // suggestions and bulk actions
            var extra = new StackPanel { Margin = new Thickness(16, 0, 16, 4) }; DockPanel.SetDock(extra, Dock.Top); left.Children.Add(extra); bulkHost = extra;
            listBox = new LazyList { Margin = new Thickness(0, 0, 0, 8) }; System.Windows.Automation.AutomationProperties.SetName(listBox, "Messages");
            listBox.Speak = o => Speak((Conv)o); listBox.Activate = o => { var cv = o as Conv; if (cv != null) { Selected.Clear(); Open(cv.Newest, cv); } };
            emptyText = Ui.Muted("", 12.5, 0); emptyText.Margin = new Thickness(16, 20, 16, 0); emptyText.Visibility = Visibility.Collapsed; emptyText.VerticalAlignment = VerticalAlignment.Top;
            left.Children.Add(new Grid { Children = { listBox, emptyText } });
            // the list and the reader share the width (2 : 3) so narrow windows still fit; the reader sits on the lighter surface;
            // no line between them: a see-through splitter on the edge of the reader's surface (1.6: or the reader below, or none)
            bool readerShown; body = Layout(left, out readerShown);
            content.Child = body;
            RefreshList();
            A11y.Name(content);
        }
        string PageTitle()
        {
            if (Page.StartsWith("folder:" + LocalFolders.Id + "|")) return LocalFolders.Title + " - " + Page.Substring(LocalFolders.Id.Length + 8);   // 1.8
            if (Page.StartsWith("folder:")) { var k = Page.Substring(7).Split(new[] { '|' }, 2); var a = c.P.Find(k[0]);
                var sb = k.Length > 1 ? SharedBoxes.BoxOf(c.P, k[0], k[1]) : null; if (sb != null) return (string.IsNullOrEmpty(sb.Name) ? sb.Address ?? sb.Prefix : sb.Name) + " (shared) - " + (string.Equals(new FolderInfo { Name = k[1] }.Short, "INBOX", StringComparison.OrdinalIgnoreCase) ? "Inbox" : new FolderInfo { Name = k[1] }.Short);   /* 1.8 */
                return (a == null ? "" : a.Display + " - ") + new FolderInfo { Name = k[1] }.Short; }
            var ss = SearchOf(c.P, Page); if (ss != null) return ss.Name;   // 1.6
            var p = Pages.FirstOrDefault(x => x[0] == Page); return p == null ? "Mail" : p[0] == "inbox" ? "Inbox - every account" : p[1];
        }
        StackPanel bulkHost;

        // ---------------- the list (conversations, newest first)
        public void MailChanged() { if (refreshTimer != null) { refreshTimer.Stop(); refreshTimer.Start(); } }
        public class Conv { public string Key; public List<MailItem> Items; public MailItem Newest { get { return Items[0]; } } }
        public List<Conv> Conversations()
        {
            var items = View(Page == "search" ? "inbox" : Page, Tab);
            items = FocusSort.Filter(this, items);   // 1.9: Focused / Other inside People
            if (!string.IsNullOrWhiteSpace(Query)) items = MailStore.Search(Page == "inbox" ? c.Store.All().Where(i => !i.Screened).ToList() : items, Query, c.P);
            var convs = items.GroupBy(i => c.S.Conversations ? i.Thread ?? i.Key : i.Key).Select(   // 1.6: conversations can be off
                g => new Conv { Key = g.Key, Items = g.OrderByDescending(x => x.When).ToList() });
            if (Page == "waiting") return convs.OrderBy(x => x.Items.Select(i => c.E.FollowUpOf(i)).Where(f => f != null).Select(f => f.DueAt).DefaultIfEmpty(DateTime.MaxValue).Min()).Take(MaxRows).ToList();
            bool pins = Page == "inbox" && string.IsNullOrWhiteSpace(Query);   // 1.5: pinned conversations first
            if (pins) { lock (c.E.P) pins = c.E.P.Pinned != null && c.E.P.Pinned.Count > 0; }   // 2.0: skip the pin check when nothing is pinned (50k rows)
            // 2.0: each key worked out once, then one List.Sort (LINQ OrderBy/ThenBy took ~3 s on 50,000 conversations); the index keeps ties in order
            var keyed = convs.Select((x, n) => new { x, n, pin = pins && c.E.IsPinned(x.Items), at = x.Items.Max(i => i.Sort) }).ToList();
            keyed.Sort((p, q) => p.pin != q.pin ? (p.pin ? -1 : 1) : p.at != q.at ? q.at.CompareTo(p.at) : p.n.CompareTo(q.n));
            return keyed.Take(MaxRows).Select(v => v.x).ToList();
        }
        public void RefreshList()
        {
            if (listBox == null) { if (Page == "outbox" || Page == "unsubscribe" || Page == "masked" || Page == "contacts" || Page == "today") { content.Child = A11y.Wrap(PageBuilder.Build(this, Page)); A11y.Name(content.Child); } return; }
            var convs = Conversations();
            BuildBulk(convs);
            emptyText.Text = c.P.Accounts.Count == 0 ? "No accounts yet - add one in Settings." : !string.IsNullOrWhiteSpace(Query) ? "Nothing in the cache matches that." : "Nothing here.";
            emptyText.Visibility = convs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            bool many = c.P.Accounts.Count > 1;
            listBox.Make = o => Row((Conv)o, many);   // built only when it scrolls into view
            listBox.Fill(convs);
            StartClock.Usable(c);
        }
        // 2.0: what a screen reader says for a row
        string Speak(Conv cv)
        {
            var m = cv.Newest; bool unread = cv.Items.Any(i => !i.Seen);
            return (unread ? "Unread. " : "") + (m.Sender ?? "") + ". " + (string.IsNullOrEmpty(m.Subject) ? "No subject" : m.Subject) + ". " + When(m.When) + (cv.Items.Count > 1 ? ". " + cv.Items.Count + " messages" : "") + (m.Flagged ? ". Starred" : "") + (m.HasAttachments ? ". Has attachments" : "");
        }
        public string HoverKey;   // snap only: show one row's hover actions
        FrameworkElement Row(Conv cv, bool many)
        {
            var m = cv.Newest; bool unread = cv.Items.Any(i => !i.Seen); bool sel = Selected.Contains(cv.Key) || cv.Items.Any(i => i.Key == Current);
            var g = new DockPanel { Margin = Compact ? new Thickness(12, 5, 12, 5) : new Thickness(12, 9, 12, 9) };   // 1.6: Compact rows
            var line1 = new DockPanel();
            // right of the name: the date (and star / paperclip); under the mouse they make way for quick actions
            var meta = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            if (cv.Items.Any(i => i.HasAttachments)) { var pc = Icons.Make("paperclip", 11, Ui.R("Muted")); pc.Margin = new Thickness(0, 0, 6, 0); meta.Children.Add(pc); }
            if (m.Flagged) { var st = Icons.Make("star", 11, Ui.R("Amber")); st.Margin = new Thickness(0, 0, 6, 0); meta.Children.Add(st); }
            // unread = bold, not a colour
            meta.Children.Add(new TextBlock { Text = When(m.When), FontSize = 11.5, Foreground = Ui.R(unread ? "Text" : "Muted"), FontWeight = unread ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center });
            var acts = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, -6, -6, -6), Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
            Func<string, Action, Button> qa = (label, a) => { var b = Ui.IconBtn(label, a); b.Padding = new Thickness(6); b.Margin = new Thickness(0); return b; };
            acts.Children.Add(qa("Archive", () => Act(() => All(cv, c.E.Archive))));
            acts.Children.Add(qa("Delete", () => Act(() => All(cv, c.E.Trash))));
            acts.Children.Add(qa(unread ? "Mark as read" : "Mark as unread", () => { foreach (var i in cv.Items) c.E.SetSeen(i, unread); MailChanged(); }));
            var star = qa(m.Flagged ? "Remove star" : "Star", () => { c.E.SetStar(m, !m.Flagged); MailChanged(); }); if (m.Flagged) star.Foreground = Ui.R("Amber"); acts.Children.Add(star);
            bool pinned = Page == "inbox" && c.E.IsPinned(cv.Items), muted = c.E.IsMuted(cv.Items);
            if (Page == "inbox") { var pin = qa(pinned ? "Unpin" : "Pin to top", () => PinConv(cv.Items)); if (pinned) pin.Foreground = Ui.R("AccentBrush"); acts.Children.Add(pin); }   // 1.5
            if (Vips.Is(c.P, m.FromAddr) && Page != "sent" && Page != "drafts") { var vi = Icons.Make("crown", 11, Ui.R("Amber")); vi.Margin = new Thickness(0, 0, 6, 0); vi.ToolTip = "VIP"; meta.Children.Insert(0, vi); }   // 1.9: VIP mail stands out
            if (pinned) { var pi = Icons.Make("thumbtack", 11, Ui.R("AccentBrush")); pi.Margin = new Thickness(0, 0, 6, 0); pi.ToolTip = "Pinned"; meta.Children.Insert(0, pi); }
            if (muted) { var mu = Icons.Make("bell-slash", 11, Ui.R("Muted")); mu.Margin = new Thickness(0, 0, 6, 0); mu.ToolTip = "Muted"; meta.Children.Insert(0, mu); }
            var right = new Grid(); right.Children.Add(meta); right.Children.Add(acts);
            DockPanel.SetDock(right, Dock.Right); line1.Children.Add(right);
            var who = Page == "sent" || Page == "drafts" || (Page == "waiting" && c.E.IsMine(m.FromAddr)) ? "To: " + ShortTo(m.To) : string.Join(", ", cv.Items.Select(i => FirstName(i)).Distinct().Take(3));
            var name = new TextBlock { Text = who, FontWeight = unread ? FontWeights.Bold : FontWeights.Normal, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            if (cv.Items.Count > 1) { var cnt = new TextBlock { Text = cv.Items.Count.ToString(), FontSize = 11.5, Foreground = Ui.R("Muted"), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }; var np = new DockPanel(); DockPanel.SetDock(cnt, Dock.Right); np.Children.Add(cnt); np.Children.Add(name); np.HorizontalAlignment = HorizontalAlignment.Left; line1.Children.Add(np); }
            else line1.Children.Add(name);
            var stack = new StackPanel(); stack.Children.Add(line1);
            var subj = new TextBlock { Text = string.IsNullOrEmpty(m.Subject) ? "(no subject)" : m.Subject, FontSize = 12.5, FontWeight = unread ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Ui.R(unread ? "Text" : "TextSoft"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            stack.Children.Add(subj);
            var pills = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
            if (Vips.Is(c.P, m.FromAddr) && Page != "sent" && Page != "drafts" && Page != "vip") pills.Children.Add(Small("VIP", "Amber", "AmberBg"));   // 1.9
            if (many) { var a = c.P.Find(m.Account); if (a != null) pills.Children.Add(Small(a.Display, "Muted", "PanelHi")); }
            if (Page == "inbox" && Tab == "all" && m.Category != null && m.Category != "people") pills.Children.Add(Small(Sorter.Title(m.Category), "Muted", "PanelHi"));
            if (!string.IsNullOrEmpty(m.SpamWhy)) pills.Children.Add(Small("Spam", "Red", "RedBg"));
            { var via = Masks.Via(c.P, m); if (via != null) pills.Children.Add(Small("via " + via, "Lilac", "LilacBg")); }   // 2.1: sent to a masked address
            foreach (var l in c.E.LabelsOf(m)) pills.Children.Add(CategoryList.Find(c.P, l) != null ? (UIElement)CategoryList.Pill(c.P, l, true) : Small(l, "Lilac", "LilacBg"));   // 1.8: colour categories
            if (c.E.IsSnoozed(m)) pills.Children.Add(Small("Snoozed", "Amber", "AmberBg"));
            if (cv.Items.Any(i => i.HasInvite)) pills.Children.Add(Small("Invite", "Lilac", "LilacBg"));   // 1.3
            var chip = cv.Items.Select(i => FollowUpUi.Chip(c.E, i, Page)).FirstOrDefault(x => x != null);   // 1.5: "No reply yet" / "Follow up" / waiting
            if (chip != null) pills.Children.Add(Small(chip.Item1, chip.Item2, chip.Item3));
            else if (!string.IsNullOrEmpty(m.Back) && !m.Seen) pills.Children.Add(Small("Back from snooze", "Amber", "AmberBg"));
            var tp = cv.Items.Select(TaskUi.Pill).FirstOrDefault(x => x != null); if (tp != null) pills.Children.Add(Small(tp.Item1, tp.Item2, tp.Item3));   // 1.6: flagged as a task
            var prev = new TextBlock { Text = m.Preview ?? "", FontSize = 12, Foreground = Ui.R("Muted"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            if (!Compact) stack.Children.Add(prev);
            if (pills.Children.Count > 0) stack.Children.Add(pills);
            g.Children.Add(stack);
            // rows: no rules between them; hover is a soft veil, the open / selected one a soft accent tint
            var row = new Border { Child = g, Background = sel ? Ui.R("RowSel") : Brushes.Transparent, CornerRadius = new CornerRadius(12), Margin = new Thickness(8, 1, 8, 1), Cursor = Cursors.Hand, Tag = cv.Key };
            Action<bool> hover = on => { meta.Visibility = on ? Visibility.Hidden : Visibility.Visible; acts.Visibility = on ? Visibility.Visible : Visibility.Collapsed; };
            row.MouseEnter += (s, e) => { hover(true); if (!(Selected.Contains(cv.Key) || cv.Items.Any(i => i.Key == Current))) row.Background = Ui.R("RowHover"); };
            row.MouseLeave += (s, e) => { hover(false); row.Background = Selected.Contains(cv.Key) || cv.Items.Any(i => i.Key == Current) ? Ui.R("RowSel") : Brushes.Transparent; };
            if (Snap.On && HoverKey == cv.Key) { hover(true); if (!sel) row.Background = Ui.R("RowHover"); }
            row.MouseLeftButtonDown += (s, e) => { if (e.ClickCount == 2 && Page != "drafts") { e.Handled = true; PopOut(cv); } };   // 1.6: double-click = its own window
            row.MouseLeftButtonUp += (s, e) =>
            {
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { if (!Selected.Remove(cv.Key)) Selected.Add(cv.Key); RefreshList(); return; }
                Selected.Clear(); Open(cv.Newest, cv);
            };
            row.ContextMenu = RowMenu(cv);
            return row;
        }
        Border Small(string text, string fg, string bg)
        {
            return new Border { Background = Ui.R(bg), CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(0, 0, 5, 0), Child = new TextBlock { Text = text, FontSize = 10.5, Foreground = Ui.R(fg), FontWeight = FontWeights.SemiBold } };
        }
        static string FirstName(MailItem i) { var n = i.Sender ?? ""; return n.Length > 28 ? n.Substring(0, 28) : n; }
        static string ShortTo(string to) { if (string.IsNullOrEmpty(to)) return "(nobody)"; MimeKit.InternetAddressList l; return MimeKit.InternetAddressList.TryParse(to, out l) ? string.Join(", ", l.Mailboxes.Select(x => string.IsNullOrEmpty(x.Name) ? x.Address : x.Name).Take(3)) : to; }
        public static string When(DateTime d)
        {
            if (d == DateTime.MinValue) return "";
            var now = Snap.On ? SnapShots.Now : DateTime.Now;
            if (d.Date == now.Date) return d.ToString("HH:mm");
            if (d.Date == now.Date.AddDays(-1)) return "Yesterday";
            if ((now - d).TotalDays < 7) return d.ToString("ddd");
            return d.Year == now.Year ? d.ToString("d MMM") : d.ToString("d MMM yyyy");
        }
        public MailItem CurrentItem() { return Current == null ? null : c.Store.Find(Current); }
        public void Open(MailItem m, Conv cv)
        {
            if (Page == "drafts" && !Snap.On) { OpenDraft(m); return; }
            Current = m.Key; RefreshList();
            if (Reader != null) Reader.Show(m, cv == null ? new List<MailItem> { m } : cv.Items);
            else if (!Snap.On) WindowsUi.PopOut(this, m, cv == null ? null : cv.Items);   // 1.6: reading pane off
            BuildSideLater();
        }
        // a draft opens in the editor; saving or sending replaces the copy on the server
        void OpenDraft(MailItem m)
        {
            string err; var v = c.E.Open(m, out err); if (v == null) { Say(err); return; }
            var st = ComposeState.FromMime(m.Account, v.Message); st.DraftUid = m.Uid;
            new ComposeWindow(c, st).Show();
        }
        void BuildSideLater() { Dispatcher.BeginInvoke(new Action(BuildSide), DispatcherPriority.Background); }

        // ---------------- row menu, bulk actions, suggestions
        ContextMenu RowMenu(Conv cv)
        {
            var m = cv.Newest; var menu = new ContextMenu();
            Action<string, Action> add = (t, a) => { var mi = new MenuItem { Header = t }; mi.Click += (s, e) => a(); menu.Items.Add(mi); };
            add(m.Seen ? "Mark as unread" : "Mark as read", () => { foreach (var i in cv.Items) c.E.SetSeen(i, !m.Seen); });
            add(m.Flagged ? "Remove star" : "Star", () => c.E.SetStar(m, !m.Flagged));
            if (m.GmId != 0) add("Gmail labels...", () => GmailLabels.Open(this, m));   // 1.7
            menu.Items.Add(CategoryList.Menu(this, cv.Items, () => MailChanged()));   // 1.8
            if (!LocalFolders.Is(m)) { menu.Items.Add(LocalFolders.Menu(this, m, false)); menu.Items.Add(LocalFolders.Menu(this, m, true)); }
            else menu.Items.Add(LocalFolders.BackMenu(this, m));
            add("Archive", () => Act(() => All(cv, c.E.Archive)));
            add("Delete (to Trash)", () => Act(() => All(cv, c.E.Trash)));
            add(Page == "spam" ? "Not spam" : "Spam", () => Act(() => All(cv, i => c.E.MarkSpam(i, Page != "spam"))));
            menu.Items.Add(new Separator());
            foreach (var cat in Sorter.Categories) { var cc = cat; if (cc != (m.Category ?? "people")) add("Always show " + (m.FromAddr ?? "this sender") + " in " + Sorter.Title(cc), () => MoveSender(m, cc)); }
            var sz = new MenuItem { Header = "Snooze" }; SnoozeChoices.Fill(sz, this, m, null); menu.Items.Add(sz);   // 1.3: the same choices as the reader
            if (!string.IsNullOrEmpty(m.FromAddr)) add("Contact card for " + m.FromAddr, () => ContactsPage.OpenFor(this, m.FromAddr, m.FromName));
            add("Create rule from this email...", () => PageBuilder.EditRule(this, Rules.FromMail(m), true));
            add("Select all from " + (m.FromAddr ?? "this sender"), () => SelectSender(m.FromAddr));
            // 1.5
            menu.Items.Add(new Separator());
            if (Page == "inbox") add(c.E.IsPinned(cv.Items) ? "Unpin conversation" : "Pin to the top of the inbox", () => PinConv(cv.Items));
            add(c.E.IsMuted(cv.Items) ? "Unmute conversation" : "Mute conversation", () => MuteConv(cv.Items));
            add(c.E.IsIgnored(cv.Items) ? "Stop ignoring" : "Ignore conversation...", () => IgnoreConv(cv.Items));   // 1.9
            var rm = new MenuItem { Header = c.E.IsMine(m.FromAddr) ? "Remind me if no reply" : "Remind me" }; FollowUpUi.FillRemind(rm, this, m, null); menu.Items.Add(rm);
            if (!string.IsNullOrEmpty(m.FromAddr) && !c.E.IsMine(m.FromAddr)) add("Clean up mail from " + CleanupDialog.Short(m) + "...", () => CleanupDialog.Open(this, m.FromAddr, m.FromName));
            if (!string.IsNullOrEmpty(m.FromAddr) && !c.E.IsMine(m.FromAddr))   // 1.9
            {
                add("Sweep...", () => SweepDialog.Open(this, m));
                add(Vips.Is(c.P, m.FromAddr) ? "Remove " + m.FromAddr + " from VIPs" : "Make " + m.FromAddr + " a VIP", () => { var on = Vips.Toggle(c.P, m.FromAddr); Say(on ? m.FromAddr + " is a VIP." : m.FromAddr + " isn't a VIP any more."); BuildSide(); MailChanged(); });
                var fm = FocusSort.Menu(this, m); if (fm != null) menu.Items.Add(fm);
            }
            Blocking.AddMenu(menu, this, m, () => MailChanged());   // 2.1: Block sender, Report phishing
            // 1.6
            menu.Items.Add(new Separator());
            var fl = new MenuItem { Header = "Flag as task" }; TaskUi.FillFlag(fl, this, m, () => MailChanged()); menu.Items.Add(fl);
            menu.Items.Add(QuickSteps.Menu(this, m, cv.Items, () => null));
            add("Open in its own window (Shift+Enter)", () => PopOut(cv));
            return menu;
        }
        static string All(Conv cv, Func<MailItem, string> f) { string err = null; foreach (var i in cv.Items) { var e = f(i); if (e != null) err = e; } return err; }
        public void MoveSender(MailItem m, string cat)
        {
            if (string.IsNullOrEmpty(m.FromAddr)) return;
            lock (c.P) c.P.SenderCategory[m.FromAddr.ToLowerInvariant()] = cat;
            foreach (var i in c.Store.All().Where(x => string.Equals(x.FromAddr, m.FromAddr, StringComparison.OrdinalIgnoreCase))) { i.Category = cat; c.Store.Put(i); }
            c.P.Save(); Say(m.FromAddr + " now goes to " + Sorter.Title(cat) + "."); MailChanged();
        }
        public void SelectSender(string addr)
        {
            Selected.Clear(); foreach (var cv in Conversations()) if (cv.Items.Any(i => string.Equals(i.FromAddr, addr, StringComparison.OrdinalIgnoreCase))) Selected.Add(cv.Key);
            RefreshList();
        }
        void BuildBulk(List<Conv> convs)
        {
            if (bulkHost == null) return;
            bulkHost.Children.Clear();
            var sel = convs.Where(x => Selected.Contains(x.Key)).ToList();
            if (sel.Count > 0)
            {
                var row = new WrapPanel();
                row.Children.Add(new TextBlock { Text = sel.Count + " selected", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
                row.Children.Add(Ui.Ghost("Archive", () => { Act(() => { string e = null; foreach (var cv in sel) e = All(cv, c.E.Archive) ?? e; return e; }); Selected.Clear(); }));
                row.Children.Add(Ui.Ghost("Delete", () => { if (!Dialogs.Confirm(this, "Move " + sel.Count + " conversation" + (sel.Count == 1 ? "" : "s") + " to Trash?", "They go to the account's Trash folder on the server - nothing is deleted for good.", "Delete", true)) return; Act(() => { string e = null; foreach (var cv in sel) e = All(cv, c.E.Trash) ?? e; return e; }); Selected.Clear(); }));
                row.Children.Add(Ui.Ghost("Move to...", () => { var f = Dialogs.PickFolder(this, c, sel[0].Newest.Account); if (f == null) return; Act(() => { string e = null; foreach (var cv in sel) foreach (var i in cv.Items.Where(x => x.Account == sel[0].Newest.Account)) e = c.E.Move(i, null, f) ?? e; return e; }); Selected.Clear(); }));
                row.Children.Add(Ui.Ghost("Mark read", () => { foreach (var cv in sel) foreach (var i in cv.Items) c.E.SetSeen(i, true); Selected.Clear(); MailChanged(); }));
                row.Children.Add(Ui.Ghost("Clear", () => { Selected.Clear(); RefreshList(); }));
                bulkHost.Children.Add(new Border { Child = row, Background = Ui.R("PanelHi"), Padding = new Thickness(10, 4, 6, 4), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(12) });
            }
            if (Page == "inbox" && string.IsNullOrWhiteSpace(Query))
                foreach (var sg in Suggestions.Make(c.P, c.Store.All()).Take(2))
                {
                    var s = sg; var box = new StackPanel();
                    { var bl = new DockPanel(); var ic = Icons.Make("lightbulb", 12, Ui.R("Amber")); ic.Margin = new Thickness(0, 3, 10, 0); ic.VerticalAlignment = VerticalAlignment.Top; bl.Children.Add(ic); bl.Children.Add(Ui.T(s.Text, 12.5, false, Ui.R("Text"))); box.Children.Add(bl); }
                    var btns = new WrapPanel { Margin = new Thickness(20, 8, 0, 0) };
                    if (s.Kind == "move") btns.Children.Add(Ui.Btn("Make the rule", () => { var r = new Rule { Id = Guid.NewGuid().ToString("N").Substring(0, 10), Name = "Mail from " + s.Sender, From = s.Sender, MoveTo = s.Folder }; lock (c.P) c.P.Rules.Add(r); c.P.Save(); Say("Rule added: " + Rules.Describe(r)); RefreshList(); }));
                    else
                    {
                        btns.Children.Add(Ui.Btn("Unsubscribe...", () => Show("unsubscribe")));
                        btns.Children.Add(Ui.Ghost("Archive automatically", () => { var r = new Rule { Id = Guid.NewGuid().ToString("N").Substring(0, 10), Name = "Archive " + s.Sender, From = s.Sender, SkipInbox = true, MarkRead = true }; lock (c.P) c.P.Rules.Add(r); c.P.Save(); Say("Rule added: " + Rules.Describe(r)); RefreshList(); }));
                    }
                    btns.Children.Add(Ui.Ghost("Not now", () => { lock (c.P) c.P.Dismissed.Add(s.Id); c.P.Save(); RefreshList(); }));
                    box.Children.Add(btns);
                    bulkHost.Children.Add(new Border { Child = box, Background = Ui.R("Panel"), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(16) });
                }
        }

        // ---------------- status line, undo send, update
        public void Say(string text)
        {
            if (sayText == null) return;
            sayText.Text = text; sayText.Foreground = Ui.R("Text"); A11y.Live(sayText, text);   // 2.0: screen readers hear the status line
            if (sayTimer == null) { sayTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) }; sayTimer.Tick += (s, e) => { sayTimer.Stop(); sayText.Foreground = Ui.R("Muted"); }; }
            sayTimer.Stop(); sayTimer.Start();
        }
        Border welcomeHost; TextBlock live;
        public FrameworkElement PageContent { get { return listBox == null && content != null ? content.Child as FrameworkElement : null; } }
        // 2.0: something a screen reader should hear, without changing the status line
        public void Announce(string text) { if (live != null) live.Text = text; A11y.Live(live, text); }
        public void ShowUndo(Queued q, int seconds)
        {
            undoId = q.Id; undoUntil = DateTime.Now.AddSeconds(seconds); undoBar.Visibility = Visibility.Visible; TickUndo();
            Announce("Sending " + (q.Subject ?? "your email") + " in " + seconds + " seconds. Undo is at the top of the window.");   // 2.0
            if (Snap.On) undoText.Text = "Sending \"" + q.Subject + "\" in " + seconds + " s";
        }
        public void TickUndo()
        {
            TickCleanup();   // 1.5
            if (undoId == null) return;
            var left = (int)Math.Ceiling((undoUntil - DateTime.Now).TotalSeconds);
            bool still; lock (c.P) still = c.P.Outbox.Any(x => x.Id == undoId);
            if (left <= 0 || !still) { undoId = null; undoBar.Visibility = Visibility.Collapsed; return; }
            Queued q; lock (c.P) q = c.P.Outbox.First(x => x.Id == undoId);
            undoText.Text = "Sending \"" + (q.Subject ?? "") + "\" in " + left + " s";
        }
        public Action<Queued> Undone;
        void DoUndo()
        {
            if (undoId == null) return; var id = undoId; Queued q; lock (c.P) q = c.P.Outbox.FirstOrDefault(x => x.Id == id);
            if (q != null && c.E.Undo(id)) { undoId = null; undoBar.Visibility = Visibility.Collapsed; Say("Not sent - it's back in a new window."); ComposeWindow.Reopen(c, q); }
            else Say("Too late - it's already on its way.");
        }
        public void ShowUpdate(string label) { if (updateBtn != null) { updateBtn.Content = label; updateBtn.Visibility = Visibility.Visible; } }
    }
}
