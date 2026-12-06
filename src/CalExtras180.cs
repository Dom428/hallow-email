// Hallow Email 1.8 - calendar extras.
// Second time zone: the day and week views can show a second column of hours for another zone (Settings > Calendar).
// Print / Save as PDF: the day, week, month or an agenda of the shown calendars, laid out as a clean page and turned into a PDF by the
// same off-screen WebView2 that saves emails as PDF (nothing is printed unless you pick a printer in its print dialog). Without
// WebView2 a plain-text PDF is written instead.
// Birthdays: a read-only "Birthdays" calendar made from your contacts' birthdays (yearly, all day). It lives only on this PC, is
// never synced, and can be hidden like any calendar or turned off in Settings. Contact birthdays come from the contact window, vCard
// BDAY (CardDAV), Google People "birthdays" and Outlook "birthday" - read with the contacts access you already granted.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace HallowEmail
{
    public static class CalExtras
    {
        public static MailSettings S;   // set by the Controller
        public const string BirthdaysId = "birthdays";

        // ---------------- small helpers
        public static double N(object d, string k)
        {
            var x = d as Dictionary<string, object>; object v; if (x == null || !x.TryGetValue(k, out v) || v == null) return 0;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return 0; }
        }
        // a birthday as "yyyy-MM-dd" or "--MM-dd" (no year); null when it isn't a date
        public static string Birthday(string v)
        {
            if (string.IsNullOrWhiteSpace(v)) return null; v = v.Trim();
            var m = Regex.Match(v, @"^(\d{4})-?(\d{2})-?(\d{2})");
            if (m.Success)
            {
                int y = int.Parse(m.Groups[1].Value), mo = int.Parse(m.Groups[2].Value), d = int.Parse(m.Groups[3].Value);
                if (mo < 1 || mo > 12 || d < 1 || d > DateTime.DaysInMonth(2000, mo)) return null;
                if (y <= 1604 || y > 2200) return "--" + mo.ToString("00") + "-" + d.ToString("00");   // 1604 = Apple's "no year"
                if (d > DateTime.DaysInMonth(y, mo)) return null;
                return y.ToString("0000") + "-" + mo.ToString("00") + "-" + d.ToString("00");
            }
            m = Regex.Match(v, @"^--(\d{2})-?(\d{2})$");
            if (m.Success)
            {
                int mo = int.Parse(m.Groups[1].Value), d = int.Parse(m.Groups[2].Value);
                if (mo < 1 || mo > 12 || d < 1 || d > DateTime.DaysInMonth(2000, mo)) return null;
                return "--" + mo.ToString("00") + "-" + d.ToString("00");
            }
            return null;
        }
        static bool Parts(string b, out int year, out int month, out int day)
        {
            year = 0; month = 0; day = 0; b = Birthday(b); if (b == null) return false;
            if (b.StartsWith("--")) { month = int.Parse(b.Substring(2, 2)); day = int.Parse(b.Substring(5, 2)); return true; }
            year = int.Parse(b.Substring(0, 4)); month = int.Parse(b.Substring(5, 2)); day = int.Parse(b.Substring(8, 2)); return true;
        }

        // ---------------- Birthdays calendar
        // rebuilds the read-only Birthdays calendar from the contacts; true when anything changed
        public static bool SyncBirthdays(CalStore s, Profile p, bool on)
        {
            if (s == null) return false; bool changed = false;
            lock (s.Lock)
            {
                var cal = s.Data.Calendars.FirstOrDefault(c => c.Id == BirthdaysId);
                if (!on || p == null)
                {
                    if (cal != null) { s.Data.Calendars.Remove(cal); changed = true; }
                    changed |= s.Data.Events.RemoveAll(e => e.CalendarId == BirthdaysId) > 0;
                }
                else
                {
                    var want = new Dictionary<string, CalEvent>();
                    List<Contact> people; lock (p) people = p.Contacts.ToList();
                    foreach (var c in people)
                    {
                        int y, mo, d; if (c.Id == null || !Parts(c.Birthday, out y, out mo, out d)) continue;
                        if (mo == 2 && d == 29) d = 28;   // shown on the 28th in the years without a 29th
                        var start = new DateTime(Math.Max(y, Cal.Now.Year - 1), mo, d);   // starts last year: the series stays short
                        var e = new CalEvent { Id = "bday-" + c.Id, Uid = "bday-" + c.Id + "@hallow-email", CalendarId = BirthdaysId, AllDay = true, Summary = c.Shown + "'s birthday",
                            Start = Cal.Wall(start), End = Cal.Wall(start.AddDays(1)), Rrule = "FREQ=YEARLY", Status = "CONFIRMED", Description = y > 0 ? "Born " + y + "." : null };
                        want[e.Id] = e;
                    }
                    // the calendar is there while at least one contact has a birthday
                    if (want.Count == 0) { if (cal != null) { s.Data.Calendars.Remove(cal); changed = true; } }
                    else if (cal == null) { cal = new CalCalendar { Id = BirthdaysId, Kind = "local", Name = "Birthdays", Color = "#D94F8E", ReadOnly = true }; s.Data.Calendars.Add(cal); changed = true; }
                    else if (!cal.ReadOnly || cal.Kind != "local") { cal.ReadOnly = true; cal.Kind = "local"; changed = true; }
                    var have = s.Data.Events.Where(e => e.CalendarId == BirthdaysId).ToList();
                    foreach (var h in have)
                    {
                        CalEvent w; if (!want.TryGetValue(h.Id, out w) || w.Summary != h.Summary || w.Start != h.Start || w.Description != h.Description) { s.Data.Events.Remove(h); changed = true; }
                        else want.Remove(h.Id);
                    }
                    foreach (var w in want.Values) { w.Created = DateTime.UtcNow.ToString("s"); s.Data.Events.Add(w); changed = true; }
                }
            }
            if (changed) s.Save();
            return changed;
        }
        public static bool IsBirthday(CalEvent e) { return e != null && e.CalendarId == BirthdaysId; }

        // ---------------- second time zone
        public static TimeZoneInfo Second
        {
            get
            {
                var id = S == null ? null : S.CalSecondZone; if (string.IsNullOrEmpty(id)) return null;
                try { var z = TimeZoneInfo.FindSystemTimeZoneById(id); return z.Id == Cal.Zone.Id ? null : z; } catch { return null; }
            }
        }
        public static double GutterWidth { get { return Second == null ? 56 : 104; } }
        public static string Short(TimeZoneInfo z, DateTime day)
        {
            var off = z.GetUtcOffset(day); var sign = off < TimeSpan.Zero ? "-" : "+"; off = off.Duration();
            return "UTC" + sign + off.Hours + (off.Minutes != 0 ? ":" + off.Minutes.ToString("00") : "");
        }
        // the hour labels of the second zone, beside your own (which start at x = 56 when there's a second zone)
        public static void SecondLabels(Canvas gutter, DateTime day, double hourH)
        {
            var z = Second; if (z == null) return;
            for (int h = 1; h < 24; h++)
            {
                var other = Cal.ToWall(Cal.ToUtc(day.Date.AddHours(h), Cal.Zone), z);
                var t = Ui.Muted(other.ToString("HH:mm", CultureInfo.InvariantCulture), 10.5); t.Opacity = 0.75;
                Canvas.SetTop(t, h * hourH - 8); Canvas.SetLeft(t, 6); gutter.Children.Add(t);
            }
        }
        public static double OwnLeft { get { return Second == null ? 10 : 58; } }
        public static FrameworkElement ZoneHeader(DateTime day)
        {
            var z = Second; if (z == null) return null;
            var g = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) }); g.ColumnDefinitions.Add(new ColumnDefinition());
            var a = Ui.Muted(Short(z, day), 9.5); a.TextWrapping = TextWrapping.Wrap; a.ToolTip = z.DisplayName; a.Margin = new Thickness(4, 0, 0, 0);
            var b = Ui.Muted(Short(Cal.Zone, day), 9.5); b.TextWrapping = TextWrapping.Wrap; b.ToolTip = Cal.Zone.DisplayName + " (yours)"; b.FontWeight = FontWeights.SemiBold; b.Margin = new Thickness(2, 0, 0, 0);
            Grid.SetColumn(b, 1); g.Children.Add(a); g.Children.Add(b);
            System.Windows.Automation.AutomationProperties.SetName(g, "Second time zone " + z.DisplayName);
            return g;
        }
        public static List<TimeZoneInfo> Zones() { return TimeZoneInfo.GetSystemTimeZones().ToList(); }

        // ---------------- Print / Save as PDF
        public class PrintRange { public string Mode; public DateTime From, To; public string Title; }
        public static PrintRange Range(string mode, DateTime day, int agendaDays = 14)
        {
            day = day.Date; var ci = CultureInfo.InvariantCulture;
            switch (mode)
            {
                case "day": return new PrintRange { Mode = mode, From = day, To = day.AddDays(1), Title = day.ToString("dddd d MMMM yyyy", ci) };
                case "week": { var f = CalUi.WeekStart(day); return new PrintRange { Mode = mode, From = f, To = f.AddDays(7), Title = "Week of " + f.ToString("d MMMM yyyy", ci) }; }
                case "month": { var f = new DateTime(day.Year, day.Month, 1); return new PrintRange { Mode = mode, From = f, To = f.AddMonths(1), Title = f.ToString("MMMM yyyy", ci) }; }
                default: return new PrintRange { Mode = "agenda", From = day, To = day.AddDays(Math.Max(1, agendaDays)), Title = "Agenda from " + day.ToString("d MMMM yyyy", ci) };
            }
        }
        static string H(string s) { return WebUtility.HtmlEncode(s ?? ""); }
        static string Time(CalOcc o) { return o.AllDay ? "All day" : o.LocalStart.ToString("HH:mm", CultureInfo.InvariantCulture) + "-" + o.LocalEnd.ToString("HH:mm", CultureInfo.InvariantCulture); }
        static string ColorOf(CalStore s, CalOcc o) { var c = s.Calendar(o.Ev.CalendarId); var col = c == null ? null : c.Color; return string.IsNullOrEmpty(col) || !Regex.IsMatch(col, "^#[0-9A-Fa-f]{6}$") ? "#4F8EF7" : col; }
        public static List<CalOcc> Occurrences(CalStore s, PrintRange r)
        {
            // the visible calendars only, cancelled events left out
            return s.Between(Cal.ToUtc(r.From, Cal.Zone), Cal.ToUtc(r.To, Cal.Zone)).Where(o => !o.Ev.Cancelled).ToList();
        }
        static IEnumerable<CalOcc> On(List<CalOcc> occ, DateTime d)
        {
            return occ.Where(o => o.AllDay ? (o.LocalStart.Date <= d && o.LocalEnd.Date > d) : (o.LocalStart < d.AddDays(1) && o.LocalEnd > d)).OrderBy(o => o.AllDay ? 0 : 1).ThenBy(o => o.LocalStart);
        }
        // the page: clean black-on-white, A4 friendly
        public static string Html(CalStore s, PrintRange r)
        {
            var occ = Occurrences(s, r); var ci = CultureInfo.InvariantCulture; var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>").Append(H(r.Title)).Append("</title><style>")
              .Append("body{font-family:'Segoe UI',Arial,sans-serif;color:#111;margin:28px;font-size:12px}h1{font-size:20px;margin:0 0 4px}.sub{color:#666;margin-bottom:14px}")
              .Append("table{border-collapse:collapse;width:100%;table-layout:fixed}td,th{border:1px solid #ccc;vertical-align:top;padding:4px}th{background:#f3f3f3;font-weight:600;font-size:11px}")
              .Append(".ev{border-left:3px solid #4F8EF7;padding:1px 4px;margin:2px 0;font-size:11px;overflow:hidden}.t{color:#555;margin-right:4px}.loc{color:#666}.dn{font-weight:600;margin-bottom:2px}")
              .Append(".muted{color:#aaa}.day h2{font-size:14px;margin:14px 0 4px;border-bottom:1px solid #ddd;padding-bottom:2px}.none{color:#888;font-style:italic}")
              .Append("@page{margin:12mm}</style></head><body>");
            sb.Append("<h1>").Append(H(r.Title)).Append("</h1><div class=\"sub\">Hallow Email calendar - printed ").Append(H(Cal.Now.ToString("d MMMM yyyy HH:mm", ci))).Append("</div>");
            Func<CalOcc, string> ev = o => "<div class=\"ev\" style=\"border-left-color:" + ColorOf(s, o) + "\"><span class=\"t\">" + H(Time(o)) + "</span>" + H(string.IsNullOrEmpty(o.Ev.Summary) ? "(no title)" : o.Ev.Summary)
                + (string.IsNullOrWhiteSpace(o.Ev.Location) ? "" : " <span class=\"loc\">- " + H(o.Ev.Location) + "</span>") + "</div>";
            if (r.Mode == "month")
            {
                var first = CalUi.WeekStart(r.From); sb.Append("<table><tr>");
                for (int i = 0; i < 7; i++) sb.Append("<th>").Append(first.AddDays(i).ToString("ddd", ci)).Append("</th>");
                sb.Append("</tr>");
                for (var d = first; d < r.To; d = d.AddDays(7))
                {
                    sb.Append("<tr style=\"height:90px\">");
                    for (int i = 0; i < 7; i++)
                    {
                        var dd = d.AddDays(i); var inMonth = dd.Month == r.From.Month;
                        sb.Append("<td").Append(inMonth ? "" : " class=\"muted\"").Append("><div class=\"dn\">").Append(dd.Day).Append("</div>");
                        if (inMonth) foreach (var o in On(occ, dd)) sb.Append(ev(o));
                        sb.Append("</td>");
                    }
                    sb.Append("</tr>");
                }
                sb.Append("</table>");
            }
            else if (r.Mode == "week")
            {
                sb.Append("<table><tr>");
                for (int i = 0; i < 7; i++) sb.Append("<th>").Append(H(r.From.AddDays(i).ToString("ddd d MMM", ci))).Append("</th>");
                sb.Append("</tr><tr style=\"height:600px\">");
                for (int i = 0; i < 7; i++) { sb.Append("<td>"); foreach (var o in On(occ, r.From.AddDays(i))) sb.Append(ev(o)); sb.Append("</td>"); }
                sb.Append("</tr></table>");
            }
            else
            {
                bool any = false;
                for (var d = r.From; d < r.To; d = d.AddDays(1))
                {
                    var list = On(occ, d).ToList(); if (list.Count == 0 && r.Mode == "agenda") continue; any = true;
                    sb.Append("<div class=\"day\"><h2>").Append(H(d.ToString("dddd d MMMM", ci))).Append("</h2>");
                    if (list.Count == 0) sb.Append("<div class=\"none\">Nothing planned.</div>");
                    foreach (var o in list) sb.Append(ev(o));
                    sb.Append("</div>");
                }
                if (!any) sb.Append("<div class=\"none\">Nothing planned.</div>");
            }
            return sb.Append("</body></html>").ToString();
        }
        // the same as plain lines - the PDF without WebView2
        public static string Text(CalStore s, PrintRange r)
        {
            var occ = Occurrences(s, r); var ci = CultureInfo.InvariantCulture; var sb = new StringBuilder();
            for (var d = r.From; d < r.To; d = d.AddDays(1))
            {
                var list = On(occ, d).ToList(); if (list.Count == 0 && r.Mode != "day") continue;
                sb.Append(d.ToString("dddd d MMMM", ci)).Append('\n');
                if (list.Count == 0) sb.Append("  Nothing planned.\n");
                foreach (var o in list) sb.Append("  ").Append(Time(o)).Append("  ").Append(string.IsNullOrEmpty(o.Ev.Summary) ? "(no title)" : o.Ev.Summary).Append(string.IsNullOrWhiteSpace(o.Ev.Location) ? "" : " - " + o.Ev.Location).Append('\n');
                sb.Append('\n');
            }
            return sb.Length == 0 ? "Nothing planned." : sb.ToString();
        }
        // writes the PDF (tests point it at a temp file); null = done, otherwise why it fell back or failed
        public static async Task<string> SavePdf(CalStore s, PrintRange r, string path, bool formatted)
        {
            if (formatted && Reader.WebView2Available())
            {
                try { var env = await Reader.SharedEnv(); var err = await SavePrint.HtmlToPdf(env, Html(s, r), path); if (err == null) return null; File.WriteAllBytes(path, SavePrint.TextPdf(r.Title, new string[0], Text(s, r))); return "plain text: " + err; }
                catch (Exception e) { File.WriteAllBytes(path, SavePrint.TextPdf(r.Title, new string[0], Text(s, r))); return "plain text: " + e.Message; }
            }
            File.WriteAllBytes(path, SavePrint.TextPdf(r.Title, new string[0], Text(s, r))); return "plain text";
        }

        // the dialog: what to print, then Print... or Save as PDF...
        public static Window PrintWindow(MainWindow w, CalStore s, string mode, DateTime day)
        {
            var win = Dialogs.Make("Print calendar - Hallow Email", 420, w);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(Ui.T("Print or save the calendar", 16, true, null, 4));
            sp.Children.Add(Ui.Muted("Only the calendars you show are included.", 12));
            var modes = new ComboBox { Style = Ui.S("Combo"), Margin = new Thickness(0, 6, 0, 0) };
            foreach (var m in new[] { "Day", "Week", "Month", "Agenda (next 14 days)" }) modes.Items.Add(new ComboBoxItem { Content = m, Style = Ui.S("ComboItem") });
            modes.SelectedIndex = mode == "day" ? 0 : mode == "month" ? 2 : mode == "agenda" ? 3 : 1;
            System.Windows.Automation.AutomationProperties.SetName(modes, "What to print");
            var wl = Ui.Caps("What"); wl.Margin = new Thickness(0, 14, 0, 0); sp.Children.Add(wl); sp.Children.Add(modes);
            var pick = Ui.Field(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); pick.Margin = new Thickness(0, 6, 0, 0); pick.ToolTip = "A date like 2026-11-20"; System.Windows.Automation.AutomationProperties.SetName(pick, "Starting from");
            var lab = Ui.Caps("From"); lab.Margin = new Thickness(0, 12, 0, 0); sp.Children.Add(lab); sp.Children.Add(pick);
            var msg = Ui.Muted("", 12); msg.Margin = new Thickness(0, 10, 0, 0); msg.TextWrapping = TextWrapping.Wrap; sp.Children.Add(msg);
            Func<PrintRange> range = () => Range(new[] { "day", "week", "month", "agenda" }[Math.Max(0, modes.SelectedIndex)], SearchBuilder.Day(pick.Text) ?? day);
            var row = new WrapPanel { Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            row.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            row.Children.Add(Ui.Btn("Print...", () => { var r = range(); win.Close(); Print(w, s, r); }));
            var save = Ui.Btn("Save as PDF...", () =>
            {
                var r = range();
                var d = new Microsoft.Win32.SaveFileDialog { FileName = "Calendar " + r.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".pdf", Filter = "PDF (*.pdf)|*.pdf", Title = "Save as PDF" };
                if (d.ShowDialog(win) != true) return;
                var path = d.FileName; win.Close(); w.Say("Making the PDF...");
                SavePdf(s, r, path, !w.c.S.SafeTextView).ContinueWith(t =>
                {
                    if (t.Exception != null) w.Say("Couldn't save it: " + t.Exception.InnerException.Message);
                    else w.Say(t.Result == null ? "Saved " + Path.GetFileName(path) + "." : "Saved " + Path.GetFileName(path) + " (" + t.Result + ").");
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }, true);
            row.Children.Add(save);
            sp.Children.Add(row); win.Content = sp;
            return win;
        }
        public static void Print(MainWindow w, CalStore s, PrintRange r)
        {
            if (!Reader.WebView2Available() || w.c.S.SafeTextView)
            {
                var pd = new PrintDialog(); if (pd.ShowDialog() != true) return;
                var d = new FlowDocument { PagePadding = new Thickness(56), ColumnWidth = double.PositiveInfinity, FontFamily = new FontFamily("Segoe UI"), FontSize = 12, Foreground = Brushes.Black, Background = Brushes.White };
                d.Blocks.Add(new Paragraph(new Run(r.Title)) { FontSize = 17, FontWeight = FontWeights.SemiBold });
                d.Blocks.Add(new Paragraph(new Run(Text(s, r))));
                d.PageWidth = pd.PrintableAreaWidth; d.PageHeight = pd.PrintableAreaHeight;
                try { pd.PrintDocument(((System.Windows.Documents.IDocumentPaginatorSource)d).DocumentPaginator, r.Title); w.Say("Sent to the printer."); } catch (Exception e) { w.Say("Couldn't print: " + e.Message); }
                return;
            }
            var html = Html(s, r);
            var win = Dialogs.Make("Print - Hallow Email", 900, w); win.SizeToContent = SizeToContent.Manual; win.Height = 760; win.ResizeMode = ResizeMode.CanResize; win.ShowInTaskbar = true;
            var web = new WebView2(); win.Content = new Border { Background = Ui.R("Bg"), Child = web };
            win.Loaded += async (o, e) =>
            {
                try
                {
                    var env = await Reader.SharedEnv(); await web.EnsureCoreWebView2Async(env);
                    Reader.Lockdown(web.CoreWebView2, env, () => false, u => { });
                    bool asked = false;
                    web.CoreWebView2.NavigationCompleted += (a, b) => { if (asked) return; asked = true; try { web.CoreWebView2.ShowPrintUI(CoreWebView2PrintDialogKind.Browser); } catch (Exception x) { w.Say("Couldn't open the print dialog: " + x.Message); } };
                    web.CoreWebView2.NavigateToString(html);
                }
                catch (Exception x) { win.Close(); w.Say("The formatted view isn't available: " + x.Message); }
            };
            win.Closed += (o, e) => { try { web.Dispose(); } catch { } };
            win.Show();
        }

        // ---------------- Settings > Calendar card
        public static FrameworkElement SettingsCard(MainWindow w)
        {
            var S2 = w.c.S; var sp = new StackPanel();
            sp.Children.Add(Ui.T("Calendar view", 14, true, null, 4));
            sp.Children.Add(Ui.Muted("A second time zone adds a column of hours beside yours in the day and week views.", 12));
            var zones = new ComboBox { Style = Ui.S("Combo"), ItemContainerStyle = Ui.S("ComboItem"), Margin = new Thickness(0, 8, 0, 0), MinWidth = 260, MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left };
            System.Windows.Automation.AutomationProperties.SetName(zones, "Second time zone");
            zones.Items.Add(new ComboBoxItem { Content = "No second time zone", Tag = "" });
            foreach (var z in Zones()) { var it = new ComboBoxItem { Content = z.DisplayName, Tag = z.Id }; zones.Items.Add(it); if (z.Id == S2.CalSecondZone) zones.SelectedItem = it; }
            if (zones.SelectedItem == null) zones.SelectedIndex = 0;
            zones.SelectionChanged += (o, e) => { var it = zones.SelectedItem as ComboBoxItem; S2.CalSecondZone = it == null || (string)it.Tag == "" ? null : (string)it.Tag; S2.Save(); };
            sp.Children.Add(zones);
            var bd = Ui.Switch("Show a Birthdays calendar made from your contacts (read-only, only on this PC)", S2.BirthdaysOn, on =>
            {
                S2.BirthdaysOn = on; S2.Save();
                if (SyncBirthdays(Cal.Current, w.c.P, on) && Cal.Current != null) Cal.Current.Fire();
            });
            bd.Margin = new Thickness(0, 12, 0, 0); sp.Children.Add(bd);
            return sp;
        }
    }
}
