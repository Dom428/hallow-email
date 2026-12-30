// Hallow Email 1.5 - follow-ups. "Remind me if no reply" when you send (1 / 3 / 7 days or a date), and "Remind me" on any message you
// got (a follow-up to yourself). They wait on this PC, encrypted in profile.bin like snoozes: Engine.Tick looks every 15 s (and right
// after a start, so ones that came due while Hallow Email was closed catch up). When the time comes and nobody else has answered in the
// same conversation (In-Reply-To / References, or the conversation grouping), the sent message comes back to the top of the inbox with a
// "No reply yet" chip and a quiet note - held while a game runs, like reminders. A reply arriving clears it by itself. The "Waiting for
// reply" view lists what's still waiting.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace HallowEmail
{
    [DataContract]
    public class FollowUp
    {
        [DataMember] public string Id;
        [DataMember] public string Kind;          // "reply": your mail waits for an answer; "self": a reminder on a message you got
        [DataMember] public string Account;
        [DataMember] public string MessageId;     // the message it's about
        [DataMember] public string Key;           // its cache key once it's in the cache
        [DataMember] public List<string> Refs = new List<string>();   // its References / In-Reply-To (the conversation it belongs to)
        [DataMember] public string Subject; [DataMember] public string To;
        [DataMember] public string Sent;          // when you sent it (or asked for the reminder)
        [DataMember] public string Due;           // when to remind you
        [DataMember] public string Fired;         // when it came back (null while it waits)
        [DataMember] public string QueueId;       // its Outbox entry: Undo send takes the follow-up away too
        public static DateTime At(string s) { DateTime d; return s != null && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.MinValue; }
        public DateTime DueAt { get { return At(Due); } }
        public DateTime SentAt { get { return At(Sent); } }
        public bool IsDue { get { return Fired != null; } }
    }

    public partial class Engine
    {
        public static readonly int[] FollowDays = { 1, 3, 7 };
        public event Action<List<FollowUp>> FollowUpsDue;
        DateTime lastFollowCheck = DateTime.MinValue;

        public FollowUp AddFollowUp(string kind, string account, string messageId, string key, string subject, string to, DateTime sent, DateTime due, IEnumerable<string> refs, string queueId)
        {
            var f = new FollowUp { Id = Guid.NewGuid().ToString("N").Substring(0, 10), Kind = kind, Account = account, MessageId = messageId, Key = key, Subject = subject, To = to,
                Sent = sent.ToString("s"), Due = due.ToString("s"), QueueId = queueId };
            if (refs != null) f.Refs.AddRange(refs.Where(r => !string.IsNullOrEmpty(r)).Distinct());
            lock (P)
            {
                P.FollowUps.RemoveAll(x => x.Kind == kind && ((key != null && x.Key == key) || (!string.IsNullOrEmpty(messageId) && x.Account == account && x.MessageId == messageId)));
                P.FollowUps.Add(f);
            }
            P.Save(); lastFollowCheck = DateTime.MinValue; Note("follow-up set (" + kind + ")"); Fire();
            return f;
        }
        // "Remind me" on a message: yours = wait for a reply; someone else's = a reminder to yourself
        public FollowUp RemindMe(MailItem m, DateTime due)
        {
            var kind = IsMine(m.FromAddr) ? "reply" : "self";
            var refs = new List<string>(); if (m.References != null) refs.AddRange(m.References); if (m.InReplyTo != null) refs.Add(m.InReplyTo);
            return AddFollowUp(kind, m.Account, m.MessageId, m.Key, m.Subject, kind == "reply" ? m.To : null, kind == "reply" ? m.When : Clock(), due, refs, null);
        }
        public void StopFollowUp(string id) { lock (P) P.FollowUps.RemoveAll(f => f.Id == id); P.Save(); Fire(); }
        public List<FollowUp> FollowUpsOf(MailItem m) { if (m == null) return new List<FollowUp>(); lock (P) return P.FollowUps.Where(f => Same(f, m)).ToList(); }
        public FollowUp FollowUpOf(MailItem m) { return FollowUpsOf(m).OrderByDescending(f => f.IsDue).FirstOrDefault(); }
        static bool Same(FollowUp f, MailItem m) { return f.Key == m.Key || (f.Account == m.Account && !string.IsNullOrEmpty(f.MessageId) && f.MessageId == m.MessageId); }
        public List<FollowUp> FollowUpsList() { lock (P) return P.FollowUps.ToList(); }

        public HashSet<string> MyAddresses()
        {
            var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (P) foreach (var a in P.Accounts) { if (!string.IsNullOrEmpty(a.Email)) s.Add(a.Email.Trim()); foreach (var x in a.SendAs ?? new List<string>()) s.Add(x.Trim()); }
            return s;
        }
        public bool IsMine(string addr) { return !string.IsNullOrEmpty(addr) && MyAddresses().Contains(addr.Trim()); }
        Dictionary<string, string> Roles()
        {
            var r = new Dictionary<string, string>();
            foreach (var a in P.Accounts.ToList()) { var idx = Store.Index(a.Id); lock (Store.Lock) foreach (var f in idx.Folders) r[a.Id + "|" + f.Name] = f.Role; }
            return r;
        }
        // the cached message a follow-up is about (its key, or the same Message-ID in that account - Sent first for "reply")
        public MailItem ItemOf(FollowUp f, List<MailItem> all = null, Dictionary<string, string> roles = null)
        {
            var m = f.Key != null ? Store.Find(f.Key) : null;
            if (m == null && !string.IsNullOrEmpty(f.MessageId))
            {
                roles = roles ?? Roles(); string want = f.Kind == "reply" ? "sent" : "inbox";
                m = (all ?? Store.All()).Where(i => i.Account == f.Account && i.MessageId == f.MessageId).OrderBy(i => { string r; roles.TryGetValue(i.Account + "|" + i.Folder, out r); return r == want ? 0 : r == "trash" || r == "junk" ? 2 : 1; }).FirstOrDefault();
                if (m != null) f.Key = m.Key;
            }
            return m;
        }
        // has the conversation moved on? "reply": a message from anyone but you after you sent it; "self": you answered it
        public bool Answered(FollowUp f, List<MailItem> all, Dictionary<string, string> roles)
        {
            if (string.IsNullOrEmpty(f.MessageId)) return false;
            var me = MyAddresses(); var item = ItemOf(f, all, roles); var since = f.SentAt.AddMinutes(-1);
            foreach (var i in all)
            {
                if (i.Account != f.Account || i.MessageId == f.MessageId) continue;
                string r; roles.TryGetValue(i.Account + "|" + i.Folder, out r); if (r == "junk" || r == "trash" || r == "drafts") continue;
                bool mine = me.Contains((i.FromAddr ?? "").Trim());
                if (f.Kind == "reply" ? mine : !mine) continue;
                if (i.When < since) continue;
                if (i.InReplyTo == f.MessageId || (i.References != null && i.References.Contains(f.MessageId)) || (item != null && item.Thread != null && i.Thread == item.Thread)) return true;
            }
            return false;
        }
        void TickFollowUps()
        {
            bool any; lock (P) any = P.FollowUps.Count > 0; if (!any) return;
            var now = Clock(); if (lastFollowCheck != DateTime.MinValue && (now - lastFollowCheck).TotalSeconds < 15 && now >= lastFollowCheck) return;
            lastFollowCheck = now;
            var fired = CheckFollowUps(now);
            if (fired.Count > 0) { var h = FollowUpsDue; if (h != null) try { h(fired); } catch { } }
        }
        // clears the answered ones and brings back the due ones (unanswered); returns the ones that came back just now
        public List<FollowUp> CheckFollowUps(DateTime now)
        {
            List<FollowUp> l; lock (P) l = P.FollowUps.ToList();
            var all = Store.All(); var roles = Roles(); var fired = new List<FollowUp>(); bool changed = false;
            foreach (var f in l)
            {
                if (Answered(f, all, roles)) { lock (P) P.FollowUps.Remove(f); changed = true; Note("follow-up cleared: " + (f.Kind == "reply" ? "a reply came" : "you answered")); continue; }
                if (f.Fired != null || f.DueAt > now) continue;
                bool queued; lock (P) queued = f.QueueId != null && P.Outbox.Any(q => q.Id == f.QueueId); if (queued) continue;   // not sent yet
                f.Fired = now.ToString("s"); changed = true; fired.Add(f);
                var it = ItemOf(f, all, roles); if (it != null) { it.Back = f.Fired; Store.Put(it); }
                Note("follow-up due (" + f.Kind + ")");
            }
            if (changed) { P.Save(); Fire(); }
            return fired;
        }
        // the inbox shows the ones that came back (wherever the message is), at the top
        public HashSet<string> DueKeys(List<MailItem> all = null)
        {
            var r = new HashSet<string>(); List<FollowUp> l; lock (P) l = P.FollowUps.Where(f => f.Fired != null).ToList();
            if (l.Count == 0) return r;
            foreach (var f in l) { var it = ItemOf(f, all); if (it != null) r.Add(it.Key); }
            return r;
        }
        public int WaitingCount() { lock (P) return P.FollowUps.Count(f => f.Kind == "reply" && f.Fired == null); }
        public int FollowUpsDueCount() { lock (P) return P.FollowUps.Count(f => f.Fired != null); }
    }

    // quiet notes that wait while a game runs (follow-ups), then go out together
    public class HeldNotes
    {
        readonly List<string[]> held = new List<string[]>();
        public int Count { get { lock (held) return held.Count; } }
        public void Add(string title, string text) { lock (held) held.Add(new[] { title, text }); }
        public int Flush(bool duringGames, Func<bool> game, Action<string, string> notify)
        {
            List<string[]> l;
            lock (held) { if (held.Count == 0) return 0; if (!duringGames && game()) return 0; l = held.ToList(); held.Clear(); }
            foreach (var n in l) notify(n[0], n[1]);
            return l.Count;
        }
        public static string[] For(FollowUp f)
        {
            var subj = string.IsNullOrEmpty(f.Subject) ? "(no subject)" : f.Subject;
            if (f.Kind == "reply") return new[] { "No reply yet", "\"" + subj + "\"" + (string.IsNullOrEmpty(f.To) ? "" : " to " + FollowUpUi.ShortTo(f.To)) + " - it's back at the top of your inbox." };
            return new[] { "Follow up", "\"" + subj + "\" - it's back at the top of your inbox." };
        }
    }

    // the screens: the compose picker, the reader's note, the Remind me menu, the Waiting for reply view
    public static class FollowUpUi
    {
        public static string ShortTo(string to)
        {
            if (string.IsNullOrEmpty(to)) return "";
            MimeKit.InternetAddressList l; if (!MimeKit.InternetAddressList.TryParse(to, out l)) return to;
            var names = l.Mailboxes.Select(x => string.IsNullOrEmpty(x.Name) ? x.Address : x.Name).ToList();
            return names.Count == 0 ? to : names[0] + (names.Count > 1 ? " +" + (names.Count - 1) : "");
        }
        public static string When(DateTime d) { var now = Snap.On ? SnapShots.Now : DateTime.Now; return d.Date == now.Date ? "today " + d.ToString("HH:mm") : d.Date == now.Date.AddDays(1) ? "tomorrow " + d.ToString("HH:mm") : d.ToString("ddd d MMM HH:mm"); }
        public static string ComposeLabel(ComposeState st)
        {
            if (st.RemindAt != null) return "Remind me " + st.RemindAt.Value.ToString("ddd d MMM");
            if (st.RemindDays > 0) return "Remind me in " + (st.RemindDays == 1 ? "1 day" : st.RemindDays + " days");
            return "Remind me";
        }
        public static DateTime? DueFor(ComposeState st, DateTime sendAt) { return st.RemindAt ?? (st.RemindDays > 0 ? sendAt.AddDays(st.RemindDays) : (DateTime?)null); }
        // compose: "Remind me if no reply" - Off / 1 / 3 / 7 days / a date
        public static FrameworkElement ComposePanel(ComposeState st, Window owner, Action changed)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            var row = new WrapPanel();
            var cap = Ui.Muted("Remind me if no reply", 12); cap.VerticalAlignment = VerticalAlignment.Center; cap.Margin = new Thickness(0, 0, 10, 4); row.Children.Add(cap);
            Action<string, bool, Action> chip = (text, on, click) =>
            {
                var t = new SwitchToggle { Style = Ui.S("Pill"), Content = text, IsChecked = on, Margin = new Thickness(0, 0, 4, 4) };
                System.Windows.Automation.AutomationProperties.SetName(t, "Remind me if no reply: " + text);
                t.Click += (s, e) => { click(); if (changed != null) changed(); }; row.Children.Add(t);
            };
            chip("Off", st.RemindDays == 0 && st.RemindAt == null, () => { st.RemindDays = 0; st.RemindAt = null; });
            foreach (var d in Engine.FollowDays) { var dd = d; chip(d == 1 ? "1 day" : d + " days", st.RemindAt == null && st.RemindDays == d, () => { st.RemindDays = dd; st.RemindAt = null; }); }
            chip(st.RemindAt != null ? st.RemindAt.Value.ToString("ddd d MMM, HH:mm") : "Pick a date...", st.RemindAt != null, () =>
            {
                var d = Dialogs.PickTime(owner, "Remind me if there's no reply by", "If nobody has answered by then, the email comes back to the top of your inbox with a note. A reply clears it.");
                if (d != null) { st.RemindAt = d; st.RemindDays = 0; }
            });
            sp.Children.Add(row);
            var due = DueFor(st, Snap.On ? SnapShots.Now : DateTime.Now);
            sp.Children.Add(Ui.Muted(due == null ? "Off: nothing comes back." : "If nobody answers by " + When(due.Value) + ", it comes back to the top of your inbox. A reply clears it.", 11.5, 0));
            return sp;
        }
        // after Send: the follow-up waits for the message's Message-ID (Undo send takes it away again)
        public static FollowUp AfterSend(Controller c, Account a, MimeKit.MimeMessage msg, Queued q, DateTime sendAt, ComposeState st)
        {
            var due = DueFor(st, sendAt); if (due == null || msg == null || string.IsNullOrEmpty(msg.MessageId)) return null;
            var refs = msg.References.ToList(); if (!string.IsNullOrEmpty(msg.InReplyTo)) refs.Add(msg.InReplyTo);
            return c.E.AddFollowUp("reply", a.Id, msg.MessageId, null, ProtectedHeaders.SubjectOf(msg), msg.To.ToString(), sendAt, due.Value, refs, q == null ? null : q.Id);
        }
        // the reader: waiting / came back, with Done / Change / Stop
        public static FrameworkElement Banner(MainWindow w, MailItem m, Action rebuild)
        {
            var f = w.c.E.FollowUpOf(m); if (f == null) return null;
            string text = f.IsDue ? (f.Kind == "reply" ? "No reply yet. You asked to be reminded " + When(f.DueAt) + "." : "You asked to be reminded about this " + When(f.DueAt) + ".")
                                  : (f.Kind == "reply" ? "Waiting for a reply. If none comes, it's back in your inbox " + When(f.DueAt) + "." : "Reminder set: it comes back to your inbox " + When(f.DueAt) + ".");
            var dp = new DockPanel();
            var ic = Icons.Make(f.IsDue ? "bell" : "hourglass-half", 13, Ui.R(f.IsDue ? "Amber" : "Lilac")); ic.Margin = new Thickness(0, 1, 8, 0); ic.VerticalAlignment = VerticalAlignment.Top; dp.Children.Add(ic);
            var sp = new StackPanel(); sp.Children.Add(Ui.T(text, 12, false, Ui.R("Text")));
            var btns = new WrapPanel { Margin = new Thickness(-10, 4, 0, -4) };
            if (f.IsDue) btns.Children.Add(Ui.Ghost("Done", () => { w.c.E.StopFollowUp(f.Id); w.Say("Done - it's off your list."); w.MailChanged(); if (rebuild != null) rebuild(); }, "Take it off the list"));
            var later = Ui.Ghost(f.IsDue ? "Remind me again" : "Change...", null); later.Click += (s, e) => { var menu = new ContextMenu { PlacementTarget = later }; FillRemind(menu, w, m, rebuild); menu.IsOpen = true; }; btns.Children.Add(later);
            if (!f.IsDue) btns.Children.Add(Ui.Ghost(f.Kind == "reply" ? "Stop waiting" : "Cancel reminder", () => { w.c.E.StopFollowUp(f.Id); w.Say("No reminder for it now."); w.MailChanged(); if (rebuild != null) rebuild(); }));
            sp.Children.Add(btns); dp.Children.Add(sp);
            return new Border { Child = dp, Background = Ui.R(f.IsDue ? "AmberBg" : "Bg"), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 4, 0, 4) };
        }
        public static List<Tuple<string, DateTime>> Choices(DateTime now)
        {
            int toMon = ((int)DayOfWeek.Monday - (int)now.DayOfWeek + 7) % 7; if (toMon == 0) toMon = 7;
            return new List<Tuple<string, DateTime>> { Tuple.Create("Tomorrow morning", now.Date.AddDays(1).AddHours(8)), Tuple.Create("In 3 days", now.Date.AddDays(3).AddHours(8)),
                Tuple.Create("In a week", now.Date.AddDays(7).AddHours(8)), Tuple.Create("Next Monday", now.Date.AddDays(toMon).AddHours(8)) };
        }
        // "Remind me" (reader More menu, the list's right-click menu, the note above)
        public static void FillRemind(ItemsControl menu, MainWindow w, MailItem m, Action after)
        {
            var c = w.c; bool mine = c.E.IsMine(m.FromAddr);
            Action<DateTime> set = d =>
            {
                c.E.RemindMe(m, d);
                w.Say(mine ? "If nobody answers by " + When(d) + ", it comes back to the top of your inbox." : "It comes back to the top of your inbox " + When(d) + " (while Hallow Email runs, or as soon as it starts).");
                w.MailChanged(); if (after != null) after();
            };
            foreach (var o in Choices(Snap.On ? SnapShots.Now : DateTime.Now)) { var oo = o; var mi = new MenuItem { Header = o.Item1 + "  (" + o.Item2.ToString("ddd d MMM") + ")" }; mi.Click += (s, e) => set(oo.Item2); menu.Items.Add(mi); }
            var pick = new MenuItem { Header = "Pick a date and time..." };
            pick.Click += (s, e) => { var d = Dialogs.PickTime(w, mine ? "Remind me if there's no reply by" : "Remind me about this", mine ? "If nobody has answered by then, it comes back to the top of your inbox. A reply clears it." : "It comes back to the top of your inbox then, with a note. It waits on this PC."); if (d != null) set(d.Value); };
            menu.Items.Add(pick);
            var f = c.E.FollowUpOf(m);
            if (f != null) { menu.Items.Add(new Separator()); var stop = new MenuItem { Header = f.IsDue ? "Done (take it off the list)" : "No reminder (now " + When(f.DueAt) + ")" }; stop.Click += (s, e) => { c.E.StopFollowUp(f.Id); w.MailChanged(); if (after != null) after(); }; menu.Items.Add(stop); }
        }
        // the Waiting for reply view: the ones that aren't in the cache yet (still sending, or the Sent folder hasn't synced)
        public static FrameworkElement Missing(MainWindow w, List<MailItem> shown)
        {
            var keys = new HashSet<string>(shown.Select(i => i.Key)); var sp = new StackPanel();
            foreach (var f in w.c.E.FollowUpsList().OrderBy(x => x.DueAt))
            {
                var it = w.c.E.ItemOf(f); if (it != null && keys.Contains(it.Key)) continue;
                var ff = f; var dp = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var x = Ui.Ghost(f.Kind == "reply" ? "Stop waiting" : "Cancel reminder", () => { w.c.E.StopFollowUp(ff.Id); w.MailChanged(); w.Show("waiting"); }); x.Padding = new Thickness(8, 3, 8, 3); DockPanel.SetDock(x, Dock.Right); dp.Children.Add(x);
                var t = Ui.Muted("\"" + (string.IsNullOrEmpty(f.Subject) ? "(no subject)" : f.Subject) + "\"" + (string.IsNullOrEmpty(f.To) ? "" : " to " + ShortTo(f.To)) + " - " + (f.IsDue ? "no reply yet" : "reminds you " + When(f.DueAt)) + (f.QueueId != null && w.c.P.Outbox.Any(q => q.Id == ff.QueueId) ? " (still in the Outbox)" : " (not on this PC yet)"), 11.5, 0);
                t.TextTrimming = TextTrimming.CharacterEllipsis; t.TextWrapping = TextWrapping.NoWrap; t.VerticalAlignment = VerticalAlignment.Center; dp.Children.Add(t);
                sp.Children.Add(dp);
            }
            return sp.Children.Count == 0 ? null : sp;
        }
        // the row's chip
        public static Tuple<string, string, string> Chip(Engine e, MailItem m, string page)
        {
            var f = e.FollowUpOf(m); if (f == null) return null;
            if (f.IsDue) return Tuple.Create(f.Kind == "reply" ? "No reply yet" : "Follow up", "Amber", "AmberBg");
            if (page == "waiting" || page == "sent" || page.StartsWith("folder:")) return Tuple.Create((f.Kind == "reply" ? "Waiting - " : "Reminder - ") + f.DueAt.ToString("ddd d MMM"), "Lilac", "LilacBg");
            return null;
        }
    }
}
