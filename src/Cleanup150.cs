// Hallow Email 1.5 - Clean up by sender: from the reader's More menu or a contact card, "Clean up mail from <sender>" shows how many
// messages are in each folder, then Archive all / Move all to Trash / Keep the newest N and archive the rest. It always asks first
// (with the count), moves the mail on the server in the background (batches of 25, with progress, stoppable) and offers Undo - moving
// everything back - for 10 minutes. Nothing is ever deleted for good. Optionally it makes a rule for future mail (the rules engine).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using MailKit.Net.Imap;

namespace HallowEmail
{
    public class CleanupMove { public string Account, From, To, MessageId; public uint OldUid, NewUid; }
    public class CleanupUndo
    {
        public readonly List<CleanupMove> Moves = new List<CleanupMove>();
        public string Sender, Where, Error; public DateTime Until; public bool Undone, Stopped;
        public int Count { get { return Moves.Count; } }
    }

    public partial class Engine
    {
        public static readonly TimeSpan CleanupUndoFor = TimeSpan.FromMinutes(10);
        // mail from one sender that a clean-up can move (not Sent / Drafts / Trash / Spam)
        public List<MailItem> FromSender(string addr)
        {
            var roles = Roles(); var a = (addr ?? "").Trim();
            return Store.All().Where(i => string.Equals(i.FromAddr, a, StringComparison.OrdinalIgnoreCase)).Where(i => { string r; roles.TryGetValue(i.Account + "|" + i.Folder, out r); return r != "sent" && r != "drafts" && r != "trash" && r != "junk"; })
                .OrderByDescending(i => i.When).ToList();
        }
        // what moves: "archive" = everything not archived yet; "trash" = everything; "keep" = all but the newest n, to the archive
        public List<MailItem> CleanupTargets(List<MailItem> mine, string how, int keep)
        {
            var l = mine.OrderByDescending(i => i.When).ToList();
            if (how == "keep") l = l.Skip(Math.Max(0, keep)).ToList();
            if (how != "trash") l = l.Where(i => RoleOf(i) != "archive").ToList();
            return l;
        }
        public static string DestRole(string how) { return how == "trash" ? "trash" : "archive"; }
        FolderInfo Dest(string acc, string role)
        {
            var idx = Store.Index(acc); FolderInfo d; lock (Store.Lock) d = idx.Folders.FirstOrDefault(x => x.Role == role);
            if (d == null && role == "archive") d = new FolderInfo { Name = "Archive", Role = "archive" };
            return d;
        }
        // moves them on the server, 25 at a time; progress(done, total); stops between batches when asked. The undo list says where each went.
        public CleanupUndo Cleanup(List<MailItem> items, string role, string sender, Action<int, int> progress, CancellationToken ct)
        {
            var u = new CleanupUndo { Sender = sender, Where = role == "trash" ? "Trash" : "Archive" }; int done = 0, total = items.Count;
            foreach (var g in items.GroupBy(i => i.Account + "\n" + i.Folder + "\n" + i.UidValidity))
            {
                var first = g.First(); var dest = Dest(first.Account, role);
                if (dest == null) { u.Error = role == "trash" ? "This account has no Trash folder." : "No archive folder."; break; }
                if (dest.Name == first.Folder) { done += g.Count(); continue; }
                var w = W(first.Account); if (w == null) { u.Error = "The account isn't connected right now."; break; }
                foreach (var batch in g.Select((x, n) => new { x, n }).GroupBy(x => x.n / 25).Select(b => b.Select(x => x.x).ToList()))
                {
                    if (ct.IsCancellationRequested) { u.Stopped = true; break; }
                    string err; var bb = batch;
                    var map = w.Run(c => w.MoveBatch(c, first.Folder, first.UidValidity, bb.Select(i => i.Uid).ToList(), dest), 120000, out err) as Dictionary<uint, uint>;
                    if (map == null) { u.Error = err ?? "The server didn't move them."; break; }
                    foreach (var i in bb)
                    {
                        uint nu; map.TryGetValue(i.Uid, out nu);
                        u.Moves.Add(new CleanupMove { Account = i.Account, From = i.Folder, To = dest.Name, MessageId = i.MessageId, OldUid = i.Uid, NewUid = nu });
                        var key = i.Key; Store.Remove(i.Account, x => x.Key == key); Store.DropBody(i);
                    }
                    done += bb.Count; if (progress != null) progress(done, total); Fire();
                }
                if (u.Error != null || u.Stopped) break;
            }
            u.Until = DateTime.Now + CleanupUndoFor;
            Note("clean-up moved " + u.Count + " message" + (u.Count == 1 ? "" : "s") + " to " + u.Where + (u.Stopped ? " (stopped)" : "") + (u.Error != null ? " (error)" : ""));
            foreach (var a in u.Moves.Select(m => m.Account).Distinct()) { var w = W(a); if (w != null) w.Kick(true); }
            Fire(); return u;
        }
        // Undo: everything goes back where it was (the ones the server gave no new UID for are found by Message-ID after a sync)
        public string UndoCleanup(CleanupUndo u, Action<int, int> progress)
        {
            if (u.Undone) return null; int done = 0; string error = null;
            foreach (var g in u.Moves.GroupBy(m => m.Account + "\n" + m.To + "\n" + m.From))
            {
                var f = g.First(); var w = W(f.Account); if (w == null) { error = "The account isn't connected right now."; break; }
                var uids = g.Where(m => m.NewUid != 0).Select(m => m.NewUid).ToList();
                var byId = g.Where(m => m.NewUid == 0 && !string.IsNullOrEmpty(m.MessageId)).Select(m => m.MessageId).ToList();
                if (byId.Count > 0) lock (Store.Lock) uids.AddRange(Store.Index(f.Account).Items.Where(i => i.Folder == f.To && byId.Contains(i.MessageId)).Select(i => i.Uid));
                foreach (var batch in uids.Select((x, n) => new { x, n }).GroupBy(x => x.n / 25).Select(b => b.Select(x => x.x).ToList()))
                {
                    string err; var bb = batch;
                    var r = w.Run(c => w.MoveBatch(c, f.To, 0, bb, new FolderInfo { Name = f.From }), 120000, out err);
                    if (r == null) { error = err ?? "The server didn't move them back."; break; }
                    var set = new HashSet<uint>(bb); Store.Remove(f.Account, x => x.Folder == f.To && set.Contains(x.Uid));
                    done += bb.Count; if (progress != null) progress(done, u.Count);
                }
                w.Kick(true);
                if (error != null) break;
            }
            if (error == null) u.Undone = true;
            Note("clean-up undone: " + done + " moved back"); Fire();
            return error;
        }
        // "and do the same with future mail"
        public static Rule CleanupRule(string addr, string how)
        {
            return new Rule { Id = Guid.NewGuid().ToString("N").Substring(0, 10), Name = (how == "trash" ? "Delete mail from " : "Archive mail from ") + addr, From = addr, Delete = how == "trash", SkipInbox = how != "trash" };
        }
    }

    // the dialog: counts per folder, the choice, then progress and Undo
    public class CleanupDialog
    {
        public static CleanupUndo Last;   // the newest clean-up (the main window's Undo bar, for 10 minutes)
        public readonly Window Win; readonly Controller c; readonly MainWindow w; readonly string addr, name;
        public string How = "archive"; public int Keep = 5; public bool MakeRule;
        public string State = "choose"; public int Done, Total; public CleanupUndo Result; CancellationTokenSource cts;
        readonly StackPanel body = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        public CleanupDialog(Controller c, MainWindow w, string addr, string name)
        {
            this.c = c; this.w = w; this.addr = (addr ?? "").Trim(); this.name = string.IsNullOrWhiteSpace(name) ? this.addr : name.Trim();
            Win = Dialogs.Make("Hallow Email", 500, w); Win.Content = body;
            Win.Closing += (s, e) => { if (State == "running") { e.Cancel = true; if (cts != null) cts.Cancel(); } };
            Build();
        }
        public static void Open(MainWindow w, string addr, string name)
        {
            if (string.IsNullOrWhiteSpace(addr)) return;
            var d = new CleanupDialog(w.c, w, addr, name); d.Win.ShowDialog();
        }
        public static string Short(MailItem m) { var s = string.IsNullOrWhiteSpace(m.FromName) ? m.FromAddr ?? "" : m.FromName.Trim(); return s.Length > 32 ? s.Substring(0, 30) + "..." : s; }
        string Folder(MailItem i) { var a = c.P.Find(i.Account); var f = new FolderInfo { Name = i.Folder }.Short; return (c.P.Accounts.Count > 1 && a != null ? a.Display + " - " : "") + f; }
        public void Build()
        {
            body.Children.Clear();
            body.Children.Add(Ui.T("Clean up mail from " + name, 15, true, null, 2));
            var mine = Snap.On && SnapItems != null ? SnapItems : c.E.FromSender(addr);
            if (State == "choose")
            {
                body.Children.Add(Ui.Muted(addr + "  -  " + mine.Count + " message" + (mine.Count == 1 ? "" : "s") + " on this PC (Sent, Drafts, Trash and Spam aren't touched)", 12, 12));
                var per = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
                foreach (var g in mine.GroupBy(Folder).OrderByDescending(g => g.Count()))
                {
                    var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                    var n = new TextBlock { Text = g.Count().ToString(), FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Text") }; DockPanel.SetDock(n, Dock.Right); dp.Children.Add(n);
                    dp.Children.Add(Icons.WithText("folder", g.Key, 12, Ui.R("TextSoft")));
                    per.Children.Add(dp);
                }
                if (mine.Count == 0) per.Children.Add(Ui.Muted("Nothing from them in the mail on this PC.", 12, 0));
                body.Children.Add(new Border { Child = new ScrollViewer { Content = per, MaxHeight = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Background = Ui.R("Panel"), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 12, 0), Margin = new Thickness(0, 0, 0, 14) });
                var choices = new StackPanel();
                Action<string, string> opt = (id, text) =>
                {
                    var t = new SwitchToggle { Style = Ui.S("Chip"), IsChecked = How == id, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6), Content = text };
                    t.Click += (s, e) => { How = id; Build(); }; choices.Children.Add(t);
                };
                opt("archive", "Archive all");
                opt("trash", "Move all to Trash");
                var keepRow = new WrapPanel();
                var kt = new SwitchToggle { Style = Ui.S("Chip"), IsChecked = How == "keep", Content = "Keep the newest", Margin = new Thickness(0, 0, 8, 6) }; kt.Click += (s, e) => { How = "keep"; Build(); }; keepRow.Children.Add(kt);
                var kn = Ui.Field(Keep.ToString(), 56); kn.Margin = new Thickness(0, 0, 8, 6); kn.VerticalAlignment = VerticalAlignment.Center; System.Windows.Automation.AutomationProperties.SetName(kn, "How many of the newest to keep");
                kn.TextChanged += (s, e) => { int k; if (int.TryParse(kn.Text.Trim(), out k) && k >= 0) { Keep = k; How = "keep"; kt.IsChecked = true; Count(); } };
                keepRow.Children.Add(kn); var kl = Ui.Muted("and archive the rest", 12.5); kl.VerticalAlignment = VerticalAlignment.Center; kl.Margin = new Thickness(0, 0, 0, 6); keepRow.Children.Add(kl);
                choices.Children.Add(keepRow);
                body.Children.Add(choices);
                var rule = Ui.Switch("And do the same with their future mail (a rule)", MakeRule, on => MakeRule = on); rule.Margin = new Thickness(0, 6, 0, 0); body.Children.Add(rule);
                countText = Ui.Muted("", 12); countText.Margin = new Thickness(0, 10, 0, 0); body.Children.Add(countText);
                var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
                row.Children.Add(Ui.Btn("Cancel", () => Win.Close()));
                go = Ui.Btn("Clean up...", Start, true); go.Margin = new Thickness(0); row.Children.Add(go);
                body.Children.Add(row);
                Count();
                return;
            }
            // running / done
            var what = Result != null ? Result.Where : Engine.DestRole(How) == "trash" ? "Trash" : "Archive";
            if (State == "running") body.Children.Add(Ui.Muted("Moving to " + what + " on the server - " + Done + " of " + Total + ". You can keep using Hallow Email.", 12.5, 10));
            else
            {
                var u = Result; var n = u == null ? 0 : u.Count;
                var text = u != null && u.Undone ? "Undone - everything went back where it was." : "Moved " + n + " message" + (n == 1 ? "" : "s") + " to " + what + "." + (u != null && u.Stopped ? " You stopped it part way." : "") + (u != null && u.Error != null ? " Stopped: " + u.Error : "");
                body.Children.Add(Ui.T(text, 12.5, false, Ui.R("Text"), 4));
                if (u != null && !u.Undone && n > 0) body.Children.Add(Ui.Muted("Changed your mind? Undo moves them all back (for 10 minutes - also from the bar at the top of the main window).", 12, 10));
            }
            body.Children.Add(Bar(Total == 0 ? 1 : (double)Done / Total));
            var btns = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            if (State == "running") { var st = Ui.Btn("Stop", () => { if (cts != null) cts.Cancel(); }); st.Margin = new Thickness(0); btns.Children.Add(st); }
            else
            {
                if (Result != null && !Result.Undone && Result.Count > 0) btns.Children.Add(Ui.Btn("Undo", DoUndo));
                var close = Ui.Btn("Close", () => Win.Close(), true); close.Margin = new Thickness(0); btns.Children.Add(close);
            }
            body.Children.Add(btns);
        }
        public List<MailItem> SnapItems;   // --snap: made-up mail
        TextBlock countText; Button go;
        public static FrameworkElement Bar(double frac)
        {
            var g = new Grid { Height = 6, Margin = new Thickness(0, 4, 0, 0) };
            g.Children.Add(new Border { Background = Ui.R("PanelHi"), CornerRadius = new CornerRadius(3) });
            var fill = new Border { Background = Ui.R("AccentBrush"), CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
            g.SizeChanged += (s, e) => fill.Width = Math.Max(0, Math.Min(1, frac)) * g.ActualWidth;
            if (Snap.On) fill.Width = Math.Max(0, Math.Min(1, frac)) * 456;
            g.Children.Add(fill); return g;
        }
        List<MailItem> Targets() { var mine = Snap.On && SnapItems != null ? SnapItems : c.E.FromSender(addr); return Snap.On && SnapItems != null ? mine.Skip(How == "keep" ? Keep : 0).ToList() : c.E.CleanupTargets(mine, How, Keep); }
        void Count()
        {
            if (countText == null) return; var n = Targets().Count;
            countText.Text = n == 0 ? "Nothing to move." : n + " message" + (n == 1 ? "" : "s") + " will go to " + (How == "trash" ? "Trash" : "the archive") + " on the server." + (How == "trash" ? " Nothing is deleted for good." : "");
            if (go != null) go.IsEnabled = n > 0;
        }
        public static string Question(int n, string how, string name) { return (how == "trash" ? "Move " : "Archive ") + n + " message" + (n == 1 ? "" : "s") + " from " + name + (how == "trash" ? " to Trash?" : "?"); }
        void Start()
        {
            var items = Targets(); if (items.Count == 0) return;
            var text = (How == "trash" ? "They go to the account's Trash folder on the server - nothing is deleted for good." : "They go to the account's archive on the server.") + " You can undo it for 10 minutes." + (MakeRule ? " A rule does the same with their new mail." : "");
            if (!Dialogs.Confirm(Win, Question(items.Count, How, name), text, How == "trash" ? "Move to Trash" : "Archive them", How == "trash")) return;
            if (MakeRule) { var r = Engine.CleanupRule(addr, How); lock (c.P) c.P.Rules.Add(r); c.P.Save(); }
            State = "running"; Done = 0; Total = items.Count; cts = new CancellationTokenSource(); Build();
            var role = Engine.DestRole(How); var ui = Win.Dispatcher; var ct = cts.Token;
            new Thread(() =>
            {
                CleanupUndo u = null;
                try { u = c.E.Cleanup(items, role, name, (d, t) => ui.BeginInvoke(new Action(() => { Done = d; Total = t; if (State == "running") Build(); })), ct); }
                catch (Exception e) { u = new CleanupUndo { Sender = name, Where = role == "trash" ? "Trash" : "Archive", Error = e.Message, Until = DateTime.Now + Engine.CleanupUndoFor }; }
                ui.BeginInvoke(new Action(() => { Result = u; State = "done"; Done = u.Count; if (u.Count > 0) Last = u; Build(); if (w != null) { w.Say("Moved " + u.Count + " message" + (u.Count == 1 ? "" : "s") + " from " + name + " to " + u.Where + "."); w.MailChanged(); w.TickCleanup(); } }));
            }) { IsBackground = true, Name = "clean-up" }.Start();
        }
        void DoUndo() { var u = Result; Undo(c, w, u, () => { if (u.Undone) Build(); }); }
        public static void Undo(Controller c, MainWindow w, CleanupUndo u, Action after)
        {
            if (u == null || u.Undone) return;
            if (DateTime.Now > u.Until) { if (w != null) w.Say("Too late to undo - it's been more than 10 minutes. The mail is in " + u.Where + "."); return; }
            if (w != null) w.Say("Moving " + u.Count + " message" + (u.Count == 1 ? "" : "s") + " back...");
            var ui = Dispatcher.CurrentDispatcher;
            new Thread(() =>
            {
                string err; try { err = c.E.UndoCleanup(u, null); } catch (Exception e) { err = e.Message; }
                ui.BeginInvoke(new Action(() => { if (w != null) { w.Say(err ?? "Undone - the mail from " + u.Sender + " is back where it was."); w.MailChanged(); w.TickCleanup(); } if (after != null) after(); }));
            }) { IsBackground = true, Name = "clean-up undo" }.Start();
        }
    }

    // the main window's Undo bar for the newest clean-up (10 minutes)
    public partial class MainWindow
    {
        Border cleanBar; TextBlock cleanText;
        Border CleanupBar()
        {
            cleanText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            var row = new DockPanel { Margin = new Thickness(16, 6, 12, 6) };
            var undo = Ui.Btn("Undo", () => CleanupDialog.Undo(c, this, CleanupDialog.Last, null)); undo.Margin = new Thickness(0); DockPanel.SetDock(undo, Dock.Right); row.Children.Add(undo);
            var ic = Icons.Make("box-archive", 13, Ui.R("AccentBrush")); ic.Margin = new Thickness(0, 0, 10, 0); ic.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(ic); row.Children.Add(cleanText);
            cleanBar = new Border { Background = Ui.R("PanelHi"), Child = row, Visibility = Visibility.Collapsed };
            TickCleanup(); return cleanBar;
        }
        public void TickCleanup()
        {
            if (cleanBar == null) return; var u = CleanupDialog.Last; var now = Snap.On ? u == null ? DateTime.Now : u.Until.AddMinutes(-9.5) : DateTime.Now;
            if (u == null || u.Undone || u.Count == 0 || now > u.Until) { cleanBar.Visibility = Visibility.Collapsed; return; }
            var left = (int)Math.Ceiling((u.Until - now).TotalMinutes);
            cleanText.Text = "Moved " + u.Count + " message" + (u.Count == 1 ? "" : "s") + " from " + u.Sender + " to " + u.Where + "  -  Undo for " + left + " more minute" + (left == 1 ? "" : "s");
            cleanBar.Visibility = Visibility.Visible;
        }
    }
}
