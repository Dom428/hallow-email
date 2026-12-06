// Hallow Email 1.9 - repeating and scheduled emails. From compose, "Repeat..." sends the email every day, week, month or every N days,
// starting when you pick, until a date or for a number of copies. It asks first, showing who gets it. Each copy is a new message
// (its own Message-ID and date) that goes through the Outbox like any other mail. The Scheduled view lists Send later mail and
// repeating mail with Edit / Skip next / Stop. Missed copies (the PC was off) are caught up at start - more than one overdue copy
// asks first (send one, send them all, or skip them).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MimeKit;

namespace HallowEmail
{
    [DataContract]
    public class RepeatMail
    {
        [DataMember] public string Id, Account, Mime, To, Subject;
        [DataMember] public string Freq;      // day | week | month | days (every N days)
        [DataMember] public int Every = 1;    // for "days"
        [DataMember] public string Start;     // the first copy (local time, s)
        [DataMember] public int Index;        // copies used up so far (sent or skipped)
        [DataMember] public string Until;     // last day (yyyy-MM-dd), or null
        [DataMember] public int Count;        // copies in all (0 = no limit)
        [DataMember] public int Sent;
        [DataMember] public string Created, LastSent;
    }

    public static class Repeats
    {
        public static Func<RepeatMail, int, string> AskOverdue;   // tests and the app: "all" | "one" | "skip" when more than one copy is overdue
        public static DateTime StartOf(RepeatMail r) { DateTime d; return DateTime.TryParse(r.Start, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.Now; }
        public static DateTime Occ(RepeatMail r, int k)
        {
            var s = StartOf(r);
            switch (r.Freq) { case "day": return s.AddDays(k); case "week": return s.AddDays(7 * k); case "month": return s.AddMonths(k); default: return s.AddDays(Math.Max(1, r.Every) * k); }
        }
        public static bool Finished(RepeatMail r, int k)
        {
            if (r.Count > 0 && k >= r.Count) return true;
            DateTime u; if (r.Until != null && DateTime.TryParseExact(r.Until, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out u) && Occ(r, k).Date > u.Date) return true;
            return false;
        }
        public static DateTime? Next(RepeatMail r) { return Finished(r, r.Index) ? (DateTime?)null : Occ(r, r.Index); }
        public static string Rule(RepeatMail r)
        {
            var s = StartOf(r); string what;
            switch (r.Freq) { case "day": what = "Every day"; break; case "week": what = "Every week on " + s.ToString("dddd", CultureInfo.CurrentCulture); break; case "month": what = "Every month on the " + Ord(s.Day); break; default: what = "Every " + Math.Max(1, r.Every) + " days"; break; }
            what += " at " + s.ToString("HH:mm");
            if (r.Count > 0) what += ", " + r.Count + " cop" + (r.Count == 1 ? "y" : "ies") + " in all"; else if (r.Until != null) what += ", until " + DateTime.ParseExact(r.Until, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("d MMM yyyy");
            return what;
        }
        static string Ord(int d) { var t = d % 100 >= 11 && d % 100 <= 13 ? "th" : d % 10 == 1 ? "st" : d % 10 == 2 ? "nd" : d % 10 == 3 ? "rd" : "th"; return d + t; }

        public static RepeatMail Make(Account a, MimeMessage msg, string freq, int every, DateTime start, string until, int count)
        {
            byte[] raw; using (var ms = new MemoryStream()) { msg.WriteTo(ms); raw = ms.ToArray(); }
            return new RepeatMail { Id = Guid.NewGuid().ToString("N").Substring(0, 10), Account = a.Id, Mime = Convert.ToBase64String(raw), Subject = msg.Subject,
                To = string.Join(", ", msg.To.Mailboxes.Concat(msg.Cc.Mailboxes).Concat(msg.Bcc.Mailboxes).Select(x => x.Address)), Freq = freq, Every = Math.Max(1, every), Start = start.ToString("s"), Until = until, Count = Math.Max(0, count), Created = DateTime.Now.ToString("s") };
        }
        // one copy, as a fresh message (new Message-ID and date), into the Outbox
        public static Queued Queue(Engine e, RepeatMail r, DateTime now)
        {
            var a = e.P.Find(r.Account); if (a == null) return null;
            MimeMessage m; using (var ms = new MemoryStream(Convert.FromBase64String(r.Mime))) m = MimeMessage.Load(ms);
            m.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId(); m.Date = DateTimeOffset.Now;
            return e.Queue(a, m, now, false);
        }
        // every 30 s from the app (and at start): due copies go out; more than one overdue asks first
        public static int Tick(Engine e, DateTime now)
        {
            List<RepeatMail> list; lock (e.P) list = e.P.Repeats.ToList(); int queued = 0; bool changed = false;
            foreach (var r in list)
            {
                int due = 0; while (!Finished(r, r.Index + due) && Occ(r, r.Index + due) <= now && due < 1000) due++;
                if (due == 0) { if (Finished(r, r.Index)) { lock (e.P) e.P.Repeats.Remove(r); e.Note("repeating email finished"); changed = true; } continue; }
                var how = due == 1 ? "all" : AskOverdue != null ? AskOverdue(r, due) : "one";
                if (how == "wait") continue;   // locked: asked after you unlock
                int send = how == "all" ? due : how == "one" ? 1 : 0;
                for (int i = 0; i < send; i++) if (Queue(e, r, now) != null) { queued++; r.Sent++; r.LastSent = now.ToString("s"); }
                r.Index += due; changed = true;
                if (due > 1) e.Note("repeating email: " + due + " overdue, sent " + send);
                if (Finished(r, r.Index)) { lock (e.P) e.P.Repeats.Remove(r); e.Note("repeating email finished"); }
            }
            if (changed) e.P.Save();
            return queued;
        }
        public static void SkipNext(Profile p, RepeatMail r) { r.Index++; if (Finished(r, r.Index)) lock (p) p.Repeats.Remove(r); p.Save(); }
        public static void Stop(Profile p, RepeatMail r) { lock (p) p.Repeats.Remove(r); p.Save(); }
        public static int Count(Profile p) { lock (p) return p.Repeats.Count; }
    }

    // the schedule picker (compose "Repeat..." and Edit in the Scheduled view)
    public class RepeatDialog
    {
        public readonly Window Win; readonly StackPanel body = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        public string Freq = "week", Ends = "never"; public int Every = 2, Count = 5; public DateTime Start; public DateTime Until; public bool Ok;
        readonly string to; readonly bool editing; TextBlock err;
        public RepeatDialog(Window owner, string to, RepeatMail existing)
        {
            this.to = to; editing = existing != null;
            var now = Snap.On ? SnapShots.Now : DateTime.Now;
            Start = now.Date.AddDays(1).AddHours(9); Until = now.Date.AddMonths(3);
            if (existing != null)
            {
                Freq = existing.Freq; Every = Math.Max(1, existing.Every); Start = Repeats.Next(existing) ?? Repeats.StartOf(existing);
                if (existing.Count > 0) { Ends = "count"; Count = Math.Max(1, existing.Count - existing.Index); } else if (existing.Until != null) { Ends = "until"; Until = DateTime.ParseExact(existing.Until, "yyyy-MM-dd", CultureInfo.InvariantCulture); }
            }
            Win = Dialogs.Make("Hallow Email", 480, owner); Win.Content = body; Build();
        }
        public void Build()
        {
            body.Children.Clear();
            body.Children.Add(Ui.T(editing ? "Change the schedule" : "Repeat this email", 15, true, null, 2));
            body.Children.Add(Ui.Muted("To " + (string.IsNullOrWhiteSpace(to) ? "(nobody yet)" : to), 12, 12));
            var fr = new WrapPanel();
            foreach (var o in new[] { new[] { "day", "Every day" }, new[] { "week", "Every week" }, new[] { "month", "Every month" }, new[] { "days", "Every few days" } })
            { var id = o[0]; var t = new ToggleButton { Style = Ui.S("Chip"), Content = o[1], IsChecked = Freq == id, Margin = new Thickness(0, 0, 6, 6) }; t.Click += (s, e) => { Freq = id; Build(); }; fr.Children.Add(t); }
            body.Children.Add(fr);
            if (Freq == "days")
            {
                var r = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) }; var l = Ui.Muted("Every", 12.5); l.VerticalAlignment = VerticalAlignment.Center; l.Margin = new Thickness(0, 0, 8, 0); r.Children.Add(l);
                var n = Ui.Field(Every.ToString(), 56); System.Windows.Automation.AutomationProperties.SetName(n, "Every how many days"); n.TextChanged += (s, e) => { int k; if (int.TryParse(n.Text.Trim(), out k) && k >= 1 && k <= 365) Every = k; }; r.Children.Add(n);
                var d = Ui.Muted("days", 12.5); d.VerticalAlignment = VerticalAlignment.Center; d.Margin = new Thickness(8, 0, 0, 0); r.Children.Add(d); body.Children.Add(r);
            }
            var cap = Ui.Caps(editing ? "Next copy" : "First copy"); cap.Margin = new Thickness(0, 8, 0, 6); body.Children.Add(cap);
            var st = Ui.Field(Start.ToString("yyyy-MM-dd HH:mm")); st.ToolTip = "yyyy-MM-dd HH:mm"; System.Windows.Automation.AutomationProperties.SetName(st, "First copy date and time"); body.Children.Add(st);
            var cap2 = Ui.Caps("Ends"); cap2.Margin = new Thickness(0, 12, 0, 6); body.Children.Add(cap2);
            var en = new WrapPanel();
            foreach (var o in new[] { new[] { "never", "Never" }, new[] { "until", "On a date" }, new[] { "count", "After some copies" } })
            { var id = o[0]; var t = new ToggleButton { Style = Ui.S("Chip"), Content = o[1], IsChecked = Ends == id, Margin = new Thickness(0, 0, 6, 6) }; t.Click += (s, e) => { Ends = id; Build(); }; en.Children.Add(t); }
            body.Children.Add(en);
            TextBox ef = null;
            if (Ends == "until") { ef = Ui.Field(Until.ToString("yyyy-MM-dd")); ef.ToolTip = "yyyy-MM-dd"; System.Windows.Automation.AutomationProperties.SetName(ef, "Last day"); body.Children.Add(ef); }
            if (Ends == "count") { ef = Ui.Field(Count.ToString(), 70); ef.HorizontalAlignment = HorizontalAlignment.Left; System.Windows.Automation.AutomationProperties.SetName(ef, "How many copies"); body.Children.Add(ef); }
            err = Ui.T("", 12, false, Ui.R("Red")); err.TextWrapping = TextWrapping.Wrap; err.Margin = new Thickness(0, 6, 0, 0); body.Children.Add(err);
            body.Children.Add(Ui.Muted("Each copy goes out from this PC at that time (Hallow Email has to be running; missed copies are caught up when it starts - more than one asks first).", 11.5, 0));
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            row.Children.Add(Ui.Btn("Cancel", () => Win.Close()));
            var go = Ui.Btn(editing ? "Save" : "Repeat...", () =>
            {
                DateTime d; if (!DateTime.TryParseExact(st.Text.Trim(), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) { err.Text = "Write the time like 2026-12-24 09:30."; return; }
                if (d <= DateTime.Now && !Snap.On) { err.Text = "That's in the past."; return; }
                Start = d;
                if (Ends == "until") { DateTime u; if (!DateTime.TryParseExact(ef.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out u) || u.Date < d.Date) { err.Text = "The last day must be on or after the first copy (yyyy-MM-dd)."; return; } Until = u; }
                if (Ends == "count") { int k; if (!int.TryParse(ef.Text.Trim(), out k) || k < 1 || k > 999) { err.Text = "How many copies? (1 to 999)"; return; } Count = k; }
                Ok = true; Win.Close();
            }, true); go.Margin = new Thickness(0); row.Children.Add(go);
            body.Children.Add(row);
        }
        public RepeatMail Apply(RepeatMail r)
        {
            r.Freq = Freq; r.Every = Every; r.Start = Start.ToString("s"); r.Index = 0;
            r.Until = Ends == "until" ? Until.ToString("yyyy-MM-dd") : null; r.Count = Ends == "count" ? Count : 0;
            return r;
        }
    }

    public partial class ComposeWindow
    {
        // compose: "Repeat..." - pick the schedule, confirm who gets it, then it's saved (the first copy goes at its time)
        void RepeatThis()
        {
            Collect(); var a = Acc(); var err = Check(a); if (err != null) { Say(err); return; }
            var msgObj = st.Build(a);
            var to = string.Join(", ", msgObj.To.Mailboxes.Concat(msgObj.Cc.Mailboxes).Concat(msgObj.Bcc.Mailboxes).Select(x => x.Address));
            var d = new RepeatDialog(this, to, null); d.Win.ShowDialog(); if (!d.Ok) return;
            var r = d.Apply(Repeats.Make(a, msgObj, d.Freq, d.Every, d.Start, null, 0));
            if (!Dialogs.Confirm(this, "Send this email again and again?", "\"" + (string.IsNullOrEmpty(msgObj.Subject) ? "(no subject)" : msgObj.Subject) + "\"\nTo: " + to + "\n\n" + Repeats.Rule(r) + ". First copy: " + d.Start.ToString("ddd d MMM HH:mm") + ".\n\nChange or stop it any time in Scheduled.", "Repeat", false)) return;
            lock (c.P) c.P.Repeats.Add(r); c.P.Save(); c.Log("repeating email saved");
            if (st.DraftUid != 0) { var uid = st.DraftUid; c.E.Do(a.Id, cl => { try { c.E.W(a.Id).DeleteFrom(cl, "drafts", uid); } catch { } }); }
            sentOrDiscarded = true; if (c.Main != null) { c.Main.Say("Repeating: " + Repeats.Rule(r) + ". It's in Scheduled."); c.Main.BuildSide(); }
            Close();
        }
        public Button RepeatButton() { return Ui.Ghost("Repeat...", RepeatThis, "Send it every day, week or month"); }
    }

    // the Scheduled view: Send later + repeating
    public static class ScheduledPage
    {
        public static FrameworkElement Build(MainWindow w)
        {
            var c = w.c; var now = Snap.On ? SnapShots.Now : DateTime.Now;
            var sp = new StackPanel { Margin = new Thickness(32, 24, 32, 32), MaxWidth = 960, HorizontalAlignment = HorizontalAlignment.Left };
            sp.Children.Add(Ui.T("Scheduled", 22, true, null, 4));
            sp.Children.Add(Ui.Muted("Mail waiting to go out from this PC: Send later and repeating emails. Hallow Email has to be running at that time.", 12, 16));
            List<Queued> later; List<RepeatMail> reps; lock (c.P) { later = c.P.Outbox.Where(q => !q.Undoable).OrderBy(q => q.SendAt).ToList(); reps = c.P.Repeats.ToList(); }
            if (later.Count == 0 && reps.Count == 0) sp.Children.Add(Ui.Muted("Nothing scheduled. In a new email, use Send later... or Repeat....", 12.5));
            if (reps.Count > 0) { var cap = Ui.Caps("Repeating"); cap.Margin = new Thickness(0, 0, 0, 6); sp.Children.Add(cap); }
            foreach (var r in reps.OrderBy(x => Repeats.Next(x) ?? DateTime.MaxValue))
            {
                var rr = r; var row = new DockPanel(); var b = new WrapPanel { VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(b, Dock.Right);
                b.Children.Add(Ui.Ghost("Edit", () => { var d = new RepeatDialog(w, rr.To, rr); d.Win.ShowDialog(); if (!d.Ok) return; var sent = rr.Sent; d.Apply(rr); if (rr.Count > 0) rr.Count = d.Count; c.P.Save(); w.Say("Schedule changed: " + Repeats.Rule(rr) + "."); w.Show("scheduled"); }));
                b.Children.Add(Ui.Ghost("Skip next", () => { var nx = Repeats.Next(rr); Repeats.SkipNext(c.P, rr); w.Say("Skipped the copy on " + (nx == null ? "-" : nx.Value.ToString("ddd d MMM")) + "."); w.Show("scheduled"); }));
                b.Children.Add(Ui.Ghost("Stop", () => { if (!Dialogs.Confirm(w, "Stop repeating this email?", "\"" + (rr.Subject ?? "(no subject)") + "\" to " + rr.To + " won't be sent again. Copies already sent stay sent.", "Stop repeating", true)) return; Repeats.Stop(c.P, rr); w.Say("Stopped."); w.BuildSide(); w.Show("scheduled"); }));
                row.Children.Add(b);
                var ic = Icons.Make("arrows-rotate", 14, Ui.R("AccentBrush")); ic.Margin = new Thickness(0, 3, 12, 0); ic.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(ic, Dock.Left); row.Children.Add(ic);
                var info = new StackPanel(); info.Children.Add(Ui.T(rr.Subject ?? "(no subject)", 13, true));
                var nx2 = Repeats.Next(rr); var a = c.P.Find(rr.Account);
                var l1 = Ui.Muted("To " + rr.To + (a != null && c.P.Accounts.Count > 1 ? "  |  from " + a.Display : ""), 11.5, 0); l1.TextWrapping = TextWrapping.Wrap; info.Children.Add(l1);
                var l2 = Ui.Muted(Repeats.Rule(rr) + "  |  next " + (nx2 == null ? "-" : nx2.Value.ToString("ddd d MMM HH:mm")) + (rr.Sent > 0 ? "  |  sent " + rr.Sent : ""), 11.5, 0); l2.TextWrapping = TextWrapping.Wrap; info.Children.Add(l2);
                row.Children.Add(info);
                var card = Ui.Card(row, 10); card.Margin = new Thickness(0, 0, 0, 6); sp.Children.Add(card);
            }
            if (later.Count > 0) { var cap = Ui.Caps("Send later"); cap.Margin = new Thickness(0, reps.Count > 0 ? 10 : 0, 0, 6); sp.Children.Add(cap); }
            foreach (var q in later)
            {
                var qq = q; var row = new DockPanel(); var b = new WrapPanel { VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(b, Dock.Right);
                b.Children.Add(Ui.Ghost("Edit", () => { var at = Dialogs.PickTime(w, "Send it at another time", "To " + qq.To); if (at == null) return; qq.SendAt = at.Value.ToString("o"); c.P.Save(); w.Show("scheduled"); }, "Change when it goes"));
                b.Children.Add(Ui.Ghost("Stop", () => { if (c.E.Undo(qq.Id)) { ComposeWindow.Reopen(c, qq); w.Say("Not sent - it's back in a new window."); } w.Show("scheduled"); }, "Take it out - it opens in a new window, nothing is lost"));
                row.Children.Add(b);
                var ic = Icons.Make("hourglass-half", 14, Ui.R("AccentBrush")); ic.Margin = new Thickness(0, 3, 12, 0); ic.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(ic, Dock.Left); row.Children.Add(ic);
                var info = new StackPanel(); info.Children.Add(Ui.T(qq.Subject ?? "(no subject)", 13, true)); DateTime at2; DateTime.TryParse(qq.SendAt, out at2);
                var l1 = Ui.Muted("To " + qq.To + "  |  " + at2.ToString("ddd d MMM HH:mm") + (qq.Error != null ? "  |  last try failed: " + qq.Error : ""), 11.5, 0); l1.TextWrapping = TextWrapping.Wrap; info.Children.Add(l1);
                row.Children.Add(info);
                var card = Ui.Card(row, 10); card.Margin = new Thickness(0, 0, 0, 6); sp.Children.Add(card);
            }
            return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }
        // more than one overdue copy: ask (the app's AskOverdue)
        public static string Ask(Window owner, RepeatMail r, int due)
        {
            MessageBoxResult res;
            Dialogs.Three(owner, due + " copies of a repeating email are overdue", "\"" + (r.Subject ?? "(no subject)") + "\" to " + r.To + " should have gone out " + due + " times while Hallow Email wasn't running.\n\nSend one copy now, all " + due + ", or skip them (the next one goes at its usual time)?", "Send one", "Send all " + due, out res);
            return res == MessageBoxResult.Yes ? "one" : res == MessageBoxResult.No ? "all" : "skip";
        }
    }
}
