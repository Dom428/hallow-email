// Hallow Email 1.9 - Sweep (like Outlook's): per sender, "Keep only the latest email", "Always move emails older than 10 days" (to the
// archive, Trash or a folder) and "Move all current and future emails". It asks first (with the count), runs at once, then at start
// and once a day; new mail from a "move all" sender is moved as it arrives, and a "keep only the latest" sender is swept after new
// mail comes. Only the inbox is swept. Every run is logged (Settings > Rules > Sweeps) and the last run can be undone for 24 hours -
// everything goes back where it was. Nothing is ever deleted for good (Trash is Trash).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace HallowEmail
{
    [DataContract]
    public class Sweep
    {
        [DataMember] public string Id, Sender, Name, Account;
        [DataMember] public string Kind;     // latest | older | all
        [DataMember] public string Action;   // archive | trash | move
        [DataMember] public string Folder;   // for move
        [DataMember] public int Days;
        [DataMember] public bool On;
        [DataMember] public string Created;
    }
    [DataContract] public class SweepMove { [DataMember] public string Account, From, To, MessageId; [DataMember] public uint OldUid, NewUid; }
    [DataContract]
    public class SweepRun
    {
        [DataMember] public string Id, When, Why, Error; [DataMember] public bool Undone;
        [DataMember] public List<SweepMove> Moves = new List<SweepMove>();
        [DataMember] public List<string> Lines = new List<string>();
        public int Count { get { return Moves == null ? 0 : Moves.Count; } }
    }

    public partial class Engine
    {
        public static readonly TimeSpan SweepUndoFor = TimeSpan.FromHours(24);
        public static string SweepText(Sweep s)
        {
            var where = s.Action == "trash" ? "Trash" : s.Action == "move" ? "\"" + new FolderInfo { Name = s.Folder ?? "" }.Short + "\"" : "the archive";
            if (s.Kind == "latest") return "Keep only the latest email from " + s.Sender + " (the rest to " + where + ")";
            if (s.Kind == "older") return "Move email from " + s.Sender + " older than " + s.Days + " day" + (s.Days == 1 ? "" : "s") + " to " + where;
            return "Move all email from " + s.Sender + " to " + where + ", now and in future";
        }
        // what a sweep would move from the inbox now
        public List<MailItem> SweepTargets(Sweep s, DateTime now)
        {
            var roles = Roles(); var a = (s.Sender ?? "").Trim();
            var mine = Store.All().Where(i => string.Equals(i.FromAddr, a, StringComparison.OrdinalIgnoreCase) && (s.Account == null || i.Account == s.Account))
                .Where(i => { string r; roles.TryGetValue(i.Account + "|" + i.Folder, out r); return r == "inbox"; }).Where(i => !IsSnoozed(i)).OrderByDescending(i => i.When).ToList();
            if (s.Kind == "latest") return mine.Skip(1).ToList();
            if (s.Kind == "older") return mine.Where(i => i.When < now.AddDays(-Math.Max(1, s.Days))).ToList();
            return mine;
        }
        FolderInfo SweepDest(string acc, Sweep s)
        {
            if (s.Action == "move")
            {
                var idx = Store.Index(acc); lock (Store.Lock) return idx.Folders.FirstOrDefault(f => f.Name == s.Folder);
            }
            return Dest(acc, s.Action == "trash" ? "trash" : "archive");
        }
        // runs the sweeps given (on this thread); the run is logged in the profile
        public SweepRun RunSweeps(List<Sweep> list, string why, DateTime now)
        {
            var run = new SweepRun { Id = Guid.NewGuid().ToString("N").Substring(0, 10), When = now.ToString("s"), Why = why };
            foreach (var s in list.Where(x => x.On))
            {
                var items = SweepTargets(s, now); int moved = 0;
                foreach (var g in items.GroupBy(i => i.Account + "\n" + i.Folder + "\n" + i.UidValidity))
                {
                    var first = g.First(); var dest = SweepDest(first.Account, s);
                    if (dest == null) { run.Error = s.Action == "move" ? "The folder \"" + s.Folder + "\" isn't there any more." : s.Action == "trash" ? "This account has no Trash folder." : "No archive folder."; break; }
                    if (dest.Name == first.Folder) continue;
                    var w = W(first.Account); if (w == null) { run.Error = "The account isn't connected right now."; break; }
                    foreach (var batch in g.Select((x, n) => new { x, n }).GroupBy(x => x.n / 25).Select(b => b.Select(x => x.x).ToList()))
                    {
                        string err; var bb = batch;
                        var map = w.Run(c => w.MoveBatch(c, first.Folder, first.UidValidity, bb.Select(i => i.Uid).ToList(), dest), 120000, out err) as Dictionary<uint, uint>;
                        if (map == null) { run.Error = err ?? "The server didn't move them."; break; }
                        foreach (var i in bb)
                        {
                            uint nu; map.TryGetValue(i.Uid, out nu);
                            run.Moves.Add(new SweepMove { Account = i.Account, From = i.Folder, To = dest.Name, MessageId = i.MessageId, OldUid = i.Uid, NewUid = nu });
                            var key = i.Key; Store.Remove(i.Account, x => x.Key == key); Store.DropBody(i); moved++;
                        }
                    }
                    if (run.Error != null) break;
                }
                if (moved > 0) run.Lines.Add(moved + " - " + SweepText(s));
            }
            lock (P) { if (run.Count > 0 || run.Error != null) { P.SweepRuns.Insert(0, run); while (P.SweepRuns.Count > 20) P.SweepRuns.RemoveAt(P.SweepRuns.Count - 1); } P.SweepsRan = now.ToString("yyyy-MM-dd"); }
            P.Save();
            Note("sweep (" + why + "): moved " + run.Count + (run.Error != null ? " (error)" : ""));
            foreach (var a in run.Moves.Select(m => m.Account).Distinct()) { var w = W(a); if (w != null) w.Kick(true); }
            Fire(); return run;
        }
        public SweepRun LastSweepRun() { lock (P) return P.SweepRuns.FirstOrDefault(); }
        public bool CanUndoSweep(SweepRun r, DateTime now) { DateTime t; return r != null && !r.Undone && r.Count > 0 && DateTime.TryParse(r.When, out t) && now - t < SweepUndoFor; }
        public string UndoSweep(SweepRun r)
        {
            if (r == null || r.Undone) return null;
            var u = new CleanupUndo(); foreach (var m in r.Moves) u.Moves.Add(new CleanupMove { Account = m.Account, From = m.From, To = m.To, MessageId = m.MessageId, OldUid = m.OldUid, NewUid = m.NewUid });
            var err = UndoCleanup(u, null);
            if (err == null) { r.Undone = true; P.Save(); Note("sweep undone: " + r.Count + " moved back"); }
            return err;
        }
        // new mail: a "move all" sender's mail moves on arrival; a "keep only the latest" one is swept soon after
        public readonly HashSet<string> SweepSoon = new HashSet<string>();
        void SweepArrival(MailItem m, Plan plan)
        {
            var a = (m.FromAddr ?? "").Trim(); if (a.Length == 0) return;
            List<Sweep> mine; lock (P) mine = P.Sweeps.Where(s => s.On && string.Equals(s.Sender, a, StringComparison.OrdinalIgnoreCase) && (s.Account == null || s.Account == m.Account)).ToList();
            foreach (var s in mine)
            {
                if (s.Kind == "all")
                {
                    if (s.Action == "trash") plan.Trash = true; else if (s.Action == "move" && !string.IsNullOrEmpty(s.Folder)) plan.MoveTo = s.Folder; else plan.Archive = true;
                    m.Screened = false; Note("sweep: new mail moved on arrival");
                }
                else if (s.Kind == "latest") lock (SweepSoon) SweepSoon.Add(s.Id);
            }
        }
        // 1.9: the hooks in Classify for new inbox mail (Sweep, Ignore)
        void Hooks190(MailItem m, Plan plan)
        {
            if (IgnoredReply(m)) { plan.Trash = true; plan.MarkRead = true; m.Seen = true; Note("a reply in an ignored conversation went to Trash"); return; }
            SweepArrival(m, plan);
        }
    }

    // the app's side: at start (after a minute), once a day, and soon after new mail from a "keep only the latest" sender
    public static class SweepHost
    {
        static int ticks; static bool running; public static int StartDelay = 60;
        public static void Tick(Controller c)
        {
            ticks++; if (running || c.SnapMode || c.E.Offline || SafeStart.On) return;   // 2.0: no sweeps in Safe mode
            List<Sweep> due = null; var now = DateTime.Now;
            lock (c.P)
            {
                if (c.P.Sweeps.Count(s => s.On) == 0) return;
                if (ticks >= StartDelay && c.P.SweepsRan != now.ToString("yyyy-MM-dd")) due = c.P.Sweeps.Where(s => s.On).ToList();
                else if (ticks >= 10 && ticks % 10 == 0) { List<string> soon; lock (c.E.SweepSoon) { soon = c.E.SweepSoon.ToList(); c.E.SweepSoon.Clear(); } if (soon.Count > 0) due = c.P.Sweeps.Where(s => s.On && soon.Contains(s.Id)).ToList(); }
            }
            if (due == null || due.Count == 0) return;
            Run(c, due, ticks >= StartDelay && due.Count > 1 ? "daily" : "new mail", null);
        }
        public static void Run(Controller c, List<Sweep> list, string why, Action<SweepRun> done)
        {
            if (running) return; running = true; var d = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            new Thread(() =>
            {
                SweepRun r = null; try { r = c.E.RunSweeps(list, why, DateTime.Now); } catch (Exception e) { c.Log("sweep failed: " + e.Message); }
                d.BeginInvoke(new Action(() => { running = false; if (r != null && r.Count > 0) c.Say("Sweep moved " + r.Count + " email" + (r.Count == 1 ? "" : "s") + ". Undo it from Settings > Rules > Sweeps (for 24 hours)."); if (done != null) done(r); }));
            }) { IsBackground = true, Name = "sweep" }.Start();
        }
    }

    // ---------------- the dialog (reader More menu, list right-click, contact card)
    public class SweepDialog
    {
        public readonly Window Win; readonly MainWindow w; readonly string addr, name, account;
        public string Kind = "latest", Action = "archive", Folder; public int Days = 10;
        readonly StackPanel body = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        TextBlock count;
        public SweepDialog(MainWindow w, string addr, string name, string account)
        {
            this.w = w; this.addr = (addr ?? "").Trim(); this.name = string.IsNullOrWhiteSpace(name) ? this.addr : name.Trim(); this.account = account;
            Win = Dialogs.Make("Hallow Email", 500, w); Win.Content = body; Build();
        }
        public static void Open(MainWindow w, MailItem m) { if (m == null || string.IsNullOrWhiteSpace(m.FromAddr)) return; new SweepDialog(w, m.FromAddr, m.FromName, m.Account).Win.ShowDialog(); }
        public Sweep Make() { return new Sweep { Id = Guid.NewGuid().ToString("N").Substring(0, 10), Sender = addr, Name = name, Account = account, Kind = Kind, Action = Action, Folder = Action == "move" ? Folder : null, Days = Days, On = true, Created = DateTime.Now.ToString("s") }; }
        public void Build()
        {
            body.Children.Clear();
            body.Children.Add(Ui.T("Sweep mail from " + name, 15, true, null, 2));
            body.Children.Add(Ui.Muted(addr + " - in your inbox. It runs now, then every day.", 12, 12));
            Action<string, string> opt = (id, text) =>
            {
                var t = new SwitchToggle { Style = Ui.S("Chip"), IsChecked = Kind == id, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6), Content = text };
                t.Click += (s, e) => { Kind = id; Build(); }; body.Children.Add(t);
            };
            opt("latest", "Keep only the latest email");
            var older = new WrapPanel();
            var ot = new SwitchToggle { Style = Ui.S("Chip"), IsChecked = Kind == "older", Content = "Always move emails older than", Margin = new Thickness(0, 0, 8, 6) }; ot.Click += (s, e) => { Kind = "older"; Build(); }; older.Children.Add(ot);
            var dn = Ui.Field(Days.ToString(), 56); dn.Margin = new Thickness(0, 0, 8, 6); dn.VerticalAlignment = VerticalAlignment.Center; System.Windows.Automation.AutomationProperties.SetName(dn, "Days");
            dn.TextChanged += (s, e) => { int k; if (int.TryParse(dn.Text.Trim(), out k) && k >= 1 && k <= 3650) { Days = k; Kind = "older"; ot.IsChecked = true; Count(); } };
            older.Children.Add(dn); var dl = Ui.Muted("days", 12.5); dl.VerticalAlignment = VerticalAlignment.Center; dl.Margin = new Thickness(0, 0, 0, 6); older.Children.Add(dl);
            body.Children.Add(older);
            opt("all", "Move all current and future emails");
            var cap = Ui.Caps("Move them to"); cap.Margin = new Thickness(0, 8, 0, 6); body.Children.Add(cap);
            var dest = new WrapPanel();
            foreach (var o in new[] { new[] { "archive", "Archive" }, new[] { "trash", "Trash" }, new[] { "move", "A folder" } })
            { var id = o[0]; var t = new SwitchToggle { Style = Ui.S("Chip"), Content = o[1], IsChecked = Action == id, Margin = new Thickness(0, 0, 6, 6) }; t.Click += (s, e) => { Action = id; Build(); }; dest.Children.Add(t); }
            body.Children.Add(dest);
            if (Action == "move")
            {
                var cb = new ComboBox { Style = Ui.S("Combo"), Margin = new Thickness(0, 0, 0, 6), MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left };
                System.Windows.Automation.AutomationProperties.SetName(cb, "Folder");
                var idx = w.c.Store.Index(account); List<FolderInfo> fs; lock (w.c.Store.Lock) fs = idx.Folders.Where(f => f.Role != "inbox" && f.Role != "drafts" && f.Role != "sent" && f.Role != "junk").OrderBy(f => f.Name).ToList();
                foreach (var f in fs) { var it = new ComboBoxItem { Content = f.Short, Tag = f.Name, Style = Ui.S("ComboItem") }; cb.Items.Add(it); if (f.Name == Folder) cb.SelectedItem = it; }
                if (cb.SelectedItem == null && cb.Items.Count > 0) { cb.SelectedIndex = 0; Folder = (string)((ComboBoxItem)cb.Items[0]).Tag; }
                cb.SelectionChanged += (s, e) => { if (cb.SelectedItem != null) Folder = (string)((ComboBoxItem)cb.SelectedItem).Tag; Count(); };
                body.Children.Add(cb);
            }
            count = Ui.Muted("", 12); count.Margin = new Thickness(0, 8, 0, 0); count.TextWrapping = TextWrapping.Wrap; body.Children.Add(count);
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            row.Children.Add(Ui.Btn("Cancel", () => Win.Close()));
            var go = Ui.Btn("Sweep...", Start, true); go.Margin = new Thickness(0); row.Children.Add(go);
            body.Children.Add(row);
            Count();
        }
        public List<MailItem> SnapItems;
        public int Targets() { return Snap.On && SnapItems != null ? (Kind == "latest" ? Math.Max(0, SnapItems.Count - 1) : SnapItems.Count) : w.c.E.SweepTargets(Make(), DateTime.Now).Count; }
        void Count()
        {
            if (count == null) return; int n = Targets();
            count.Text = (n == 0 ? "Nothing in the inbox to move now" : n + " email" + (n == 1 ? "" : "s") + " in the inbox would move now") + (Kind == "older" || Kind == "all" ? "; it keeps going with new mail." : "; later ones are swept as they come.") + " The last run can be undone for 24 hours.";
        }
        void Start()
        {
            if (Action == "move" && string.IsNullOrEmpty(Folder)) { w.Say("Pick a folder first."); return; }
            var s = Make(); int n = Targets();
            if (!Dialogs.Confirm(Win, "Sweep mail from " + name + "?", Engine.SweepText(s) + ".\n\n" + (n == 0 ? "Nothing moves now." : n + " email" + (n == 1 ? "" : "s") + " move now.") + " You can undo the run for 24 hours, and change or stop the sweep in Settings > Rules > Sweeps.", "Sweep", Action == "trash")) return;
            lock (w.c.P) { w.c.P.Sweeps.RemoveAll(x => string.Equals(x.Sender, s.Sender, StringComparison.OrdinalIgnoreCase) && x.Account == s.Account); w.c.P.Sweeps.Add(s); }
            w.c.P.Save(); Win.Close();
            if (n > 0 && !Snap.On) SweepHost.Run(w.c, new List<Sweep> { s }, "you asked", r => { w.Current = null; w.MailChanged(); });
            else w.Say("Sweep saved: " + Engine.SweepText(s) + ".");
        }
    }

    // Settings > Rules > Sweeps
    public static class SweepsUi
    {
        public static FrameworkElement Card(MainWindow w)
        {
            var c = w.c; var sp = new StackPanel(); List<Sweep> list; lock (c.P) list = c.P.Sweeps.ToList();
            sp.Children.Add(Ui.Caps("Sweeps")); sp.Children.Add(new Border { Height = 8 });
            if (list.Count == 0) sp.Children.Add(Ui.Muted("No sweeps yet. Open an email and pick More > Sweep... to tidy a sender's mail automatically.", 12, 6));
            foreach (var s in list)
            {
                var ss = s; var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(btns, Dock.Right);
                btns.Children.Add(Ui.Ghost("Edit", () => Edit(w, ss)));
                btns.Children.Add(Ui.Ghost("Remove", () => { if (!Dialogs.Confirm(w, "Stop this sweep?", Engine.SweepText(ss) + ".\n\nMail it already moved stays where it is.", "Stop", false)) return; lock (c.P) c.P.Sweeps.Remove(ss); c.P.Save(); w.Show("rules"); }));
                row.Children.Add(btns);
                var sw = new SwitchBox { IsChecked = s.On, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), ToolTip = "On / off" }; System.Windows.Automation.AutomationProperties.SetName(sw, "Sweep on");
                sw.Click += (o, e) => { ss.On = sw.IsChecked == true; c.P.Save(); }; DockPanel.SetDock(sw, Dock.Left); row.Children.Add(sw);
                var t = Ui.T(Engine.SweepText(s), 12.5, false, Ui.R(s.On ? "Text" : "Muted")); t.TextWrapping = TextWrapping.Wrap; t.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(t);
                sp.Children.Add(row);
            }
            var r = c.E.LastSweepRun(); var now = Snap.On ? SnapShots.Now : DateTime.Now;
            if (r != null)
            {
                DateTime when; DateTime.TryParse(r.When, out when);
                var box = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
                box.Children.Add(Ui.T("Last run: " + MainWindow.When(when) + " (" + r.Why + ") - " + (r.Undone ? "undone" : r.Count + " moved") + (r.Error != null ? " - " + r.Error : ""), 12, true));
                foreach (var l in r.Lines.Take(6)) { var lt = Ui.Muted(l, 11.5, 0); lt.TextWrapping = TextWrapping.Wrap; box.Children.Add(lt); }
                if (c.E.CanUndoSweep(r, now))
                {
                    var ub = Ui.Ghost("Undo last run", () =>
                    {
                        if (!Dialogs.Confirm(w, "Undo the last sweep?", r.Count + " email" + (r.Count == 1 ? "" : "s") + " go back where they were.", "Undo", false)) return;
                        w.Say("Moving them back...");
                        new Thread(() => { var err = c.E.UndoSweep(r); w.Dispatcher.BeginInvoke(new Action(() => { w.Say(err ?? "Undone - everything went back."); w.Show("rules"); })); }) { IsBackground = true }.Start();
                    });
                    ub.HorizontalAlignment = HorizontalAlignment.Left; ub.Margin = new Thickness(-10, 4, 0, 0); box.Children.Add(ub);
                }
                sp.Children.Add(box);
                var older = c.P.SweepRuns.Skip(1).Take(4).ToList();
                if (older.Count > 0) { var ol = Ui.Muted("Earlier: " + string.Join("; ", older.Select(x => { DateTime t2; DateTime.TryParse(x.When, out t2); return MainWindow.When(t2) + " " + (x.Undone ? "undone" : x.Count + " moved"); })), 11.5, 0); ol.TextWrapping = TextWrapping.Wrap; ol.Margin = new Thickness(0, 6, 0, 0); sp.Children.Add(ol); }
            }
            var run = new WrapPanel { Margin = new Thickness(-10, 6, 0, 0) };
            if (list.Any(s => s.On)) run.Children.Add(Ui.Ghost("Run sweeps now", () => { List<Sweep> on; lock (c.P) on = c.P.Sweeps.Where(s => s.On).ToList(); if (!Snap.On) SweepHost.Run(c, on, "you asked", x => w.Show("rules")); }));
            sp.Children.Add(run);
            sp.Children.Add(Ui.Muted("Sweeps run when Hallow Email starts and once a day, only in the inbox. Every run is listed here; the last one can be undone for 24 hours.", 11.5, 0));
            var card = Ui.Card(sp); card.Margin = new Thickness(0, 0, 0, 12); return card;
        }
        static void Edit(MainWindow w, Sweep s)
        {
            var d = new SweepDialog(w, s.Sender, s.Name, s.Account) { Kind = s.Kind, Action = s.Action, Folder = s.Folder, Days = s.Days <= 0 ? 10 : s.Days };
            d.Build(); d.Win.ShowDialog(); w.Show("rules");
        }
    }
}
