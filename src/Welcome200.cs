// Hallow Email 2.0 - "What's new in 2.0": a card at the top of the main window after updating from 1.x (dismissable, shown
// until you close it; a fresh install doesn't get it), and the version history (Settings > About > Version history).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace HallowEmail
{
    public static class Welcome
    {
        public const string Pending = "pending:";
        // compare "1.9" / "2.0" / "2.10"
        public static int Compare(string a, string b)
        {
            Func<string, int[]> p = s => (s ?? "0").Split('.').Select(x => { int n; return int.TryParse(x, out n) ? n : 0; }).ToArray();
            var x1 = p(a); var x2 = p(b);
            for (int i = 0; i < Math.Max(x1.Length, x2.Length); i++) { int u = i < x1.Length ? x1[i] : 0, v = i < x2.Length ? x2[i] : 0; if (u != v) return u.CompareTo(v); }
            return 0;
        }
        // every start: remember the version; an update from 1.x (or a 1.x data folder without LastVersion) earns the card
        public static void NoteStart(Controller c) { if (Note(c.S, c.P.Accounts.Count > 0 || File.Exists(Path.Combine(MailSettings.Dir, "profile.bin")))) c.S.Save(); }
        public static bool Note(MailSettings S, bool existingUser)
        {
            var prev = S.LastVersion; var now = Program.Version;
            if (prev == now) return false;
            bool updated = prev != null ? Compare(prev, now) < 0 : existingUser;
            if (updated && Compare(prev ?? "1.9", "2.0") < 0 && Compare(S.WhatsNewSeen == null || S.WhatsNewSeen.StartsWith(Pending) ? "0" : S.WhatsNewSeen, "2.0") < 0) S.WhatsNewSeen = Pending + "2.0";
            else if (prev == null && S.WhatsNewSeen == null) S.WhatsNewSeen = "2.0";   // a fresh install: nothing to tell
            S.LastVersion = now;
            return true;
        }
        public static bool Showing(MailSettings S) { return S.WhatsNewSeen != null && S.WhatsNewSeen.StartsWith(Pending); }
        public static void Dismiss(MailSettings S) { S.WhatsNewSeen = Showing(S) ? S.WhatsNewSeen.Substring(Pending.Length) : S.WhatsNewSeen ?? Program.Version; S.Save(); }

        public static readonly string[][] New20 =
        {
            new[] { "Hallow Email Sync", "VIPs, rules, signatures, templates, snoozes and more follow you between PCs and the phone app - end-to-end encrypted." },
            new[] { "Today", "Meetings, tasks, follow-ups, deliveries and VIP mail on one page - it can be your home view." },
            new[] { "Safe start", "If Hallow Email can't start twice in a row, it starts in Safe mode and shows what went wrong. Settings > Diagnostics tests each account's connection." },
            new[] { "Big mailboxes", "The list only draws what's on screen, and search uses an index - 100,000 messages stay quick." },
            new[] { "Accessibility", "Names for screen readers everywhere, F6 between panes, ? for the shortcuts, high contrast and text size 90-150%." },
            new[] { "Moving in", "Bring contacts (CSV, vCard), Thunderbird and Windows Live Mail folders and Outlook signatures - Settings > Moving in." },
        };
        public static FrameworkElement Card(MainWindow w)
        {
            var S = w.c.S; if (!Showing(S) || SafeStart.On || AppLock.Locked) return null;
            var sp = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var x = Ui.IconBtn("Not now", () => { Dismiss(S); w.Rebuild(); }, "Close What's new"); DockPanel.SetDock(x, Dock.Right); head.Children.Add(x);
            var t = Ui.T("What's new in Hallow Email " + Program.Version, 14, true); t.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(t);
            sp.Children.Add(head);
            var grid = new WrapPanel();
            foreach (var n in New20.Take(4))
            {
                var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Width = 300, Margin = new Thickness(0, 0, 16, 6), Foreground = Ui.R("Muted") };
                tb.Inlines.Add(new System.Windows.Documents.Run(n[0] + ". ") { FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Text") }); tb.Inlines.Add(new System.Windows.Documents.Run(n[1]));
                grid.Children.Add(tb);
            }
            sp.Children.Add(grid);
            var acts = new WrapPanel { Margin = new Thickness(-10, 2, 0, 0) };
            acts.Children.Add(Ui.Ghost("Set up sync...", () => { Dismiss(S); w.Show("settings"); if (w.c.Sync != null && Dialogs.AutoAnswer == null) SyncUi.SetupWindow(w).ShowDialog(); }, "Start Hallow Email Sync"));
            acts.Children.Add(Ui.Ghost("Today", () => { Dismiss(S); w.Show("today"); }, "Open the Today page"));
            acts.Children.Add(Ui.Ghost("What's new", () => HistoryWindow(w).ShowDialog(), "Everything in 2.0 and before"));
            sp.Children.Add(acts);
            var card = new Border { Child = sp, Background = Ui.R("Panel"), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 10, 10), BorderBrush = Ui.R("AccentBrush"), BorderThickness = new Thickness(1) };
            AutomationProperties.SetName(card, "What's new in Hallow Email " + Program.Version);
            return card;
        }

        // ---- version history
        public static readonly string[][] History =
        {
            new[] { "2.0", "Hallow Email Sync between your PCs and the phone app (end-to-end encrypted, through a folder you pick); the Today page; Safe start and Settings > Diagnostics; quick 100,000-message mailboxes; screen readers, keyboard, high contrast and text size; moving in from Outlook, Thunderbird, Windows Live Mail and Google contacts." },
            new[] { "1.9", "Smart cards for deliveries, trips and bills; VIPs and Focused / Other; sweeps; Send later and repeating mail; signatures with pictures; ignore a conversation; read aloud; the lock screen." },
            new[] { "1.8", "Meetings you organise; colour categories; better search; folders On this PC; mail merge; shared mailboxes; server rules." },
            new[] { "1.7", "Microsoft 365 work and school accounts; S/MIME; a full offline copy; Hallow Email as the default mail app; find a time." },
            new[] { "1.6", "Tasks; Quick Steps; contact groups and address-book sync; spelling; reply from the note; read receipts; reading pane and density choices." },
            new[] { "1.5", "Follow-ups (\"Remind me if no reply\"); attachments view; backup and import; clean-up suggestions; save and print." },
            new[] { "1.4", "The calendar: day / week / month / agenda, repeating events, reminders, CalDAV, Google and Microsoft calendars." },
            new[] { "1.3", "Contacts; calendar invites; templates and quick replies; snooze; rules." },
            new[] { "1.2", "A calmer look matching the rest of Hallow." },
            new[] { "1.1", "Per-account status for Hallow Remote and Hub." },
            new[] { "1.0", "IMAP and SMTP accounts with app passwords or your own OAuth sign-in; the spam filter and Screener; masked addresses; tracker blocking." },
        };
        public static Window HistoryWindow(Window owner)
        {
            var win = Dialogs.Make("Hallow Email", 600, owner);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            win.Content = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 620 };
            sp.Children.Add(Ui.T("What's new", 15, true, null, 4));
            sp.Children.Add(Ui.Muted("You have Hallow Email " + Program.Version + ".", 12, 12));
            foreach (var n in New20)
            {
                var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 6) };
                tb.Inlines.Add(new System.Windows.Documents.Run(n[0] + ". ") { FontWeight = FontWeights.SemiBold }); tb.Inlines.Add(new System.Windows.Documents.Run(n[1]) { Foreground = Ui.R("Muted") });
                sp.Children.Add(tb);
            }
            var cap = Ui.Caps("Version history"); cap.Margin = new Thickness(0, 12, 0, 8); sp.Children.Add(cap);
            foreach (var h in History)
            {
                var d = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                var v = Ui.Num(h[0], 12.5, Ui.R(h[0] == Program.Version ? "AccentBrush" : "Text")); v.Width = 40; v.VerticalAlignment = VerticalAlignment.Top; d.Children.Add(v);
                d.Children.Add(new TextBlock { Text = h[1], TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.R("Muted") });
                AutomationProperties.SetName(d, "Version " + h[0] + ": " + h[1]);
                sp.Children.Add(d);
            }
            var bar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            var ok = Ui.Btn("Close", () => win.Close(), true); ok.Margin = new Thickness(0); ok.IsDefault = true; bar.Children.Add(ok); sp.Children.Add(bar);
            return win;
        }
    }
}
