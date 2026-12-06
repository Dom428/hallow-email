// Hallow Email 1.8 - meetings you organise. The event editor has People: add them (your contacts are suggested), required or optional,
// and see who said yes / maybe / no / nothing yet. Saving asks before anything goes out and shows who it goes to:
//  - Google and Microsoft calendars create the meeting with its attendees on the server, and the server sends the invitations, updates
//    and cancellations (Google: sendUpdates=all; Microsoft: attendees + the cancel action).
//  - Other calendars (CalDAV, On this PC) send an iTIP email (METHOD:REQUEST with ORGANIZER / ATTENDEE / SEQUENCE) from your account,
//    an update when the meeting changes (SEQUENCE goes up), and METHOD:CANCEL when it's deleted or someone is taken off.
//  - Answers (METHOD:REPLY) that arrive by mail update the attendee's status on the event.
// Also: "Email attendees", "Send invite" from Find a time, and meeting rooms with free / busy for Microsoft 365 (Place.Read.All, asked for
// only when you add a room; hidden where the organisation has no room list).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MimeKit;

namespace HallowEmail
{
    public static class Meetings
    {
        public static bool Native(CalCalendar cal) { return cal != null && (cal.Kind == "google" || cal.Kind == "graph"); }
        public static bool Organising(CalEvent e) { return e != null && e.Invite && e.Attendees.Count > 0; }
        public static string StatusWord(string s) { return s == "ACCEPTED" ? "Accepted" : s == "TENTATIVE" ? "Maybe" : s == "DECLINED" ? "Declined" : s == "DELEGATED" ? "Delegated" : "No answer"; }
        static string StatusKey(string s) { return s == "ACCEPTED" ? "Green" : s == "TENTATIVE" ? "Amber" : s == "DECLINED" ? "Red" : "Muted"; }
        public static string Summary(List<CalPerson> l)
        {
            var p = l.Where(x => !x.Room).ToList(); if (p.Count == 0) return null;
            var bits = new List<string>(); Action<string, string> add = (st, w) => { var n = p.Count(x => (x.Status ?? "NEEDS-ACTION") == st); if (n > 0) bits.Add(n + " " + w); };
            add("ACCEPTED", "accepted"); add("TENTATIVE", "maybe"); add("DECLINED", "declined"); add("NEEDS-ACTION", "no answer");
            return string.Join(", ", bits);
        }
        public static CalPerson Copy(CalPerson x) { return new CalPerson { Email = x.Email, Name = x.Name, Status = x.Status, Optional = x.Optional, Room = x.Room }; }
        public static List<CalPerson> Parse(Profile p, string text, List<CalPerson> have)
        {
            var r = new List<CalPerson>();
            foreach (var part in (text ?? "").Split(',', ';', '\n').Select(x => x.Trim()).Where(x => x.Length > 0))
            {
                InternetAddressList l; string addr = null, name = null;
                if (InternetAddressList.TryParse(part, out l) && l.Mailboxes.Any()) { var mb = l.Mailboxes.First(); addr = mb.Address; name = string.IsNullOrWhiteSpace(mb.Name) ? null : mb.Name; }
                else if (p != null) { var ct = Contacts.Suggest(p, part, 1).FirstOrDefault(); if (ct != null && ct.Contact != null) { addr = ct.Email; name = ct.Contact.Name; } }
                if (addr == null || !Contacts.Valid(addr)) continue;
                addr = addr.ToLowerInvariant();
                if (have.Any(x => x.Email == addr) || r.Any(x => x.Email == addr)) continue;
                if (name == null && p != null) { lock (p) { var ct = p.Contacts.FirstOrDefault(c => c.Has(addr)); if (ct != null) name = ct.Name; } }
                r.Add(new CalPerson { Email = addr, Name = name, Status = "NEEDS-ACTION" });
            }
            return r;
        }

        // ---- the editor's People section
        public static FrameworkElement Panel(Window win, EventEditor.Form f, CalEvent ev, CalCalendar cal, Profile p, bool ro, Canvas layer)
        {
            f.People = ev.Attendees.Select(Copy).ToList();
            var box = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            var head = new DockPanel(); var sum = Ui.Muted("", 11.5); sum.HorizontalAlignment = HorizontalAlignment.Right; DockPanel.SetDock(sum, Dock.Right); head.Children.Add(sum);
            head.Children.Add(Ui.Muted("People", 11.5, 4)); box.Children.Add(head);
            var list = new StackPanel(); box.Children.Add(list);
            Action draw = null;
            draw = () =>
            {
                list.Children.Clear(); var s = Summary(f.People); sum.Text = s ?? "";
                foreach (var x in f.People)
                {
                    var xx = x; var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                    var right = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(right, Dock.Right);
                    if (!xx.Room) { var st = Ui.Pill(StatusWord(xx.Status), StatusKey(xx.Status), "PanelHi"); st.Margin = new Thickness(6, 0, 4, 0); right.Children.Add(st); }
                    if (!ro && !xx.Room)
                    {
                        var opt = Ui.Ghost(xx.Optional ? "Optional" : "Required", () => { xx.Optional = !xx.Optional; draw(); }, "Required or optional - click to change"); opt.Padding = new Thickness(6, 2, 6, 2); opt.FontSize = 11.5; right.Children.Add(opt);
                    }
                    if (!ro) { var rm = Ui.IconBtn("Cancel", () => { f.People.Remove(xx); draw(); }, "Take " + (xx.Name ?? xx.Email) + " off"); rm.Padding = new Thickness(6, 4, 6, 4); right.Children.Add(rm); }
                    row.Children.Add(right);
                    var who = Ui.T((xx.Room ? "Room: " : "") + (string.IsNullOrWhiteSpace(xx.Name) ? xx.Email : xx.Name), 12.5); who.VerticalAlignment = VerticalAlignment.Center; who.TextTrimming = TextTrimming.CharacterEllipsis;
                    if (!string.IsNullOrWhiteSpace(xx.Name)) who.ToolTip = xx.Email;
                    row.Children.Add(who); list.Children.Add(row);
                }
            };
            draw();
            if (!ro)
            {
                f.AddPeople = Ui.Field(""); f.AddPeople.ToolTip = "Names or addresses, separated by commas - your contacts are suggested";
                System.Windows.Automation.AutomationProperties.SetName(f.AddPeople, "Add people");
                if (layer != null) new AutoComplete(f.AddPeople, layer, (typed, skip) => Contacts.Suggest(p, typed, 6, skip));
                Action add = () => { var more = Parse(p, f.AddPeople.Text, f.People); if (more.Count == 0) return; f.People.AddRange(more); f.AddPeople.Text = ""; draw(); };
                f.AddPeople.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) { add(); e.Handled = true; } };
                f.AddPeople.LostKeyboardFocus += (s, e) => { if (!string.IsNullOrWhiteSpace(f.AddPeople.Text) && f.AddPeople.Text.TrimEnd().EndsWith(",")) add(); };
                var addBtn = Ui.Btn("Add", add); addBtn.Margin = new Thickness(8, 0, 0, 0);
                var ar = new DockPanel { Margin = new Thickness(0, 4, 0, 0) }; DockPanel.SetDock(addBtn, Dock.Right); ar.Children.Add(addBtn); ar.Children.Add(f.AddPeople); box.Children.Add(ar);
                f.AddPending = add;
                var extra = new WrapPanel { Margin = new Thickness(-8, 4, 0, 0) };
                var mw = win.Owner as MainWindow ?? (Application.Current == null ? null : Application.Current.MainWindow as MainWindow);
                if (ev.Attendees.Count > 0 && mw != null) extra.Children.Add(Ui.Ghost("Email attendees", () => EmailAttendees(mw, ev, f.People), "Write to everyone on this meeting"));
                var acc = cal == null || p == null ? null : p.Find(cal.Account);
                if (acc != null && Rooms.Can(acc)) extra.Children.Add(Ui.Ghost("Add a room...", () => { var r = Rooms.Pick(win, acc, f); if (r != null && !f.People.Any(x => x.Email == r.Email)) { f.People.Add(r); draw(); } }, "Book a meeting room (Microsoft 365)"));
                if (extra.Children.Count > 0) box.Children.Add(extra);
                f.RedrawPeople = draw;
            }
            return box;
        }

        // ---- before / after the editor saves
        public static string[] LastAsk;
        public class Plan { public string Send; public List<CalPerson> Removed = new List<CalPerson>(); public Account From; public bool Native; }
        static bool Changed(CalEvent before, CalEvent after) { return before.Start != after.Start || before.End != after.End || before.Summary != after.Summary || before.Location != after.Location || before.AllDay != after.AllDay || before.TzId != after.TzId || (before.Rrule ?? "") != (after.Rrule ?? "") || before.Description != after.Description; }
        public static Account Sender(Profile p, CalCalendar cal) { if (p == null) return null; var a = cal == null ? null : p.Find(cal.Account); return a ?? p.Accounts.FirstOrDefault(x => !x.Off); }
        static string Names(List<CalPerson> l) { var s = string.Join(", ", l.Take(5).Select(x => string.IsNullOrWhiteSpace(x.Name) ? x.Email : x.Name + " <" + x.Email + ">")); return l.Count > 5 ? s + " and " + (l.Count - 5) + " more" : s; }
        // null = don't save (the user said no)
        public static Plan Ask(Window win, Profile p, CalStore s, CalEvent before, CalEvent after, List<CalPerson> people, string calendarId)
        {
            var plan = new Plan { Send = "none" }; if (people == null) return plan;
            var cal = s.Calendar(calendarId); plan.Native = Native(cal); plan.From = Sender(p, cal);
            bool mine = before == null || CalUi.IsMine(before, p == null ? new List<Account>() : p.Accounts);
            if (!mine) return plan;
            var was = before == null ? new List<CalPerson>() : before.Attendees;
            plan.Removed = was.Where(x => !people.Any(y => y.Email == x.Email)).ToList();
            var added = people.Where(x => !was.Any(y => y.Email == x.Email)).ToList();
            if (people.Count == 0 && plan.Removed.Count == 0) return plan;
            if (plan.From == null && !plan.Native) { if (people.Count > 0) Dialogs.Info(win, "No account to send from", "Add a mail account first - invitations go out from it."); return people.Count > 0 ? null : plan; }
            string title, text, ok;
            var invited = before != null && before.Invite;
            if (!invited && people.Count > 0) { plan.Send = "request"; title = "Send the invitation to " + people.Count + (people.Count == 1 ? " person?" : " people?"); text = "To: " + Names(people) + "\n\n" + (plan.Native ? "The meeting goes on your " + (cal.Kind == "google" ? "Google" : "Microsoft") + " calendar with them on it, and " + (cal.Kind == "google" ? "Google" : "Microsoft") + " emails each of them the invitation." : "Each of them gets an email invitation from " + plan.From.Email + " that their calendar app can add."); ok = "Save and send"; }
            else if (invited && (added.Count > 0 || plan.Removed.Count > 0 || Changed(before, after)))
            {
                plan.Send = "update"; var to = people.ToList();
                title = people.Count == 0 ? "Tell " + plan.Removed.Count + (plan.Removed.Count == 1 ? " person" : " people") + " they're off the meeting?" : "Send the update to " + to.Count + (to.Count == 1 ? " person?" : " people?");
                text = (to.Count > 0 ? "To: " + Names(to) : "") + (plan.Removed.Count > 0 ? (to.Count > 0 ? "\n" : "") + "Cancelled for: " + Names(plan.Removed) : "") + "\n\nThey're told what changed (" + (plan.Native ? (cal.Kind == "google" ? "Google" : "Microsoft") + " sends it" : "an email from " + plan.From.Email) + ").";
                ok = "Save and send";
            }
            else return plan;
            LastAsk = new[] { title, text, ok };   // the snapshots show this confirmation
            if (!Dialogs.Confirm(win, title, text, ok, false)) return null;
            return plan;
        }
        public static void Done(Window win, Controller c, CalStore s, CalEvent master, Plan plan)
        {
            if (plan == null || plan.Send == "none") return;
            lock (s.Lock)
            {
                master.Invite = master.Attendees.Count > 0 || plan.Removed.Count > 0;
                if (!plan.Native && plan.From != null) { master.Organizer = plan.From.Email.ToLowerInvariant(); master.OrganizerName = plan.From.Name; }
                if (plan.Send == "update") master.Sequence++;
                foreach (var x in master.Attendees) if (x.Status == null) x.Status = "NEEDS-ACTION";
            }
            s.Update(master, false);
            if (plan.Native) { Say(win, plan.Send == "request" ? "Saved - " + (s.Calendar(master.CalendarId).Kind == "google" ? "Google" : "Microsoft") + " is sending the invitations." : "Saved - the update goes out with the next sync."); return; }
            var ex = s.ExceptionsOf(master); int sent = 0;
            if (master.Attendees.Count > 0) { Queue(c, plan.From, master, ex, "REQUEST", master.Attendees, plan.Send == "update"); sent += master.Attendees.Count; }
            if (plan.Removed.Count > 0) Queue(c, plan.From, master, ex, "CANCEL", plan.Removed, true);
            Say(win, (plan.Send == "request" ? "Invitation" : "Update") + " sent to " + sent + (sent == 1 ? " person" : " people") + (plan.Removed.Count > 0 ? ", cancellation to " + plan.Removed.Count : "") + " (in the Outbox for a moment).");
        }
        static void Say(Window win, string t) { var mw = (win == null ? null : win.Owner as MainWindow) ?? (Application.Current == null ? null : Application.Current.MainWindow as MainWindow); if (mw != null) mw.Say(t); }

        // ---- the iTIP email
        public static MimeMessage Message(Account from, CalEvent master, List<CalEvent> exceptions, string method, List<CalPerson> to, bool update)
        {
            var m = master.Copy(); m.Organizer = from.Email.ToLowerInvariant(); m.OrganizerName = from.Name; m.Invite = true;
            if (method == "CANCEL") { m.Status = "CANCELLED"; m.Attendees = to.Select(Copy).ToList(); }
            var ics = CalIcs.ToIcs(m, method == "CANCEL" ? null : exceptions, method);
            var msg = new MimeMessage(); msg.From.Add(new MailboxAddress(from.Name ?? "", from.Email));
            foreach (var x in to.Where(x => !x.Optional)) msg.To.Add(new MailboxAddress(x.Name ?? "", x.Email));
            foreach (var x in to.Where(x => x.Optional)) msg.Cc.Add(new MailboxAddress(x.Name ?? "", x.Email));
            if (msg.To.Count == 0 && msg.Cc.Count > 0) { foreach (var a in msg.Cc.Mailboxes.ToList()) msg.To.Add(a); msg.Cc.Clear(); }
            var when = When(master);
            msg.Subject = (method == "CANCEL" ? "Cancelled: " : update ? "Updated invitation: " : "Invitation: ") + (string.IsNullOrEmpty(master.Summary) ? "(no title)" : master.Summary) + " @ " + when;
            msg.Date = DateTimeOffset.Now; msg.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId();
            var text = new StringBuilder();
            text.Append(method == "CANCEL" ? "This meeting has been cancelled.\n\n" : update ? "This meeting has changed.\n\n" : "You're invited.\n\n");
            text.Append(master.Summary ?? "(no title)").Append("\nWhen: ").Append(when);
            if (!string.IsNullOrEmpty(master.Location)) text.Append("\nWhere: ").Append(master.Location);
            var ppl = master.Attendees.Where(x => !x.Room).ToList(); if (ppl.Count > 0 && method != "CANCEL") text.Append("\nWho: ").Append(string.Join(", ", ppl.Select(x => string.IsNullOrWhiteSpace(x.Name) ? x.Email : x.Name)));
            if (!string.IsNullOrEmpty(master.Description)) text.Append("\n\n").Append(master.Description);
            text.Append("\n\nOrganised by ").Append(string.IsNullOrWhiteSpace(from.Name) ? from.Email : from.Name + " <" + from.Email + ">").Append(".\n");
            var alt = new MultipartAlternative();
            alt.Add(new TextPart("plain") { Text = text.ToString() });
            var cal = new TextPart("calendar") { Text = ics }; cal.ContentType.Parameters.Add("method", method); cal.ContentType.Charset = "utf-8";
            alt.Add(cal);
            var mixed = new Multipart("mixed"); mixed.Add(alt);
            var file = new MimePart("application", "ics") { Content = new MimeContent(new System.IO.MemoryStream(Encoding.UTF8.GetBytes(ics))), ContentDisposition = new ContentDisposition(ContentDisposition.Attachment), ContentTransferEncoding = ContentEncoding.Base64, FileName = method == "CANCEL" ? "cancel.ics" : "invite.ics" };
            mixed.Add(file);
            msg.Body = mixed;
            return msg;
        }
        static string When(CalEvent e)
        {
            var ci = CultureInfo.InvariantCulture;
            if (e.AllDay) return e.StartWall.ToString("ddd d MMM yyyy", ci) + (e.Repeats ? " (" + Cal.Describe(e) + ")" : "");
            var z = Cal.ZoneOf(e); var tz = e.TzId == null ? Cal.Zone.StandardName : e.TzId;
            return e.StartWall.ToString("ddd d MMM yyyy HH:mm", ci) + " - " + e.EndWall.ToString(e.EndWall.Date == e.StartWall.Date ? "HH:mm" : "ddd d MMM HH:mm", ci) + " (" + tz + ")" + (e.Repeats ? ", " + Cal.Describe(e) : "");
        }
        public static Func<Account, MimeMessage, Queued> QueueOverride;   // tests
        public static void Queue(Controller c, Account from, CalEvent master, List<CalEvent> ex, string method, List<CalPerson> to, bool update)
        {
            if (to.Count == 0) return;
            var msg = Message(from, master, ex, method, to, update);
            if (QueueOverride != null) { QueueOverride(from, msg); return; }
            c.E.Queue(from, msg, DateTime.Now.AddSeconds(Math.Max(3, c.S.UndoSeconds)), true);
        }
        // the meeting is deleted (whole series): tell everyone (asks first). false = don't delete
        public static bool AskCancel(Window win, Controller c, CalStore s, CalEvent master)
        {
            if (!Organising(master) || c == null || !CalUi.IsMine(master, c.P.Accounts)) return true;
            var cal = s.Calendar(master.CalendarId); var native = Native(cal); var from = Sender(c.P, cal);
            var ppl = master.Attendees.ToList();
            if (!Dialogs.Confirm(win, "Cancel the meeting for " + ppl.Count + (ppl.Count == 1 ? " person?" : " people?"), "To: " + Names(ppl) + "\n\n" + (native ? (cal.Kind == "google" ? "Google" : "Microsoft") + " tells them it's cancelled." : "Each of them gets a cancellation email from " + (from == null ? "your account" : from.Email) + "."), "Cancel meeting", true)) return false;
            if (!native && from != null) { lock (s.Lock) master.Sequence++; Queue(c, from, master, null, "CANCEL", ppl, true); }
            return true;
        }

        // ---- answers: an attendee's REPLY by mail
        public static string TakeReply(CalStore s, string icsText)
        {
            if (s == null) return null;
            var items = CalIcs.Parse(icsText); if (items.Count == 0 || items[0].Master == null) return null;
            var r = items[0].Master; if (r.Attendees.Count == 0) return null;
            CalEvent cur; lock (s.Lock) cur = s.Data.Events.FirstOrDefault(e => e.Uid == r.Uid && e.MasterId == null && !e.PendingDelete);
            if (cur == null) return null;
            var said = new List<string>();
            lock (s.Lock)
                foreach (var a in r.Attendees)
                {
                    var x = cur.Attendees.FirstOrDefault(y => string.Equals(y.Email, a.Email, StringComparison.OrdinalIgnoreCase)); if (x == null) continue;   // only people on the meeting
                    var st = (a.Status ?? "NEEDS-ACTION").ToUpperInvariant(); if (x.Status == st) continue;
                    x.Status = st; said.Add((string.IsNullOrWhiteSpace(x.Name) ? x.Email : x.Name) + " " + (st == "ACCEPTED" ? "accepted" : st == "TENTATIVE" ? "said maybe to" : st == "DECLINED" ? "declined" : "answered"));
                }
            if (said.Count == 0) return null;
            s.Save(); s.Fire();
            return string.Join(", ", said) + " \"" + cur.Summary + "\"";
        }

        // ---- compose to everyone on it
        public static void EmailAttendees(MainWindow w, CalEvent ev, List<CalPerson> people)
        {
            var c = w.c; var mine = new HashSet<string>(c.P.Accounts.Select(x0 => (x0.Email ?? "").ToLowerInvariant()));
            var to = (people ?? ev.Attendees).Where(x => !x.Room && !mine.Contains(x.Email)).Select(x => string.IsNullOrWhiteSpace(x.Name) ? x.Email : new MailboxAddress(x.Name, x.Email).ToString()).ToList();
            var a = c.P.Accounts.FirstOrDefault(); if (a == null) return;
            var st = new ComposeState { Account = a.Id, From = a.Email, To = string.Join(", ", to), Subject = ev.Summary ?? "" };
            new ComposeWindow(c, st).Show();
        }
        // Find a time > Send invite: a new event at that time with those people (saving it asks before sending)
        public static void InviteFrom(MainWindow w, DateTime start, DateTime end, List<string> people)
        {
            var s = Cal.Current; if (s == null) return;
            var cal = s.Calendar(EventEditor.LastCalendar ?? "") ?? s.Calendars().FirstOrDefault(x => !x.ReadOnly && x.Account != null) ?? s.Calendar("local");
            var fresh = new CalEvent { Summary = "", CalendarId = cal.Id, StartWall = start, EndWall = end, Reminders = new List<int> { 15 } };
            foreach (var p in people) fresh.Attendees.Add(new CalPerson { Email = p.ToLowerInvariant(), Status = "NEEDS-ACTION", Name = NameOf(w.c.P, p) });
            EventEditor.Open(w, s, null, fresh);
        }
        static string NameOf(Profile p, string addr) { lock (p) { var c = p.Contacts.FirstOrDefault(x => x.Has(addr)); return c == null ? null : c.Name; } }

        // ---- Google / Microsoft: the attendees go with the event
        public static void Decorate(Dictionary<string, object> d, CalEvent e, string kind)
        {
            if (e.Categories != null && kind == "graph") d["categories"] = e.Categories.ToArray();
            if (!Organising(e)) return;
            if (kind == "graph")
                d["attendees"] = e.Attendees.Select(x => new Dictionary<string, object> { { "emailAddress", new Dictionary<string, object> { { "address", x.Email }, { "name", x.Name ?? x.Email } } }, { "type", x.Room ? "resource" : x.Optional ? "optional" : "required" } }).ToArray();
            else
                d["attendees"] = e.Attendees.Select(x => { var a = new Dictionary<string, object> { { "email", x.Email } }; if (!string.IsNullOrWhiteSpace(x.Name)) a["displayName"] = x.Name; if (x.Optional) a["optional"] = true; if (x.Room) a["resource"] = true; return a; }).ToArray();
        }
    }

    // ---- meeting rooms (Microsoft 365): the organisation's room list and whether each is free then
    public static class Rooms
    {
        public static readonly FeatureAuth Auth = new FeatureAuth("rrt", "meeting rooms", "the event editor > Add a room...")
        {
            Microsoft = FeatureAuth.M("rooms-microsoft", "https://graph.microsoft.com/Place.Read.All", "In the Microsoft Entra app registration you made for mail: API permissions > Add a permission > Microsoft Graph > Delegated > Place.Read.All (an admin may need to approve it).")
        };
        public static readonly FeatureSpec Spec = new FeatureSpec { Name = "Meeting rooms", Button = "Add a room...", Thing = "your organisation's meeting rooms", MicrosoftPerm = "see your organisation's rooms (Place.Read.All)", Auth = Auth,
            IsOn = a => Auth.Granted(a), SetOn = (a, on) => { }, TurnOff = (c, a) => Auth.Forget(a), State = a => null };
        static readonly HashSet<string> none = new HashSet<string>();   // accounts whose organisation lists no rooms: the button hides
        public static Func<Account, string> TokenOverride;   // tests
        public static bool Can(Account a) { lock (none) return a != null && (GraphMail.Is(a) || a.Preset == "m365") && a.Auth == OAuth.Microsoft.Id && !none.Contains(a.Id); }
        public class Room { public string Email, Name; public int Capacity; public string Status; }
        public static List<Room> List(Account a, out string err)
        {
            err = null; var r = new List<Room>();
            try
            {
                var tk = TokenOverride != null ? TokenOverride(a) : Auth.Token(a);
                var resp = CalHttp.Send("GET", FreeBusy.GraphApi + "/places/microsoft.graph.room?$top=100", "Bearer " + tk, null, null, "Accept", "application/json");
                if (resp.Status == 403 || resp.Status == 404 || resp.Status == 400) { lock (none) none.Add(a.Id); err = "Your organisation doesn't list meeting rooms that Hallow Email can see."; return r; }
                if (!resp.Ok) { err = CalHttp.Err(resp, "Microsoft 365"); return r; }
                foreach (var x in CalHttp.A(resp.Json, "value")) { int cap; int.TryParse(CalHttp.S(x, "capacity"), out cap); var em = CalHttp.S(x, "emailAddress"); if (!string.IsNullOrEmpty(em)) r.Add(new Room { Email = em.ToLowerInvariant(), Name = CalHttp.S(x, "displayName") ?? em, Capacity = cap }); }
                if (r.Count == 0) { lock (none) none.Add(a.Id); err = "Your organisation has no meeting rooms listed."; }
            }
            catch (Exception x) { err = x.Message; }
            return r;
        }
        // free / busy at that time (the calendar's own access: getSchedule)
        public static void Check(Account a, List<Room> rooms, DateTime startLocal, DateTime endLocal)
        {
            try
            {
                var av = FreeBusy.Graph(a, rooms.Select(x => x.Email).ToList(), Cal.ToUtc(startLocal, Cal.Zone).UtcDateTime, Cal.ToUtc(endLocal, Cal.Zone).UtcDateTime);
                foreach (var rm in rooms) { var v = av.FirstOrDefault(x => string.Equals(x.Who, rm.Email, StringComparison.OrdinalIgnoreCase)); rm.Status = v == null || v.Error != null ? "unknown" : FreeBusy.IsBusy(v, startLocal, endLocal) ? "busy" : "free"; }
            }
            catch { foreach (var rm in rooms) rm.Status = "unknown"; }
        }
        public static CalPerson Pick(Window owner, Account a, EventEditor.Form f)
        {
            if (!Auth.Granted(a) && TokenOverride == null) { var mw = owner.Owner as MainWindow; FeatureWindow.Make(owner, mw == null ? null : mw.c, a, Spec).ShowDialog(); if (!Auth.Granted(a)) return null; }
            DateTime s, e; if (!EventEditor.Times(f, out s, out e)) { s = Cal.Now; e = s.AddHours(1); }
            string err; var rooms = List(a, out err);
            if (rooms.Count == 0) { Dialogs.Info(owner, "No rooms", err ?? "No rooms found."); return null; }
            Check(a, rooms, s, e);
            return Window(owner, rooms, s, e);
        }
        public static Func<List<Room>, Room> AutoPick;   // tests
        public static CalPerson Window(Window owner, List<Room> rooms, DateTime s, DateTime e)
        {
            if (AutoPick != null) { var r0 = AutoPick(rooms); return r0 == null ? null : new CalPerson { Email = r0.Email, Name = r0.Name, Room = true, Status = "NEEDS-ACTION" }; }
            var win = Make(owner, rooms, s, e); CalPerson pick = null; win.Tag = null; win.ShowDialog();
            var rr = win.Tag as Room; if (rr != null) pick = new CalPerson { Email = rr.Email, Name = rr.Name, Room = true, Status = "NEEDS-ACTION" };
            return pick;
        }
        public static Window Make(Window owner, List<Room> rooms, DateTime s, DateTime e)
        {
            var win = Dialogs.Make("Hallow Email", 460, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = sp;
            sp.Children.Add(Ui.T("Add a room", 15, true, null, 4));
            sp.Children.Add(Ui.Muted(s.ToString("ddd d MMM, HH:mm", CultureInfo.InvariantCulture) + " - " + e.ToString("HH:mm", CultureInfo.InvariantCulture) + ". Free rooms first.", 12, 10));
            foreach (var r in rooms.OrderBy(x => x.Status == "free" ? 0 : x.Status == "unknown" ? 1 : 2).ThenBy(x => x.Name))
            {
                var rr = r; var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var b = Ui.Btn("Add", () => { win.Tag = rr; win.Close(); }); b.Margin = new Thickness(8, 0, 0, 0); b.IsEnabled = rr.Status != "busy"; DockPanel.SetDock(b, Dock.Right); row.Children.Add(b);
                var st = Ui.Pill(rr.Status == "free" ? "Free" : rr.Status == "busy" ? "Busy" : "Unknown", rr.Status == "free" ? "Green" : rr.Status == "busy" ? "Red" : "Muted", "PanelHi"); DockPanel.SetDock(st, Dock.Right); row.Children.Add(st);
                var t = Ui.T(rr.Name + (rr.Capacity > 0 ? "  (" + rr.Capacity + " seats)" : ""), 12.5); t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; row.Children.Add(t);
                sp.Children.Add(row);
            }
            var close = Ui.Btn("Cancel", () => win.Close()); close.HorizontalAlignment = HorizontalAlignment.Right; close.Margin = new Thickness(0, 10, 0, 0); sp.Children.Add(close);
            return win;
        }
    }
}
