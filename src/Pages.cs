// Hallow Email - the full pages: Settings (accounts, look, reading, sending, spam filter, Screener, notifications), Rules, the
// Unsubscribe finder, Your addresses (Cloudflare Email Routing + masked addresses) and the Outbox.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MimeKit;

namespace HallowEmail
{
    public static class PageBuilder
    {
        static ScrollViewer Page(StackPanel sp) { return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; }
        static StackPanel Panel(string title, string sub)
        {
            var sp = new StackPanel { Margin = new Thickness(32, 24, 32, 32), MaxWidth = 960, HorizontalAlignment = HorizontalAlignment.Left };
            sp.Children.Add(Ui.T(title, 22, true, null, 4)); if (sub != null) sp.Children.Add(Ui.Muted(sub, 12, 20));
            return sp;
        }
        public static Border Section(string caps, params UIElement[] items)
        {
            var sp = new StackPanel(); sp.Children.Add(Ui.Caps(caps)); var gap = new Border { Height = 10 }; sp.Children.Add(gap);
            foreach (var i in items) if (i != null) sp.Children.Add(i);
            var card = Ui.Card(sp); card.Margin = new Thickness(0, 0, 0, 12); return card;
        }
        public static FrameworkElement Build(MainWindow w, string page)
        {
            switch (page)
            {
                case "settings": return Settings(w);
                case "today": return TodayPage.Build(w);   // 2.0 (Today200.cs)
                case "rules": return RulesPage(w);
                case "unsubscribe": return Unsub(w);
                case "masked": return Masked(w);
                case "outbox": return Outbox(w);
                case "contacts": return ContactsPage.Build(w);   // 1.3
                case "templates": return TemplatesPage.Build(w);
                case "calendar": return CalendarPage.Build(w);   // 1.4
                case "attachments": return AttachmentsPage.Build(w);   // 1.5
                case "tasks": return TasksPage.Build(w);   // 1.6
                case "trips": return SmartCards.Page(w);   // 1.9: Deliveries & trips
                case "scheduled": return ScheduledPage.Build(w);   // 1.9: Send later and repeating mail
            }
            return Ui.Muted("Nothing here.", 12);
        }

        // ---------------- settings
        static FrameworkElement AboutRow(MainWindow w)
        {
            var r = new WrapPanel { Margin = new Thickness(-10, 0, 0, 6) };
            r.Children.Add(Ui.Ghost("What's new", () => Welcome.HistoryWindow(w).ShowDialog(), "What's new in " + Program.Version + " and the version history"));
            r.Children.Add(Ui.Ghost("Keyboard shortcuts", () => A11y.ShortcutWindow(w).ShowDialog(), "Every shortcut (press ? anywhere)"));
            return r;
        }
        // 1.6: Settings > Reading: what to do when someone asks for a read receipt
        static FrameworkElement ReceiptChoice(MainWindow w)
        {
            var S = w.c.S; var sp = new StackPanel { Margin = new Thickness(0, 8, 0, 6) };
            var row = new DockPanel(); var t = Ui.Muted("Read receipts", 12.5); t.Width = 130; t.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(t);
            var wp = new WrapPanel();
            foreach (var o in new[] { new[] { "ask", "Ask" }, new[] { "always", "Always send" }, new[] { "never", "Never send" } })
            { var v = o[0]; var b = new ToggleButton { Style = Ui.S("Chip"), Content = o[1], IsChecked = (S.ReadReceipts ?? "ask") == v, Margin = new Thickness(0, 0, 6, 0) }; b.Click += (s, e) => { S.ReadReceipts = v; S.Save(); w.Show("settings"); }; wp.Children.Add(b); }
            row.Children.Add(wp); sp.Children.Add(row);
            sp.Children.Add(Ui.Muted("Even with Always, newsletters, automatic mail and people you've never written to are only asked about.", 11.5, 0));
            return sp;
        }
        static FrameworkElement Settings(MainWindow w)
        {
            var c = w.c; var S = c.S;
            var sp = Panel("Settings", "Everything Hallow Email keeps is on this PC: mail cache, accounts, rules and the spam filter are encrypted with a key only your Windows user can open.");
            // accounts
            var acc = new StackPanel();
            foreach (var a in c.P.Accounts)
            {
                var aa = a; var row = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };   // 1.2: the account, then its actions underneath (fits narrow windows)
                var b = new WrapPanel { Margin = new Thickness(-10, 6, 0, 0) };
                b.Children.Add(Ui.Ghost("Edit", () => new AccountWizard(c, aa).Show()));
                b.Children.Add(Ui.Ghost("Signature...", () => TemplatesPage.EditSignature(w, aa)));   // 1.3: a proper multi-line editor
                b.Children.Add(Ui.Ghost("Send as...", () => { var s = Dialogs.Ask(w, "Extra From addresses for " + aa.Email, "Addresses you can send as through this account's outgoing server (comma separated) - for example your own domain (Your addresses). Your provider has to allow it (Gmail: Settings > Accounts > Send mail as).", string.Join(", ", aa.SendAs)); if (s == null) return; aa.SendAs = s.Split(',', ';').Select(x => x.Trim()).Where(x => x.Contains("@")).Distinct().ToList(); c.P.Save(); w.Say("Saved."); }));
                var sens = new ComboBox { Style = Ui.S("Combo"), Width = 170, ToolTip = "Spam filter sensitivity for this account" };
                foreach (var o in new[] { new[] { "low", "Spam filter: low" }, new[] { "normal", "Spam filter: normal" }, new[] { "high", "Spam filter: high" } }) { var it = new ComboBoxItem { Content = o[1], Tag = o[0], Style = Ui.S("ComboItem") }; sens.Items.Add(it); if (o[0] == aa.Sensitivity) sens.SelectedItem = it; }
                sens.SelectionChanged += (s, e) => { aa.Sensitivity = (string)((ComboBoxItem)sens.SelectedItem).Tag; c.P.Save(); };
                b.Children.Add(sens);
                b.Children.Add(Ui.Ghost("Calendar...", () => { CalAccountWindow.Open(w, aa); w.Show("settings"); }, aa.CalendarOn ? "The calendar is on for this account" : "Show this account's calendar (asks for permission first)"));   // 1.4
                // 1.6: each asks for its own permission only when you turn it on
                b.Children.Add(Ui.Ghost("Tasks...", () => { FeatureWindow.Open(w, aa, TaskUi.Spec(c)); w.Show("settings"); }, aa.TasksOn ? "Tasks are on for this account" : "Sync this account's task lists (asks for permission first)"));
                b.Children.Add(Ui.Ghost("Contacts...", () => { FeatureWindow.Open(w, aa, ContactSync.Spec(c)); w.Show("settings"); }, aa.ContactsOn ? "Contacts sync is on for this account" : "Sync this account's address book (asks for permission first)"));
                b.Children.Add(Ui.Ghost("Automatic replies...", () => { AutoReplies.Open(w, aa); w.Show("settings"); }, "Out of office: an automatic answer while you're away"));
                b.Children.Add(Ui.Ghost("Shared mailboxes...", () => { SharedBoxes.Window(c, aa, w).ShowDialog(); w.Show("settings"); }, SharedBoxes.Of(c.P, aa.Id).Count > 0 ? SharedBoxes.Of(c.P, aa.Id).Count + " shared or delegate mailboxes" : "Open a mailbox someone shared with you, and send as or on behalf of it"));   // 1.8
                b.Children.Add(Ui.Ghost("Certificate...", () => { SmimeUi.Open(w, aa); w.Show("settings"); }, string.IsNullOrEmpty(aa.SmimeCert) ? "Sign and encrypt mail with your own certificate (S/MIME)" : "Your S/MIME certificate for this account"));   // 1.7
                b.Children.Add(Ui.Danger("Remove", () => { if (!Dialogs.Confirm(w, "Remove " + aa.Email + "?", "Hallow Email forgets this account: its password, its cached mail on this PC and any mail waiting to be sent from it. Your mail on the server isn't touched.", "Remove", true)) return; c.RemoveAccount(aa); w.Show("settings"); }));
                sens.VerticalAlignment = VerticalAlignment.Center; sens.Margin = new Thickness(6, 0, 8, 0);
                var info = new StackPanel();
                info.Children.Add(Icons.WithText(Preset.Get(a.Preset).Icon, a.Display + "  -  " + a.Email, 13, Ui.R("Text")));
                info.Children.Add(Ui.Muted((GraphMail.Is(a) ? "Microsoft 365 work or school account" : a.Auth == "password" ? "App password" : "OAuth (" + (a.Auth == "oauth-google" ? "Google" : "Microsoft") + ")") + "  |  " + MainWindow.StateText(Snap.On ? "idle" : c.E.State(a.Id)), 11.5));
                var wk = c.E.W(a.Id); var att = Snap.On || wk == null ? null : wk.AttentionCode;
                if (att != null) { var at = Ui.Muted("Needs attention: " + Attention.Text(att), 11.5); at.Foreground = Ui.R("Amber"); info.Children.Add(at); }
                row.Children.Add(info); row.Children.Add(b); acc.Children.Add(row);
            }
            if (c.P.Accounts.Count == 0) acc.Children.Add(Ui.Muted("No accounts yet.", 12.5, 8));
            var add = Ui.Btn("Add an account", () => new AccountWizard(c).Show()); add.HorizontalAlignment = HorizontalAlignment.Left; acc.Children.Add(add);
            sp.Children.Add(Section("Accounts", acc));
            // look
            var look = new WrapPanel();
            foreach (var o in new[] { new[] { "hallow", "Follow Hallow" }, new[] { "light", "Light" }, new[] { "dark", "Dark" } })
            { var v = o[0]; var t = new ToggleButton { Style = Ui.S("Chip"), Content = o[1], IsChecked = S.Look == v, Margin = new Thickness(0, 0, 6, 0) }; t.Click += (s, e) => { c.SetLook(v); if (c.Main != null) c.Main.Show("settings"); }; look.Children.Add(t); }
            sp.Children.Add(Section("Look", look, Ui.Muted("Follow Hallow = the Light / Dark / Same as Windows switch in Hallow Toolkit.", 11.5, 6),
                Ui.Switch("Use the Hallow accent colour", S.UseHallowAccent, on => { S.UseHallowAccent = on; S.Save(); c.ApplyLook(); }),
                Ui.Switch("Use the Hallow icon (Hallow Hub's tray menu) instead of my own", S.UseHallowIcon, on => { S.UseHallowIcon = on; S.Save(); c.CheckHost(); }),
                WindowsUi.LookItems(w)));   // 1.6: reading pane, density, conversations
            // 2.0: the home view, text size, high contrast (A11y200.cs)
            var home = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            foreach (var o in new[] { new[] { "inbox", "Inbox" }, new[] { "today", "Today" } })
            { var v = o[0]; var t = new ToggleButton { Style = Ui.S("Chip"), Content = o[1], IsChecked = S.StartPage == v, Margin = new Thickness(0, 0, 6, 0) }; System.Windows.Automation.AutomationProperties.SetName(t, "Start on " + o[1]); t.Click += (s, e) => { S.StartPage = v; S.Save(); w.Show("settings"); }; home.Children.Add(t); }
            var homeRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) }; var homeT = Ui.Muted("Start on", 12.5); homeT.Width = 130; homeT.VerticalAlignment = VerticalAlignment.Center; homeRow.Children.Add(homeT); homeRow.Children.Add(home);
            sp.Children.Add(Section("Home and readability", new UIElement[] { homeRow }.Concat(A11y.SettingsItems(w)).ToArray()));
            // reading & privacy
            sp.Children.Add(Section("Reading and privacy",
                Ui.Muted("Remote images and tracking pixels are always blocked until you click \"Load images from this sender\" - trackers stay blocked even then. Tracker list: " + Trackers.Source + " (" + Trackers.Count + " hosts).", 12, 6),
                Ui.Switch("Always show mail as plain text (no formatted view)", S.SafeTextView, on => { S.SafeTextView = on; S.Save(); }),
                ReceiptChoice(w),   // 1.6
                SenderList(w, "Senders allowed to show images", c.P.ImageSenders)));
            // 1.6: writing
            sp.Children.Add(Section("Writing",
                Ui.Switch("Check spelling as I type (in the Windows language)", S.SpellCheck, on => { S.SpellCheck = on; S.Save(); }),
                Ui.Muted("Right-click a word with a red line for suggestions, Ignore or Add to dictionary. Your own words: " + Spelling.Words().Count + " (custom.lex in the data folder). Paste or drag pictures straight into the text; type @ and a name to add someone to To.", 11.5, 0)));
            // 1.6: Quick Steps
            sp.Children.Add(Section("Quick Steps", QuickStepsUi.Items(w)));
            // 1.8: colour categories, search, folders On this PC, calendar view, mail merge
            var catRow = new WrapPanel { Margin = new Thickness(-10, 0, 0, 0) }; catRow.Children.Add(Ui.Ghost("Categories...", () => { HallowEmail.CategoryList.CategoriesWindow(c, w).ShowDialog(); w.Show("settings"); }, "Names, colours and shortcuts (Ctrl+F2..F12)"));
            int catN; lock (c.P) catN = c.P.Categories.Count;
            sp.Children.Add(Section("Categories", Ui.Muted("Colour categories work like Outlook's: " + catN + (catN == 1 ? " category" : " categories") + ". They show as coloured pills in the list, the reader and the calendar, and sync as Outlook categories, Gmail labels or IMAP keywords.", 12, 6), catRow));
            sp.Children.Add(Section("Search",
                Ui.Switch("Show \"Search the server\" for mail that isn't on this PC yet", S.ServerSearch, on => { S.ServerSearch = on; S.Save(); }),
                Ui.Muted("Search words: before:2026-01-31 after: older_than:2w newer_than: larger:5M smaller: in:inbox in:pc filename:pdf category:Red - or use the options button in the search box.", 11.5, 0)));
            var pcRow = new WrapPanel { Margin = new Thickness(-10, 0, 0, 0) }; pcRow.Children.Add(Ui.Ghost("New folder...", () => { var n = Dialogs.Ask(w, "New folder on this PC", "Mail you move here is downloaded whole and kept only on this PC (encrypted, searchable).", ""); if (string.IsNullOrWhiteSpace(n)) return; var err = LocalFolders.Create(c.Store, n); w.Say(err ?? "Made " + n.Trim() + " on this PC."); w.BuildSide(); }));
            pcRow.Children.Add(Ui.Ghost("Archive old mail to this PC...", () => LocalFolders.ArchiveDialog(w)));
            sp.Children.Add(Section("Folders on this PC", Ui.Muted(LocalFolders.Count(c.Store) + " messages kept only on this PC.", 12, 6), pcRow));
            sp.Children.Add(Section("Calendar", CalExtras.SettingsCard(w)));
            sp.Children.Add(Section("Mail merge", MailMerge.SettingsCard(w)));
            // 1.6: contacts
            var groups = new WrapPanel { Margin = new Thickness(-10, 0, 0, 0) }; groups.Children.Add(Ui.Ghost("Groups...", () => ContactGroupsUi.Manage(w), "Contact groups you can send to in one go"));
            sp.Children.Add(Section("Contacts",
                Ui.Switch("Show contact photos from synced address books", S.ContactPhotos, on => { S.ContactPhotos = on; S.Save(); if (ContactSync.Current != null) ContactSync.Current.SyncNow(); }),
                Ui.Muted("Turn on contacts sync per account (Accounts > Contacts...). Synced contacts merge with the ones learned from your mail by email address - no duplicates.", 11.5, 4),
                groups));
            // sorting & spam
            sp.Children.Add(Section("Spam filter and sorting",
                Ui.Switch("Spam filter (private, learns from your Spam / Not spam clicks)", S.SpamFilter, on => { S.SpamFilter = on; S.Save(); }),
                Ui.Muted("Spam is moved to the account's Junk folder with the reason shown - never deleted. People you've written to are never marked as spam. Learned: " + c.P.Bayes.NS + " spam / " + c.P.Bayes.NH + " good messages.", 11.5, 6),
                Ui.Switch("Screener: first-time senders wait until I let them in", S.Screener, on => { S.Screener = on; if (on) Screener.TurnOn(c.P); S.Save(); c.P.Save(); w.BuildSide(); }),
                Ui.Muted("Turning it on lets everyone who has already written to you through; only new senders wait.", 11.5, 6),
                CategoryList(w)));
            // sending
            var undo = new WrapPanel();
            foreach (var n in new[] { 0, 5, 10, 20, 30 }) { var nn = n; var t = new ToggleButton { Style = Ui.S("Chip"), Content = n == 0 ? "Off" : n + " s", IsChecked = S.UndoSeconds == n, Margin = new Thickness(0, 0, 6, 0) }; t.Click += (s, e) => { S.UndoSeconds = nn; S.Save(); w.Show("settings"); }; undo.Children.Add(t); }
            sp.Children.Add(Section("Sending", Ui.Muted("Undo send: how long mail waits before it really goes.", 12, 6), undo,
                Ui.Muted("Send later and snoozes wait on this PC: Hallow Email must be running at that time (it sends anything overdue as soon as it starts).", 11.5, 0)));
            // notifications
            sp.Children.Add(Section("Inbox", FocusSort.Items(w)));   // 1.9: Focused / Other, VIPs
            var ign = IgnoreUi.Items(w); if (ign != null) sp.Children.Add(Section("Ignored conversations", ign));   // 1.9
            sp.Children.Add(Section("Privacy", LockSettings.Items(w)));   // 1.9: the lock screen
            sp.Children.Add(Section("Notifications",
                Ui.Switch("A quiet note for new mail from People (through Hallow Hub's icon when it hosts it)", S.NotifyPeople, on => { S.NotifyPeople = on; S.Save(); }),
                Ui.Switch("Also while a game is running", S.NotifyDuringGames, on => { S.NotifyDuringGames = on; S.Save(); }),
                Ui.Switch("Reply straight from the note (when one new message comes in)", S.ReplyNotes, on => { S.ReplyNotes = on; S.Save(); }),   // 1.6
                Ui.Muted("Newsletters, receipts, notifications and the Screener never notify. Games: Delta Force, Discovery, and whatever Hallow Hub says you're playing.", 11.5, 0)));
            // 1.5: back up (Backup150.cs)
            sp.Children.Add(Section("Backup", BackupUi.Items(w)));
            sp.Children.Add(Section("Moving in", MovingIn.Items(w)));   // 2.0 (MovingIn200.cs)
            sp.Children.Add(Section("Sync", SyncUi.Items(w)));   // 2.0: Hallow Email Sync (SyncUi200.cs)
            // 1.7: the full offline copy (Offline170.cs) and the default mail app (DefaultApp170.cs)
            sp.Children.Add(Section("Storage", OfflineCopy.Items(w)));
            sp.Children.Add(Section("Apps", DefaultApp.Items(w)));
            // app
            var app = new WrapPanel();
            app.Children.Add(Ui.Ghost("Check for updates", () => c.CheckForUpdate(true)));
            app.Children.Add(Ui.Ghost("Open data folder", () => { if (!Snap.On) try { System.Diagnostics.Process.Start("explorer.exe", "\"" + MailSettings.Dir + "\""); } catch { } }));
            sp.Children.Add(Section("App", Ui.Switch("Start with Windows (in the tray)", c.StartsWithWindows(), on => c.SetStartWithWindows(on)), app));
            sp.Children.Add(Section("Diagnostics", Diag.Items(w)));   // 2.0 (Diag200.cs)
            // about: the one place that names what powers Hallow Email (everyday screens use Hallow's own words)
            sp.Children.Add(Section("About",
                Ui.T("Hallow Email " + Program.Version, 13, true, null, 4),
                AboutRow(w),   // 2.0: what's new and the version history, the keyboard shortcuts
                Ui.Muted("What powers it:", 12, 4),
                Ui.Muted("- MailKit and MimeKit (MIT, .NET Foundation and Contributors): talking to your mail servers and reading messages", 11.5, 2),
                Ui.Muted("- Microsoft Edge WebView2 (Microsoft's licence): the locked-down formatted mail view", 11.5, 2),
                Ui.Muted("- Microsoft Defender (part of Windows): the virus scan before an attachment opens", 11.5, 2),
                Ui.Muted("- Windows data protection (DPAPI): the encryption key for your mail cache and passwords", 11.5, 2),
                Ui.Muted("- Cloudflare Email Routing: your own domain and masked addresses, only if you set them up", 11.5, 2),
                Ui.Muted("- Microsoft Graph: Microsoft 365 work and school accounts, only if you add one; Windows' certificate store (read only): S/MIME, only if you pick a certificate", 11.5, 2),   // 1.7
                Ui.Muted("- GitHub Releases: where the update check and updates come from", 11.5, 2),
                Ui.Muted("- Hallow Shield's tracker lists (EasyPrivacy, Peter Lowe's) when Hallow Browser is on this PC", 11.5, 2),
                Ui.Muted("- .NET support libraries (MIT) and Font Awesome Free icons (CC BY 4.0)", 11.5, 6),
                Ui.Muted("Licences are in the install folder.", 11.5, 0)));
            return Page(sp);
        }
        static FrameworkElement SenderList(MainWindow w, string title, List<string> list)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            sp.Children.Add(Ui.Muted(title + (list.Count == 0 ? ": none" : ":"), 12, 4));
            foreach (var s in list.ToList())
            {
                var ss = s; var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
                var x = Ui.Ghost("Remove", () => { lock (w.c.P) list.Remove(ss); w.c.P.Save(); w.Show("settings"); }); x.Padding = new Thickness(8, 3, 8, 3); DockPanel.SetDock(x, Dock.Right); row.Children.Add(x);
                row.Children.Add(new TextBlock { Text = ss, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(row);
            }
            return sp;
        }
        static FrameworkElement CategoryList(MainWindow w)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            var d = w.c.P.SenderCategory;
            sp.Children.Add(Ui.Muted("Senders you moved to another tab" + (d.Count == 0 ? ": none yet (right-click a message > Always show ... in)" : ":"), 12, 4));
            foreach (var kv in d.ToList())
            {
                var k = kv.Key; var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
                var x = Ui.Ghost("Remove", () => { lock (w.c.P) w.c.P.SenderCategory.Remove(k); w.c.P.Save(); w.Show("settings"); }); x.Padding = new Thickness(8, 3, 8, 3); DockPanel.SetDock(x, Dock.Right); row.Children.Add(x);
                row.Children.Add(new TextBlock { Text = k + "  ->  " + Sorter.Title(kv.Value), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(row);
            }
            return sp;
        }

        // ---------------- rules
        static FrameworkElement RulesPage(MainWindow w)
        {
            var c = w.c;
            var sp = Panel("Rules", "Sort new mail as it arrives in the inbox: move it, label it, mark it read, star it, archive it or get a note. Rules run on this PC and act on the server (moves sync to every device).");
            var add = Ui.Btn("New rule", () => EditRule(w, new Rule { Id = Guid.NewGuid().ToString("N").Substring(0, 10), Name = "New rule" }, true)); add.HorizontalAlignment = HorizontalAlignment.Left; add.Margin = new Thickness(0, 0, 0, 12);
            sp.Children.Add(add);
            sp.Children.Add(Ui.Muted("Rules run on new mail. To run one on mail you already have, use Run now... - it shows how many messages match and asks first.", 12, 10));
            foreach (var r in c.P.Rules.ToList())
            {
                var rr = r; var row = new DockPanel();
                var b = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(b, Dock.Right);
                b.Children.Add(Ui.Switch(r.On ? "On" : "Off", r.On, on => { rr.On = on; c.P.Save(); w.Show("rules"); }));
                b.Children.Add(Ui.Ghost("Run now...", () => { RuleRun.Ask(w, rr); w.Show("rules"); }, "Run this rule on a folder (asks first)"));
                b.Children.Add(Ui.Ghost("Edit", () => EditRule(w, rr, false)));
                if (rr.RunsOn == "server") b.Children.Add(Ui.Ghost("This PC only", () => ServerRules.Back(w, rr, () => w.Show("rules")), "Take it off the server; this PC runs all of it"));   // 1.8
                else b.Children.Add(Ui.Ghost("Run on the server...", () => { ServerRules.Dialog(w, rr, () => w.Show("rules")).ShowDialog(); w.Show("rules"); }, "Let the mail server run it, even while this PC is off"));
                b.Children.Add(Ui.Danger("Delete", () => { if (!Dialogs.Confirm(w, "Delete the rule \"" + rr.Name + "\"?", "Mail it already sorted stays where it is." + (rr.RunsOn == "server" ? " It's taken off the server too." : ""), "Delete", true)) return; lock (c.P) c.P.Rules.Remove(rr); c.P.Save(); if (rr.RunsOn == "server") { var ui = w.Dispatcher; System.Threading.ThreadPool.QueueUserWorkItem(_ => { var err = ServerRules.Forget(c.P, rr); if (err != null) ui.BeginInvoke(new Action(() => w.Say("Deleted here, but the server said: " + err))); }); } w.Show("rules"); }));
                foreach (FrameworkElement x in b.Children) x.VerticalAlignment = VerticalAlignment.Center;   // 1.8: a tall card doesn't stretch the buttons
                row.Children.Add(b);
                var info = new StackPanel(); var nameRow = new WrapPanel(); var nt = Ui.T(r.Name, 13.5, true); nt.Margin = new Thickness(0, 0, 8, 0); nameRow.Children.Add(nt); nameRow.Children.Add(ServerRules.Badge(c.P, r)); info.Children.Add(nameRow); info.Children.Add(Ui.Muted(Rules.Describe(r) + (r.Hits > 0 ? "   (used " + r.Hits + " times)" : ""), 12));   // 1.8: where it runs
                if (r.RunsOn == "server" && !string.IsNullOrEmpty(r.ServerNote)) info.Children.Add(Ui.Muted(r.ServerNote, 11.5));
                row.Children.Add(info);
                var card = Ui.Card(row, 12); card.Margin = new Thickness(0, 0, 0, 8); sp.Children.Add(card);
            }
            if (c.P.Rules.Count == 0) sp.Children.Add(Ui.Muted("No rules yet. Tip: right-click a message > Create rule from this email.", 12.5));
            var sugg = Suggestions.Make(c.P, c.Store.All());
            if (sugg.Count > 0) { sp.Children.Add(Ui.Caps("Suggestions", 10.5)); foreach (var s in sugg) sp.Children.Add(Ui.Muted(s.Text, 12.5, 4)); }
            var swc = SweepsUi.Card(w); ((FrameworkElement)swc).Margin = new Thickness(0, 14, 0, 12); sp.Children.Add(swc);   // 1.9: Sweeps
            return Page(sp);
        }
        public static Window RuleWindow(Controller c, Rule r, bool isNew, Action saved)
        {
            var win = Dialogs.Make("Rule - Hallow Email", 560, null); win.ResizeMode = ResizeMode.CanResize;
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(Ui.T(isNew ? "New rule" : "Edit rule", 16, true, null, 8));
            var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) }); g.ColumnDefinitions.Add(new ColumnDefinition()); int row = 0;
            Action<string, FrameworkElement> line = (l, el) => { g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); var t = Ui.Muted(l, 12.5); t.VerticalAlignment = VerticalAlignment.Center; Grid.SetRow(t, row); g.Children.Add(t); el.Margin = new Thickness(0, 0, 0, 6); Grid.SetRow(el, row); Grid.SetColumn(el, 1); g.Children.Add(el); row++; };
            var name = Ui.Field(r.Name); name.FontFamily = (System.Windows.Media.FontFamily)Application.Current.FindResource("BodyFont"); line("Name", name);
            var from = Ui.Field(r.From); line("If the sender contains", from);
            var subj = Ui.Field(r.Subject); line("and the subject contains", subj);
            var to = Ui.Field(r.To); line("and To / Cc contains", to);
            var list = Ui.Field(r.ListId); line("and the mailing list is", list);
            var att = new ComboBox { Style = Ui.S("Combo") }; foreach (var o in new[] { "doesn't matter", "has an attachment", "has no attachment" }) att.Items.Add(new ComboBoxItem { Content = o, Style = Ui.S("ComboItem") }); att.SelectedIndex = r.HasAttachment == null ? 0 : r.HasAttachment.Value ? 1 : 2; line("Attachments", att);
            var move = Ui.Field(r.MoveTo); move.ToolTip = "A folder name on the server (e.g. Receipts). It's created when first used."; line("Then move to folder", move);
            var label = Ui.Field(r.Label); line("and add the label", label);
            var cat = new ComboBox { Style = Ui.S("Combo") }; cat.Items.Add(new ComboBoxItem { Content = "(keep the tab)", Tag = null, Style = Ui.S("ComboItem") }); foreach (var k in Sorter.Categories) cat.Items.Add(new ComboBoxItem { Content = "Show in " + Sorter.Title(k), Tag = k, Style = Ui.S("ComboItem") }); cat.SelectedIndex = r.Category == null ? 0 : Array.IndexOf(Sorter.Categories, r.Category) + 1; line("and", cat);
            sp.Children.Add(g);
            var read = Ui.Switch("Mark as read", r.MarkRead, null); var star = Ui.Switch("Star it", r.Star, null); var skip = Ui.Switch("Skip the inbox (archive it)", r.SkipInbox, null); var notify = Ui.Switch("Notify me (even if it's not from People)", r.Notify, null);
            var del = Ui.Switch("Delete it (moves to Trash)", r.Delete, null);   // 1.3
            foreach (var x in new[] { read, star, skip, notify, del }) sp.Children.Add(x);
            var msg = Ui.Muted("", 12); msg.Foreground = Ui.R("Red"); sp.Children.Add(msg);
            var btns = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            btns.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            var ok = Ui.Btn("Save rule", () =>
            {
                Func<TextBox, string> v = t => string.IsNullOrWhiteSpace(t.Text) ? null : t.Text.Trim();
                var n = new Rule { Id = r.Id, Name = v(name) ?? "Rule", From = v(from), Subject = v(subj), To = v(to), ListId = v(list), HasAttachment = att.SelectedIndex == 0 ? (bool?)null : att.SelectedIndex == 1, MoveTo = v(move), Label = v(label), Category = (string)((ComboBoxItem)cat.SelectedItem).Tag, MarkRead = read.IsChecked == true, Star = star.IsChecked == true, SkipInbox = skip.IsChecked == true, Notify = notify.IsChecked == true, Delete = del.IsChecked == true, On = r.On || isNew, Hits = r.Hits };
                if (n.From == null && n.Subject == null && n.To == null && n.ListId == null && n.HasAttachment == null) { msg.Text = "Give it at least one condition."; return; }
                if (n.MoveTo == null && n.Label == null && n.Category == null && !n.MarkRead && !n.Star && !n.SkipInbox && !n.Notify && !n.Delete) { msg.Text = "Give it at least one action."; return; }
                if (n.Delete && (n.MoveTo != null || n.SkipInbox)) { msg.Text = "Delete already moves it to Trash - turn off the other move."; return; }
                lock (c.P) { c.P.Rules.RemoveAll(x => x.Id == n.Id); c.P.Rules.Add(n); }
                c.P.Save(); win.Close(); if (saved != null) saved();
            }, true); ok.Margin = new Thickness(0); btns.Children.Add(ok);
            sp.Children.Add(btns); win.Content = sp;
            return win;
        }
        public static void EditRule(MainWindow w, Rule r, bool isNew)
        {
            var win = RuleWindow(w.c, r, isNew, () => { ServerRules.PushLater(w.c, w.c.P.Rules.FirstOrDefault(x => x.Id == r.Id) ?? r); /* 1.8: keep the server copy in step */ w.Say("Rule saved: " + Rules.Describe(w.c.P.Rules.First(x => x.Id == r.Id))); if (w.Page == "rules") w.Show("rules"); });
            win.Owner = w; win.WindowStartupLocation = WindowStartupLocation.CenterOwner; win.ShowDialog();
        }

        // ---------------- the Screener
        public static void ScreenerAnswer(MainWindow w, MailItem m, bool yes)
        {
            var c = w.c; var a = (m.FromAddr ?? "").ToLowerInvariant(); if (a.Length == 0) return;
            lock (c.P) { c.P.ScreenerOk.Remove(a); c.P.ScreenerNo.Remove(a); if (yes) c.P.ScreenerOk.Add(a); else c.P.ScreenerNo.Add(a); }
            var theirs = c.Store.All().Where(x => x.Screened && string.Equals(x.FromAddr, a, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var x in theirs) { x.Screened = false; c.Store.Put(x); if (!yes) c.E.Archive(x); }
            c.P.Save(); w.Current = null; w.Say(yes ? a + " is in - their mail goes to your inbox." : a + " is screened out - their mail is archived quietly."); w.MailChanged(); w.BuildSide();
        }

        // ---------------- unsubscribe finder
        static FrameworkElement Unsub(MainWindow w)
        {
            var c = w.c;
            var sp = Panel("Unsubscribe finder", "Newsletters and mailing lists in your cached mail, most mail first. Nothing is sent until you confirm: one-click unsubscribe (RFC 8058) is a single web request; otherwise a short email or the sender's page.");
            var rows = Unsubscribe.Finder(c.Store.All());
            if (rows.Count == 0) sp.Children.Add(Ui.Muted("No newsletters found in the cache yet.", 12.5));
            foreach (var r in rows.Take(150))
            {
                var rr = r; var row = new DockPanel();
                var b = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(b, Dock.Right);
                if (r.Header != null) b.Children.Add(Ui.Btn("Unsubscribe", () => UnsubscribeOne(w, rr.Sender, rr.Name, rr.Header, rr.Post, rr.Account)));
                b.Children.Add(Ui.Ghost("Archive automatically", () => { var rule = new Rule { Id = Guid.NewGuid().ToString("N").Substring(0, 10), Name = "Archive " + rr.Sender, From = rr.Sender, SkipInbox = true, MarkRead = true }; lock (c.P) c.P.Rules.Add(rule); c.P.Save(); w.Say("New mail from " + rr.Sender + " will be archived and marked read."); }));
                row.Children.Add(b);
                var info = new StackPanel();
                info.Children.Add(new TextBlock { Text = (r.Name ?? r.Sender), FontWeight = FontWeights.SemiBold, FontSize = 13 });
                var how = r.Kind == "oneclick" ? "one click" : r.Kind == "mailto" ? "by email" : r.Kind == "web" ? "on their web page" : "no unsubscribe link";
                info.Children.Add(Ui.Muted(r.Sender + "   |   " + r.Count + " message" + (r.Count == 1 ? "" : "s") + ", opened " + r.Opened + "   |   " + how, 11.5));
                row.Children.Add(info);
                var card = Ui.Card(row, 10); card.Margin = new Thickness(0, 0, 0, 6); sp.Children.Add(card);
            }
            return Page(sp);
        }
        public static Window UnsubWindow(string sender, string name, UnsubPlan plan, Action<bool> done)
        {
            return Dialogs.ConfirmWindow("Unsubscribe from " + (name ?? sender) + "?", plan.Describe + "\n\nHallow Email also keeps a rule so anything that still comes is archived.", plan.Kind == "web" ? "Open the page" : "Unsubscribe", false, done);
        }
        public static void UnsubscribeOne(MainWindow w, string sender, string name, string header, string post, string account)
        {
            var c = w.c; var plan = Unsubscribe.Plan(header, post);
            if (plan.Kind == "none") { Dialogs.Info(w, "Can't unsubscribe here", plan.Describe); return; }
            bool ok = false;
            if (Dialogs.AutoAnswer != null) ok = Dialogs.AutoAnswer("Unsubscribe from " + (name ?? sender) + "?");   // tests: never sends anything without a yes
            else { var win = UnsubWindow(sender, name, plan, a => ok = a); win.Owner = w; win.WindowStartupLocation = WindowStartupLocation.CenterOwner; win.ShowDialog(); }
            if (!ok) { w.Say("Nothing was sent - still subscribed."); return; }
            lock (c.P) c.P.Unsubscribed[(sender ?? "").ToLowerInvariant()] = DateTime.Now.ToString("s");   // 1.3: the reader shows "Unsubscribed"
            var rule = new Rule { Id = Guid.NewGuid().ToString("N").Substring(0, 10), Name = "Unsubscribed: " + sender, From = sender, SkipInbox = true, MarkRead = true };
            lock (c.P) { c.P.Rules.Add(rule); } c.P.Save();
            w.Say("Unsubscribing from " + sender + "...");
            Task.Factory.StartNew(() => DoUnsubscribe(c.E, plan, account)).ContinueWith(t => w.Say(t.Result ?? "Done - you're unsubscribed from " + sender + "."), TaskScheduler.FromCurrentSynchronizationContext());
        }
        public static string DoUnsubscribe(Engine e, UnsubPlan plan, string account)
        {
            if (plan.Kind == "oneclick") { var err = Unsubscribe.OneClick(plan.Url); return err == null ? null : "Unsubscribe didn't go through: " + err; }
            if (plan.Kind == "mailto")
            {
                var a = e.P.Find(account) ?? e.P.Accounts.FirstOrDefault(); if (a == null) return "No account to send it from.";
                var m = new MimeMessage(); m.From.Add(new MailboxAddress(a.Name ?? "", a.Email)); m.To.Add(MailboxAddress.Parse(plan.MailTo)); m.Subject = plan.MailSubject ?? "unsubscribe";
                m.Body = new TextPart("plain") { Text = plan.MailBody ?? "unsubscribe" };
                e.Queue(a, m, DateTime.Now, false); return null;
            }
            if (plan.Kind == "web") { if (MailSettings.TestDir == null && !Snap.On) try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(plan.Url) { UseShellExecute = true }); } catch { } return "Finish on the sender's page in your browser."; }
            return plan.Describe;
        }

        // ---------------- your own domain + masked addresses (Cloudflare Email Routing)
        static FrameworkElement Masked(MainWindow w)
        {
            var c = w.c; var P = c.P;
            var sp = Panel("Your addresses", "Use your own domain for mail, and make throw-away \"masked\" addresses that forward to your inbox - turn one off when it starts getting spam.");
            sp.Children.Add(Section("Set it up (once, in Cloudflare Email Routing)",
                Ui.T("1. In the Cloudflare dashboard open your domain (e.g. hallowservices.com) > Email > Email Routing and click Enable. Cloudflare adds the MX and SPF records for you.\n" +
                     "2. Under Destination addresses add the inbox you read here (e.g. your Gmail) and click the verification link Cloudflare emails you.\n" +
                     "3. Add a routing rule such as you@yourdomain -> your inbox, or turn on Catch-all. Mail to your domain now arrives in that inbox - and in Hallow Email.\n" +
                     "4. To REPLY from your domain, add it as a \"Send as\" address of the account that receives it (Settings > Accounts > Send as...). Your provider sends it through its own SMTP: in Gmail add it under Settings > Accounts > Send mail as (\"Treat as an alias\", Gmail's SMTP); Outlook.com and others have similar alias settings. Without that, replies come from the provider address.\n" +
                     "5. Masked addresses (below) need an API token: Cloudflare dashboard > My Profile > API Tokens > Create token > Custom: permissions Zone > Email Routing Rules > Edit, and Zone > Zone > Read, for that one zone. Paste it here - it's stored encrypted on this PC and only used when you create or turn off an address.", 12, false, Ui.R("Text"))));
            var dom = Ui.Field(P.CfZone ?? ""); var fwd = Ui.Field(P.CfForwardTo ?? (P.Accounts.Count > 0 ? P.Accounts[0].Email : "")); var tok = new PasswordBox { Style = Ui.S("Pass") };
            var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) }); g.ColumnDefinitions.Add(new ColumnDefinition()); int row = 0;
            Action<string, FrameworkElement> line = (l, el) => { g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); var t = Ui.Muted(l, 12.5); t.VerticalAlignment = VerticalAlignment.Center; Grid.SetRow(t, row); g.Children.Add(t); el.Margin = new Thickness(0, 0, 0, 6); Grid.SetRow(el, row); Grid.SetColumn(el, 1); g.Children.Add(el); row++; };
            line("Your domain", dom); line("Forward masked mail to", fwd); line(Secrets.Has("cf") ? "API token (saved - paste to replace)" : "Cloudflare API token", tok);
            var msg = Ui.Muted("", 12);
            var save = Ui.Btn("Save and check", () =>
            {
                P.CfZone = dom.Text.Trim().ToLowerInvariant(); P.CfForwardTo = fwd.Text.Trim(); if (tok.Password.Length > 0) Secrets.Set("cf", tok.Password.Trim());
                if (!Secrets.Has("cf") || P.CfZone.Length == 0) { msg.Text = "Fill in the domain and the token."; return; }
                msg.Text = "Checking your domain..."; var token = Secrets.Get("cf"); var zone = P.CfZone;
                Task.Factory.StartNew(() => { string err; var id = Cloudflare.ZoneId(token, zone, out err); return Tuple.Create(id, err); }).ContinueWith(t =>
                {
                    if (t.Result.Item1 == null) { msg.Text = t.Result.Item2; msg.Foreground = Ui.R("Red"); return; }
                    P.CfZoneId = t.Result.Item1; P.Save(); msg.Text = "Connected to " + zone + "."; msg.Foreground = Ui.R("Green");
                }, TaskScheduler.FromCurrentSynchronizationContext());
            });
            save.HorizontalAlignment = HorizontalAlignment.Left;
            sp.Children.Add(Section("Connect your domain (off until a token is set)", g, save, msg));
            // the addresses
            var list = new StackPanel();
            var note = Ui.Field(""); note.ToolTip = "What it's for, e.g. the shop's name - it becomes part of the address";
            var create = Ui.Btn("Create masked address", () => CreateMasked(w, note.Text));
            create.IsEnabled = Secrets.Has("cf") && !string.IsNullOrEmpty(P.CfZoneId) || Snap.On;
            list.Children.Add(new DockPanel { Children = { create, note } }); DockPanel.SetDock(create, Dock.Right); create.Margin = new Thickness(8, 0, 0, 0);
            foreach (var m in P.MaskedAddresses.OrderByDescending(x => x.Created).ToList())
            {
                var mm = m; var r = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
                var b = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(b, Dock.Right);
                b.Children.Add(Ui.Ghost("Copy", () => { try { if (!Snap.On) Clipboard.SetText(mm.Address); } catch { } w.Say("Copied " + mm.Address); }));
                if (!m.Off) b.Children.Add(Ui.Danger("Turn off", () => TurnOffMasked(w, mm)));
                r.Children.Add(b);
                var info = new StackPanel(); info.Children.Add(new TextBlock { Text = m.Address, FontSize = 12.5, Foreground = Ui.R(m.Off ? "Faint" : "Text") });
                info.Children.Add(Ui.Muted((m.Note ?? "") + (m.Off ? "  (off - mail to it bounces)" : "") + "  -  made " + (m.Created ?? "").Replace("T", " "), 11.5));
                r.Children.Add(info); list.Children.Add(r);
            }
            sp.Children.Add(Section("Masked addresses", list));
            sp.Children.Add(Section("Hallow Keys (later)", Ui.Muted("Planned hook: Hallow Keys will be able to ask Hallow Email for a new masked address while you sign up for a site, over the family pipe: \"masked-new <site>\" -> ok {\"address\":\"...\"} (only after you confirm in Hallow Email). Not switched on in 1.0, and Hallow Email never reads Keys' data.", 12)));
            return Page(sp);
        }
        public static string CreateMasked(MainWindow w, string note)
        {
            var c = w == null ? null : w.c; return CreateMaskedFor(c.P, note, s => { if (w != null) { w.Say(s); w.Show("masked"); } });
        }
        public static string CreateMaskedFor(Profile P, string note, Action<string> say)
        {
            var token = Secrets.Get("cf");
            if (token == null || string.IsNullOrEmpty(P.CfZoneId) || string.IsNullOrEmpty(P.CfZone)) { say("Connect your domain first (Your addresses: domain + token)."); return "not set up"; }
            if (string.IsNullOrWhiteSpace(P.CfForwardTo)) { say("Say where masked mail should go."); return "no destination"; }
            var alias = Cloudflare.NewAlias(P.CfZone, note); string err;
            var id = Cloudflare.CreateRule(token, P.CfZoneId, alias, P.CfForwardTo, string.IsNullOrWhiteSpace(note) ? null : note.Trim(), out err);
            if (id == null) { say(err); return err; }
            lock (P) P.MaskedAddresses.Add(new Masked { Address = alias, RuleId = id, Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(), Created = DateTime.Now.ToString("s") });
            P.Save(); say("New masked address: " + alias + " (forwards to " + P.CfForwardTo + ")."); return null;
        }
        static void TurnOffMasked(MainWindow w, Masked m)
        {
            var c = w.c;
            if (!Dialogs.Confirm(w, "Turn off " + m.Address + "?", "Its forwarding rule on your domain is deleted, so mail sent to it is refused from now on. Mail you already got stays.", "Turn off", true)) return;
            var err = Cloudflare.DeleteRule(Secrets.Get("cf"), c.P.CfZoneId, m.RuleId);
            if (err != null) { w.Say(err); return; }
            m.Off = true; c.P.Save(); w.Say(m.Address + " is off."); w.Show("masked");
        }

        // ---------------- outbox
        static FrameworkElement Outbox(MainWindow w)
        {
            var c = w.c; var sp = Panel("Outbox", "Mail waiting on this PC: Undo send, Send later, or a retry after a failed send. It goes out while Hallow Email is running.");
            List<Queued> l; lock (c.P) l = c.P.Outbox.ToList();
            if (l.Count == 0) sp.Children.Add(Ui.Muted("Nothing waiting.", 12.5));
            foreach (var q in l.OrderBy(x => x.SendAt))
            {
                var qq = q; var row = new DockPanel();
                var b = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(b, Dock.Right);
                b.Children.Add(Ui.Ghost("Send now", () => { qq.SendAt = DateTime.Now.ToString("o"); qq.Tries = 0; qq.Error = null; c.P.Save(); w.Say("Sending..."); }));
                b.Children.Add(Ui.Ghost("Edit (take it out)", () => { if (c.E.Undo(qq.Id)) ComposeWindow.Reopen(c, qq); w.Show("outbox"); }));
                row.Children.Add(b);
                var info = new StackPanel(); info.Children.Add(Ui.T(qq.Subject ?? "(no subject)", 13, true)); var a = c.P.Find(qq.Account);
                info.Children.Add(Ui.Muted("To " + qq.To + "  |  " + DateTime.Parse(qq.SendAt).ToString("ddd d MMM HH:mm") + (a != null ? "  |  from " + a.Display : "") + (qq.Error != null ? "  |  last try failed: " + qq.Error : ""), 11.5));
                row.Children.Add(info);
                var card = Ui.Card(row, 10); card.Margin = new Thickness(0, 0, 0, 6); sp.Children.Add(card);
            }
            return Page(sp);
        }
    }
}
