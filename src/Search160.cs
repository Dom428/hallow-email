// Hallow Email 1.6 - saved searches and Quick Steps, like Outlook's Search Folders and Quick Steps.
//  - A saved search is a folder in the folder list ("SAVED SEARCHES") with a live unread count; it runs the same search as the box
//    above the list (from:, to:, subject:, has:attachment, is:unread, label:...) over every account. Edit / rename / delete from its
//    right-click menu, or "Save search" next to the search box.
//  - A Quick Step does several things to a message in one click: move, label, read / unread, star, pin, archive, delete, reply with a
//    template, forward to someone, make a task. In the reader's More menu, the list's right-click menu, and Ctrl+Shift+1..9 (the first
//    nine that are on). Three to start with: "Reply and archive", "Move to Receipts and mark read" and "To my manager..." (off until
//    you set who your manager is). Deleting a Quick Step asks first; deleting mail goes to Trash as always.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using MimeKit;

namespace HallowEmail
{
    [DataContract] public class SavedSearch { [DataMember] public string Id, Name, Query; }
    [DataContract]
    public class QuickAction
    {
        [DataMember] public string Kind;   // move, label, read, unread, star, pin, archive, delete, reply, forward, task
        [DataMember] public string Arg;    // the folder / label / template text / address / due ("today", "tomorrow", "week")
    }
    [DataContract]
    public class QuickStep
    {
        [DataMember] public string Id, Name; [DataMember] public bool Off; [DataMember] public List<QuickAction> Actions = new List<QuickAction>();
        public bool NeedsSetup { get { return Actions.Any(a => (a.Kind == "forward" || a.Kind == "move" || a.Kind == "label") && string.IsNullOrWhiteSpace(a.Arg)); } }
        public bool Usable { get { return !Off && !NeedsSetup && Actions.Count > 0; } }
    }

    public static class SavedSearches
    {
        public static SavedSearch Find(Profile p, string id) { lock (p) return p.Searches.FirstOrDefault(s => s.Id == id); }
        public static SavedSearch Add(Profile p, string name, string query)
        {
            var s = new SavedSearch { Id = Guid.NewGuid().ToString("N").Substring(0, 8), Name = string.IsNullOrWhiteSpace(name) ? query.Trim() : name.Trim(), Query = query.Trim() };
            lock (p) p.Searches.Add(s); p.Save(); return s;
        }
        // what it finds: every account, nothing from Trash / Junk / Drafts
        public static List<MailItem> Run(Profile p, MailStore store, SavedSearch s)
        {
            var roles = new Dictionary<string, string>();
            foreach (var a in p.Accounts) { var idx = store.Index(a.Id); lock (store.Lock) foreach (var f in idx.Folders) roles[a.Id + "|" + f.Name] = f.Role; }
            var items = store.All().Where(i => { string r; roles.TryGetValue(i.Account + "|" + i.Folder, out r); return r != "trash" && r != "junk" && r != "drafts"; });
            return MailStore.Search(items, s.Query, p);
        }
        public static int Unread(Profile p, MailStore store, SavedSearch s) { return Run(p, store, s).Count(i => !i.Seen); }
    }

    public static class QuickSteps
    {
        public static readonly string[][] Kinds = {
            new[] { "move", "Move to folder" }, new[] { "label", "Add a label" }, new[] { "read", "Mark as read" }, new[] { "unread", "Mark as unread" }, new[] { "star", "Star" },
            new[] { "pin", "Pin to the top" }, new[] { "archive", "Archive" }, new[] { "delete", "Delete (to Trash)" }, new[] { "reply", "Reply with text" }, new[] { "forward", "Forward to" }, new[] { "task", "Make a task" } };
        public static string KindName(string k) { var x = Kinds.FirstOrDefault(y => y[0] == k); return x == null ? k : x[1]; }
        public static void Seed(Profile p)
        {
            lock (p)
            {
                if (p.QuickStepsSeeded) return; p.QuickStepsSeeded = true;
                p.QuickSteps.Add(new QuickStep { Id = "qs-reply-archive", Name = "Reply and archive", Actions = { new QuickAction { Kind = "reply" }, new QuickAction { Kind = "archive" } } });
                p.QuickSteps.Add(new QuickStep { Id = "qs-receipts", Name = "Move to Receipts and mark read", Actions = { new QuickAction { Kind = "read" }, new QuickAction { Kind = "move", Arg = "Receipts" } } });
                p.QuickSteps.Add(new QuickStep { Id = "qs-manager", Name = "To my manager...", Actions = { new QuickAction { Kind = "forward", Arg = "" } } });
            }
        }
        public static List<QuickStep> Usable(Profile p) { lock (p) return p.QuickSteps.Where(q => q.Usable).ToList(); }
        public static string Describe(QuickStep q)
        {
            if (q.Actions.Count == 0) return "Does nothing yet";
            return string.Join(", then ", q.Actions.Select(a => KindName(a.Kind) + (string.IsNullOrWhiteSpace(a.Arg) ? (a.Kind == "forward" || a.Kind == "move" || a.Kind == "label" ? " (not set yet)" : "") : a.Kind == "reply" ? " \"" + Short(a.Arg) + "\"" : " " + a.Arg)));
        }
        static string Short(string s) { s = (s ?? "").Replace("\n", " "); return s.Length > 30 ? s.Substring(0, 30) + "..." : s; }
        public static Action<ComposeState> ComposeHook;   // tests: the reply / forward a Quick Step would open

        // run it on a message (and its conversation for read / archive / delete); moves and deletes go last
        public static string Run(Controller c, QuickStep q, MailItem m, List<MailItem> conv, BodyView body = null)
        {
            if (!q.Usable) return q.NeedsSetup ? "\"" + q.Name + "\" isn't set up yet - Settings > Quick Steps." : "\"" + q.Name + "\" is off.";
            conv = conv ?? new List<MailItem> { m }; string err = null;
            var acts = q.Actions.Where(a => a.Kind != "move" && a.Kind != "archive" && a.Kind != "delete").Concat(q.Actions.Where(a => a.Kind == "move" || a.Kind == "archive" || a.Kind == "delete")).ToList();
            bool gone = false;
            foreach (var a in acts)
            {
                if (gone) break;
                switch (a.Kind)
                {
                    case "read": foreach (var i in conv) if (!i.Seen) c.E.SetSeen(i, true); break;
                    case "unread": c.E.SetSeen(m, false); break;
                    case "star": if (!m.Flagged) c.E.SetStar(m, true); break;
                    case "pin": if (!c.E.IsPinned(conv)) c.E.TogglePin(conv); break;
                    case "label": c.E.AddLabel(m, a.Arg.Trim()); c.P.Save(); { var l = a.Arg.Trim(); c.E.Do(m.Account, cl => { var w = c.E.W(m.Account); if (w != null) w.Keywords(cl, m, new List<string> { l }); }); } break;
                    case "task": TaskUi.FromMail(c, m, a.Arg ?? "today", null); break;
                    case "reply": { var st = ComposeWindow.ReplyState(c, m, false, string.IsNullOrWhiteSpace(a.Arg) ? null : Templates.Fill(a.Arg, Templates.FirstName(m.FromName ?? m.FromAddr))); if (st != null) Open(c, st); break; }
                    case "forward": { var st = ComposeWindow.ForwardState(c, m, body); if (st != null) { st.To = a.Arg.Trim(); Open(c, st); } break; }
                    case "archive": foreach (var i in conv) err = c.E.Archive(i) ?? err; gone = true; break;
                    case "delete": foreach (var i in conv) err = c.E.Trash(i) ?? err; gone = true; break;
                    case "move": err = c.E.MoveTo(m, a.Arg.Trim()) ?? err; gone = true; break;
                }
            }
            c.Log("quick step: " + string.Join("+", q.Actions.Select(a => a.Kind)));
            return err;
        }
        static void Open(Controller c, ComposeState st) { if (ComposeHook != null) { ComposeHook(st); return; } if (MailSettings.Headless || c.SnapMode) return; new ComposeWindow(c, st).Show(); }

        // the "Quick Steps" submenu (reader's More menu, the list's right-click menu)
        public static MenuItem Menu(MainWindow w, MailItem m, List<MailItem> conv, Func<BodyView> body)
        {
            var mi = new MenuItem { Header = "Quick Steps" }; var c = w.c; List<QuickStep> all; lock (c.P) all = c.P.QuickSteps.ToList();
            int n = 0;
            foreach (var q in all)
            {
                var qq = q; bool ok = q.Usable; if (ok) n++;
                var it = new MenuItem { Header = q.Name + (q.NeedsSetup ? "  (set it up first)" : ""), IsEnabled = ok || q.NeedsSetup, InputGestureText = ok && n <= 9 ? "Ctrl+Shift+" + n : null, ToolTip = Describe(q) };
                it.Click += (s, e) => { if (qq.NeedsSetup) { QuickStepsUi.Edit(w, qq); return; } Do(w, qq, m, conv, body == null ? null : body()); };
                mi.Items.Add(it);
            }
            if (all.Count > 0) mi.Items.Add(new Separator());
            var man = new MenuItem { Header = "Manage Quick Steps..." }; man.Click += (s, e) => QuickStepsUi.Manage(w); mi.Items.Add(man);
            return mi;
        }
        public static void Do(MainWindow w, QuickStep q, MailItem m, List<MailItem> conv, BodyView body)
        {
            var err = Run(w.c, q, m, conv, body);
            if (err != null) w.Say(err); else { w.Say("Done: " + q.Name + "."); if (q.Actions.Any(a => a.Kind == "move" || a.Kind == "archive" || a.Kind == "delete")) w.Current = null; w.MailChanged(); }
        }
        // Ctrl+Shift+1..9
        public static bool Key(MainWindow w, KeyEventArgs e, MailItem m, List<MailItem> conv)
        {
            if (m == null || Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Shift)) return false;
            var k = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key; int n = k >= System.Windows.Input.Key.D1 && k <= System.Windows.Input.Key.D9 ? k - System.Windows.Input.Key.D1 : k >= System.Windows.Input.Key.NumPad1 && k <= System.Windows.Input.Key.NumPad9 ? k - System.Windows.Input.Key.NumPad1 : -1;
            if (n < 0) return false;
            var l = Usable(w.c.P); if (n >= l.Count) { w.Say("No Quick Step " + (n + 1) + " yet - Settings > Quick Steps."); return true; }
            Do(w, l[n], m, conv, w.Reader != null && w.Reader.Item != null && w.Reader.Item.Key == m.Key ? w.Reader.Body : null); return true;
        }
    }

    // ---------------- the dialogs: Settings > Quick Steps, and one Quick Step's editor
    public static class QuickStepsUi
    {
        public static FrameworkElement Items(MainWindow w)
        {
            var c = w.c; var sp = new StackPanel(); List<QuickStep> all; lock (c.P) all = c.P.QuickSteps.ToList();
            sp.Children.Add(Ui.Muted("Several actions in one click - in the reader's More menu, the list's right-click menu, and Ctrl+Shift+1..9 (in this order).", 12, 8));
            int n = 0;
            foreach (var q in all)
            {
                var qq = q; if (q.Usable) n++;
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                var b = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(b, Dock.Right);
                b.Children.Add(Ui.Ghost("Edit", () => { if (Edit(w, qq)) w.Show("settings"); }));
                b.Children.Add(Ui.Danger("Remove", () => { if (!Dialogs.Confirm(w, "Remove the Quick Step \"" + qq.Name + "\"?", "Only the Quick Step goes - no mail is touched.", "Remove", true)) return; lock (c.P) c.P.QuickSteps.Remove(qq); c.P.Save(); w.Show("settings"); }));
                row.Children.Add(b);
                var info = new StackPanel();
                var t = Ui.T(q.Name + (q.Usable && n <= 9 ? "   Ctrl+Shift+" + n : ""), 12.5, true, Ui.R(q.Usable ? "Text" : "Muted")); t.TextTrimming = TextTrimming.CharacterEllipsis; info.Children.Add(t);
                var d = Ui.Muted((q.Off ? "Off - " : q.NeedsSetup ? "Set it up first - " : "") + QuickSteps.Describe(q), 11.5); d.TextTrimming = TextTrimming.CharacterEllipsis; info.Children.Add(d);
                row.Children.Add(info); sp.Children.Add(row);
            }
            var add = Ui.Btn("New Quick Step", () => { var q = new QuickStep { Id = Guid.NewGuid().ToString("N").Substring(0, 8), Name = "New Quick Step" }; if (Edit(w, q, true)) w.Show("settings"); }); add.HorizontalAlignment = HorizontalAlignment.Left; add.Margin = new Thickness(0, 4, 0, 0);
            sp.Children.Add(add);
            return sp;
        }
        public static void Manage(MainWindow w) { w.Show("settings"); w.Say("Quick Steps are in Settings > Quick Steps."); }
        public static bool Edit(MainWindow w, QuickStep q, bool isNew = false) { bool saved = false; var win = EditWindow(w.c, q, isNew, ok => saved = ok, w); win.ShowDialog(); return saved; }
        public static Window EditWindow(Controller c, QuickStep q, bool isNew, Action<bool> done, Window owner = null)
        {
            var w = Dialogs.Make("Hallow Email", 560, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; w.Content = sp;
            sp.Children.Add(Ui.T(isNew ? "New Quick Step" : "Edit Quick Step", 16, true, null, 10));
            sp.Children.Add(Ui.Muted("Name", 11.5, 4)); var name = Ui.Field(q.Name); sp.Children.Add(name);
            var work = q.Actions.Select(a => new QuickAction { Kind = a.Kind, Arg = a.Arg }).ToList();
            var list = new StackPanel { Margin = new Thickness(0, 12, 0, 0) }; sp.Children.Add(list);
            Action draw = null;
            draw = () =>
            {
                list.Children.Clear(); list.Children.Add(Ui.Caps("Actions, in order")); list.Children.Add(new Border { Height = 6 });
                foreach (var a in work)
                {
                    var aa = a; var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                    var x = Ui.IconBtn("Remove", () => { work.Remove(aa); draw(); }, "Remove this action"); x.Padding = new Thickness(6); DockPanel.SetDock(x, Dock.Right); row.Children.Add(x);
                    var kind = new ComboBox { Style = Ui.S("Combo"), Width = 170, Margin = new Thickness(0, 0, 8, 0) };
                    foreach (var k in QuickSteps.Kinds) { var it = new ComboBoxItem { Content = k[1], Tag = k[0], Style = Ui.S("ComboItem") }; kind.Items.Add(it); if (k[0] == a.Kind) kind.SelectedItem = it; }
                    kind.SelectionChanged += (s, e) => { aa.Kind = (string)((ComboBoxItem)kind.SelectedItem).Tag; draw(); };
                    row.Children.Add(kind);
                    string hint = a.Kind == "move" ? "Folder name (made if it's missing)" : a.Kind == "label" ? "Label" : a.Kind == "reply" ? "Text to start the reply with (optional; {first} = their first name)" : a.Kind == "forward" ? "Address to forward to" : a.Kind == "task" ? "Due: today, tomorrow or week" : null;
                    if (hint != null) { var f = Ui.Field(a.Arg ?? (a.Kind == "task" ? "today" : "")); f.ToolTip = hint; f.TextChanged += (s, e) => aa.Arg = f.Text; System.Windows.Automation.AutomationProperties.SetName(f, hint); row.Children.Add(f); }
                    else row.Children.Add(new Border());
                    list.Children.Add(row);
                }
                var addRow = new WrapPanel();
                var add = Ui.Ghost("Add an action", null); add.Click += (s, e) =>
                {
                    var m = new ContextMenu { PlacementTarget = add };
                    foreach (var k in QuickSteps.Kinds) { var kk = k[0]; var mi = new MenuItem { Header = k[1] }; mi.Click += (o, ev) => { work.Add(new QuickAction { Kind = kk, Arg = kk == "task" ? "today" : null }); draw(); }; m.Items.Add(mi); }
                    m.IsOpen = true;
                };
                addRow.Children.Add(add); list.Children.Add(addRow);
            };
            draw();
            var off = Ui.Switch("On", !q.Off, v => { }); off.Margin = new Thickness(0, 10, 0, 0); sp.Children.Add(off);
            var msg = Ui.Muted("", 12); msg.Foreground = Ui.R("Red"); sp.Children.Add(msg);
            var row2 = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right }; bool ok = false;
            row2.Children.Add(Ui.Btn("Cancel", () => w.Close()));
            row2.Children.Add(Ui.Btn("Save", () =>
            {
                if (string.IsNullOrWhiteSpace(name.Text)) { msg.Text = "Give it a name."; return; }
                if (work.Count == 0) { msg.Text = "Add at least one action."; return; }
                var fw = work.FirstOrDefault(a => a.Kind == "forward" && !string.IsNullOrWhiteSpace(a.Arg) && !Contacts.Valid(a.Arg.Trim())); if (fw != null) { msg.Text = "\"" + fw.Arg + "\" isn't an email address."; return; }
                q.Name = name.Text.Trim(); q.Actions = work; q.Off = off.IsChecked != true;
                lock (c.P) if (!c.P.QuickSteps.Contains(q)) c.P.QuickSteps.Add(q);
                c.P.Save(); ok = true; w.Close();
            }, true));
            sp.Children.Add(row2);
            w.Closed += (s, e) => { if (done != null) done(ok); };
            return w;
        }
    }

    // ---------------- the folder list's "SAVED SEARCHES", their page, and moving to a folder by name
    public partial class MainWindow
    {
        public static SavedSearch SearchOf(Profile p, string page) { return page != null && page.StartsWith("search:") ? SavedSearches.Find(p, page.Substring(7)) : null; }
        void SavedSearchSide(StackPanel sp)
        {
            List<SavedSearch> l; lock (c.P) l = c.P.Searches.ToList(); if (l.Count == 0) return;
            var cap = new DockPanel { Margin = new Thickness(20, 16, 16, 4) }; cap.Children.Add(Ui.Caps("Saved searches", 11)); sp.Children.Add(cap);
            foreach (var s in l)
            {
                var ss = s; var b = NavBtn("search:" + s.Id, s.Name, "magnifying-glass", SavedSearches.Unread(c.P, c.Store, s));
                b.ToolTip = s.Query;
                var m = new ContextMenu();
                Action<string, Action> add = (t, a) => { var mi = new MenuItem { Header = t }; mi.Click += (o, e) => a(); m.Items.Add(mi); };
                add("Edit search...", () => EditSearch(ss));
                add("Rename...", () => { var n = Dialogs.Ask(this, "Rename saved search", null, ss.Name); if (string.IsNullOrWhiteSpace(n)) return; lock (c.P) ss.Name = n.Trim(); c.P.Save(); BuildPage(); });
                add("Delete", () => { if (!Dialogs.Confirm(this, "Delete the saved search \"" + ss.Name + "\"?", "Only the search goes - the mail it found stays where it is.", "Delete", true)) return; lock (c.P) c.P.Searches.Remove(ss); c.P.Save(); if (Page == "search:" + ss.Id) Show("inbox"); else BuildSide(); });
                b.ContextMenu = m; sp.Children.Add(b);
            }
        }
        public void EditSearch(SavedSearch s)
        {
            var q = Dialogs.Ask(this, "Edit saved search", "The search it runs - for example from:anna has:attachment, or subject:invoice is:unread.", s.Query); if (string.IsNullOrWhiteSpace(q)) return;
            lock (c.P) s.Query = q.Trim(); c.P.Save(); BuildPage();
        }
        public void SaveSearch()
        {
            if (string.IsNullOrWhiteSpace(Query)) return;
            var n = Dialogs.Ask(this, "Save this search", "It shows up under Saved searches in the folder list, with its unread count.", Query.Trim()); if (string.IsNullOrWhiteSpace(n)) return;
            var s = SavedSearches.Add(c.P, n, Query); Query = ""; Show("search:" + s.Id); Say("Saved \"" + s.Name + "\".");
        }
    }
    public partial class Engine
    {
        // a Quick Step's "move to": the folder by its full or short name; made on the server when it's missing (like Archive)
        public string MoveTo(MailItem m, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Which folder?";
            var idx = Store.Index(m.Account); FolderInfo f;
            lock (Store.Lock) f = idx.Folders.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)) ?? idx.Folders.FirstOrDefault(x => string.Equals(x.Short, name, StringComparison.OrdinalIgnoreCase));
            if (f != null) return Move(m, null, f.Name);
            var dest = new FolderInfo { Name = name };
            Store.Remove(m.Account, x => x.Key == m.Key); Fire();
            Do(m.Account, c => W(m.Account).MoveMsg(c, m, dest)); return null;
        }
    }
}
