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
            if (updated && Compare(S.WhatsNewSeen == null || S.WhatsNewSeen.StartsWith(Pending) ? "0" : S.WhatsNewSeen, now) < 0) S.WhatsNewSeen = Pending + now;
            else if (prev == null && S.WhatsNewSeen == null) S.WhatsNewSeen = now;   // a fresh install: nothing to tell
            S.LastVersion = now;
            return true;
        }
        public static bool Showing(MailSettings S) { return S.WhatsNewSeen != null && S.WhatsNewSeen.StartsWith(Pending); }
        public static void Dismiss(MailSettings S) { S.WhatsNewSeen = Showing(S) ? S.WhatsNewSeen.Substring(Pending.Length) : S.WhatsNewSeen ?? Program.Version; S.Save(); }

        // 2.1
        public static readonly string[][] New21 =
        {
            new[] { "Block sender", "Mail from a blocked address or domain goes straight to Junk - on Gmail, Outlook or your mail server too where it can. Report phishing is one click." },
            new[] { "DKIM and DMARC", "Hallow Email checks the signatures itself and says in plain words whether a sender is who they claim - the provider's verdict is a second opinion." },
            new[] { "Send later while closed", "Send later, snooze, follow-ups and repeating email work even when Hallow Email isn't open." },
            new[] { "Working hours and timeboxing", "Shaded working hours, Book focus time, and drag a task onto the calendar to book time for it." },
            new[] { "Share your calendar", "Give someone View or Edit access to a Google or Microsoft calendar, and see who has it." },
            new[] { "Masked addresses with Hallow Keys", "Hallow Keys can ask for a new masked address while you sign up - you confirm it here. Replies go out from the masked address." },
        };
        // 2.1.1: the one new thing first, then 2.1's (the card shows the first five)
        public static readonly string[][] New211 =
        {
            new[] { "Masked addresses on all your devices", "Your masked addresses now go to your other PCs and the phone app through Hallow Email Sync - the phone can ask this PC to turn one off. Never the Cloudflare token." },
        };
        // 2.5: the new look first (the pages moved into the bar)
        public static readonly string[][] New25 =
        {
            new[] { "A new look", "Neutral black or clean white, rounder corners. The pages are icons in the slim bar on the left - hover for the name." },
        };
        // 2.3: the two new things first, then 2.2's (the card shows the first five)
        public static readonly string[][] New23 =
        {
            new[] { "Encrypted subjects", "Encrypted PGP mail now hides its subject too (\"...\" outside), the way Thunderbird and Proton do - and their encrypted subjects show here." },
            new[] { "PGP keys on all your PCs", "Other people's public keys go to your other PCs through Hallow Email Sync - never your own secret keys or passphrases." },
        };
        // 2.2: PGP and Proton Mail first (the card shows the first five)
        public static readonly string[][] New22 =
        {
            new[] { "PGP encryption", "Make or import a PGP key (Settings > Encryption), then Encrypt (PGP) and Sign (PGP) when you write - it works with Proton Mail, GnuPG and Thunderbird." },
            new[] { "Proton Mail", "Add your Proton account through Proton Mail Bridge: Add account > Proton Mail (via Bridge), with the Bridge password." },
            new[] { "Encrypted mail you get", "PGP mail opens here with your key, signatures are checked, and keys that come with mail can be added in one click." },
        };
        public static string[][] New { get { return New25.Concat(New23).Concat(New22).Concat(New211).Concat(New21).ToArray(); } }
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
            foreach (var n in New.Take(5))
            {
                var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Width = 300, Margin = new Thickness(0, 0, 16, 6), Foreground = Ui.R("Muted") };
                tb.Inlines.Add(new System.Windows.Documents.Run(n[0] + ". ") { FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Text") }); tb.Inlines.Add(new System.Windows.Documents.Run(n[1]));
                grid.Children.Add(tb);
            }
            sp.Children.Add(grid);
            var acts = new WrapPanel { Margin = new Thickness(-10, 2, 0, 0) };
            acts.Children.Add(Ui.Ghost("Settings", () => { Dismiss(S); w.Show("settings"); }, "Encryption: your PGP keys, and other people's"));
            acts.Children.Add(Ui.Ghost("Calendar", () => { Dismiss(S); w.Show("calendar"); }, "Working hours, focus time and sharing"));
            acts.Children.Add(Ui.Ghost("What's new", () => HistoryWindow(w).ShowDialog(), "Everything in " + Program.Version + " and before"));
            sp.Children.Add(acts);
            var card = new Border { Child = sp, Background = Ui.R("Panel"), CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 10, 10, 10), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1) };
            AutomationProperties.SetName(card, "What's new in Hallow Email " + Program.Version);
            return card;
        }

        // ---- version history
        public static readonly string[][] History =
        {
            new[] { "2.5", "A new look: neutral black or clean white, rounder corners, and Today, Mail, Calendar, Tasks, Contacts and Settings as icons in a slim bar on the left (hover for the name)." },
            new[] { "2.4", "Switches, tabs and option buttons work for screen readers and other accessibility tools" },
            new[] { "2.3", "PGP subjects are encrypted too (protected headers), and other people's PGP public keys go to your other PCs through Hallow Email Sync." },
            new[] { "2.2", "PGP (OpenPGP): your own keys, Encrypt (PGP) and Sign (PGP), reading encrypted and signed PGP mail, keys from Autocrypt, attachments and WKD; Proton Mail through Proton Mail Bridge." },
            new[] { "2.1.1", "Masked addresses go to your other PCs and the phone app through Hallow Email Sync; the phone's Turn off / Turn on / Delete are done by the PC with your domain connected." },
            new[] { "2.1", "Block sender and Report phishing; DKIM and DMARC checked by the app; Send later, snooze and repeating email while it's closed; share your calendar; working hours, focus time and timeboxing; masked addresses for Hallow Keys." },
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
            foreach (var n in New)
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
