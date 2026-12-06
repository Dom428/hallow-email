// Hallow Email 2.1 - share your calendar with a person: View or Edit, through Microsoft Graph (calendarPermission, the
// Calendars.ReadWrite permission the calendar already has) or the Google Calendar ACL (the calendar scope it already has).
// It always shows who and which level and asks first; the current shares are listed with Remove (which asks too).
// CalDAV calendars and calendars On this PC explain that sharing isn't available there. Nothing about it is kept on this PC.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace HallowEmail
{
    public class CalShareEntry { public string Id, Who, Name, Level; public bool Removable = true; }   // Level: view, edit, busy, owner, other

    public static class CalShare
    {
        public static Func<Account, Func<string>> TokenFor = a => () => CalAuth.Token(a);   // tests: fixed tokens
        static string GraphApi { get { return (GraphCalProvider.ApiOverride ?? "https://graph.microsoft.com/v1.0").TrimEnd('/'); } }
        static string GoogleApi { get { return (GoogleCalProvider.ApiOverride ?? "https://www.googleapis.com/calendar/v3").TrimEnd('/'); } }
        static string E(string s) { return Uri.EscapeDataString(s ?? ""); }

        // null = it can be shared; otherwise why not, in plain words
        public static string CantShare(CalCalendar c)
        {
            if (c == null) return "Pick a calendar first.";
            if (c.Kind == "local" || c.Account == null) return "This calendar is only on this PC, so there's nothing to share it from. Make the event in a Google or Microsoft calendar to share it.";
            if (c.Kind == "caldav") return "Sharing isn't available for CalDAV calendars from Hallow Email - your calendar provider's website can share it.";
            if (c.Shared) return "This calendar belongs to someone else - only its owner can share it.";
            if (c.Kind == "birthdays" || c.ReadOnly) return "This calendar is read-only here, so it can't be shared from Hallow Email.";
            if (c.Kind != "graph" && c.Kind != "google") return "Sharing isn't available for this calendar.";
            return null;
        }
        public static string Words(string level) { return level == "edit" ? "Can edit" : level == "view" ? "Can view" : level == "busy" ? "Can see when you're busy" : level == "owner" ? "Owner" : "Other access"; }
        public static string Explain(string level) { return level == "edit" ? "see every event and add, change or delete events" : "see every event and its details, but not change anything"; }

        // ---- list / add / remove; errors come back as plain words in err
        public static List<CalShareEntry> List(Account a, CalCalendar c, out string err)
        {
            err = CantShare(c); var l = new List<CalShareEntry>(); if (err != null) return l;
            try
            {
                if (c.Kind == "graph")
                {
                    var r = CalHttp.Send("GET", GraphApi + "/me/calendars/" + E(c.RemoteId) + "/calendarPermissions", "Bearer " + TokenFor(a)(), null, null, "Accept", "application/json");
                    if (!r.Ok) { err = CalHttp.Err(r, "Microsoft"); return l; }
                    foreach (var x in CalHttp.A(r.Json, "value").OfType<Dictionary<string, object>>())
                    {
                        var em = x.ContainsKey("emailAddress") ? x["emailAddress"] as Dictionary<string, object> : null; var addr = em == null ? null : CalHttp.S(em, "address");
                        var role = (CalHttp.S(x, "role") ?? "").ToLowerInvariant(); var rem = !(x.ContainsKey("isRemovable") && x["isRemovable"] is bool && !(bool)x["isRemovable"]);
                        if (string.IsNullOrEmpty(addr) || !rem) continue;   // "My organization" and other built-in entries
                        l.Add(new CalShareEntry { Id = CalHttp.S(x, "id"), Who = addr.ToLowerInvariant(), Name = em == null ? null : CalHttp.S(em, "name"), Level = role == "write" ? "edit" : role == "read" || role == "limitedread" ? "view" : role == "freebusyread" ? "busy" : role.StartsWith("delegate") ? "edit" : "other" });
                    }
                }
                else
                {
                    var r = CalHttp.Send("GET", GoogleApi + "/calendars/" + E(c.RemoteId) + "/acl", "Bearer " + TokenFor(a)(), null, null, "Accept", "application/json");
                    if (!r.Ok) { err = CalHttp.Err(r, "Google Calendar"); return l; }
                    foreach (var x in CalHttp.A(r.Json, "items").OfType<Dictionary<string, object>>())
                    {
                        var sc = x.ContainsKey("scope") ? x["scope"] as Dictionary<string, object> : null; var type = sc == null ? null : CalHttp.S(sc, "type"); var who = sc == null ? null : CalHttp.S(sc, "value");
                        var role = CalHttp.S(x, "role") ?? "";
                        if ((type != "user" && type != "group") || string.IsNullOrEmpty(who) || string.Equals(who, a.Email, StringComparison.OrdinalIgnoreCase) || role == "none") continue;   // you, the public / domain entries
                        l.Add(new CalShareEntry { Id = CalHttp.S(x, "id"), Who = who.ToLowerInvariant(), Level = role == "writer" ? "edit" : role == "reader" ? "view" : role == "freeBusyReader" ? "busy" : role == "owner" ? "owner" : "other", Removable = role != "owner" || !string.Equals(who, c.RemoteId, StringComparison.OrdinalIgnoreCase) });
                    }
                }
            }
            catch (CalAuthException e) { err = e.Message; }
            catch (Exception e) { err = "Couldn't reach " + (c.Kind == "graph" ? "Microsoft" : "Google Calendar") + " - " + e.Message; }
            return l.OrderBy(x => x.Who).ToList();
        }
        public static bool ValidAddress(string s) { return Regex.IsMatch((s ?? "").Trim(), @"^[^@\s,;<>]+@[^@\s,;<>]+\.[^@\s,;<>]+$"); }
        public static string Add(Account a, CalCalendar c, string who, string level)
        {
            var why = CantShare(c); if (why != null) return why; who = (who ?? "").Trim();
            if (!ValidAddress(who)) return "That isn't an email address.";
            if (string.Equals(who, a.Email, StringComparison.OrdinalIgnoreCase)) return "That's you - the calendar is already yours.";
            try
            {
                CalResp r;
                if (c.Kind == "graph") r = CalHttp.Send("POST", GraphApi + "/me/calendars/" + E(c.RemoteId) + "/calendarPermissions", "Bearer " + TokenFor(a)(),
                    CalHttp.Json(new Dictionary<string, object> { { "emailAddress", new Dictionary<string, object> { { "address", who }, { "name", who } } }, { "role", level == "edit" ? "write" : "read" } }), "application/json", "Accept", "application/json");
                else r = CalHttp.Send("POST", GoogleApi + "/calendars/" + E(c.RemoteId) + "/acl?sendNotifications=true", "Bearer " + TokenFor(a)(),
                    CalHttp.Json(new Dictionary<string, object> { { "role", level == "edit" ? "writer" : "reader" }, { "scope", new Dictionary<string, object> { { "type", "user" }, { "value", who } } } }), "application/json", "Accept", "application/json");
                return r.Ok ? null : CalHttp.Err(r, c.Kind == "graph" ? "Microsoft" : "Google Calendar");
            }
            catch (CalAuthException e) { return e.Message; }
            catch (Exception e) { return "Couldn't reach " + (c.Kind == "graph" ? "Microsoft" : "Google Calendar") + " - " + e.Message; }
        }
        public static string Remove(Account a, CalCalendar c, CalShareEntry s)
        {
            var why = CantShare(c); if (why != null) return why;
            try
            {
                var r = c.Kind == "graph" ? CalHttp.Send("DELETE", GraphApi + "/me/calendars/" + E(c.RemoteId) + "/calendarPermissions/" + E(s.Id), "Bearer " + TokenFor(a)(), null, null)
                                          : CalHttp.Send("DELETE", GoogleApi + "/calendars/" + E(c.RemoteId) + "/acl/" + E(s.Id), "Bearer " + TokenFor(a)(), null, null);
                return r.Ok || r.Status == 404 ? null : CalHttp.Err(r, c.Kind == "graph" ? "Microsoft" : "Google Calendar");
            }
            catch (CalAuthException e) { return e.Message; }
            catch (Exception e) { return "Couldn't reach " + (c.Kind == "graph" ? "Microsoft" : "Google Calendar") + " - " + e.Message; }
        }

        // ---- the window: who has it, Remove; add a person with View / Edit (asks first)
        public static List<CalShareEntry> SnapEntries;   // --snap: made-up shares
        public static Window Make(MainWindow w, CalCalendar c)
        {
            var win = Dialogs.Make("Hallow Email", 520, w); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = sp;
            sp.Children.Add(Ui.T("Share " + (c == null ? "a calendar" : c.Name), 15, true, null, 4));
            var a = c == null ? null : w.c.P.Find(c.Account);
            var why = CantShare(c);
            if (why != null)
            {
                sp.Children.Add(Ui.Muted(why, 12.5, 8));
                var close = Ui.Btn("Close", () => win.Close(), true); close.HorizontalAlignment = HorizontalAlignment.Right; close.Margin = new Thickness(0, 10, 0, 0); sp.Children.Add(close);
                return win;
            }
            sp.Children.Add(Ui.Muted((a != null ? a.Display + " - " : "") + (c.Kind == "graph" ? "shared through Microsoft 365 / Outlook." : "shared through Google Calendar.") + " The person gets an email from " + (c.Kind == "graph" ? "Microsoft" : "Google") + " about it.", 12, 12));
            sp.Children.Add(Ui.Caps("Shared with")); sp.Children.Add(new Border { Height = 6 });
            var list = new StackPanel(); sp.Children.Add(list);
            var status = Ui.Muted("", 11.5); status.Margin = new Thickness(0, 6, 0, 0);
            Action load = null;
            Action<List<CalShareEntry>, string> show = (l, err) =>
            {
                list.Children.Clear();
                if (err != null) { var t = Ui.T(err, 12, false, Ui.R("Red")); t.TextWrapping = TextWrapping.Wrap; list.Children.Add(t); return; }
                if (l.Count == 0) { list.Children.Add(Ui.Muted("Nobody yet - only you can see this calendar.", 12)); return; }
                foreach (var s in l)
                {
                    var ss = s; var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                    if (s.Removable) { var rm = Ui.Ghost("Remove", () => RemoveAsk(w, win, a, c, ss, load), "Stop sharing with " + s.Who + " (asks first)"); DockPanel.SetDock(rm, Dock.Right); row.Children.Add(rm); }
                    var lv = Ui.Pill(Words(s.Level), s.Level == "edit" ? "Amber" : "Muted", s.Level == "edit" ? "AmberBg" : "PanelHi"); lv.VerticalAlignment = VerticalAlignment.Center; lv.Margin = new Thickness(8, 0, 4, 0); DockPanel.SetDock(lv, Dock.Right); row.Children.Add(lv);
                    var who = Ui.T(string.IsNullOrEmpty(s.Name) || s.Name == s.Who ? s.Who : s.Name + "  <" + s.Who + ">", 12.5); who.VerticalAlignment = VerticalAlignment.Center; who.TextTrimming = TextTrimming.CharacterEllipsis; row.Children.Add(who);
                    System.Windows.Automation.AutomationProperties.SetName(row, s.Who + ": " + Words(s.Level));
                    list.Children.Add(row);
                }
            };
            load = () =>
            {
                if (Snap.On || SnapEntries != null) { show(SnapEntries ?? new List<CalShareEntry>(), null); return; }
                list.Children.Clear(); list.Children.Add(Ui.Muted("Asking " + (c.Kind == "graph" ? "Microsoft" : "Google") + "...", 12));
                Task.Factory.StartNew(() => { string err; var l = List(a, c, out err); return Tuple.Create(l, err); }).ContinueWith(t => show(t.Result.Item1, t.Result.Item2), TaskScheduler.FromCurrentSynchronizationContext());
            };
            load();
            var cap = Ui.Caps("Share with someone"); cap.Margin = new Thickness(0, 16, 0, 6); sp.Children.Add(cap);
            var who2 = Ui.Field(""); System.Windows.Automation.AutomationProperties.SetName(who2, "Their email address"); who2.ToolTip = "Their email address";
            var lvl = new ComboBox { Style = Ui.S("Combo"), Width = 120, Margin = new Thickness(8, 0, 0, 0) }; System.Windows.Automation.AutomationProperties.SetName(lvl, "What they can do");
            lvl.Items.Add(new ComboBoxItem { Content = "Can view", Tag = "view", Style = Ui.S("ComboItem") }); lvl.Items.Add(new ComboBoxItem { Content = "Can edit", Tag = "edit", Style = Ui.S("ComboItem") }); lvl.SelectedIndex = 0;
            var add = new DockPanel(); DockPanel.SetDock(lvl, Dock.Right); add.Children.Add(lvl); add.Children.Add(who2); sp.Children.Add(add);
            sp.Children.Add(status);
            var bar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            bar.Children.Add(Ui.Btn("Close", () => win.Close()));
            var share = Ui.Btn("Share...", () =>
            {
                var addr = who2.Text.Trim(); var level = (string)((ComboBoxItem)lvl.SelectedItem).Tag;
                if (!ValidAddress(addr)) { status.Text = "Type their email address."; status.Foreground = Ui.R("Red"); return; }
                if (!Dialogs.Confirm(win, "Share " + c.Name + " with " + addr + "?", addr + " will " + (level == "edit" ? "be able to " : "be able to ") + Explain(level) + " (" + Words(level) + "). " + (c.Kind == "graph" ? "Microsoft" : "Google") + " emails them an invitation. You can remove it here at any time.", level == "edit" ? "Share - can edit" : "Share - can view", false)) return;
                status.Text = "Sharing..."; status.Foreground = Ui.R("Muted");
                if (Snap.On) return;
                Task.Factory.StartNew(() => Add(a, c, addr, level)).ContinueWith(t =>
                {
                    if (t.Result != null) { status.Text = t.Result; status.Foreground = Ui.R("Red"); return; }
                    status.Text = "Shared with " + addr + " (" + Words(level) + ")."; status.Foreground = Ui.R("Green"); who2.Text = ""; w.Say("Shared " + c.Name + " with " + addr + "."); load();
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }, true, "Asks first, showing who and what they can do");
            share.Margin = new Thickness(0); bar.Children.Add(share);
            sp.Children.Add(bar);
            return win;
        }
        static void RemoveAsk(MainWindow w, Window win, Account a, CalCalendar c, CalShareEntry s, Action reload)
        {
            if (!Dialogs.Confirm(win, "Stop sharing " + c.Name + " with " + s.Who + "?", s.Who + " (" + Words(s.Level).ToLowerInvariant() + ") won't see this calendar any more.", "Stop sharing", true)) return;
            if (Snap.On) return;
            Task.Factory.StartNew(() => Remove(a, c, s)).ContinueWith(t => { if (t.Result != null) w.Say(t.Result); else w.Say("Stopped sharing " + c.Name + " with " + s.Who + "."); reload(); }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        public static void Open(MainWindow w, CalCalendar c) { Make(w, c).ShowDialog(); }
        // the calendar's More menu: pick which one
        public static void Pick(MainWindow w)
        {
            var s = Cal.Current; if (s == null) return;
            var cals = s.Calendars().Where(x => !x.Shared && x.Kind != "birthdays").ToList();
            var own = cals.Where(x => CantShare(x) == null).ToList();
            if (own.Count == 1) { Open(w, own[0]); return; }
            var dw = Dialogs.Make("Hallow Email", 400, w); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; dw.Content = sp;
            sp.Children.Add(Ui.T("Share which calendar?", 15, true, null, 8));
            foreach (var c in cals) { var cc = c; var b = TemplatesPage.Row(); var dp = new DockPanel(); dp.Children.Add(CalUi.Dot(c.Color)); var t = Ui.T("  " + c.Name + (CantShare(c) != null ? "  (can't be shared)" : ""), 12.5, false, Ui.R(CantShare(c) != null ? "Muted" : "Text")); dp.Children.Add(t); b.Content = dp; b.Click += (o, e) => { dw.Close(); Open(w, cc); }; sp.Children.Add(b); }
            var cn = Ui.Btn("Cancel", () => dw.Close()); cn.HorizontalAlignment = HorizontalAlignment.Right; cn.Margin = new Thickness(0, 10, 0, 0); sp.Children.Add(cn);
            dw.ShowDialog();
        }
    }
}
