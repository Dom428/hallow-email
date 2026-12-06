// Hallow Email 1.8 - colour categories, like Outlook's: a named list with a colour and an optional shortcut (Ctrl+F2..F12), shown as
// coloured pills in the mail list, the reader and the calendar. A category on a message is the same thing as a label (Profile.Labels),
// so labels you already had become categories with a colour - nothing is lost. On the server: Microsoft 365 gets message categories
// (and, when "Sync the category list" is on, the master list through MailboxSettings.ReadWrite); Gmail gets a label of the same name;
// other IMAP servers get a keyword (spaces become _) where they keep keywords.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MailKit;
using MailKit.Net.Imap;

namespace HallowEmail
{
    [DataContract]
    public class CategoryDef
    {
        [DataMember] public string Name; [DataMember] public string Color;   // "#RRGGBB"
        [DataMember] public string Shortcut;   // "F2" .. "F12" (pressed with Ctrl), or null
    }

    public static class CategoryList
    {
        // Outlook's colours (and their Microsoft Graph preset names)
        public static readonly string[][] Colors = {
            new[] { "Red", "#E5484D", "preset0" }, new[] { "Orange", "#E8743B", "preset1" }, new[] { "Brown", "#B07A4F", "preset2" }, new[] { "Yellow", "#D9A21B", "preset3" },
            new[] { "Green", "#3DBE8B", "preset4" }, new[] { "Teal", "#2BB3C0", "preset5" }, new[] { "Blue", "#4F8EF7", "preset7" }, new[] { "Purple", "#B36BEA", "preset8" },
            new[] { "Cranberry", "#C23B6A", "preset9" }, new[] { "Grey", "#8E8E99", "preset12" } };
        public static readonly string[] Shortcuts = { "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12" };
        public static readonly FeatureAuth Auth = new FeatureAuth("cgt", "the category list", "Settings > Categories > Sync the category list")
        {
            Microsoft = FeatureAuth.M("categories-microsoft", "https://graph.microsoft.com/MailboxSettings.ReadWrite", "In the Microsoft Entra app registration you made for mail: API permissions > Add a permission > Microsoft Graph > Delegated > MailboxSettings.ReadWrite.")
        };

        // labels you already had (on messages and in rules) become categories, once, each with its own colour
        public static void Migrate(Profile p)
        {
            if (p.CategoriesSeeded) return;
            var names = new List<string>();
            foreach (var l in p.Labels.Values) if (l != null) names.AddRange(l);
            foreach (var r in p.Rules) if (!string.IsNullOrWhiteSpace(r.Label)) names.Add(r.Label.Trim());
            foreach (var n in names.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase)) Ensure(p, n);
            p.CategoriesSeeded = true;
        }
        public static CategoryDef Find(Profile p, string name) { if (name == null) return null; lock (p) return p.Categories.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)); }
        public static CategoryDef Ensure(Profile p, string name)
        {
            name = (name ?? "").Trim(); if (name.Length == 0) return null;
            lock (p)
            {
                var d = p.Categories.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)); if (d != null) return d;
                d = new CategoryDef { Name = name, Color = Colors[p.Categories.Count % Colors.Length][1] }; p.Categories.Add(d); return d;
            }
        }
        public static string ColorOf(Profile p, string name) { var d = Find(p, name); return d != null && d.Color != null ? d.Color : null; }
        public static string ColorName(string hex) { var c = Colors.FirstOrDefault(x => string.Equals(x[1], hex, StringComparison.OrdinalIgnoreCase)); return c == null ? "Custom" : c[0]; }
        public static string Preset(string hex) { var c = Colors.FirstOrDefault(x => string.Equals(x[1], hex, StringComparison.OrdinalIgnoreCase)); return c == null ? "preset12" : c[2]; }
        public static string FromPreset(string preset) { var c = Colors.FirstOrDefault(x => x[2] == preset); return c == null ? Colors[9][1] : c[1]; }
        public static string ByShortcut(Profile p, string key) { lock (p) { var d = p.Categories.FirstOrDefault(c => c.Shortcut == key); return d == null ? null : d.Name; } }
        public static string Keyword(string name) { return Regex.Replace(name ?? "", @"[^A-Za-z0-9_-]", "_"); }

        // add / rename / delete in the list. Rename renames it on every message on this PC; delete only takes it off the list
        public static string Add(Profile p, string name, string color, string shortcut)
        {
            name = (name ?? "").Trim(); if (name.Length == 0) return "Give the category a name.";
            if (name.Length > 40) return "Keep the name under 40 letters.";
            lock (p)
            {
                if (p.Categories.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))) return "There's already a category called " + name + ".";
                if (shortcut != null) foreach (var o in p.Categories.Where(c => c.Shortcut == shortcut)) o.Shortcut = null;
                p.Categories.Add(new CategoryDef { Name = name, Color = color ?? Colors[p.Categories.Count % Colors.Length][1], Shortcut = shortcut });
            }
            return null;
        }
        public static string Rename(Profile p, CategoryDef d, string name)
        {
            name = (name ?? "").Trim(); if (name.Length == 0) return "Give the category a name.";
            lock (p)
            {
                if (p.Categories.Any(c => c != d && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))) return "There's already a category called " + name + ".";
                var old = d.Name; d.Name = name;
                foreach (var l in p.Labels.Values) for (int i = 0; i < l.Count; i++) if (string.Equals(l[i], old, StringComparison.OrdinalIgnoreCase)) l[i] = name;
                foreach (var r in p.Rules) if (string.Equals(r.Label, old, StringComparison.OrdinalIgnoreCase)) r.Label = name;
            }
            return null;
        }
        public static void SetShortcut(Profile p, CategoryDef d, string key) { lock (p) { if (key != null) foreach (var o in p.Categories.Where(c => c != d && c.Shortcut == key)) o.Shortcut = null; d.Shortcut = key; } }
        public static int Uses(Profile p, string name) { lock (p) return p.Labels.Values.Count(l => l.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase))); }
        public static void Remove(Profile p, CategoryDef d) { lock (p) p.Categories.Remove(d); }
        public static void Restore(Profile p, CategoryDef d, int at) { lock (p) { if (!p.Categories.Contains(d)) p.Categories.Insert(Math.Max(0, Math.Min(at, p.Categories.Count)), d); } }

        // ---- on a message: this PC at once, then the server
        public static bool Has(Engine e, MailItem m, string name) { return e.LabelsOf(m).Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)); }
        public static void Set(Controller c, MailItem m, string name, bool on)
        {
            var e = c.E; Ensure(c.P, name);
            lock (c.P)
            {
                List<string> l; if (!c.P.Labels.TryGetValue(m.Key, out l)) c.P.Labels[m.Key] = l = new List<string>();
                l.RemoveAll(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)); if (on) l.Add(name);
                if (l.Count == 0) c.P.Labels.Remove(m.Key);
            }
            c.P.Save(); e.Fire();
            if (m.Account == LocalFolders.Id) return;   // mail on this PC: nothing on a server
            var all = e.LabelsOf(m); var acc = c.P.Find(m.Account);
            e.Do(m.Account, cl => { try { ToServer(e, acc, m, name, on, all, cl); } catch (Exception ex) { e.Note("category: " + ex.Message); } });
        }
        public static Action<Account, MailItem, string, bool, List<string>> ServerOverride;   // tests: see what goes to the server
        public static void ToServer(Engine e, Account acc, MailItem m, string name, bool on, List<string> all, ImapClient cl)
        {
            if (ServerOverride != null) { ServerOverride(acc, m, name, on, all); return; }
            var w = e.W(m.Account) as GraphWorker;
            if (w != null) { if (SharedBoxes.IsSharedName(m.Folder)) { SharedGraph.Patch(w, m, new Dictionary<string, object> { { "categories", all.ToArray() } }); return; } w.G.Patch(m.RemoteId, new Dictionary<string, object> { { "categories", all.ToArray() } }); return; }   // Microsoft 365: the whole set
            if (cl == null) return;
            var f = cl.GetFolder(m.Folder); if (!f.IsOpen || f.Access != FolderAccess.ReadWrite) f.Open(FolderAccess.ReadWrite);
            var u = new UniqueId(m.UidValidity, m.Uid);
            if (m.GmId != 0) { var l = new List<string> { name }; if (on) f.Store(u, new StoreLabelsRequest(StoreAction.Add, l) { Silent = true }); else f.Store(u, new StoreLabelsRequest(StoreAction.Remove, l) { Silent = true }); return; }   // Gmail: a label
            if (!f.PermanentFlags.HasFlag(MessageFlags.UserDefined)) return;   // the server doesn't keep keywords: this PC only
            var kw = new HashSet<string> { Keyword(name) };
            if (on) f.AddFlags(u, MessageFlags.None, kw, true); else f.RemoveFlags(u, MessageFlags.None, kw, true);
        }

        // ---- Microsoft 365's master category list (only when the user turns it on - it needs MailboxSettings.ReadWrite)
        public static string GraphApi { get { return (GraphMail.ApiOverride ?? "https://graph.microsoft.com/v1.0").TrimEnd('/'); } }
        public static string SyncMaster(Profile p, Account a, Func<string> token = null)
        {
            try
            {
                var tk = token != null ? token() : Auth.Token(a);
                var r = CalHttp.Send("GET", GraphApi + "/me/outlook/masterCategories", "Bearer " + tk, null, null, "Accept", "application/json");
                if (!r.Ok) return CalHttp.Err(r, "Microsoft 365");
                var theirs = CalHttp.A(r.Json, "value").Select(x => new[] { CalHttp.S(x, "displayName"), CalHttp.S(x, "color") }).Where(x => !string.IsNullOrEmpty(x[0])).ToList();
                int added = 0, sent = 0;
                foreach (var t in theirs) if (Find(p, t[0]) == null) { lock (p) p.Categories.Add(new CategoryDef { Name = t[0], Color = FromPreset(t[1]) }); added++; }
                List<CategoryDef> mine; lock (p) mine = p.Categories.ToList();
                foreach (var d in mine.Where(d => !theirs.Any(t => string.Equals(t[0], d.Name, StringComparison.OrdinalIgnoreCase))))
                {
                    var pr = CalHttp.Send("POST", GraphApi + "/me/outlook/masterCategories", "Bearer " + tk, CalHttp.Json(new Dictionary<string, object> { { "displayName", d.Name }, { "color", Preset(d.Color) } }), "application/json");
                    if (!pr.Ok) return CalHttp.Err(pr, "Microsoft 365"); sent++;
                }
                p.Save(); return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        // ---- looks
        public static Color Parse(string hex) { try { return (Color)ColorConverter.ConvertFromString(hex); } catch { return Color.FromRgb(0x8E, 0x8E, 0x99); } }
        public static Border Pill(Profile p, string name, bool small)
        {
            var hex = ColorOf(p, name);
            if (hex == null) { var b0 = small ? new Border { Background = Ui.R("LilacBg"), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(0, 0, 5, 0), Child = new TextBlock { Text = name, FontSize = 10.5, Foreground = Ui.R("Lilac"), FontWeight = FontWeights.SemiBold } } : Ui.Pill(name, "Lilac", "LilacBg"); return b0; }
            var c = Parse(hex);
            var dot = new System.Windows.Shapes.Ellipse { Width = small ? 7 : 8, Height = small ? 7 : 8, Fill = new SolidColorBrush(c), Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
            var t = new TextBlock { Text = name, FontSize = small ? 10.5 : 11, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Text"), VerticalAlignment = VerticalAlignment.Center };
            var sp = new StackPanel { Orientation = Orientation.Horizontal }; sp.Children.Add(dot); sp.Children.Add(t);
            return new Border { Background = new SolidColorBrush(Color.FromArgb(0x38, c.R, c.G, c.B)), CornerRadius = new CornerRadius(small ? 5 : 6), Padding = small ? new Thickness(6, 1, 7, 2) : new Thickness(8, 2, 9, 3), Margin = new Thickness(0, 0, small ? 5 : 6, 0), VerticalAlignment = VerticalAlignment.Center, Child = sp, ToolTip = "Category: " + name };
        }
        public static Brush Fill(string hex, byte alpha) { var c = Parse(hex); return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B)); }

        // ---- the Categorize menu (reader's More menu, the list's right-click menu)
        public static MenuItem Menu(MainWindow w, List<MailItem> items, Action changed)
        {
            var mi = new MenuItem { Header = "Categorize" }; var c = w.c;
            List<CategoryDef> list; lock (c.P) list = c.P.Categories.ToList();
            foreach (var d in list)
            {
                var dd = d; bool on = items.All(m => Has(c.E, m, dd.Name));
                var row = new MenuItem { Header = dd.Name, IsCheckable = true, IsChecked = on, InputGestureText = dd.Shortcut == null ? null : "Ctrl+" + dd.Shortcut };
                row.Icon = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(Parse(dd.Color)) };
                row.Click += (s, e) => { foreach (var m in items) Set(c, m, dd.Name, !on); w.Say((on ? "Took off " : "Added ") + dd.Name + "."); if (changed != null) changed(); };
                mi.Items.Add(row);
            }
            if (list.Count > 0) mi.Items.Add(new Separator());
            var nw = new MenuItem { Header = "New category..." }; nw.Click += (s, e) =>
            {
                var n = Dialogs.Ask(w, "New category", "A name for it (it gets a colour you can change in Settings > Categories).", ""); if (string.IsNullOrWhiteSpace(n)) return;
                var err = Add(c.P, n, null, null); if (err != null && Find(c.P, n) == null) { w.Say(err); return; }
                foreach (var m in items) Set(c, m, n.Trim(), true); if (changed != null) changed();
            };
            mi.Items.Add(nw);
            var all = new MenuItem { Header = "Manage categories..." }; all.Click += (s, e) => { CategoriesWindow(c, w).ShowDialog(); if (changed != null) changed(); }; mi.Items.Add(all);
            return mi;
        }
        // the event editor's chips: click to add / take off a category (Outlook shows them on the event too)
        public static FrameworkElement EventPicker(Profile p, CalEvent ev, EventEditor.Form f, bool ro)
        {
            if (p == null) return null; List<CategoryDef> list; lock (p) list = p.Categories.ToList();
            f.Cats = (ev.Categories ?? new List<string>()).ToList();
            if (list.Count == 0 && f.Cats.Count == 0) return null;
            var wp = new WrapPanel();
            foreach (var n in f.Cats.Where(x => !list.Any(d => string.Equals(d.Name, x, StringComparison.OrdinalIgnoreCase))).ToList()) list.Add(new CategoryDef { Name = n, Color = "#8E8E99" });
            foreach (var d in list)
            {
                var dd = d; var t = new System.Windows.Controls.Primitives.ToggleButton { Style = Ui.S("Chip"), Margin = new Thickness(0, 0, 6, 6), IsEnabled = !ro, IsChecked = f.Cats.Any(x => string.Equals(x, dd.Name, StringComparison.OrdinalIgnoreCase)) };
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(Parse(dd.Color)), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(new TextBlock { Text = dd.Name, VerticalAlignment = VerticalAlignment.Center }); t.Content = sp;
                System.Windows.Automation.AutomationProperties.SetName(t, "Category " + dd.Name);
                t.Click += (s, e) => { f.Cats.RemoveAll(x => string.Equals(x, dd.Name, StringComparison.OrdinalIgnoreCase)); if (t.IsChecked == true) f.Cats.Add(dd.Name); };
                wp.Children.Add(t);
            }
            return wp;
        }
        // Ctrl+F2..F12 on the open / selected message
        public static bool Key(MainWindow w, KeyEventArgs e, MailItem it)
        {
            if (it == null || Keyboard.Modifiers != ModifierKeys.Control) return false;
            var k = e.Key.ToString(); if (!Shortcuts.Contains(k)) return false;
            var name = ByShortcut(w.c.P, k); if (name == null) return false;
            var on = !Has(w.c.E, it, name); Set(w.c, it, name, on); w.Say((on ? "Added " : "Took off ") + name + "."); w.MailChanged();
            return true;
        }

        // ---- Settings > Categories...: the list, colours and shortcuts
        public static Window CategoriesWindow(Controller c, Window owner)
        {
            var win = Dialogs.Make("Categories - Hallow Email", 560, owner); win.ResizeMode = ResizeMode.CanResize;
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            win.Content = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 760 };
            Action build = null;
            build = () =>
            {
                sp.Children.Clear();
                sp.Children.Add(Ui.T("Categories", 16, true, null, 4));
                sp.Children.Add(Ui.Muted("A colour and a name for mail and events, like Outlook's categories. They show as coloured pills in the list, the reader and the calendar. Microsoft 365 keeps them on the message; Gmail gets a label; other servers a keyword where they can.", 12, 12));
                List<CategoryDef> list; lock (c.P) list = c.P.Categories.ToList();
                if (list.Count == 0) sp.Children.Add(Ui.Muted("No categories yet.", 12.5, 8));
                foreach (var d in list)
                {
                    var dd = d; var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };   // narrow: the controls go under the name
                    var right = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
                    var color = new ComboBox { Style = Ui.S("Combo"), Width = 112, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Colour" };
                    foreach (var col in Colors) { var cc = col; var ci = new ComboBoxItem { Style = Ui.S("ComboItem"), Tag = cc[1], Content = cc[0] /* plain text: the pill beside it shows the colour */ }; color.Items.Add(ci); if (string.Equals(cc[1], dd.Color, StringComparison.OrdinalIgnoreCase)) color.SelectedItem = ci; }
                    if (color.SelectedItem == null) color.SelectedIndex = Colors.Length - 1;
                    color.SelectionChanged += (s, e) => { var ci = color.SelectedItem as ComboBoxItem; if (ci == null) return; dd.Color = (string)ci.Tag; c.P.Save(); build(); };
                    var key = new ComboBox { Style = Ui.S("Combo"), Width = 96, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Shortcut (with Ctrl)" };
                    key.Items.Add(new ComboBoxItem { Content = "No key", Tag = null, Style = Ui.S("ComboItem") });
                    foreach (var k in Shortcuts) { var ki = new ComboBoxItem { Content = "Ctrl+" + k, Tag = k, Style = Ui.S("ComboItem") }; key.Items.Add(ki); if (dd.Shortcut == k) key.SelectedItem = ki; }
                    if (key.SelectedItem == null) key.SelectedIndex = 0;
                    key.SelectionChanged += (s, e) => { var ki = key.SelectedItem as ComboBoxItem; if (ki == null) return; SetShortcut(c.P, dd, (string)ki.Tag); c.P.Save(); build(); };
                    right.Children.Add(color); right.Children.Add(key);
                    right.Children.Add(Ui.Ghost("Rename", () => { var n = Dialogs.Ask(win, "Rename " + dd.Name, "The new name (messages on this PC with it are renamed too).", dd.Name); if (n == null) return; var err = Rename(c.P, dd, n); if (err != null) Dialogs.Info(win, "Can't rename it", err); c.P.Save(); build(); }, "Rename this category"));
                    right.Children.Add(Ui.IconBtn("Delete", () =>
                    {
                        var n = Uses(c.P, dd.Name);
                        if (!Dialogs.Confirm(win, "Delete the category \"" + dd.Name + "\"?", "It comes off the list." + (n > 0 ? " " + n + " message" + (n == 1 ? "" : "s") + " keep it as a plain label - add the category again to get its colour back." : ""), "Delete", true)) return;
                        int at; lock (c.P) at = c.P.Categories.IndexOf(dd); Remove(c.P, dd); c.P.Save(); build();
                        var mw = owner as MainWindow; if (mw != null) mw.Undoable("Deleted the category " + dd.Name + ".", () => { Restore(c.P, dd, at); c.P.Save(); build(); });
                    }, "Delete this category"));
                    var pill = Pill(c.P, dd.Name, false); pill.HorizontalAlignment = HorizontalAlignment.Left; pill.VerticalAlignment = VerticalAlignment.Center;
                    row.Children.Add(new Border { Width = 150, Child = pill, VerticalAlignment = VerticalAlignment.Center }); row.Children.Add(right);
                    sp.Children.Add(row);
                }
                // add
                var addRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
                var nb = Ui.Field(""); nb.ToolTip = "A new category's name";
                var addBtn = Ui.Btn("Add", () => { var err = Add(c.P, nb.Text, null, null); if (err != null) { Dialogs.Info(win, "Can't add it", err); return; } c.P.Save(); build(); }); addBtn.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(addBtn, Dock.Right); addRow.Children.Add(addBtn); addRow.Children.Add(nb); sp.Children.Add(addRow);
                // Microsoft 365's list
                var graph = c.P.Accounts.Where(a => GraphMail.Is(a) || a.Auth == OAuth.Microsoft.Id).ToList();
                if (graph.Count > 0)
                {
                    sp.Children.Add(new Border { Height = 1, Background = Ui.R("LineDim"), Margin = new Thickness(0, 16, 0, 12) });
                    sp.Children.Add(Ui.T("Microsoft 365 category list", 13, true, null, 4));
                    foreach (var a in graph)
                    {
                        var aa = a; var granted = Auth.Granted(aa);
                        var r = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                        var b = Ui.Ghost(granted ? "Sync now" : "Sync the category list...", () =>
                        {
                            if (!Auth.Granted(aa)) { FeatureWindow.Make(win, c, aa, Spec).ShowDialog(); if (!Auth.Granted(aa)) { build(); return; } }
                            var err = SyncMaster(c.P, aa); Dialogs.Info(win, err == null ? "Categories synced" : "Couldn't sync", err ?? "Your categories and " + aa.Display + "'s list now match."); build();
                        }, "Adds Outlook's categories here and yours there. Asks for MailboxSettings.ReadWrite the first time.");
                        DockPanel.SetDock(b, Dock.Right); r.Children.Add(b);
                        var t = Ui.Muted(aa.Display + (granted ? " - allowed" : " - off (message categories still sync without it)"), 12); t.VerticalAlignment = VerticalAlignment.Center; t.TextWrapping = TextWrapping.Wrap; r.Children.Add(t);
                        sp.Children.Add(r);
                    }
                }
                var close = Ui.Btn("Done", () => win.Close(), true); close.HorizontalAlignment = HorizontalAlignment.Right; close.Margin = new Thickness(0, 16, 0, 0); sp.Children.Add(close);
            };
            build();
            return win;
        }
        public static readonly FeatureSpec Spec = new FeatureSpec { Name = "Category list", Button = "Sync the category list...", Thing = "your category list", MicrosoftPerm = "read and change your mailbox settings (the category list)", Auth = Auth,
            IsOn = a => Auth.Granted(a), SetOn = (a, on) => { }, TurnOff = (cc, a) => Auth.Forget(a), State = a => null };
    }
}
