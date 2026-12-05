// Hallow Email 1.5 - the --snap pictures for follow-ups, pin and mute, the Attachments view, clean up by sender, Settings > Backup and
// the reader's More menu. Made-up mail only (example.com / example.org / example.net), never the network, nothing saved.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using MimeKit;

namespace HallowEmail
{
    public static class Snap150
    {
        static uint uid = 900;
        static MailItem Make(Controller c, string acc, string folder, string fromName, string fromAddr, string to, string subject, string body, DateTime when, string id, string inReplyTo, params string[] files)
        {
            var m = new MimeMessage(); m.From.Add(new MailboxAddress(fromName, fromAddr)); m.To.Add(MailboxAddress.Parse(to)); m.Subject = subject; m.Date = new DateTimeOffset(when); m.MessageId = id;
            if (inReplyTo != null) { m.InReplyTo = inReplyTo; m.References.Add(inReplyTo); }
            var bb = new BodyBuilder { TextBody = body }; foreach (var f in files) bb.Attachments.Add(f, new byte[f.EndsWith(".jpg") ? 1800000 : f.EndsWith(".zip") ? 5400000 : 240000]); m.Body = bb.ToMessageBody();
            byte[] raw; using (var ms = new MemoryStream()) { m.WriteTo(ms); raw = ms.ToArray(); }
            var fi = c.Store.Index(acc).Folders.First(f => f.Name == folder);
            var it = Parse.Item(acc, fi, new MailKit.UniqueId(1, ++uid), MailKit.MessageFlags.Seen, m.Headers, raw.Length, null);
            c.Store.PutBody(it, raw); Worker.Fill(it, Parse.Body(raw)); it.Category = "people"; it.Seen = true; c.Store.Put(it); return it;
        }
        static void Conv(MainWindow w, string subject)
        {
            var cv = w.Conversations().FirstOrDefault(x => x.Items.Any(i => i.Subject == subject));
            if (cv != null) w.Open(cv.Items.First(i => i.Subject == subject), cv);
        }
        public static void Shots(Controller c, MainWindow w, Func<string, string> F)
        {
            var p = c.P; var E = c.E; var now = SnapShots.Now;
            Action<string> shot = n => Snap.Save(w, F(n), 1360, 840); Action<string> narrow = n => Snap.Save(w, F(n), 1000, 640);
            // ---- mail for 1.5: things you're waiting on, attachments, a muted thread
            var sent = c.Store.All().First(i => i.Subject == "Re: Saturday hike" && i.Folder.Contains("Sent"));
            var flat = Make(c, "acc1", "[Gmail]/Sent Mail", "Alex Rivera", "alex.rivera@example.com", "Harbour Lettings <lettings@harbour-homes.example>", "Flat viewing on Thursday?", "Hi,\n\nCould I view the flat on Elm Street this Thursday after 5? I've attached my references.\n\nThanks,\nAlex", now.AddDays(-4), "flat1@example.com", null, "references.pdf");
            var quote = Make(c, "acc2", "Sent", "Alex Rivera", "alex@northwind.example", "Dev Patel <dev@northwind.example>", "Supplier quote for the Q1 order", "Hi Dev, can you send me the updated supplier quote by Friday? Thanks, Alex", now.AddDays(-1), "quote1@northwind.example", null);
            var tickets = Make(c, "acc1", "INBOX", "Riley Chen", "riley@example.org", "alex.rivera@example.com", "Concert tickets - can you pay me back?", "Hey! The tickets came to 64 for the two of us. Whenever suits.\n\nRiley", now.AddDays(-2), "tix1@example.org", null);
            Make(c, "acc1", "INBOX", "Mum", "mum@example.net", "alex.rivera@example.com", "Photos from the weekend", "Here are the pictures from Sunday!\n\nLove, Mum", now.AddHours(-26), "ph1@example.net", null, "IMG_2041.jpg", "IMG_2042.jpg");
            Make(c, "acc2", "INBOX", "Priya Shah", "priya@northwind.example", "alex@northwind.example", "Brand guidelines v3", "The new guidelines are attached - fonts and logos in the zip.", now.AddDays(-3), "bg3@northwind.example", null, "Brand-guidelines-v3.pdf", "logo-pack.zip");
            var big = Make(c, "acc2", "INBOX", "Casey Morgan", "casey@northwind.example", "alex@northwind.example", "Team offsite photos", "Some of the photos from the offsite.", now.AddDays(-9), "off1@northwind.example", null);
            big.BodyCached = false; big.HasAttachments = true; big.Parts = null; c.Store.Put(big); c.Store.DropBody(big);   // not downloaded yet, no structure either
            var preview = Make(c, "acc1", "INBOX", "Northwind Supplies", "orders@northwind-supplies.example", "alex.rivera@example.com", "Your quote 7741", "Your quote is attached.", now.AddDays(-12), "q7741@northwind-supplies.example", null, "quote-7741.pdf");
            preview.PartsFromBody = false; preview.BodyCached = false; c.Store.Put(preview);   // listed from the server's BODYSTRUCTURE only
            var chat1 = Make(c, "acc1", "INBOX", "Book Club", "club@readers.example", "alex.rivera@example.com", "December book vote", "Vote for December's book!", now.AddHours(-30), "bc1@readers.example", null);
            foreach (var a in p.Accounts) Threads.Assign(c.Store.Index(a.Id).Items);
            // follow-ups: one waiting, one that came back with no reply, one reminder to yourself, one still in the Outbox
            E.AddFollowUp("reply", "acc1", sent.MessageId, sent.Key, sent.Subject, sent.To, sent.When, now.AddDays(2).Date.AddHours(9), null, null);
            E.AddFollowUp("reply", "acc2", quote.MessageId, quote.Key, quote.Subject, "Dev Patel <dev@northwind.example>", quote.When, now.AddDays(3).Date.AddHours(8), null, null);
            var fl = E.AddFollowUp("reply", "acc1", flat.MessageId, flat.Key, flat.Subject, "Harbour Lettings <lettings@harbour-homes.example>", flat.When, now.AddHours(-2), null, null);
            fl.Fired = now.AddMinutes(-5).ToString("s"); flat.Back = fl.Fired; c.Store.Put(flat);
            E.AddFollowUp("self", "acc1", tickets.MessageId, tickets.Key, tickets.Subject, null, now, now.AddDays(1).Date.AddHours(8), null, null);
            var q = new Queued { Id = "snapq", Account = "acc1", Subject = "Monthly report", To = "team@northwind.example", SendAt = now.AddDays(1).Date.AddHours(8).ToString("o") }; lock (p) p.Outbox.Add(q);
            E.AddFollowUp("reply", "acc1", "monthly@example.com", null, "Monthly report", "team@northwind.example", now.AddDays(1).Date.AddHours(8), now.AddDays(4).Date.AddHours(9), null, "snapq");
            // pinned and muted
            var mum = c.Store.All().First(i => i.Subject == "Sunday lunch"); E.TogglePin(new List<MailItem> { mum });
            lock (p) p.Muted.Add(Engine.MarkOf(new List<MailItem> { chat1 }));
            // ---- the inbox: the follow-up that came back is on top, the pinned one first
            w.Tab = "all"; w.Show("inbox"); w.HoverKey = null; Conv(w, "Flat viewing on Thursday?"); shot("inbox-followup-due"); narrow("inbox-followup-due-narrow");
            var mk = w.Conversations().FirstOrDefault(x => x.Items.Any(i => i.Subject == "Sunday lunch")); w.HoverKey = mk == null ? null : mk.Key; w.Show("inbox"); Conv(w, "Sunday lunch"); shot("inbox-pinned"); w.HoverKey = null;
            // ---- Waiting for reply
            w.Show("waiting"); Conv(w, "Re: Saturday hike"); shot("waiting"); narrow("waiting-narrow");
            w.Show("waiting"); Conv(w, "Concert tickets - can you pay me back?"); shot("waiting-reminder");
            // ---- a muted conversation in the reader
            w.Tab = "all"; w.Show("folder:acc1|INBOX"); Conv(w, "December book vote"); shot("reader-muted");
            // ---- the reader's More menu (and its Remind me choices)
            w.Tab = "people"; w.Show("inbox"); Conv(w, "Re: Saturday hike");
            var cur = w.CurrentItem();
            if (cur != null && w.Reader != null)
            {
                Menu(w.Reader.MoreItems(cur, false), F("reader-more-menu"));
                var rm = new ContextMenu(); FollowUpUi.FillRemind(rm, w, cur, null); Menu(rm, F("reader-remind-menu"));
            }
            // ---- compose: Remind me if no reply
            var st = new ComposeState { Account = "acc1", From = "alex.rivera@example.com", To = "lettings@harbour-homes.example", Subject = "Flat viewing on Thursday?", Text = "Hi,\n\nCould I view the flat on Elm Street this Thursday after 5?\n\nThanks,\nAlex", Rich = false, RemindDays = 3, RemindShown = true };
            Snap.Save(new ComposeWindow(c, st), F("compose-followup"), 820, 680);
            Snap.Save(new ComposeWindow(c, st), F("compose-followup-narrow"), 620, 680);
            st.RemindDays = 0; st.RemindAt = now.AddDays(5).Date.AddHours(9); Snap.Save(new ComposeWindow(c, st), F("compose-followup-date"), 820, 680);
            // ---- Attachments
            AttachmentsPage.Filter = "all"; AttachmentsPage.Query = ""; AttachmentsPage.Sort = "date";
            var inv = c.Store.All().First(i => i.Subject == "Your order 48213 has shipped"); AttachmentsPage.HoverKey = inv.Key + "|0";
            w.Show("attachments"); shot("attachments"); narrow("attachments-narrow"); AttachmentsPage.HoverKey = null;
            AttachmentsPage.Filter = "pdfs"; AttachmentsPage.Sort = "size"; w.Show("attachments"); shot("attachments-pdfs");
            AttachmentsPage.Filter = "all"; AttachmentsPage.Sort = "date"; AttachmentsPage.Query = "photo"; w.Show("attachments"); shot("attachments-search"); AttachmentsPage.Query = "";
            // ---- clean up by sender
            var items = new List<MailItem>();
            for (int i = 0; i < 9; i++) items.Add(new MailItem { Account = "acc1", Folder = i < 6 ? "INBOX" : "Archive", FromAddr = "hello@trailhead-weekly.example", FromName = "Trailhead Weekly", Subject = "Issue " + (40 - i), Date = now.AddDays(-7 * i).ToString("s") });
            items.Add(new MailItem { Account = "acc1", Folder = "Games", FromAddr = "hello@trailhead-weekly.example", FromName = "Trailhead Weekly", Subject = "Old issue", Date = now.AddDays(-90).ToString("s") });
            var d = new CleanupDialog(c, w, "hello@trailhead-weekly.example", "Trailhead Weekly") { SnapItems = items }; d.Build();
            Snap.Save(d.Win, F("dialog-cleanup"), 500, 0); Snap.Save(d.Win, F("dialog-cleanup-narrow"), 420, 0);
            d.How = "keep"; d.Keep = 3; d.MakeRule = true; d.Build(); Snap.Save(d.Win, F("dialog-cleanup-keep"), 500, 0);
            Snap.Save(Dialogs.ConfirmWindow(CleanupDialog.Question(7, "keep", "Trailhead Weekly"), "They go to the account's archive on the server. You can undo it for 10 minutes. A rule does the same with their new mail.", "Archive them", false, null), F("dialog-cleanup-confirm"), 480, 0);
            d.State = "running"; d.Done = 4; d.Total = 7; d.Build(); Snap.Save(d.Win, F("dialog-cleanup-progress"), 500, 0);
            var u = new CleanupUndo { Sender = "Trailhead Weekly", Where = "Archive", Until = DateTime.Now.AddMinutes(10) };
            for (int i = 0; i < 7; i++) u.Moves.Add(new CleanupMove { Account = "acc1", From = "INBOX", To = "Archive", OldUid = (uint)i + 1, NewUid = (uint)i + 50 });
            d.Result = u; d.State = "done"; d.Done = 7; d.Build(); Snap.Save(d.Win, F("dialog-cleanup-done"), 500, 0); Snap.Save(d.Win, F("dialog-cleanup-done-narrow"), 420, 0);
            CleanupDialog.Last = u; w.Tab = "people"; w.Show("inbox"); w.TickCleanup(); Conv(w, "Re: Saturday hike"); shot("cleanup-undo-bar"); narrow("cleanup-undo-bar-narrow"); CleanupDialog.Last = null; w.TickCleanup();
            // ---- Settings > Backup, with an export running
            Backup.Current = new BackupJob { Kind = "export", What = "Exporting Personal - Inbox", Done = 412, Total = 1280 };
            w.Show("settings"); Snap.Save(w, F("settings-backup-full"), 1360, 0); Snap.Save(w, F("settings-backup-narrow-full"), 1000, 0);
            var done = new BackupJob { Kind = "import", What = "Importing into Work - Archive", Done = 214, Total = 214, Skipped = 3, Finished = true, Result = "Imported 211 messages into Work - Archive (3 already there)." }; Backup.Current = done;
            w.Show("settings"); Snap.Save(w, F("settings-backup-done-full"), 1360, 0);
            Backup.Current = null;
            Snap.Save(Dialogs.ConfirmWindow("Add 211 messages to Work - Archive?", "3 already there are skipped. They're added on the server as read. You can stop part way.", "Import", false, null), F("dialog-import-confirm"), 480, 0);
            // tidy up (later passes start from fresh data anyway)
            lock (p) { p.Outbox.Clear(); p.FollowUps.Clear(); p.Pinned.Clear(); p.Muted.Clear(); }
        }
        // a menu drawn as it looks when open (a ContextMenu can't sit in a window, so its items move into the same frame)
        static void Menu(ContextMenu menu, string path)
        {
            var win = new Window(); Ui.Restyle(win);
            var items = menu.Items.Cast<object>().ToList(); menu.Items.Clear();
            var list = new StackPanel(); foreach (var i in items) list.Children.Add((UIElement)i);
            var frame = new Border { Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(4), Child = list, HorizontalAlignment = HorizontalAlignment.Left };
            TextElement.SetForeground(frame, Ui.R("Text"));
            win.Content = new Border { Padding = new Thickness(16), Background = Ui.R("Bg"), Child = frame };
            Snap.Save(win, path, 420, 0);
        }
    }
}
