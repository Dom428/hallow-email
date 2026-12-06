// Hallow Email 1.9 - Ignore conversation (like Outlook's): the whole conversation goes to Trash, and future replies go straight there
// too (read, no note). It asks first. Different from Mute, which only archives quietly. "Stop ignoring" (Settings > Inbox lists the
// ignored conversations; also the More menu of a message of it) forgets it and brings the conversation back from Trash to the inbox -
// found on the server by its Message-IDs, as Hallow Email doesn't keep a copy of Trash.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace HallowEmail
{
    public partial class Engine
    {
        public bool IsIgnored(IEnumerable<MailItem> conv) { lock (P) return P.Ignored.Any(k => Hit(k, conv)); }
        public List<ConvMark> IgnoredList() { lock (P) return P.Ignored.ToList(); }
        // remembered, unpinned and unmuted; every copy not in Trash yet goes there. Returns how many moved (or an error).
        public int Ignore(List<MailItem> conv, out string error)
        {
            error = null;
            var mark = MarkOf(conv); var subj = conv.Select(i => i.Subject).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)); if (subj != null) mark.Subject = System.Text.RegularExpressions.Regex.Replace(subj, @"^\s*((re|fw|fwd|aw|sv|wg)(\[\d+\])?\s*:\s*)+", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();   // shown in Settings > Inbox
            lock (P) { if (!P.Ignored.Any(k => Hit(k, conv))) P.Ignored.Add(mark); P.Pinned.RemoveAll(k => Hit(k, conv)); P.Muted.RemoveAll(k => Hit(k, conv)); }
            P.Save(); int n = 0;
            foreach (var i in conv.Where(i => RoleOf(i) != "trash" && RoleOf(i) != "sent" && RoleOf(i) != "drafts").ToList()) { if (!i.Seen) SetSeen(i, true); var e = Trash(i); if (e == null) n++; else error = e; }
            Note("conversation ignored"); Fire(); return n;
        }
        // forget it; its copies in Trash go back to the inbox (runs on the account's worker - call it off the UI thread). Returns an error or null.
        public string StopIgnoring(List<MailItem> conv)
        {
            List<ConvMark> marks; lock (P) marks = P.Ignored.Where(k => Hit(k, conv)).ToList();
            string err = null;
            foreach (var k in marks) { var e = StopIgnoring(k); if (e != null) err = e; }
            foreach (var i in conv.Where(i => RoleOf(i) == "trash").ToList()) { var e = Move(i, "inbox", null); if (e != null) err = e; }
            return err;
        }
        public string StopIgnoring(ConvMark k)
        {
            lock (P) P.Ignored.Remove(k);
            P.Save(); string err = null; int back = 0;
            foreach (var i in Store.Items(k.Account).Where(i => RoleOf(i) == "trash" && Hit(k, i)).ToList()) { var e = Move(i, "inbox", null); if (e == null) back++; else err = e; }   // cached copies (Microsoft 365 Deleted Items)
            var w = W(k.Account); var trash = Dest(k.Account, "trash"); var inbox = Dest(k.Account, "inbox");
            if (w != null && trash != null && inbox != null && k.Ids.Count > 0)
            {
                var ids = k.Ids.Take(60).ToList(); string e;
                var r = w.Run(c =>
                {
                    var found = w.FindIds(c, trash.Name, ids); if (found == null || found.Item2.Count == 0) return 0;
                    w.MoveBatch(c, trash.Name, found.Item1, found.Item2, inbox); return found.Item2.Count;
                }, 120000, out e);
                if (e != null) err = e; else if (r is int) back += (int)r;
                w.Kick(true);
            }
            Note("conversation no longer ignored (" + back + " back from Trash)"); Fire(); return err;
        }
        // new mail: a reply in an ignored conversation? (its id is remembered, so replies to it are caught too)
        public bool IgnoredReply(MailItem it)
        {
            var refs = (it.References ?? new List<string>()).Concat(new[] { it.InReplyTo }).Where(x => !string.IsNullOrEmpty(x)).ToList();
            if (refs.Count == 0) return false;
            lock (P)
                foreach (var k in P.Ignored)
                {
                    if (k.Account != it.Account || !refs.Any(r => k.Ids.Contains(r))) continue;
                    if (!string.IsNullOrEmpty(it.MessageId) && !k.Ids.Contains(it.MessageId)) k.Ids.Add(it.MessageId);
                    return true;
                }
            return false;
        }
    }

    public partial class MainWindow
    {
        public void IgnoreConv(List<MailItem> conv)
        {
            if (conv == null || conv.Count == 0) return;
            if (c.E.IsIgnored(conv)) { var cv = conv.ToList(); IgnoreUi.Off(this, () => c.E.StopIgnoring(cv)); Current = null; MailChanged(); return; }
            var subj = string.IsNullOrEmpty(conv[0].Subject) ? "(no subject)" : conv[0].Subject;
            if (!Dialogs.Confirm(this, "Ignore this conversation?", "\"" + subj + "\" (" + conv.Count + " message" + (conv.Count == 1 ? "" : "s") + ") goes to Trash, and so will every new reply to it - read, without a note.\n\nTo undo it: Settings > Inbox > Ignored conversations > Stop ignoring.", "Ignore", true)) return;
            string error; var n = c.E.Ignore(conv, out error);
            Say(error ?? "Ignored - " + n + " moved to Trash. New replies go there too. Stop ignoring is in Settings > Inbox.");
            Current = null; MailChanged();
        }
    }

    // Settings > Inbox: the ignored conversations, each with Stop ignoring
    public static class IgnoreUi
    {
        public static void Off(MainWindow w, Func<string> stop)
        {
            w.Say("Bringing it back from Trash...");
            new Thread(() =>
            {
                string err; try { err = stop(); } catch (Exception e) { err = e.Message; }
                w.Dispatcher.BeginInvoke(new Action(() => { w.Say(err ?? "Not ignored any more - it's back in your inbox, and new replies come in as usual."); w.MailChanged(); if (w.Page == "settings") w.Show("settings"); }));
            }) { IsBackground = true }.Start();
        }
        public static UIElement[] Items(MainWindow w)
        {
            var l = w.c.E.IgnoredList().OrderByDescending(k => k.When).ToList();
            if (l.Count == 0) return null;
            var items = new List<UIElement>();
            foreach (var k in l.Take(30))
            {
                var kk = k; var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var b = Ui.Ghost("Stop ignoring", () => Off(w, () => w.c.E.StopIgnoring(kk)), "Brings it back from Trash to the inbox"); b.Padding = new Thickness(8, 2, 8, 2); b.FontSize = 11.5; DockPanel.SetDock(b, Dock.Right); row.Children.Add(b);
                var acc = w.c.P.Find(k.Account);
                var t = Ui.T(string.IsNullOrWhiteSpace(k.Subject) ? "(no subject)" : k.Subject, 12.5); t.TextTrimming = TextTrimming.CharacterEllipsis; t.VerticalAlignment = VerticalAlignment.Center;
                t.ToolTip = (acc != null ? (acc.Label ?? acc.Email) + " - " : "") + "ignored " + (k.When ?? "").Replace("T", " "); row.Children.Add(t);
                items.Add(row);
            }
            items.Add(Ui.Muted("New replies to these go straight to Trash, read. Stop ignoring brings the conversation back to the inbox.", 11.5, 0));
            return items.ToArray();
        }
    }
}
