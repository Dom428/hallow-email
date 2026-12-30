// Hallow Email 1.8 - mail merge. One personal email to each person on a list: the recipients come from a contact group or a CSV
// file (with a header row and an email column), and {first name}, {name}, {email} or any {CSV column} in the subject and text are
// filled in for each person. You preview every email, the confirmation shows how many people it goes to and the first few
// addresses, and nothing is sent until you say so. The emails go through the Outbox one at a time - one every 5 seconds by default
// (Settings > Mail merge pace) - with progress, Pause / Resume, Cancel the rest and a final report. Nobody sees anyone else's address.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MimeKit;

namespace HallowEmail
{
    [DataContract]
    public class MergeRun
    {
        [DataMember] public string Id, Account, Subject, Started, Finished;
        [DataMember] public int Total, Sent, Seconds;
        [DataMember] public bool Paused, Cancelled, Reported;
        [DataMember] public List<string> Ids = new List<string>();      // Outbox entries still to go
        [DataMember] public List<string> Failed = new List<string>();   // addresses whose email failed (still in the Outbox, retried)
        public bool Done { get { return Finished != null; } }
        public string Progress { get { return Sent + " of " + Total + " sent" + (Failed.Count > 0 ? ", " + Failed.Count + " failed" : "") + (Cancelled ? ", the rest cancelled" : Paused ? " - paused" : Done ? "" : ""); } }
    }
    public class MergePerson { public string Email, Name; public Dictionary<string, string> Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); }

    public static class MailMerge
    {
        // ---------------- recipients
        public static List<string[]> Csv(string text)
        {
            var rows = new List<string[]>(); var row = new List<string>(); var cell = new StringBuilder(); bool q = false;
            text = (text ?? "").TrimStart('﻿');
            char sep = ','; var firstLine = text.Split('\n')[0]; if (firstLine.Count(ch => ch == ';') > firstLine.Count(ch => ch == ',')) sep = ';'; else if (firstLine.Count(ch => ch == '\t') > firstLine.Count(ch => ch == ',')) sep = '\t';
            for (int i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                if (q) { if (ch == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; } else q = false; } else cell.Append(ch); continue; }
                if (ch == '"') q = true;
                else if (ch == sep) { row.Add(cell.ToString()); cell.Clear(); }
                else if (ch == '\r') { }
                else if (ch == '\n') { row.Add(cell.ToString()); cell.Clear(); if (row.Any(x => x.Trim().Length > 0)) rows.Add(row.ToArray()); row = new List<string>(); }
                else cell.Append(ch);
            }
            row.Add(cell.ToString()); if (row.Any(x => x.Trim().Length > 0)) rows.Add(row.ToArray());
            return rows;
        }
        // people from a CSV with a header row; error explains what's wrong
        public static List<MergePerson> FromCsv(string text, out List<string> columns, out string error)
        {
            error = null; columns = new List<string>(); var res = new List<MergePerson>();
            var rows = Csv(text); if (rows.Count < 2) { error = "The file needs a header row and at least one person."; return res; }
            columns = rows[0].Select(h => h.Trim()).ToList();
            int em = columns.FindIndex(h => Regex.IsMatch(h, @"^(e-?mail|e-?mail address|address)$", RegexOptions.IgnoreCase));
            if (em < 0) em = columns.FindIndex(h => h.ToLowerInvariant().Contains("mail"));
            if (em < 0) { error = "No email column - name one of the columns \"Email\"."; return res; }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); int bad = 0;
            foreach (var r in rows.Skip(1))
            {
                var mail = em < r.Length ? r[em].Trim().Trim('<', '>') : ""; if (!Contacts.Valid(mail.ToLowerInvariant())) { bad++; continue; }
                if (!seen.Add(mail)) continue;
                var p = new MergePerson { Email = mail.ToLowerInvariant() };
                for (int i = 0; i < columns.Count; i++) if (columns[i].Length > 0) p.Fields[columns[i]] = i < r.Length ? r[i].Trim() : "";
                string v;
                if (p.Fields.TryGetValue("name", out v) || p.Fields.TryGetValue("full name", out v)) p.Name = v;
                if (string.IsNullOrEmpty(p.Name) && (p.Fields.TryGetValue("first name", out v) || p.Fields.TryGetValue("firstname", out v) || p.Fields.TryGetValue("first", out v)))
                {
                    string l; p.Name = (v + " " + (p.Fields.TryGetValue("last name", out l) || p.Fields.TryGetValue("lastname", out l) || p.Fields.TryGetValue("surname", out l) ? l : "")).Trim();
                }
                res.Add(p);
            }
            if (res.Count == 0) error = "Nobody in the file has a valid email address.";
            else if (bad > 0) error = bad + (bad == 1 ? " row was" : " rows were") + " left out (no valid email address).";
            return res;
        }
        public static List<MergePerson> FromGroup(Profile p, ContactGroup g)
        {
            var res = new List<MergePerson>(); if (g == null) return res;
            foreach (var m in g.Members.Distinct())
            {
                var ct = Contacts.Find(p, m);
                var mp = new MergePerson { Email = m, Name = ct == null ? null : ct.Name };
                if (ct != null && !string.IsNullOrEmpty(ct.Company)) mp.Fields["company"] = ct.Company;
                res.Add(mp);
            }
            return res;
        }
        public static string FirstName(MergePerson p)
        {
            string v; if (p.Fields.TryGetValue("first name", out v) || p.Fields.TryGetValue("firstname", out v) || p.Fields.TryGetValue("first", out v)) if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            if (!string.IsNullOrWhiteSpace(p.Name)) { var n = p.Name.Trim(); if (n.Contains(",")) n = n.Substring(n.IndexOf(',') + 1).Trim(); return n.Split(' ')[0]; }
            return "";
        }
        // {first name}, {name}, {email}, {any column}; missing = the fields it couldn't fill
        static readonly Regex FieldRx = new Regex(@"\{([^{}\r\n]{1,40})\}");
        public static string Fill(string template, MergePerson p, List<string> missing = null)
        {
            return FieldRx.Replace(template ?? "", m =>
            {
                var k = m.Groups[1].Value.Trim(); string v = null;
                var kl = k.ToLowerInvariant().Replace("_", " ");
                if (kl == "first name" || kl == "firstname" || kl == "first") v = FirstName(p);
                else if (kl == "name" || kl == "full name") v = string.IsNullOrWhiteSpace(p.Name) ? (p.Fields.ContainsKey(k) ? p.Fields[k] : "") : p.Name;
                else if (kl == "email" || kl == "email address") v = p.Email;
                else if (!p.Fields.TryGetValue(k, out v)) { if (missing != null && !missing.Contains(k)) missing.Add(k); return m.Value; }
                if (string.IsNullOrEmpty(v) && missing != null && !missing.Contains(k)) missing.Add(k);
                return v ?? "";
            });
        }
        public static List<string> Fields(string subject, string body) { return FieldRx.Matches((subject ?? "") + "\n" + (body ?? "")).Cast<Match>().Select(m => m.Groups[1].Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); }
        public static MimeMessage Message(Account a, MergePerson p, string subject, string body)
        {
            var msg = new MimeMessage(); msg.From.Add(new MailboxAddress(a.Name ?? "", a.Email)); msg.To.Add(new MailboxAddress(p.Name ?? "", p.Email));
            msg.Subject = Fill(subject, p); var text = Fill(body, p);
            if (!string.IsNullOrEmpty(a.Signature)) text = text.TrimEnd() + "\n\n-- \n" + a.Signature;
            msg.Body = new TextPart("plain") { Text = text }; msg.Date = DateTimeOffset.Now; msg.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId();
            return msg;
        }
        // the confirmation text: count, the first few addresses, the pace
        public static string ConfirmText(List<MergePerson> people, int seconds)
        {
            var first = people.Take(5).Select(x => x.Email).ToList();
            return "This sends " + people.Count + (people.Count == 1 ? " separate email" : " separate emails") + " - one to each person, nobody sees the others:\n\n" + string.Join("\n", first)
                + (people.Count > first.Count ? "\n... and " + (people.Count - first.Count) + " more" : "") + "\n\nOne goes every " + seconds + (seconds == 1 ? " second" : " seconds")
                + (people.Count > 1 ? " (" + Duration(people.Count * seconds) + " in all)" : "") + ". You can pause or cancel the rest while it runs.";
        }

        // 1.9: how long it takes, in words - "about 15 seconds", "about 1 minute", "about 2 hours 5 minutes" (1.8 rounded 15 seconds up to "about 1 minute")
        public static string Duration(int seconds)
        {
            if (seconds < 60) return "about " + seconds + (seconds == 1 ? " second" : " seconds");
            var mins = (int)Math.Round(seconds / 60.0); if (mins < 60) return "about " + mins + (mins == 1 ? " minute" : " minutes");
            int h = mins / 60, m = mins % 60; return "about " + h + (h == 1 ? " hour" : " hours") + (m == 0 ? "" : " " + m + (m == 1 ? " minute" : " minutes"));
        }

        // ---------------- running it: one Outbox entry each, spaced out
        public static MergeRun Start(Controller c, Account a, List<MergePerson> people, string subject, string body)
        {
            var secs = Math.Max(1, Math.Min(600, c.S.MergeSeconds));
            var run = new MergeRun { Id = Guid.NewGuid().ToString("N").Substring(0, 10), Account = a.Id, Subject = subject, Total = people.Count, Seconds = secs, Started = DateTime.Now.ToString("s") };
            lock (c.P) c.P.Merges.Add(run);
            var t = DateTime.Now.AddSeconds(2);
            foreach (var p in people) { var q = c.E.Queue(a, Message(a, p, subject, body), t, false); lock (c.P) run.Ids.Add(q.Id); t = t.AddSeconds(secs); }
            c.P.Save(); return run;
        }
        public static MergeRun Of(Profile p, string queueId) { lock (p) return p.Merges.FirstOrDefault(r => r.Ids.Contains(queueId)); }
        // the Engine's Sent event: count it, and finish the run when nothing is left
        public static MergeRun Track(Profile p, Queued q, string err)
        {
            lock (p)
            {
                var run = p.Merges.FirstOrDefault(r => r.Ids.Contains(q.Id)); if (run == null) return null;
                if (err == null) { run.Ids.Remove(q.Id); run.Sent++; run.Failed.Remove(q.To); }
                else if (!run.Failed.Contains(q.To)) run.Failed.Add(q.To);
                if (err != null && q.Tries >= 5) run.Ids.Remove(q.Id);   // given up on: left in the Outbox, counted as failed
                if (run.Ids.Count == 0 && run.Finished == null) run.Finished = DateTime.Now.ToString("s");
                return run;
            }
        }
        public static void Pause(Controller c, MergeRun run)
        {
            lock (c.P)
            {
                run.Paused = true; var far = new DateTime(9999, 1, 1).ToString("o");
                foreach (var q in c.P.Outbox.Where(x => run.Ids.Contains(x.Id))) q.SendAt = far;
            }
            c.P.Save(); c.E.Fire();
        }
        public static void Resume(Controller c, MergeRun run)
        {
            lock (c.P)
            {
                run.Paused = false; var t = DateTime.Now.AddSeconds(1);
                foreach (var q in c.P.Outbox.Where(x => run.Ids.Contains(x.Id))) { q.SendAt = t.ToString("o"); t = t.AddSeconds(run.Seconds); }
            }
            c.P.Save(); c.E.Fire();
        }
        public static int CancelRest(Controller c, MergeRun run)
        {
            List<string> ids; lock (c.P) ids = run.Ids.ToList(); int n = 0;
            foreach (var id in ids) if (c.E.Undo(id)) { n++; lock (c.P) run.Ids.Remove(id); }
            lock (c.P) { run.Cancelled = n > 0 || run.Cancelled; if (run.Ids.Count == 0 && run.Finished == null) run.Finished = DateTime.Now.ToString("s"); }
            c.P.Save(); return n;
        }
        public static string Report(MergeRun r)
        {
            return "Mail merge \"" + (string.IsNullOrEmpty(r.Subject) ? "(no subject)" : r.Subject) + "\" finished: " + r.Sent + " of " + r.Total + " sent"
                + (r.Failed.Count > 0 ? ", " + r.Failed.Count + " failed (" + string.Join(", ", r.Failed.Take(3)) + (r.Failed.Count > 3 ? "..." : "") + " - still in the Outbox)" : "")
                + (r.Cancelled ? ", the rest cancelled" : "") + ".";
        }
        public static int Pending(Profile p) { lock (p) return p.Merges.Where(r => !r.Done).Sum(r => r.Ids.Count); }

        // ---------------- the window
        public static Window Window(MainWindow w) { return Make(w.c, w, w.Say); }
        public static Window Make(Controller c, Window owner, Action<string> say)
        {
            var win = Dialogs.Make("Mail merge - Hallow Email", 640, owner);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(Ui.T("Mail merge", 16, true, null, 4));
            sp.Children.Add(Ui.Muted("One personal email to each person. Use {first name}, {name}, {email} or any column of your CSV file.", 12));
            var people = new List<MergePerson>(); var columns = new List<string>();
            // from
            var accs = c.P.Accounts.Where(a => !a.Off).ToList();
            var from = new ComboBox { Style = Ui.S("Combo"), ItemContainerStyle = Ui.S("ComboItem"), Margin = new Thickness(0, 4, 0, 0) }; foreach (var a in accs) from.Items.Add(a.Display + " <" + a.Email + ">"); if (accs.Count > 0) from.SelectedIndex = 0;
            System.Windows.Automation.AutomationProperties.SetName(from, "From");
            var l1 = Ui.Caps("From"); l1.Margin = new Thickness(0, 14, 0, 0); sp.Children.Add(l1); sp.Children.Add(from);
            // recipients
            var l2 = Ui.Caps("To"); l2.Margin = new Thickness(0, 12, 0, 0); sp.Children.Add(l2);
            var who = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            var groups = new ComboBox { Style = Ui.S("Combo"), ItemContainerStyle = Ui.S("ComboItem"), MinWidth = 200, Margin = new Thickness(0, 0, 8, 4) }; groups.Items.Add("Pick a contact group");
            List<ContactGroup> gl; lock (c.P) gl = c.P.Groups.ToList(); foreach (var g in gl) groups.Items.Add(g.Name + " (" + g.Members.Count + ")"); groups.SelectedIndex = 0;
            System.Windows.Automation.AutomationProperties.SetName(groups, "Contact group");
            who.Children.Add(groups);
            var whoText = Ui.Muted("Nobody yet.", 12); whoText.TextWrapping = TextWrapping.Wrap; whoText.Margin = new Thickness(0, 4, 0, 0);
            var subject = Ui.Field(""); var body = Ui.Field("Hi {first name},\n\n"); body.AcceptsReturn = true; body.VerticalContentAlignment = VerticalAlignment.Top; body.TextWrapping = TextWrapping.Wrap; body.MinHeight = 140; body.MaxHeight = 260; body.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; TemplatesPage.Multi(body);   /* 1.9: the text starts at the top, not centred in the box */
            System.Windows.Automation.AutomationProperties.SetName(subject, "Subject"); System.Windows.Automation.AutomationProperties.SetName(body, "Message");
            var preview = new Border { BorderBrush = Ui.R("LineDim"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12), Margin = new Thickness(0, 6, 0, 0) };
            var prevText = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Ui.R("Text"), FontSize = 12.5, MaxHeight = 180 }; preview.Child = prevText;
            var prevHead = Ui.Muted("", 12); int at = 0;
            var msg = Ui.Muted("", 12); msg.Foreground = Ui.R("Red"); msg.TextWrapping = TextWrapping.Wrap; msg.Margin = new Thickness(0, 6, 0, 0);
            Button send = null; Action insRefresh = null;
            Action redraw = () =>
            {
                if (insRefresh != null) insRefresh();
                whoText.Text = people.Count == 0 ? "Nobody yet." : people.Count + (people.Count == 1 ? " person: " : " people: ") + string.Join(", ", people.Take(4).Select(x => x.Email)) + (people.Count > 4 ? ", ..." : "");
                if (at >= people.Count) at = Math.Max(0, people.Count - 1);
                if (people.Count == 0) { prevHead.Text = "Preview"; prevText.Text = "Pick who it goes to, and each person's email shows here."; }
                else
                {
                    var p = people[at]; var miss = new List<string>();
                    var s1 = Fill(subject.Text, p, miss); var b1 = Fill(body.Text, p, miss);
                    prevHead.Text = "Preview " + (at + 1) + " of " + people.Count + " - to " + p.Email;
                    prevText.Text = "Subject: " + s1 + "\n\n" + b1;
                    msg.Text = miss.Count == 0 ? "" : "Not filled in for this person: {" + string.Join("}, {", miss) + "}";
                }
                if (send != null) { send.IsEnabled = people.Count > 0 && accs.Count > 0; send.Content = people.Count == 0 ? "Send..." : "Send " + people.Count + (people.Count == 1 ? " email..." : " emails..."); }
            };
            groups.SelectionChanged += (o, e) => { if (groups.SelectedIndex <= 0) return; people = FromGroup(c.P, gl[groups.SelectedIndex - 1]); columns = new List<string> { "company" }; at = 0; redraw(); };
            var csv = Ui.Btn("Use a CSV file...", () =>
            {
                var d = new Microsoft.Win32.OpenFileDialog { Filter = "CSV files (*.csv)|*.csv|All files|*.*", Title = "Recipients" };
                if (d.ShowDialog(win) != true) return;
                try { LoadCsv(File.ReadAllText(d.FileName), ref people, ref columns, msg); groups.SelectedIndex = 0; at = 0; redraw(); } catch (Exception ex) { msg.Text = "Couldn't read it: " + ex.Message; }
            });
            csv.Margin = new Thickness(0, 0, 0, 4); who.Children.Add(csv);
            sp.Children.Add(who); sp.Children.Add(whoText);
            var l3 = Ui.Caps("Subject"); l3.Margin = new Thickness(0, 12, 0, 0); sp.Children.Add(l3); sp.Children.Add(subject);
            var l4 = Ui.Caps("Message"); l4.Margin = new Thickness(0, 12, 0, 0); sp.Children.Add(l4); sp.Children.Add(body);
            var ins = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            string insShown = null;
            insRefresh = () =>
            {
                var names = new List<string> { "first name", "name", "email" }; names.AddRange(columns.Where(col => !IsBuiltIn(col) && !string.IsNullOrWhiteSpace(col)));   // and the CSV's own columns
                var key = string.Join("|", names); if (key == insShown) return; insShown = key; ins.Children.Clear();
                foreach (var f in names) { var ff = f; var b = Ui.Ghost("{" + f + "}", () => { var i = body.CaretIndex; body.Text = body.Text.Insert(i, "{" + ff + "}"); body.CaretIndex = i + ff.Length + 2; body.Focus(); }); b.ToolTip = "Insert {" + f + "}"; ins.Children.Add(b); }
            };
            insRefresh();
            sp.Children.Add(ins);
            var ph = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            var nx = Ui.IconBtn("Next", () => { if (at < people.Count - 1) { at++; redraw(); } }, "Next person"); DockPanel.SetDock(nx, Dock.Right); ph.Children.Add(nx);
            var pv = Ui.IconBtn("Previous", () => { if (at > 0) { at--; redraw(); } }, "Previous person"); DockPanel.SetDock(pv, Dock.Right); ph.Children.Add(pv);
            prevHead.VerticalAlignment = VerticalAlignment.Center; ph.Children.Add(prevHead);
            sp.Children.Add(ph); sp.Children.Add(preview); sp.Children.Add(msg);
            subject.TextChanged += (o, e) => redraw(); body.TextChanged += (o, e) => redraw();
            var row = new WrapPanel { Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            row.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            send = Ui.Btn("Send...", () =>
            {
                if (people.Count == 0 || from.SelectedIndex < 0) return;
                if (string.IsNullOrWhiteSpace(subject.Text)) { msg.Text = "Give it a subject."; return; }
                var unknown = Fields(subject.Text, body.Text).Where(f => !IsBuiltIn(f) && !columns.Any(col => string.Equals(col, f, StringComparison.OrdinalIgnoreCase))).ToList();
                if (unknown.Count > 0) { msg.Text = "There's no column for {" + string.Join("}, {", unknown) + "} - fix it or take it out."; return; }
                var a = accs[from.SelectedIndex];
                if (!Dialogs.Confirm(win, "Send " + people.Count + (people.Count == 1 ? " email?" : " emails?"), ConfirmText(people, Math.Max(1, c.S.MergeSeconds)), "Send " + people.Count, false)) return;
                var run = Start(c, a, people, subject.Text, body.Text);
                win.Close(); if (say != null) say("Mail merge started: " + run.Total + (run.Total == 1 ? " email" : " emails") + ", one every " + run.Seconds + " s. Progress is in Settings > Mail merge.");
            }, true);
            row.Children.Add(send);
            sp.Children.Add(row);
            win.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sp, MaxHeight = 820 };
            redraw();
            win.Tag = (Action<string>)(text => { LoadCsv(text, ref people, ref columns, msg); at = 0; redraw(); });   // snapshots / tests: load a CSV without the file dialog
            return win;
        }
        static bool IsBuiltIn(string f) { var k = f.ToLowerInvariant().Replace("_", " "); return k == "first name" || k == "firstname" || k == "first" || k == "name" || k == "full name" || k == "email" || k == "email address"; }
        static void LoadCsv(string text, ref List<MergePerson> people, ref List<string> columns, TextBlock msg)
        {
            string err; var cols = new List<string>(); var got = FromCsv(text, out cols, out err);
            msg.Text = err ?? ""; if (got.Count > 0) { people = got; columns = cols; }
        }

        // ---------------- Settings card: pace, running and finished merges
        public static FrameworkElement SettingsCard(MainWindow w)
        {
            var c = w.c; var sp = new StackPanel();
            sp.Children.Add(Ui.T("Mail merge", 14, true, null, 4));
            sp.Children.Add(Ui.Muted("One personal email to each person in a contact group or CSV file, sent one at a time.", 12));
            var pace = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            var pl = Ui.Muted("Send one every", 12.5); pl.VerticalAlignment = VerticalAlignment.Center; pl.Margin = new Thickness(0, 0, 8, 0); pace.Children.Add(pl);
            var box = new ComboBox { Style = Ui.S("Combo"), ItemContainerStyle = Ui.S("ComboItem"), MinWidth = 130 }; System.Windows.Automation.AutomationProperties.SetName(box, "Mail merge pace");
            var opts = new[] { 1, 2, 5, 10, 30, 60, 120 }; foreach (var o in opts) box.Items.Add(o + (o == 1 ? " second" : " seconds"));
            var cur = Array.IndexOf(opts, c.S.MergeSeconds); if (cur < 0) { box.Items.Add(c.S.MergeSeconds + " seconds"); cur = box.Items.Count - 1; }
            box.SelectedIndex = cur; box.SelectionChanged += (o, e) => { if (box.SelectedIndex >= 0 && box.SelectedIndex < opts.Length) { c.S.MergeSeconds = opts[box.SelectedIndex]; c.S.Save(); } };
            pace.Children.Add(box); sp.Children.Add(pace);
            List<MergeRun> runs; lock (c.P) runs = c.P.Merges.OrderByDescending(r => r.Started).Take(5).ToList();
            foreach (var r in runs)
            {
                var rr = r; var line = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
                var acts = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(acts, Dock.Right);
                if (!r.Done)
                {
                    acts.Children.Add(Ui.Ghost(r.Paused ? "Resume" : "Pause", () => { if (rr.Paused) Resume(c, rr); else Pause(c, rr); w.Show("settings"); }));
                    acts.Children.Add(Ui.Ghost("Cancel the rest", () =>
                    {
                        if (!Dialogs.Confirm(w, "Cancel the rest?", rr.Ids.Count + " emails haven't gone yet. They'll be taken out of the Outbox.", "Cancel the rest", true)) return;
                        var n = CancelRest(c, rr); w.Say(n + (n == 1 ? " email" : " emails") + " cancelled."); w.Show("settings");
                    }));
                }
                line.Children.Add(acts);
                var t = new StackPanel(); t.Children.Add(Ui.T(string.IsNullOrEmpty(r.Subject) ? "(no subject)" : r.Subject, 12.5, true)); t.Children.Add(Ui.Muted(r.Progress + (r.Done ? " - finished " + r.Finished.Replace("T", " ") : ""), 12));
                if (!r.Done && r.Total > 0) t.Children.Add(new ProgressBar { Value = 100.0 * r.Sent / r.Total, Height = 4, Margin = new Thickness(0, 4, 12, 0), Foreground = Ui.R("AccentBrush"), Background = Ui.R("LineDim"), BorderThickness = new Thickness(0) });
                line.Children.Add(t); sp.Children.Add(line);
            }
            var start = Ui.Btn("New mail merge...", () => Window(w).ShowDialog()); start.HorizontalAlignment = HorizontalAlignment.Left; start.Margin = new Thickness(0, 12, 0, 0);
            sp.Children.Add(start);
            return sp;
        }
    }
}
