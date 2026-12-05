// Hallow Email 1.3 - Snooze that really brings mail back to the inbox, and rules run on a folder.
// Snooze and Send later both wait on this PC: Engine.Tick (every second) handles anything due, and the first Tick after a start catches
// up on whatever came due while Hallow Email was closed. Snoozed mail comes back unread, at the top of the list, and - if it had been
// archived or moved meanwhile - is moved back to the inbox on the server (without running rules or the spam filter on it again).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MailKit;

namespace HallowEmail
{
    public partial class Engine
    {
        public static Func<DateTime> Clock = () => DateTime.Now;   // tests

        // the cached message a snooze points at: its key, or (after a move / a server reset) the same Message-ID in the same account
        public MailItem FindSnoozed(Snooze s)
        {
            var m = Store.Find(s.Key);
            if (m == null && !string.IsNullOrEmpty(s.MessageId)) m = Store.All().Where(i => i.Account == s.Account && i.MessageId == s.MessageId).OrderBy(i => RoleOf(i) == "inbox" ? 0 : 1).FirstOrDefault();
            return m;
        }
        public string RoleOf(MailItem m)
        {
            var idx = Store.Index(m.Account);
            lock (Store.Lock) { var f = idx.Folders.FirstOrDefault(x => x.Name == m.Folder); return f == null ? null : f.Role; }
        }
        // a snooze is due: unread again, sorted by now, and back in the inbox
        void Resurface(Snooze s)
        {
            var m = FindSnoozed(s);
            if (m == null) { Note("snoozed mail is due (it's no longer in the cache)"); return; }
            m.Back = Clock().ToString("s");
            if (m.Seen) { m.Seen = false; var mm = m; Do(m.Account, c => W(mm.Account).Flag(c, mm, MessageFlags.Seen, false)); }
            Store.Put(m);
            var role = RoleOf(m);
            if (role != "inbox" && role != "trash" && role != "junk")
            {
                if (!string.IsNullOrEmpty(m.MessageId)) lock (P) { var k = m.Account + "|" + m.MessageId; if (!P.Returning.Contains(k)) P.Returning.Add(k); }
                var err = Move(m, "inbox", null); if (err != null) Note("snoozed mail couldn't go back to the inbox: " + err);
            }
            Note("snoozed mail is back");
        }
        // the sync found a message that a due snooze moved back: it's not new mail
        public bool TakeReturning(MailItem it)
        {
            if (string.IsNullOrEmpty(it.MessageId)) return false;
            lock (P) return P.Returning.Remove(it.Account + "|" + it.MessageId);
        }
        public void Unsnooze(MailItem m) { lock (P) P.Snoozed.RemoveAll(s => s.Key == m.Key); P.Save(); Fire(); }
        public Snooze SnoozeOf(MailItem m) { lock (P) return P.Snoozed.FirstOrDefault(s => s.Key == m.Key); }

        // ---- Rules > Run now: the rule's actions on mail already in a folder (after the user said yes)
        public static Rule Active(Rule r) { var c = Json.Read<Rule>(Json.Bytes(r)); c.On = true; return c; }   // a copy that matches even while the rule is switched off
        public List<MailItem> RuleMatches(Rule r, IEnumerable<MailItem> items) { var a = Active(r); return items.Where(m => Rules.Matches(a, m)).ToList(); }
        public int RunRule(Rule r, IEnumerable<MailItem> items)
        {
            int n = 0;
            foreach (var m in RuleMatches(r, items))
            {
                var plan = new Plan { MoveTo = r.MoveTo, MarkRead = r.MarkRead, Star = r.Star, Archive = r.SkipInbox, Trash = r.Delete };
                if (!string.IsNullOrEmpty(r.Label)) { plan.Labels.Add(r.Label); AddLabel(m, r.Label); }
                if (!string.IsNullOrEmpty(r.Category)) m.Category = r.Category;
                if (r.MarkRead) m.Seen = true;
                if (r.Star) m.Flagged = true;
                Store.Put(m);
                var mm = m; Do(m.Account, c => W(mm.Account).ApplyPlan(c, mm, plan));
                n++;
            }
            lock (P) r.Hits += n;
            P.Save(); Fire(); Note("rule run by hand on " + n + " message" + (n == 1 ? "" : "s"));
            return n;
        }
    }

    // the snooze choices (the reader's Snooze button, the list's right-click menu)
    public static class SnoozeChoices
    {
        public static List<Tuple<string, DateTime>> For(DateTime now)
        {
            var l = new List<Tuple<string, DateTime>>();
            if (now.Hour < 17) l.Add(Tuple.Create("Later today", now.AddHours(3)));
            l.Add(Tuple.Create("This evening", now.Date.AddHours(now.Hour >= 18 ? 42 : 18)));
            l.Add(Tuple.Create("Tomorrow morning", now.Date.AddDays(1).AddHours(8)));
            if (now.DayOfWeek != DayOfWeek.Saturday && now.DayOfWeek != DayOfWeek.Sunday) l.Add(Tuple.Create("This weekend", now.Date.AddDays(6 - (int)now.DayOfWeek).AddHours(9)));
            int toMon = ((int)DayOfWeek.Monday - (int)now.DayOfWeek + 7) % 7; if (toMon == 0) toMon = 7;
            l.Add(Tuple.Create("Next week", now.Date.AddDays(toMon).AddHours(8)));
            return l;
        }
        // fills a menu: the choices, "Pick a date and time...", and Unsnooze when it's snoozed
        public static void Fill(ItemsControl menu, MainWindow w, MailItem m, Action after)
        {
            var c = w.c;
            Action<DateTime> snooze = d => { c.E.SnoozeIt(m, d); w.Say("Snoozed until " + d.ToString("ddd d MMM HH:mm") + ". It comes back to the inbox then (while Hallow Email runs, or as soon as it starts)."); w.Current = null; w.MailChanged(); if (after != null) after(); };
            foreach (var o in For(DateTime.Now)) { var oo = o; var mi = new MenuItem { Header = o.Item1 + "  (" + o.Item2.ToString("ddd HH:mm") + ")" }; mi.Click += (s, e) => snooze(oo.Item2); menu.Items.Add(mi); }
            var pick = new MenuItem { Header = "Pick a date and time..." };
            pick.Click += (s, e) => { var d = Dialogs.PickTime(w, "Snooze until", "It disappears from your lists until then and comes back to the inbox, unread, at the top. It waits on this PC: if Hallow Email isn't running then, it comes back as soon as it starts."); if (d != null) snooze(d.Value); };
            menu.Items.Add(pick);
            var sz = c.E.SnoozeOf(m);
            if (sz != null)
            {
                menu.Items.Add(new Separator());
                var un = new MenuItem { Header = "Unsnooze (now " + DateTime.Parse(sz.Until).ToString("ddd d MMM HH:mm") + ")" };
                un.Click += (s, e) => { c.E.Unsnooze(m); w.Say("Unsnoozed - it's back in its folder."); w.MailChanged(); if (after != null) after(); };
                menu.Items.Add(un);
            }
        }
    }

    // Rules > Run now: pick where, see how many match, say yes
    public static class RuleRun
    {
        public class Target { public string Label; public Func<MailItem, bool> Has; }
        public static List<Target> Targets(Controller c)
        {
            var l = new List<Target>();
            var roles = new Dictionary<string, string>();
            foreach (var a in c.P.Accounts) { var idx = c.Store.Index(a.Id); lock (c.Store.Lock) foreach (var f in idx.Folders) roles[a.Id + "|" + f.Name] = f.Role; }
            Func<MailItem, string> role = i => { string r; return roles.TryGetValue(i.Account + "|" + i.Folder, out r) ? r : null; };
            l.Add(new Target { Label = c.P.Accounts.Count > 1 ? "Inbox (every account)" : "Inbox", Has = i => role(i) == "inbox" });
            foreach (var a in c.P.Accounts)
            {
                var aa = a; var idx = c.Store.Index(a.Id); List<FolderInfo> fs; lock (c.Store.Lock) fs = idx.Folders.ToList();
                foreach (var f in fs.Where(f => f.Role != "trash" && f.Role != "all").OrderBy(f => f.Role == "inbox" ? 0 : 1).ThenBy(f => f.Name))
                { var name = f.Name; l.Add(new Target { Label = (c.P.Accounts.Count > 1 ? a.Display + " - " : "") + f.Short, Has = i => i.Account == aa.Id && i.Folder == name }); }
            }
            return l;
        }
        public static string What(Rule r)
        {
            var d = Rules.Describe(r); var i = d.IndexOf(": "); return i < 0 ? d : d.Substring(i + 2);
        }
        // the question asked before anything happens
        public static string Question(Rule r, int n, string where) { return "Run \"" + r.Name + "\" on " + n + " message" + (n == 1 ? "" : "s") + " in " + where + "?"; }
        public static void Ask(MainWindow w, Rule r)
        {
            Target pick = null; var win = AskWindow(w.c, r, t => pick = t); win.Owner = w; win.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            win.ShowDialog();
            if (pick == null) return;
            Confirmed(w, r, pick.Label, w.c.Store.All().Where(pick.Has).ToList());
        }
        public static Window AskWindow(Controller c, Rule r, Action<Target> picked)
        {
            var all = c.Store.All();
            var win = Dialogs.Make("Hallow Email", 440, null); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = sp;
            sp.Children.Add(Ui.T("Run \"" + r.Name + "\" on mail you already have", 15, true, null, 6));
            sp.Children.Add(Ui.Muted("Pick a folder. Hallow Email counts what matches in the mail on this PC and asks before it does anything: " + What(r) + ".", 12, 10));
            var list = new StackPanel();
            foreach (var t in Targets(c))
            {
                var tt = t; int n = c.E.RuleMatches(r, all.Where(t.Has)).Count;
                var b = TemplatesPage.Row(); b.IsEnabled = n > 0; if (n == 0) b.Opacity = 0.55;
                var dp = new DockPanel(); var cnt = Ui.Muted(n == 0 ? "nothing matches" : n + (n == 1 ? " match" : " matches"), 11.5); DockPanel.SetDock(cnt, Dock.Right); dp.Children.Add(cnt); dp.Children.Add(new TextBlock { Text = t.Label });
                b.Content = dp; System.Windows.Automation.AutomationProperties.SetName(b, t.Label + ", " + (n == 0 ? "nothing matches" : n + (n == 1 ? " match" : " matches")));
                b.Click += (s, e) => { if (picked != null) picked(tt); win.Close(); }; list.Children.Add(b);
            }
            sp.Children.Add(new ScrollViewer { Content = list, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right }; var cn = Ui.Btn("Cancel", () => win.Close()); cn.Margin = new Thickness(0); row.Children.Add(cn); sp.Children.Add(row);
            return win;
        }
        public static int Confirmed(MainWindow w, Rule r, string where, List<MailItem> items)
        {
            var c = w.c; var hits = c.E.RuleMatches(r, items);
            if (hits.Count == 0) { w.Say("Nothing in " + where + " matches."); return 0; }
            var text = "It will " + What(r) + "." + (r.Delete ? " Deleted mail goes to the account's Trash folder - nothing is deleted for good." : "") + " Moves happen on the server, so every device sees them.";
            if (!Dialogs.Confirm(w, Question(r, hits.Count, where), text, "Run it", r.Delete)) return 0;
            var n = c.E.RunRule(r, hits);
            w.Say("\"" + r.Name + "\" ran on " + n + " message" + (n == 1 ? "" : "s") + "."); w.MailChanged();
            return n;
        }
    }
}
