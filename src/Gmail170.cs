// Hallow Email 1.7 - Gmail labels as folders. Gmail shows one message in every label it has (INBOX, "Work", All Mail...); with
// X-GM-EXT-1 each copy carries the same X-GM-MSGID and the list of labels (X-GM-LABELS), so the unified views show it once, the
// label folders and All Mail stay browsable, and labels are added / removed on the message itself (STORE X-GM-LABELS) - archiving
// (a move to All Mail, which only takes the Inbox label away) keeps the others.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MailKit;
using MailKit.Net.Imap;

namespace HallowEmail
{
    public static class GmailLabels
    {
        public static void Read(MailItem it, IMessageSummary s)
        {
            if (s.GMailMessageId.HasValue) it.GmId = s.GMailMessageId.Value;
            if (s.GMailLabels != null) it.GmLabels = s.GMailLabels.Select(Clean).Where(l => l.Length > 0).Distinct().ToList();
        }
        public static string Clean(string l) { return (l ?? "").Trim().Trim('"'); }
        static readonly string[] SystemLabels = { "\\Inbox", "\\Important", "\\Starred", "\\Sent", "\\Draft", "\\Drafts", "\\Spam", "\\Trash", "\\All" };
        public static bool IsSystem(string l) { return l.StartsWith("\\") || SystemLabels.Contains(l, StringComparer.OrdinalIgnoreCase) || l.StartsWith("[Gmail]", StringComparison.OrdinalIgnoreCase) || l.Equals("INBOX", StringComparison.OrdinalIgnoreCase); }
        public static List<string> UserLabels(MailItem m) { return (m.GmLabels ?? new List<string>()).Where(l => !IsSystem(l)).ToList(); }
        // one entry per Gmail message: the inbox copy if there is one, then a label folder's, then All Mail's
        public static List<MailItem> Dedupe(List<MailItem> l, Func<MailItem, string> role)
        {
            if (!l.Any(i => i.GmId != 0)) return l;
            var best = new Dictionary<string, MailItem>();
            Func<MailItem, int> rank = i => { var r = role(i); return r == "inbox" ? 0 : r == null ? 1 : r == "sent" || r == "drafts" ? 2 : 3; };
            foreach (var i in l.Where(i => i.GmId != 0)) { var k = i.Account + "|" + i.GmId; MailItem cur; if (!best.TryGetValue(k, out cur) || rank(i) < rank(cur)) best[k] = i; }
            return l.Where(i => i.GmId == 0 || best[i.Account + "|" + i.GmId] == i).ToList();
        }
        // the labels this account has (its label folders), for the picker
        public static List<string> Known(Controller c, string account)
        {
            var idx = c.Store.Index(account); List<string> l;
            lock (c.Store.Lock) l = idx.Folders.Where(f => f.Role == null && !f.Name.StartsWith("[Gmail]", StringComparison.OrdinalIgnoreCase) && !f.Name.StartsWith("[Google Mail]", StringComparison.OrdinalIgnoreCase)).Select(f => f.Name).ToList();
            lock (c.Store.Lock) foreach (var i in idx.Items) if (i.GmLabels != null) foreach (var x in i.GmLabels) if (!IsSystem(x) && !l.Contains(x)) l.Add(x);
            return l.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }
        public static bool Has(Controller c, MailItem m) { return m != null && m.GmId != 0; }
        // add / take away labels on the server (on whichever copy we have - Gmail applies it to the message)
        public static string Set(Controller c, MailItem m, List<string> add, List<string> remove)
        {
            if ((add == null || add.Count == 0) && (remove == null || remove.Count == 0)) return null;
            var w = c.E.W(m.Account); if (w == null) return "The account isn't connected.";
            string err; w.Run(cl =>
            {
                if (cl == null) throw new InvalidOperationException("The account isn't connected right now.");
                var f = cl.GetFolder(m.Folder); if (!f.IsOpen || f.Access != FolderAccess.ReadWrite) f.Open(FolderAccess.ReadWrite);
                var u = new UniqueId(m.UidValidity, m.Uid);
                if (add != null && add.Count > 0) f.Store(u, new StoreLabelsRequest(StoreAction.Add, add) { Silent = true });
                if (remove != null && remove.Count > 0) f.Store(u, new StoreLabelsRequest(StoreAction.Remove, remove) { Silent = true });
                return null;
            }, 30000, out err);
            if (err != null) return err;
            var now = (m.GmLabels ?? new List<string>()).ToList();
            if (add != null) foreach (var x in add) if (!now.Contains(x)) now.Add(x);
            if (remove != null) now.RemoveAll(x => remove.Contains(x));
            foreach (var copy in c.Store.Items(m.Account).Where(i => i.GmId == m.GmId)) { copy.GmLabels = now.ToList(); c.Store.Put(copy); }
            if (remove != null && remove.Count > 0) c.Store.Remove(m.Account, i => i.GmId == m.GmId && remove.Contains(i.Folder) && i.Key != m.Key);   // its copy in that label's folder goes
            w.Kick(true); c.E.Fire(); c.Log("gmail labels changed");
            return null;
        }

        // ---- "Labels..." (reader More menu / right-click): tick the labels this message should have
        public static void Open(MainWindow w, MailItem m) { var win = Window(w.c, m, w); win.ShowDialog(); }
        public static Window Window(Controller c, MailItem m, Window owner)
        {
            var win = Dialogs.Make("Hallow Email", 440, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = sp;
            sp.Children.Add(Ui.T("Gmail labels", 16, true, null, 4));
            sp.Children.Add(Ui.Muted("\"" + (string.IsNullOrEmpty(m.Subject) ? "(no subject)" : m.Subject) + "\" shows in every label you tick - in Gmail too. Archiving keeps them.", 12, 10));
            var mine = UserLabels(m); var boxes = new List<CheckBox>();
            var list = new StackPanel();
            foreach (var l in Known(c, m.Account).Union(mine).Distinct()) { var cb = new SwitchBox { Content = l, IsChecked = mine.Contains(l), Foreground = Ui.R("Text"), Margin = new Thickness(0, 3, 0, 3) }; boxes.Add(cb); list.Children.Add(cb); }
            if (boxes.Count == 0) list.Children.Add(Ui.Muted("No labels yet - make one below.", 12, 4));
            sp.Children.Add(new ScrollViewer { Content = list, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var nl = Ui.Muted("New label", 11.5, 4); nl.Margin = new Thickness(0, 10, 0, 4); sp.Children.Add(nl);
            var fresh = Ui.Field(""); System.Windows.Automation.AutomationProperties.SetName(fresh, "New label"); sp.Children.Add(fresh);
            var status = Ui.Muted("", 12); status.Margin = new Thickness(0, 8, 0, 0); sp.Children.Add(status);
            var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            row.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            row.Children.Add(Ui.Btn("Save labels", () =>
            {
                var want = boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Content).ToList();
                var n = fresh.Text.Trim(); if (n.Length > 0 && !want.Contains(n)) want.Add(n);
                var add = want.Where(x => !mine.Contains(x)).ToList(); var remove = mine.Where(x => !want.Contains(x)).ToList();
                var err = Set(c, m, add, remove);
                if (err != null) { status.Text = err; status.Foreground = Ui.R("Red"); return; }
                if (c.Main != null) c.Main.Say("Labels saved."); win.Close();
            }, true));
            sp.Children.Add(row);
            return win;
        }
    }
}
