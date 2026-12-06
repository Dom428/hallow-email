// Hallow Email 1.9 - online meetings: Teams / Zoom / Google Meet / Webex / Jitsi join links found in events and invites (the event's
// own join link from Microsoft 365 or Google, the location, the notes, an invite's X-MICROSOFT-SKYPETEAMSMEETINGURL / X-GOOGLE-CONFERENCE),
// a Join button in Next up, on the event, in the 10-minute heads-up and in reminder notes - it shows the address and opens it in your
// browser (or the meeting app the link hands over to). "Add online meeting" when you make an event: a Teams meeting on Microsoft 365
// (isOnlineMeeting + onlineMeetingProvider teamsForBusiness, when the calendar allows it), Google Meet on Google Calendar
// (conferenceData.createRequest hangoutsMeet), otherwise a pasted link that goes into the notes so every calendar app sees it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace HallowEmail
{
    public static class OnlineMeetings
    {
        public class Link { public string Url, Provider; }
        public static Action<string> Launch = u => Process.Start(new ProcessStartInfo(u) { UseShellExecute = true });   // tests replace it
        static readonly string[][] Patterns = {
            new[] { "Teams", @"https://teams\.microsoft\.com/l/meetup-join/[^\s""'<>]+" }, new[] { "Teams", @"https://teams\.live\.com/meet/[^\s""'<>]+" },
            new[] { "Zoom", @"https://(?:[a-z0-9-]+\.)?zoom(?:gov)?\.(?:us|com)/(?:j|my|w|s)/[^\s""'<>]+" },
            new[] { "Google Meet", @"https://meet\.google\.com/[a-z]{3}-[a-z]{4}-[a-z]{3}(?:\?[^\s""'<>]*)?" },
            new[] { "Webex", @"https://[a-z0-9-]+\.webex\.com/(?:meet|join|[a-z0-9-]+/j\.php|[a-z0-9-]+/meet)[^\s""'<>]*" },
            new[] { "Jitsi", @"https://(?:meet\.jit\.si|8x8\.vc)/[^\s""'<>]+" } };
        // the first join link in some text
        public static Link Find(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            foreach (var p in Patterns)
            {
                var m = Regex.Match(text, p[1], RegexOptions.IgnoreCase); if (!m.Success) continue;
                var u = m.Value.TrimEnd('.', ',', ';', ')', ']', '>', '\'', '"'); if (p[0] == "Jitsi" && u.TrimEnd('/').EndsWith(".si")) continue;
                return new Link { Url = u, Provider = p[0] };
            }
            return null;
        }
        public static string ProviderOf(string url) { var l = Find(url); return l == null ? "online" : l.Provider; }
        // an event's link: the server's own join link first, then the location and the notes
        public static Link Of(CalEvent e)
        {
            if (e == null) return null;
            if (!string.IsNullOrEmpty(e.OnlineUrl) && e.OnlineUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return new Link { Url = e.OnlineUrl, Provider = Find(e.OnlineUrl) != null ? Find(e.OnlineUrl).Provider : e.OnlineProvider ?? "online" };
            return Find(e.Location) ?? Find(e.Description);
        }
        public static Link Of(CalOcc o) { return o == null ? null : Of(o.Ev) ?? Of(o.Master); }
        public static Link Of(Invite inv, string mailText)
        {
            if (inv == null) return Find(mailText);
            if (inv.Event != null) foreach (var n in new[] { "X-MICROSOFT-SKYPETEAMSMEETINGURL", "X-GOOGLE-CONFERENCE", "X-MICROSOFT-ONLINEMEETINGEXTERNALLINK" }) { var p = inv.Event.Get(n); if (p != null) { var l = Find(p.Value); if (l != null) return l; } }
            return Find(inv.Location) ?? Find(inv.Description) ?? Find(mailText);
        }
        public static string Label(Link l) { return l == null ? null : l.Provider == "online" ? "Join" : "Join " + l.Provider; }

        // Join: the address first, then the browser (no mail content, nothing sent anywhere by Hallow Email)
        public static void Join(Window owner, Link l)
        {
            if (l == null || !l.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
            if (!Dialogs.Confirm(owner, "Join the " + (l.Provider == "online" ? "online" : l.Provider) + " meeting?", "It opens in your web browser (which may hand it to the " + (l.Provider == "online" ? "meeting" : l.Provider) + " app):\n" + l.Url, "Join", false)) return;
            try { Launch(l.Url); } catch (Exception e) { var mw = owner as MainWindow; if (mw != null) mw.Say("Couldn't open it: " + e.Message); }
        }
        public static Button Button(Window owner, Link l, bool accent)
        {
            if (l == null) return null;
            var b = accent ? Ui.Btn(Label(l), () => Join(owner, l), true, l.Url) : Ui.Ghost(Label(l), () => Join(owner, l), l.Url);
            System.Windows.Automation.AutomationProperties.SetName(b, Label(l));
            return b;
        }

        // ---------------- making an event: what this calendar can do
        public static string Kind(CalCalendar cal)
        {
            if (cal == null) return "link";
            if (cal.Kind == "graph") return cal.OnlineProviders == null || cal.OnlineProviders.Count == 0 || cal.OnlineProviders.Contains("teamsForBusiness") ? "teams" : "link";
            if (cal.Kind == "google") return cal.OnlineProviders == null || cal.OnlineProviders.Count == 0 || cal.OnlineProviders.Contains("hangoutsMeet") ? "meet" : "link";
            return "link";
        }
        // the editor's "Online meeting" row (follows the calendar picked)
        public static FrameworkElement Panel(EventEditor.Form f, CalStore s, CalEvent ev, bool ro)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            var existing = Of(ev);
            if (existing != null)
            {
                var row = new DockPanel(); var t = Ui.Muted((existing.Provider == "online" ? "Online meeting" : existing.Provider + " meeting") + ": " + existing.Url, 11.5); t.TextTrimming = TextTrimming.CharacterEllipsis; t.TextWrapping = TextWrapping.NoWrap; t.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(t); sp.Children.Add(row); return sp;
            }
            if (ro) return null;
            f.Online = Ui.Switch("Add online meeting", false, null); sp.Children.Add(f.Online);
            f.OnlineLink = Ui.Field(""); f.OnlineLink.Margin = new Thickness(0, 6, 0, 0); f.OnlineLink.ToolTip = "Paste the meeting's join link (Zoom, Teams, Meet, Webex, Jitsi...)"; System.Windows.Automation.AutomationProperties.SetName(f.OnlineLink, "Meeting link");
            var note = Ui.Muted("", 11.5); note.Margin = new Thickness(0, 4, 0, 0);
            sp.Children.Add(f.OnlineLink); sp.Children.Add(note);
            Action refresh = () =>
            {
                var cal = f.Calendar == null || f.Calendar.SelectedItem == null ? null : s.Calendar((string)((ComboBoxItem)f.Calendar.SelectedItem).Tag);
                var k = Kind(cal); bool on = f.Online.IsChecked == true;
                ((TextBlock)f.Online.Content).Text = k == "teams" ? "Add a Teams meeting" : k == "meet" ? "Add a Google Meet" : "Add online meeting";
                f.OnlineLink.Visibility = on && k == "link" ? Visibility.Visible : Visibility.Collapsed;
                note.Text = !on ? "" : k == "teams" ? "Microsoft 365 makes the Teams meeting when the event is saved; its Join link appears here after the next sync." : k == "meet" ? "Google makes the Meet link when the event is saved; it appears here after the next sync." : "Paste the join link - it goes into the notes so every calendar app shows it.";
                note.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            };
            f.Online.Click += (o, e) => refresh(); if (f.Calendar != null) f.Calendar.SelectionChanged += (o, e) => refresh(); refresh();
            return sp;
        }
        // reading the form: a request for the server, or the pasted link in the notes. Returns an error or null.
        public static string Read(EventEditor.Form f, CalEvent into, CalStore s, string calId)
        {
            if (f.Online == null || f.Online.IsChecked != true) return null;
            var k = Kind(s == null ? null : s.Calendar(calId));
            if (k == "teams") { into.OnlineRequest = "teams"; return null; }
            if (k == "meet") { into.OnlineRequest = "meet"; return null; }
            var l = Find((f.OnlineLink.Text ?? "").Trim());
            if (l == null) { var raw = (f.OnlineLink.Text ?? "").Trim(); if (raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !raw.Contains(" ")) l = new Link { Url = raw, Provider = "online" }; }
            if (l == null) return "Paste the meeting's join link (it starts with https://).";
            into.OnlineUrl = l.Url; into.OnlineProvider = l.Provider;
            if ((into.Description ?? "").IndexOf(l.Url, StringComparison.OrdinalIgnoreCase) < 0) into.Description = ((into.Description ?? "").TrimEnd() + "\n\nJoin online: " + l.Url).Trim();
            return null;
        }

        // ---------------- Microsoft Graph and Google Calendar
        public static void ToGraph(Dictionary<string, object> d, CalEvent e)
        {
            if (e.OnlineRequest == "teams") { d["isOnlineMeeting"] = true; d["onlineMeetingProvider"] = "teamsForBusiness"; }
        }
        public static void FromGraph(object x, CalEvent e)
        {
            var url = CalHttp.S(CalHttp.O(x, "onlineMeeting"), "joinUrl") ?? CalHttp.S(x, "onlineMeetingUrl");
            if (!string.IsNullOrEmpty(url)) { e.OnlineUrl = url; var p = CalHttp.S(x, "onlineMeetingProvider"); e.OnlineProvider = p == "teamsForBusiness" || p == "skypeForBusiness" ? "Teams" : ProviderOf(url); }
        }
        public static List<string> GraphProviders(object cal) { return CalHttp.A(cal, "allowedOnlineMeetingProviders").Select(o => Convert.ToString(o)).ToList(); }
        public static void ToGoogle(Dictionary<string, object> d, CalEvent e)
        {
            if (e.OnlineRequest != "meet") return;
            d["conferenceData"] = new Dictionary<string, object> { { "createRequest", new Dictionary<string, object> { { "requestId", "hallow-" + (e.Id ?? Cal.NewId()) }, { "conferenceSolutionKey", new Dictionary<string, object> { { "type", "hangoutsMeet" } } } } } };
        }
        public static bool GoogleWants(CalEvent e) { return e.OnlineRequest == "meet" || (e.OnlineUrl != null && e.OnlineProvider == "Google Meet"); }
        public static void FromGoogle(object x, CalEvent e)
        {
            string url = null;
            foreach (var ep in CalHttp.A(CalHttp.O(x, "conferenceData"), "entryPoints")) if (CalHttp.S(ep, "entryPointType") == "video") { url = CalHttp.S(ep, "uri"); break; }
            url = url ?? CalHttp.S(x, "hangoutLink");
            if (!string.IsNullOrEmpty(url)) { e.OnlineUrl = url; var name = CalHttp.S(CalHttp.O(CalHttp.O(x, "conferenceData"), "conferenceSolution"), "name"); e.OnlineProvider = Find(url) != null ? Find(url).Provider : name ?? "online"; }
        }
        public static List<string> GoogleProviders(object cal) { return CalHttp.A(CalHttp.O(cal, "conferenceProperties"), "allowedConferenceSolutionTypes").Select(o => Convert.ToString(o)).ToList(); }
    }
}
