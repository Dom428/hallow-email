// Hallow Email 1.6 - the --snap pictures for tasks, contacts sync, automatic replies, writing (tables, pictures, @mentions, groups),
// saved searches and Quick Steps, read receipts, pop-out windows and the layout choices. Made-up data only, never the network, nothing saved.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace HallowEmail
{
    public static class Snap160
    {
        static MailItem Find(Controller c, string subject) { return c.Store.All().FirstOrDefault(i => i.Subject == subject && !(i.Folder ?? "").Contains("Sent")); }
        static void Conv(MainWindow w, string subject)
        {
            var cv = w.Conversations().FirstOrDefault(x => x.Items.Any(i => i.Subject == subject));
            if (cv != null) w.Open(cv.Items.First(i => i.Subject == subject), cv);
        }
        static TaskStore Tasks(Controller c)
        {
            var s = new TaskStore(null); TaskStore.Current = s; var today = Cal.Now.Date;
            var home = new TaskList { Id = "home", Name = "Home", Kind = "google", Account = "acc1", Color = Cal.Colors[1] };
            var work = new TaskList { Id = "work", Name = "Work", Kind = "caldav", Account = "acc2", Color = Cal.Colors[2] };
            var shared = new TaskList { Id = "team", Name = "Team board", Kind = "caldav", Account = "acc2", Color = Cal.Colors[3], ReadOnly = true };
            lock (s.Lock) { s.Data.Lists.Add(home); s.Data.Lists.Add(work); s.Data.Lists.Add(shared); }
            s.Add(new TaskItem { ListId = "home", Title = "Book the car service", DueDate = today, Important = true, ReminderAt = today.AddHours(17) });
            s.Add(new TaskItem { ListId = "home", Title = "Pay Riley back for the concert tickets", DueDate = today.AddDays(-1), Notes = "64 for the two tickets." });
            s.Add(new TaskItem { ListId = "home", Title = "Water the plants", DueDate = today.AddDays(1), Repeat = "FREQ=WEEKLY" });
            var pack = s.Add(new TaskItem { ListId = "home", Title = "Pack for the hike", DueDate = today.AddDays(3), Notes = "Meet at 8:30 by the lake.",
                Steps = new List<TaskStep> { new TaskStep { Title = "Map", Done = true }, new TaskStep { Title = "Snacks" }, new TaskStep { Title = "Rain jacket" } } });
            s.Add(new TaskItem { ListId = "work", Title = "Send the Q1 supplier order", DueDate = today, Important = true });
            s.Add(new TaskItem { ListId = "work", Title = "Review the brand guidelines v3", DueDate = today.AddDays(2) });
            s.Add(new TaskItem { ListId = "work", Title = "Book the team offsite venue" });
            s.Add(new TaskItem { ListId = "team", Title = "Quarterly report draft", DueDate = today.AddDays(6) });
            var done = s.Add(new TaskItem { ListId = "local", Title = "Renew the library card" }); s.Complete(done, true);
            s.Add(new TaskItem { ListId = "local", Title = "Call the dentist", DueDate = today.AddDays(9) });
            var clash = s.Add(new TaskItem { ListId = "work", Title = "Prepare the client demo", DueDate = today.AddDays(1) });
            var theirs = clash.Copy(); theirs.Title = "Prepare the client demo (moved to Friday)"; theirs.DueDate = today.AddDays(4);
            clash.Conflict = true; clash.Theirs = Encoding.UTF8.GetString(Json.Bytes(theirs));
            var hike = Find(c, "Re: Saturday hike"); if (hike != null) TaskUi.FromMail(c, hike, "tomorrow", null);
            var tix = Find(c, "Concert tickets - can you pay me back?"); if (tix != null) { var tt = TaskUi.FromMail(c, tix, null, null); tt.DueDate = today.AddDays(-1); s.Update(tt); }
            lock (s.Lock) foreach (var t in s.Data.Tasks) if (!t.Conflict && t.Title != "Send the Q1 supplier order") t.Dirty = false;   // synced, but for one change still to go
            s.Data.SyncState["acc1"] = "ok"; TasksPage.SelectedId = pack.Id;
            return s;
        }
        public static void Shots(Controller c, MainWindow w, Func<string, string> F)
        {
            var p = c.P; var now = SnapShots.Now; QuickSteps.Seed(p);
            Action<string> shot = n => Snap.Save(w, F(n), 1360, 840); Action<string> narrow = n => Snap.Save(w, F(n), 1000, 640);
            var s = Tasks(c);
            // ---- Tasks: My Day with a task open, a list, the narrow window, a conflict, flagged email
            TasksPage.ListKey = "myday"; TasksPage.ShowDone = false; w.Show("tasks"); shot("tasks"); narrow("tasks-narrow");
            TasksPage.ListKey = "home"; w.Show("tasks"); shot("tasks-list");
            var clash = s.All().First(t => t.Conflict); TasksPage.ListKey = "work"; TasksPage.SelectedId = clash.Id; w.Show("tasks"); shot("tasks-conflict");
            TasksPage.ListKey = "flagged"; TasksPage.SelectedId = null; w.Show("tasks"); shot("tasks-flagged");
            TasksPage.ListKey = "all"; TasksPage.ShowDone = true; w.Show("tasks"); shot("tasks-all-done"); TasksPage.ShowDone = false;
            TasksPage.ListKey = "myday";
            // ---- the inbox: task pills, Next up with tasks, automatic replies on, a saved search in the side bar
            SavedSearches.Add(p, "From Sam", "from:sam@example.org");
            var ss = SavedSearches.Add(p, "Invoices", "invoice");
            lock (p) p.AutoReplies.Add(new AutoReply { Account = "acc1", On = true, End = Cal.Wall(now.Date.AddDays(6).AddHours(8)), Inside = "I'm away until the 28th." });
            w.Tab = "people"; w.Show("inbox"); Conv(w, "Re: Saturday hike"); shot("inbox-tasks-autoreply"); narrow("inbox-tasks-autoreply-narrow");
            w.Show("search:" + ss.Id); shot("saved-search");
            lock (p) p.AutoReplies.Clear();
            // ---- the reader: a read receipt asked for, the More menu with Flag as task and Quick Steps
            var mum = Find(c, "Sunday lunch");
            if (mum != null) { mum.Dnt = "mum@example.net"; c.Store.Put(mum); }
            w.Tab = "people"; w.Show("inbox"); Conv(w, "Sunday lunch"); shot("reader-receipt"); narrow("reader-receipt-narrow");
            var cur = w.CurrentItem();
            if (cur != null && w.Reader != null) Menu(w.Reader.MoreItems(cur, false), F("reader-more-menu-160"));
            var qm = cur == null ? null : QuickSteps.Menu(w, cur, new List<MailItem> { cur }, () => null);
            if (qm != null) { var cm = new ContextMenu(); var sub = qm.Items.Cast<object>().ToList(); qm.Items.Clear(); foreach (var i in sub) cm.Items.Add(i); Menu(cm, F("quick-steps-menu")); }
            // ---- a message in its own window
            if (cur != null) { var rw = WindowsUi.PopOut(w, cur, new List<MailItem> { cur }); if (rw != null) { Snap.Save(rw, F("popout"), 860, 760); Snap.Save(rw, F("popout-narrow"), 560, 640); } }
            if (mum != null) { mum.Dnt = null; c.Store.Put(mum); }
            // ---- layout: reading pane below, off, compact rows, conversations off
            var pane = c.S.ReadingPane; var dens = c.S.Density; var convs = c.S.Conversations;
            c.S.ReadingPane = "bottom"; w.Show("inbox"); Conv(w, "Re: Saturday hike"); shot("layout-pane-bottom"); narrow("layout-pane-bottom-narrow");
            c.S.ReadingPane = "off"; w.Show("inbox"); shot("layout-pane-off");
            c.S.ReadingPane = "right"; c.S.Density = "compact"; w.Tab = "all"; w.Show("inbox"); Conv(w, "Re: Saturday hike"); shot("layout-compact"); narrow("layout-compact-narrow");
            c.S.Density = dens; c.S.Conversations = false; w.Show("inbox"); shot("layout-no-conversations");
            c.S.ReadingPane = pane; c.S.Density = dens; c.S.Conversations = convs;
            // ---- the calendar's agenda with tasks
            var mode = CalendarPage.Mode; CalendarPage.Mode = "agenda"; w.Show("calendar"); shot("calendar-agenda-tasks"); narrow("calendar-agenda-tasks-narrow"); CalendarPage.Mode = mode;
            // ---- contacts: a synced card with phone, company and its address book; groups
            lock (p) p.Books.Add(new ContactBook { Id = "b1", Account = "acc1", Kind = "google", Name = "Google Contacts" });
            var sam = Contacts.Find(p, "sam@example.org");
            if (sam != null) { sam.Phone = "+44 20 7946 0123"; sam.Company = "Trail Club"; sam.Links = new List<ContactLink> { new ContactLink { Account = "acc1", Book = "b1", RemoteId = "people/c1" } }; ContactsPage.SelectedId = sam.Id; }
            var hikers = ContactGroups.Add(p, "Hiking group", new[] { "sam@example.org", "sam.lee@trailclub.example", "riley@example.org" });
            ContactGroups.Add(p, "Family", new[] { "mum@example.net" });
            w.Show("contacts"); shot("contacts-synced"); narrow("contacts-synced-narrow");
            Snap.Save(ContactGroupsUi.ManageWindow(c, null), F("dialog-groups"), 480, 0); Snap.Save(ContactGroupsUi.ManageWindow(c, null), F("dialog-groups-narrow"), 400, 0);
            Snap.Save(ContactGroupsUi.EditWindow(c, hikers, false, null, null), F("dialog-group"), 480, 0); Snap.Save(ContactGroupsUi.EditWindow(c, hikers, false, null, null), F("dialog-group-narrow"), 400, 0);
            // ---- Settings: the new sections (Look, Reading, Writing, Quick Steps, Contacts, Notifications)
            w.Show("settings"); Snap.Save(w, F("settings-160-full"), 1360, 0); Snap.Save(w, F("settings-160-narrow-full"), 1000, 0);
            // ---- the undo bar after an action
            w.Tab = "people"; w.Show("inbox"); w.Undoable("Archived \"Re: Saturday hike\".", () => { }); shot("undo-bar"); w.RunUndo();
            // ---- feature windows: Tasks / Contacts on a Google account not allowed yet, on a Microsoft account, on an app-password account
            var g = new Account { Id = "g1", Email = "alex.rivera@example.com", Name = "Alex Rivera", Label = "Personal", Preset = "gmail", Auth = OAuth.Google.Id };
            var m = new Account { Id = "m1", Email = "alex@contoso.example", Name = "Alex Rivera", Label = "Work", Preset = "outlook", Auth = OAuth.Microsoft.Id };
            var dav = p.Accounts.First(a => a.Id == "acc2");
            Snap.Save(FeatureWindow.Make(null, c, g, TaskUi.Spec(c)), F("dialog-tasks-google"), 560, 0); Snap.Save(FeatureWindow.Make(null, c, g, TaskUi.Spec(c)), F("dialog-tasks-google-narrow"), 440, 0);
            Snap.Save(FeatureWindow.Make(null, c, m, TaskUi.Spec(c)), F("dialog-tasks-microsoft"), 560, 0);
            Snap.Save(FeatureWindow.Make(null, c, dav, TaskUi.Spec(c)), F("dialog-tasks-caldav"), 560, 0);
            Snap.Save(FeatureWindow.Make(null, c, g, ContactSync.Spec(c)), F("dialog-contacts-google"), 560, 0);
            dav.ContactsOn = true; Snap.Save(FeatureWindow.Make(null, c, dav, ContactSync.Spec(c)), F("dialog-contacts-on"), 560, 0); dav.ContactsOn = false;
            Snap.Save(FeatureWindow.Make(null, c, dav, ContactSync.Spec(c)), F("dialog-contacts-carddav"), 560, 0);
            // ---- automatic replies: Microsoft 365 (two messages), Gmail, Sieve, a host that can't, and the permission page
            Snap.Save(AutoReplies.Make(null, c, m), F("dialog-autoreply-permission"), 580, 0);
            var factory = AutoReplies.Factory; var grant = FeatureSpec.AutoGrant;
            FeatureSpec.AutoGrant = a => null;
            AutoReplies.Factory = a => a.Auth == OAuth.Microsoft.Id ? (AutoReplyProvider)new GraphAutoReply(a, () => "x") : a.Auth == OAuth.Google.Id ? (AutoReplyProvider)new GmailAutoReply(a, () => "x") : new SieveAutoReply(a, "x");
            try
            {
                lock (p) p.AutoReplies.Add(new AutoReply { Account = "m1", On = true, Start = Cal.Wall(now.Date.AddDays(1).AddHours(8)), End = Cal.Wall(now.Date.AddDays(8).AddHours(8)), Inside = "Thanks for your email. I'm away until {date} and will reply when I'm back.", Outside = "Thanks for getting in touch. I'm out of the office until {date}.", Audience = "contacts" });
                Snap.Save(AutoReplies.Make(null, c, m), F("dialog-autoreply-microsoft"), 580, 0); Snap.Save(AutoReplies.Make(null, c, m), F("dialog-autoreply-microsoft-narrow"), 460, 0);
                Snap.Save(AutoReplies.Make(null, c, g), F("dialog-autoreply-gmail"), 580, 0);
                Snap.Save(AutoReplies.Make(null, c, dav), F("dialog-autoreply-sieve"), 580, 0);
                var icloud = new Account { Id = "i1", Email = "alex@icloud.example", Preset = "icloud" };
                Snap.Save(AutoReplies.Make(null, c, icloud), F("dialog-autoreply-not-here"), 580, 0);
            }
            finally { AutoReplies.Factory = factory; FeatureSpec.AutoGrant = grant; lock (p) p.AutoReplies.Clear(); }
            // ---- a Quick Step being edited
            var qs = QuickSteps.Usable(p).FirstOrDefault();
            if (qs != null) { Snap.Save(QuickStepsUi.EditWindow(c, qs, false, null), F("dialog-quick-step"), 520, 0); Snap.Save(QuickStepsUi.EditWindow(c, qs, false, null), F("dialog-quick-step-narrow"), 420, 0); }
            Snap.Save(QuickStepsUi.EditWindow(c, new QuickStep { Name = "" }, true, null), F("dialog-quick-step-new"), 520, 0);
            // ---- writing: a table and a picture, a group in To, a read receipt asked for, an @mention being typed
            var st = new ComposeState { Account = "acc1", From = "alex.rivera@example.com", To = ContactGroups.Token(hikers), Subject = "Saturday plan", Html = "<p>Hi all - here's the plan for Saturday.</p>", ReadReceipt = true };
            var cw = new ComposeWindow(c, st); cw.Editor.CaretPosition = cw.Editor.Document.ContentEnd; cw.InsertImage(SnapPicture(), "route-map.png"); cw.InsertTable(3, 3);
            Snap.Save(cw, F("compose-table-picture"), 820, 680); Snap.Save(cw, F("compose-table-picture-narrow"), 620, 680);
            var st2 = new ComposeState { Account = "acc1", From = "alex.rivera@example.com", To = "sam@example.org", Subject = "Hike photos", Html = "<p>Thanks for organising!</p>" };
            var cw2 = new ComposeWindow(c, st2); Snap.Save(cw2, F("compose-mention"), 820, 680); cw2.TypeMention("Ri"); Snap.Save(cw2, F("compose-mention"), 820, 680);
            // ---- the new-mail note with Reply, its quick reply, and a task reminder
            var tix = Find(c, "Concert tickets - can you pay me back?") ?? c.Store.All().First();
            Snap.Save(Frame(MailToast.Body(tix, () => { }, () => { }, () => { })), F("toast-mail"), 400, 0);
            Snap.Save(QuickReply.Make(c, tix), F("dialog-quick-reply"), 480, 0); Snap.Save(QuickReply.Make(c, tix), F("dialog-quick-reply-narrow"), 400, 0);
            var due = s.All().First(t => t.Title == "Book the car service");
            Snap.Save(Frame(TaskToast.Body(due, () => { }, () => { }, () => { }, () => { })), F("toast-task"), 400, 0);
            // tidy up
            lock (p) { p.Searches.Clear(); p.Groups.Clear(); p.Books.Clear(); }
            if (sam != null) { sam.Phone = null; sam.Company = null; sam.Links = null; }
            TaskStore.Current = null; TasksPage.SelectedId = null; TasksPage.ListKey = "myday";
        }
        static Window Frame(FrameworkElement body)
        {
            var win = new Window(); Ui.Restyle(win);
            var frame = new Border { Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Child = body };
            TextElement.SetForeground(frame, Ui.R("Text"));
            win.Content = new Border { Padding = new Thickness(16), Background = Ui.R("Bg"), Child = frame };
            return win;
        }
        // a small made-up picture (a map-ish block of colour), as PNG bytes
        static byte[] SnapPicture()
        {
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xCF, 0xE8, 0xD5)), null, new Rect(0, 0, 320, 180));
                dc.DrawEllipse(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x7F, 0xB8, 0xE0)), null, new Point(220, 110), 70, 45);
                var pen = new System.Windows.Media.Pen(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xC0, 0x5A, 0x3A)), 5);
                dc.DrawLine(pen, new Point(20, 160), new Point(110, 90)); dc.DrawLine(pen, new Point(110, 90), new Point(170, 60));
            }
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(320, 180, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bmp.Render(dv);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using (var ms = new System.IO.MemoryStream()) { enc.Save(ms); return ms.ToArray(); }
        }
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
