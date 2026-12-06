// Hallow Email 1.7 - the full offline copy (Settings > Storage, per account): how much mail is kept on this PC - the newest 400 per
// folder (as before, the default), the last 3 months, the last year or everything - and its bodies downloaded in the background,
// a few at a time while the connection has nothing else to do, with progress, the size so far, and Pause. Bodies go into the same
// encrypted cache as before (Vault.cs), and search covers everything that's on this PC.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MailKit.Net.Imap;

namespace HallowEmail
{
    public static class OfflineCopy
    {
        public static readonly string[][] Scopes = { new[] { "newest400", "Newest 400 per folder" }, new[] { "3months", "The last 3 months" }, new[] { "1year", "The last year" }, new[] { "all", "Everything" } };
        public static int Batch = 20;                   // bodies per step (then the connection is free again for a moment)
        public const long MaxBody = 50L * 1024 * 1024;   // bigger messages stay on the server until opened
        public static string ScopeOf(Account a) { var s = a == null ? null : a.OfflineScope; return Scopes.Any(x => x[0] == s) ? s : "newest400"; }
        public static bool On(Account a) { return ScopeOf(a) != "newest400"; }
        // how many list entries per folder are kept, and from when
        public static int Keep(Engine e, Account a) { return On(a) ? int.MaxValue : e.MaxPerFolder; }
        public static DateTime? Since(Account a)
        {
            var s = ScopeOf(a); var now = DateTime.Now;
            return s == "3months" ? now.AddMonths(-3) : s == "1year" ? now.AddYears(-1) : (DateTime?)null;
        }
        // which of the cached list entries belong in the offline copy (all except Trash; the newest 400 always do)
        static IEnumerable<MailItem> InScope(Engine e, Account a)
        {
            var idx = e.Store.Index(a.Id); List<MailItem> items; HashSet<string> trash;
            lock (e.Store.Lock) { items = idx.Items.ToList(); trash = new HashSet<string>(idx.Folders.Where(f => f.Role == "trash").Select(f => f.Name)); }
            var since = Since(a);
            return items.Where(i => !trash.Contains(i.Folder) && (since == null || i.When >= since.Value || i.BodyCached));
        }
        public class Progress { public int Done, Total; public long Bytes, TotalBytes; public bool Paused, Running, Finished; public int Failed; }
        static readonly Dictionary<string, HashSet<string>> failed = new Dictionary<string, HashSet<string>>();
        static readonly Dictionary<string, bool> running = new Dictionary<string, bool>();
        public static Progress Status(Engine e, Account a)
        {
            var l = InScope(e, a).ToList(); HashSet<string> f; lock (failed) failed.TryGetValue(a.Id, out f);
            var p = new Progress { Total = l.Count, Done = l.Count(i => i.BodyCached), Bytes = l.Where(i => i.BodyCached).Sum(i => i.Size), TotalBytes = l.Sum(i => i.Size), Paused = a.OfflinePaused, Failed = f == null ? 0 : f.Count };
            bool r; lock (running) running.TryGetValue(a.Id, out r); p.Running = r && !a.OfflinePaused; p.Finished = On(a) && p.Done + p.Failed >= p.Total;
            return p;
        }
        public static event Action Changed;
        // one step of the download, on the account's own worker (c is null for Microsoft 365 accounts). true = there was work.
        public static bool Step(Engine e, Worker w, ImapClient c)
        {
            var a = w.A; if (!On(a) || a.OfflinePaused || e.Offline) { Running(a, false); return false; }
            HashSet<string> bad; lock (failed) { if (!failed.TryGetValue(a.Id, out bad)) failed[a.Id] = bad = new HashSet<string>(); }
            var todo = InScope(e, a).Where(i => !i.BodyCached && i.Size < MaxBody && !bad.Contains(i.Key)).OrderByDescending(i => i.When).Take(Batch).ToList();
            if (todo.Count == 0) { if (Running(a, false)) { e.Note(a.Id + ": offline copy complete"); e.Store.Save(a.Id); Fire(); } return false; }
            Running(a, true);
            foreach (var it in todo)
            {
                if (a.OfflinePaused) break;
                try { w.FetchBody(c, it); if (!it.BodyCached) { it.BodyCached = true; e.Store.Put(it); } }
                catch (Exception ex) { lock (failed) bad.Add(it.Key); e.Note(a.Id + ": offline copy: " + ex.Message); if (c != null && !c.IsConnected) throw; }
            }
            e.Store.Save(a.Id); Fire();
            return true;
        }
        public static bool IsRunning(Account a) { lock (running) { bool r; return running.TryGetValue(a.Id, out r) && r && !a.OfflinePaused; } }
        static bool Running(Account a, bool on) { lock (running) { bool was; running.TryGetValue(a.Id, out was); running[a.Id] = on; return was != on; } }
        static void Fire() { var h = Changed; if (h != null) try { h(); } catch { } }
        public static void SetScope(Controller c, Account a, string scope)
        {
            a.OfflineScope = scope == "newest400" ? null : scope; a.OfflinePaused = false; c.P.Save();
            lock (failed) failed.Remove(a.Id);
            var w = c.E.W(a.Id); if (w != null) w.Kick(true);   // a full sync lists the older mail, then the download starts
            c.Log("offline copy: " + ScopeOf(a));
        }
        public static void Pause(Controller c, Account a, bool paused) { a.OfflinePaused = paused; c.P.Save(); var w = c.E.W(a.Id); if (w != null && !paused) w.Kick(false); Fire(); }
        public static string Size(long b) { return b >= 1L << 30 ? (b / (double)(1L << 30)).ToString("0.0") + " GB" : b >= 1L << 20 ? (b / (double)(1L << 20)).ToString("0") + " MB" : Math.Max(0, b / 1024) + " KB"; }
        public static string Describe(Progress p)
        {
            var s = p.Done.ToString("N0") + " of " + p.Total.ToString("N0") + " messages on this PC (" + Size(p.Bytes) + (p.TotalBytes > p.Bytes ? " of about " + Size(p.TotalBytes) : "") + ")";
            if (p.Paused) s += " - paused"; else if (p.Finished) s += " - complete"; else if (p.Running) s += " - downloading";
            if (p.Failed > 0) s += ". " + p.Failed + " couldn't be downloaded (they open from the server)";
            return s + ".";
        }

        // ---- Settings > Storage
        public static FrameworkElement Items(MainWindow w)
        {
            var c = w.c; var sp = new StackPanel();
            sp.Children.Add(Ui.Muted("How much mail each account keeps on this PC, encrypted like the rest of the cache. Search covers all of it, and it opens without a connection. Big messages (over 50 MB) stay on the server until you open them.", 11.5, 8));
            foreach (var a0 in c.P.Accounts)
            {
                var a = a0; var row = new StackPanel { Margin = new Thickness(0, 4, 0, 10) };
                var head = new DockPanel();
                var box = new ComboBox { Style = Ui.S("Combo"), MinWidth = 220 }; DockPanel.SetDock(box, Dock.Right);
                System.Windows.Automation.AutomationProperties.SetName(box, "Offline copy for " + a.Display);
                foreach (var s in Scopes) { var it = new ComboBoxItem { Content = s[1], Tag = s[0], Style = Ui.S("ComboItem") }; box.Items.Add(it); if (s[0] == ScopeOf(a)) box.SelectedItem = it; }
                box.SelectionChanged += (o, e) =>
                {
                    var v = (string)((ComboBoxItem)box.SelectedItem).Tag; if (v == ScopeOf(a)) return;
                    if (v == "all" && !Dialogs.Confirm(w, "Keep all of " + a.Email + "'s mail on this PC?", "Every message in every folder (except Trash) is downloaded in the background - this can take a while and use a lot of space. You can pause it, or go back to the newest 400 any time.", "Keep everything", false)) { w.BuildPage(); return; }
                    SetScope(c, a, v); w.BuildPage();
                };
                head.Children.Add(box);
                var name = Ui.T(a.Display + "  -  " + a.Email, 12.5, true); name.VerticalAlignment = VerticalAlignment.Center; name.TextTrimming = TextTrimming.CharacterEllipsis; head.Children.Add(name);
                row.Children.Add(head);
                if (On(a))
                {
                    var p = Snap.On ? SnapProgress(a) : Status(c.E, a);
                    var bar = CleanupDialog.Bar(p.Total == 0 ? 0 : (double)p.Done / p.Total); bar.Margin = new Thickness(0, 8, 0, 4);
                    row.Children.Add(bar);
                    var info = new DockPanel();
                    if (!p.Finished) { var pb = Ui.Ghost(p.Paused ? "Resume" : "Pause", () => { Pause(c, a, !a.OfflinePaused); w.BuildPage(); }); pb.Margin = new Thickness(8, -4, 0, -4); DockPanel.SetDock(pb, Dock.Right); info.Children.Add(pb); }
                    var t = Ui.Muted(Describe(p), 11.5); t.VerticalAlignment = VerticalAlignment.Center; info.Children.Add(t);
                    row.Children.Add(info);
                    if (!Snap.On)
                    {
                        // keep the numbers moving while the page is open (the bar is redrawn in place)
                        var rr = row; Action h = () => w.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            var q = Status(c.E, a); t.Text = Describe(q);
                            int at = rr.Children.IndexOf(bar); if (at < 0) return;
                            var nb = CleanupDialog.Bar(q.Total == 0 ? 0 : (double)q.Done / q.Total); nb.Margin = bar.Margin; rr.Children[at] = nb; bar = nb;
                        }));
                        Changed += h; t.Unloaded += (o, e) => Changed -= h;
                    }
                }
                sp.Children.Add(row);
            }
            if (c.P.Accounts.Count == 0) sp.Children.Add(Ui.Muted("Add an account first.", 12));
            return sp;
        }
        public static Progress SnapNumbers;   // --snap: made-up numbers
        static Progress SnapProgress(Account a) { return SnapNumbers != null ? SnapNumbers : new Progress { Done = 1204, Total = 3310, Bytes = 412L << 20, TotalBytes = 1180L << 20, Running = true }; }
    }
}
