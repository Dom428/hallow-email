// Hallow Email 1.8 - folders "On this PC", like Outlook's local folders / .pst: mail kept only here, in the same encrypted cache as
// everything else (cache\_pc\index.bin and its messages), searchable with the rest and listed in the folder list under ON THIS PC.
// Move or copy mail into them (the whole message is downloaded first; a move then sends the server's copy to its Trash), "Archive to
// this PC" for old mail (it says how many and asks first), and Import / Backup can use them. Deleting mail here moves it to the
// Deleted folder on this PC; only "Empty Deleted" removes it for good, and that asks first.
// Also here: Backup export / import for Microsoft 365 accounts through Graph ($value out, MIME create in).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using MailKit;
using MimeKit;

namespace HallowEmail
{
    public static class LocalFolders
    {
        public const string Id = "_pc", Deleted = "Deleted", Title = "On this PC";
        public static bool Is(MailItem m) { return m != null && m.Account == Id; }
        public static Account Pseudo { get { return new Account { Id = Id, Email = "", Label = Title, Name = Title }; } }
        public static List<FolderInfo> Folders(MailStore s) { var idx = s.Index(Id); lock (s.Lock) return idx.Folders.OrderBy(f => f.Name == Deleted ? 1 : 0).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList(); }
        public static int Count(MailStore s) { var idx = s.Index(Id); lock (s.Lock) return idx.Items.Count(i => i.Folder != Deleted); }
        public static string Check(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return "Give the folder a name.";
            if (name.Length > 60) return "Keep the name under 60 letters.";
            if (name.IndexOfAny(new[] { '/', '\\', '.', '|', ':' }) >= 0) return "A folder name can't have / \\ . | or : in it.";
            return null;
        }
        public static string Create(MailStore s, string name)
        {
            var err = Check(name); if (err != null) return err; name = name.Trim();
            var idx = s.Index(Id);
            lock (s.Lock) { if (idx.Folders.Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))) return null; idx.Folders.Add(new FolderInfo { Name = name, UidValidity = 1, UidNext = 1 }); }
            s.Save(Id); return null;
        }
        public static string Rename(Controller c, string old, string name)
        {
            var err = Check(name); if (err != null) return err; name = name.Trim(); if (old == Deleted) return "The Deleted folder keeps its name.";
            var idx = c.Store.Index(Id); var moved = new List<KeyValuePair<string, MailItem>>();
            lock (c.Store.Lock)
            {
                if (idx.Folders.Any(f => f.Name != old && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))) return "There's already a folder called " + name + ".";
                var fi = idx.Folders.FirstOrDefault(f => f.Name == old); if (fi == null) return "That folder is gone.";
                fi.Name = name;
                foreach (var i in idx.Items.Where(i => i.Folder == old)) moved.Add(new KeyValuePair<string, MailItem>(i.Key, i));
            }
            foreach (var kv in moved) { var body = c.Store.Body(kv.Value); var oldKey = kv.Key; c.Store.DropBody(kv.Value); kv.Value.Folder = name; if (body != null) c.Store.PutBody(kv.Value, body); Relabel(c.P, oldKey, kv.Value.Key); }
            c.Store.Save(Id); c.P.Save(); return null;
        }
        static void Relabel(Profile p, string oldKey, string newKey) { lock (p) { List<string> l; if (p.Labels.TryGetValue(oldKey, out l)) { p.Labels.Remove(oldKey); p.Labels[newKey] = l; } } }
        // a folder with mail in it: its mail goes to Deleted first (the folder only goes when it's empty)
        public static string DeleteFolder(Controller c, string name)
        {
            if (name == Deleted) return "The Deleted folder can't be removed - empty it instead.";
            var idx = c.Store.Index(Id); List<MailItem> items; lock (c.Store.Lock) items = idx.Items.Where(i => i.Folder == name).ToList();
            foreach (var i in items) MoveTo(c.Store, c.P, i, Deleted);
            lock (c.Store.Lock) idx.Folders.RemoveAll(f => f.Name == name);
            c.Store.Save(Id); return null;
        }

        // ---- the messages
        static FolderInfo Folder(MailStore s, string name)
        {
            var idx = s.Index(Id);
            lock (s.Lock)
            {
                var f = idx.Folders.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                if (f == null) { f = new FolderInfo { Name = name, UidValidity = 1, UidNext = 1 }; idx.Folders.Add(f); }
                return f;
            }
        }
        // a copy of a whole message into a folder here
        public static MailItem Add(MailStore s, Profile p, MailItem from, byte[] raw, string folder, List<string> labels = null)
        {
            if (raw == null) throw new InvalidOperationException("The whole message isn't here.");
            var f = Folder(s, folder);
            var n = from != null ? Json.Read<MailItem>(Json.Bytes(from)) : ItemFrom(raw);
            n.Account = Id; n.Folder = f.Name; n.UidValidity = 1; n.RemoteId = null; n.GmId = 0; n.GmLabels = null; n.BodyCached = true; n.Screened = false; n.Classified = true; n.Back = null;
            lock (s.Lock) { n.Uid = f.UidNext == 0 ? 1 : f.UidNext; f.UidNext = n.Uid + 1; }
            try { var v = Parse.Body(raw); if (n.Text == null) n.Text = Parse.Clip(v.Text ?? "", 4000); if (n.Preview == null) n.Preview = Parse.Preview(v.Text ?? ""); if (n.Parts == null) { n.Parts = v.Attachments.Select(a => new AttMeta { Name = a.Name, Type = a.Type, Size = a.Data == null ? 0 : a.Data.Length }).ToList(); n.PartsFromBody = true; n.HasAttachments = n.Parts.Count > 0; } } catch { }
            s.PutBody(n, raw); s.Put(n);
            if (labels != null && labels.Count > 0) lock (p) p.Labels[n.Key] = labels.ToList();
            lock (s.Lock) { var idx = s.Index(Id); f.Count = idx.Items.Count(i => i.Folder == f.Name); f.Unread = idx.Items.Count(i => i.Folder == f.Name && !i.Seen); }
            return n;
        }
        static MailItem ItemFrom(byte[] raw)
        {
            MimeMessage m; using (var ms = new MemoryStream(raw)) m = MimeMessage.Load(ms);
            var it = Parse.Item(Id, new FolderInfo { Name = "x", UidValidity = 1 }, new UniqueId(1, 1), MessageFlags.Seen, m.Headers, raw.Length, m.Date == DateTimeOffset.MinValue ? (DateTimeOffset?)null : m.Date);
            it.Seen = true; it.Category = "people"; return it;
        }
        // between folders here (Deleted included)
        public static MailItem MoveTo(MailStore s, Profile p, MailItem m, string folder)
        {
            if (string.Equals(m.Folder, folder, StringComparison.OrdinalIgnoreCase)) return m;
            var raw = s.Body(m); var labels = LabelsOf(p, m);
            var n = Add(s, p, m, raw, folder, labels);
            s.Remove(Id, x => x.Key == m.Key); s.DropBody(m); lock (p) p.Labels.Remove(m.Key);
            return n;
        }
        static List<string> LabelsOf(Profile p, MailItem m) { lock (p) { List<string> l; return p.Labels.TryGetValue(m.Key, out l) ? l.ToList() : null; } }
        // Engine.Move for mail here: Trash = Deleted on this PC, a folder name = that folder here
        public static string Move(Engine e, MailItem m, string role, string folderName)
        {
            string dest = folderName ?? (role == "trash" ? Deleted : null);
            if (dest == null) return role == "archive" ? "This message is already kept on this PC." : role == "junk" ? "Mail on this PC isn't checked for spam - delete it instead." : "Pick a folder on this PC.";
            if (Check(dest) != null && dest != Deleted) return Check(dest);
            MoveTo(e.Store, e.P, m, dest); e.Store.Save(Id); e.P.Save(); e.Fire(); return null;
        }
        public static int EmptyDeleted(Controller c)
        {
            var idx = c.Store.Index(Id); List<MailItem> l; lock (c.Store.Lock) l = idx.Items.Where(i => i.Folder == Deleted).ToList();
            foreach (var m in l) { c.Store.DropBody(m); lock (c.P) c.P.Labels.Remove(m.Key); }
            c.Store.Remove(Id, i => i.Folder == Deleted); c.Store.Save(Id); c.P.Save(); c.E.Fire(); return l.Count;
        }

        // ---- from an account: the whole message first, then (move) the server's copy to its Trash
        public static byte[] Whole(Engine e, MailItem m, out string err)
        {
            err = null; var raw = e.Store.Body(m); if (raw != null) return raw;
            var w = e.W(m.Account); if (w == null) { err = "The account is offline, so the whole message can't be downloaded."; return null; }
            raw = w.Run(c => w.FetchBody(c, m), 60000, out err) as byte[];
            if (raw == null && err == null) err = "Couldn't download the message."; return raw;
        }
        public static string FromAccount(Controller c, MailItem m, string folder, bool move, out MailItem copy)
        {
            copy = null; if (Is(m)) { copy = MoveTo(c.Store, c.P, m, folder); c.Store.Save(Id); return null; }
            string err; var raw = Whole(c.E, m, out err); if (raw == null) return err;
            copy = Add(c.Store, c.P, m, raw, folder, LabelsOf(c.P, m)); c.Store.Save(Id); c.P.Save();
            if (move) { var t = c.E.Trash(m); if (t != null) return "Copied to " + folder + " on this PC, but the server's copy stayed: " + t; }
            c.E.Fire(); return null;
        }
        // back to an account (its inbox): appended there, then removed from this PC
        public static string ToAccount(Controller c, MailItem m, Account a)
        {
            var raw = c.Store.Body(m); if (raw == null) return "The message is missing on this PC.";
            MimeMessage msg; using (var ms = new MemoryStream(raw)) msg = MimeMessage.Load(ms);
            var err = c.E.DoWait(a.Id, cl => { c.E.W(a.Id).AppendTo(cl, "inbox", msg, m.Seen ? MessageFlags.Seen : MessageFlags.None, 0); return null; });
            if (err != null) return err;
            c.Store.Remove(Id, x => x.Key == m.Key); c.Store.DropBody(m); c.Store.Save(Id); c.E.SyncNow(); c.E.Fire(); return null;
        }

        // ---- "Archive to this PC": mail older than a date, from every folder of an account but Trash / Spam / Drafts
        public static List<MailItem> OldMail(Controller c, Account a, DateTime before)
        {
            var idx = c.Store.Index(a.Id); List<FolderInfo> fs; List<MailItem> items; lock (c.Store.Lock) { fs = idx.Folders.ToList(); items = idx.Items.ToList(); }
            var skip = new HashSet<string>(fs.Where(f => f.Role == "trash" || f.Role == "junk" || f.Role == "drafts" || f.Role == "all").Select(f => f.Name));
            return items.Where(i => !skip.Contains(i.Folder) && i.When != DateTime.MinValue && i.When < before && !i.Flagged).OrderBy(i => i.When).ToList();
        }
        public class ArchiveJob { public volatile int Done, Failed, Total; public volatile bool Finished, Stop; public string Error; }
        public static ArchiveJob Current;
        public static void Archive(Controller c, List<MailItem> items, string folder, ArchiveJob job, Action changed)
        {
            job.Total = items.Count;
            foreach (var m in items)
            {
                if (job.Stop) break;
                MailItem copy; var err = FromAccount(c, m, folder, true, out copy);
                if (err != null && copy == null) { job.Failed++; job.Error = err; } else job.Done++;
                if (changed != null) changed();
            }
            job.Finished = true; if (changed != null) changed();
        }
        public static void ArchiveDialog(MainWindow w) { ArchiveWindow(w).ShowDialog(); }
        public static Window ArchiveWindow(MainWindow w)
        {
            var c = w.c; var win = Dialogs.Make("Hallow Email", 480, w); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = sp;
            sp.Children.Add(Ui.T("Archive old mail to this PC", 15, true, null, 6));
            sp.Children.Add(Ui.Muted("Mail older than the date you pick is downloaded whole into a folder on this PC (encrypted, searchable), then the server's copy goes to its Trash. Starred mail stays where it is.", 12, 12));
            var acc = new ComboBox { Style = Ui.S("Combo"), Margin = new Thickness(0, 0, 0, 8) };
            foreach (var a in c.P.Accounts) acc.Items.Add(new ComboBoxItem { Content = a.Display + "  -  " + a.Email, Tag = a, Style = Ui.S("ComboItem") });
            if (acc.Items.Count > 0) acc.SelectedIndex = 0; sp.Children.Add(acc);
            var age = new ComboBox { Style = Ui.S("Combo"), Margin = new Thickness(0, 0, 0, 8) };
            foreach (var o in new[] { new object[] { "Older than 6 months", 6 }, new object[] { "Older than 1 year", 12 }, new object[] { "Older than 2 years", 24 }, new object[] { "Older than 3 years", 36 } }) age.Items.Add(new ComboBoxItem { Content = o[0], Tag = o[1], Style = Ui.S("ComboItem") });
            age.SelectedIndex = 1; sp.Children.Add(age);
            sp.Children.Add(Ui.Muted("Into the folder", 11.5, 4)); var name = Ui.Field("Archive " + Cal.Now.Year); sp.Children.Add(name);
            var count = Ui.Muted("", 12); count.Margin = new Thickness(0, 10, 0, 0); sp.Children.Add(count);
            Func<List<MailItem>> pick = () => { var a = acc.SelectedItem == null ? null : (Account)((ComboBoxItem)acc.SelectedItem).Tag; if (a == null) return new List<MailItem>(); return OldMail(c, a, Cal.Now.AddMonths(-(int)((ComboBoxItem)age.SelectedItem).Tag)); };
            Action recount = () => { var n = pick().Count; count.Text = n == 0 ? "Nothing that old on this PC's copy of the account." : n + " message" + (n == 1 ? "" : "s") + " on this PC's copy of the account" + (OfflineCopy.On(acc.SelectedItem == null ? null : (Account)((ComboBoxItem)acc.SelectedItem).Tag) ? "." : " (turn on the full offline copy in Settings > Storage to reach older mail)."); };
            acc.SelectionChanged += (s, e) => recount(); age.SelectionChanged += (s, e) => recount(); recount();
            var row = new WrapPanel { Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            row.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            var go = Ui.Btn("Archive...", () =>
            {
                var items = pick(); var folder = name.Text.Trim(); var bad = Check(folder); if (bad != null) { count.Text = bad; return; }
                if (items.Count == 0) { win.Close(); return; }
                if (!Dialogs.Confirm(win, "Archive " + items.Count + " message" + (items.Count == 1 ? "" : "s") + " to this PC?", "They're downloaded into \"" + folder + "\" on this PC, then moved to the server's Trash (empty it there when you're happy). Mail on this PC isn't on your other devices.", "Archive", false)) return;
                win.Close(); Create(c.Store, folder);
                var job = new ArchiveJob(); Current = job; var ui = w.Dispatcher;
                new Thread(() => { Archive(c, items, folder, job, null); ui.BeginInvoke(new Action(() => { w.Say("Archived " + job.Done + " message" + (job.Done == 1 ? "" : "s") + " to " + folder + " on this PC" + (job.Failed > 0 ? " - " + job.Failed + " couldn't be downloaded (" + job.Error + ")" : "") + "."); w.BuildPage(); })); }) { IsBackground = true, Name = "archive to pc" }.Start();
                w.Say("Archiving " + items.Count + " to this PC...");
            }, true);
            go.Margin = new Thickness(0); row.Children.Add(go); sp.Children.Add(row);
            return win;
        }

        // ---- menus: Move / Copy to a folder on this PC
        public static MenuItem Menu(MainWindow w, MailItem m, bool copy)
        {
            var c = w.c; var mi = new MenuItem { Header = copy ? "Copy to this PC" : "Move to this PC" };
            foreach (var f in Folders(c.Store).Where(f => f.Name != Deleted && f.Name != m.Folder))
            {
                var name = f.Name; var it = new MenuItem { Header = name };
                it.Click += (s, e) => Do(w, m, name, copy); mi.Items.Add(it);
            }
            if (mi.Items.Count > 0) mi.Items.Add(new Separator());
            var nf = new MenuItem { Header = "New folder..." };
            nf.Click += (s, e) => { var n = Dialogs.Ask(w, "New folder on this PC", "A name for the folder (mail in it stays only on this PC).", ""); if (n == null) return; var err = Create(c.Store, n); if (err != null) { w.Say(err); return; } Do(w, m, n.Trim(), copy); };
            mi.Items.Add(nf);
            return mi;
        }
        static void Do(MainWindow w, MailItem m, string folder, bool copy)
        {
            var c = w.c; w.Say("Downloading the whole message...");
            var ui = w.Dispatcher;
            new Thread(() =>
            {
                MailItem n; string err; try { err = FromAccount(c, m, folder, !copy, out n); } catch (Exception e) { err = e.Message; }
                ui.BeginInvoke(new Action(() => { w.Say(err ?? (copy ? "Copied to " : "Moved to ") + folder + " on this PC."); w.Current = null; w.MailChanged(); w.BuildSide(); }));
            }) { IsBackground = true }.Start();
        }
        public static MenuItem BackMenu(MainWindow w, MailItem m)
        {
            var c = w.c; var mi = new MenuItem { Header = "Move back to an account's inbox" };
            foreach (var a in c.P.Accounts.Where(a => !a.Off))
            {
                var aa = a; var it = new MenuItem { Header = a.Display };
                it.Click += (s, e) => { var ui = w.Dispatcher; new Thread(() => { var err = ToAccount(c, m, aa); ui.BeginInvoke(new Action(() => { w.Say(err ?? "Moved back to " + aa.Display + "'s inbox."); w.Current = null; w.MailChanged(); })); }) { IsBackground = true }.Start(); };
                mi.Items.Add(it);
            }
            mi.IsEnabled = mi.Items.Count > 0; return mi;
        }
        // the folder list's section
        public static void Side(MainWindow w, StackPanel sp, Func<string, string, string, int, Button> nav)
        {
            var c = w.c; var fs = Folders(c.Store); if (fs.Count == 0) return;
            var cap = new DockPanel { Margin = new Thickness(20, 16, 16, 4) };
            cap.Children.Add(Ui.Caps("On this PC", 11)); sp.Children.Add(cap);
            var idx = c.Store.Index(Id);
            foreach (var f in fs)
            {
                int n; lock (c.Store.Lock) n = idx.Items.Count(i => i.Folder == f.Name && !i.Seen);
                var b = nav("folder:" + Id + "|" + f.Name, f.Name, f.Name == Deleted ? "trash" : "folder", f.Name == Deleted ? 0 : n); b.Padding = new Thickness(22, 6, 12, 6);
                var ff = f.Name; var menu = new ContextMenu();
                Action<string, Action> add = (t, a) => { var mi = new MenuItem { Header = t }; mi.Click += (s, e) => a(); menu.Items.Add(mi); };
                if (ff == Deleted) add("Empty Deleted...", () =>
                {
                    int k; lock (c.Store.Lock) k = idx.Items.Count(i => i.Folder == Deleted); if (k == 0) { w.Say("Deleted on this PC is already empty."); return; }
                    if (!Dialogs.Confirm(w, "Delete " + k + " message" + (k == 1 ? "" : "s") + " for good?", "They're only on this PC, so they can't be brought back afterwards.", "Delete for good", true)) return;
                    var gone = EmptyDeleted(c); w.Say("Deleted " + gone + " for good."); w.BuildPage();
                });
                else
                {
                    add("Rename...", () => { var n2 = Dialogs.Ask(w, "Rename " + ff, "The new name.", ff); if (n2 == null) return; var err = Rename(c, ff, n2); if (err != null) w.Say(err); else { if (w.Page == "folder:" + Id + "|" + ff) w.Page = "folder:" + Id + "|" + n2.Trim(); w.BuildPage(); } });
                    add("Delete folder...", () =>
                    {
                        int k; lock (c.Store.Lock) k = idx.Items.Count(i => i.Folder == ff);
                        if (!Dialogs.Confirm(w, "Delete the folder " + ff + "?", k == 0 ? "It's empty." : "Its " + k + " message" + (k == 1 ? " goes" : "s go") + " to Deleted on this PC first, so nothing is lost yet.", "Delete folder", true)) return;
                        DeleteFolder(c, ff); if (w.Page == "folder:" + Id + "|" + ff) w.Page = "inbox"; w.BuildPage();
                    });
                }
                b.ContextMenu = menu; sp.Children.Add(b);
            }
        }

        // ---- Backup: export a folder here to .mbox, import an .mbox / .eml into a folder here
        public static string Export(MailStore s, string folder, string path, BackupJob job, Action changed)
        {
            var idx = s.Index(Id); List<MailItem> l; lock (s.Lock) l = idx.Items.Where(i => folder == null ? i.Folder != Deleted : i.Folder == folder).OrderBy(i => i.When).ToList();
            job.Total += l.Count; if (changed != null) changed();
            if (folder == null) Directory.CreateDirectory(path);
            var groups = l.GroupBy(i => i.Folder);
            foreach (var g in groups)
            {
                var file = folder == null ? Path.Combine(path, AttachmentActions.SafeName(g.Key, "mail") + ".mbox") : path;
                using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.Read))
                    foreach (var m in g)
                    {
                        if (job.Stopped) return "stopped";
                        var raw = s.Body(m); if (raw == null) { job.Skipped++; continue; }
                        Mbox.Write(fs, raw, m.When == DateTime.MinValue ? DateTime.Now : m.When); job.Done++; if (changed != null) changed();
                    }
            }
            return null;
        }
        public static Backup.Plan PlanImport(MailStore s, string folder, string source, CancellationToken ct)
        {
            var p = new Backup.Plan();
            try
            {
                foreach (var i in s.Items(Id).Where(i => i.Folder == folder && !string.IsNullOrEmpty(i.MessageId))) p.There.Add(i.MessageId);
                var seen = new HashSet<string>();
                foreach (var raw in Backup.Messages(source, ct)) { p.Count++; var id = Backup.IdOf(raw); if (id != null && (p.There.Contains(id) || !seen.Add(id))) p.Dupes++; }
            }
            catch (OperationCanceledException) { p.Error = "stopped"; }
            catch (Exception x) { p.Error = x.Message; }
            return p;
        }
        public static string Import(MailStore s, Profile pr, string folder, string source, Backup.Plan plan, BackupJob job, Action changed)
        {
            var ct = job.Cts.Token; job.Total = plan.Count; var there = new HashSet<string>(plan.There);
            try
            {
                Create(s, folder);
                foreach (var raw in Backup.Messages(source, ct))
                {
                    if (ct.IsCancellationRequested) return "stopped";
                    var id = Backup.IdOf(raw); if (id != null && !there.Add(id)) { job.Skipped++; job.Done++; if (changed != null) changed(); continue; }
                    Add(s, pr, null, raw, folder); job.Done++; if (changed != null) changed();
                }
                lock (s.Lock) Threads.Assign(s.Index(Id).Items);
                s.Save(Id); return null;
            }
            catch (OperationCanceledException) { s.Save(Id); return "stopped"; }
            catch (Exception x) { s.Save(Id); return x.Message; }
        }
    }

    // ---- Backup for Microsoft 365: each message's MIME ($value) into the .mbox; import = create from MIME in the folder
    public static class GraphBackup
    {
        static string E(string s) { return Uri.EscapeDataString(s ?? ""); }
        static FolderInfo Find(Engine e, Account a, string folder) { var idx = e.Store.Index(a.Id); lock (e.Store.Lock) return idx.Folders.FirstOrDefault(f => f.Name == folder); }
        // the folder's messages, oldest first: id + received
        public static List<KeyValuePair<string, DateTime>> List(GraphMailClient g, string folderId, CancellationToken ct, string select = "id,receivedDateTime")
        {
            var r = new List<KeyValuePair<string, DateTime>>(); string next = "/me/mailFolders/" + E(folderId) + "/messages?$select=" + select + "&$orderby=receivedDateTime&$top=100";
            while (next != null)
            {
                ct.ThrowIfCancellationRequested();
                var resp = g.Call("GET", next, null, null); if (!resp.Ok) throw new InvalidOperationException(resp.Error("Microsoft 365"));
                foreach (var x in CalHttp.A(resp.Json, "value")) { DateTime d; DateTime.TryParse(CalHttp.S(x, "receivedDateTime") ?? "", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out d); r.Add(new KeyValuePair<string, DateTime>(CalHttp.S(x, select.StartsWith("internet") ? "internetMessageId" : "id"), d)); }
                next = CalHttp.S(resp.Json, "@odata.nextLink");
            }
            return r;
        }
        public static string ExportFolder(GraphMailClient g, FolderInfo f, string path, BackupJob job, Action changed)
        {
            var ct = job.Cts.Token; var all = List(g, f.RemoteId, ct);
            var mark = Backup.LoadMark(path); FileStream fs; int skip = 0;
            if (mark != null && mark.Folder == f.Name && File.Exists(path) && new FileInfo(path).Length >= mark.Bytes) { fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read); fs.SetLength(mark.Bytes); fs.Seek(0, SeekOrigin.End); skip = mark.Done; job.Done += skip; }
            else { fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read); mark = new Backup.Mark { Folder = f.Name }; }
            job.Total += all.Count; if (changed != null) changed();
            using (fs)
            {
                foreach (var kv in all.Skip(skip))
                {
                    if (ct.IsCancellationRequested) { fs.Flush(); return "stopped"; }
                    var raw = g.Mime(kv.Key); Mbox.Write(fs, raw, kv.Value == DateTime.MinValue ? DateTime.Now : kv.Value); fs.Flush();
                    mark.Bytes = fs.Length; mark.Done++; File.WriteAllLines(Backup.MarkPath(path), new[] { mark.Folder, "0", "0", mark.Bytes.ToString(), mark.Done.ToString() });
                    job.Done++; if (changed != null) changed();
                }
            }
            try { File.Delete(Backup.MarkPath(path)); } catch { }
            return null;
        }
        public static string Export(Engine e, Account a, string folder, string path, BackupJob job, Action changed)
        {
            try
            {
                var g = new GraphMailClient(a);
                if (folder != null) { var f = Find(e, a, folder); if (f == null || f.RemoteId == null) return "That folder isn't known yet - wait for the account to sync."; return ExportFolder(g, f, path, job, changed); }
                foreach (var f in Backup.Folders(e, a).Where(x => x.RemoteId != null && !SharedBoxes.IsSharedName(x.Name)))
                {
                    var r = ExportFolder(g, f, Path.Combine(path, Backup.FileFor(a, f.Name, false)), job, changed); if (r != null) return r;
                }
                return null;
            }
            catch (OperationCanceledException) { return "stopped"; }
            catch (Exception x) { return x.Message; }
        }
        public static Backup.Plan PlanImport(Engine e, Account a, string folder, string source, CancellationToken ct)
        {
            var p = new Backup.Plan();
            try
            {
                foreach (var i in e.Store.All().Where(i => i.Account == a.Id && i.Folder == folder && !string.IsNullOrEmpty(i.MessageId))) p.There.Add(i.MessageId);
                var f = Find(e, a, folder); if (f == null || f.RemoteId == null) { p.Error = "That folder isn't known yet - wait for the account to sync."; return p; }
                foreach (var kv in List(new GraphMailClient(a), f.RemoteId, ct, "internetMessageId")) if (!string.IsNullOrEmpty(kv.Key)) p.There.Add(kv.Key.Trim().Trim('<', '>'));
                var seen = new HashSet<string>();
                foreach (var raw in Backup.Messages(source, ct)) { p.Count++; var id = Backup.IdOf(raw); if (id != null && (p.There.Contains(id) || !seen.Add(id))) p.Dupes++; }
            }
            catch (OperationCanceledException) { p.Error = "stopped"; }
            catch (Exception x) { p.Error = x.Message; }
            return p;
        }
        public static string Import(Engine e, Account a, string folder, string source, Backup.Plan plan, BackupJob job, Action changed)
        {
            var ct = job.Cts.Token; job.Total = plan.Count; if (changed != null) changed();
            try
            {
                var f = Find(e, a, folder); if (f == null || f.RemoteId == null) return "That folder isn't known yet.";
                var g = new GraphMailClient(a); var there = new HashSet<string>(plan.There);
                foreach (var raw in Backup.Messages(source, ct))
                {
                    if (ct.IsCancellationRequested) return "stopped";
                    var id = Backup.IdOf(raw); if (id != null && !there.Add(id)) { job.Skipped++; job.Done++; if (changed != null) changed(); continue; }
                    var r = g.Call("POST", "/me/mailFolders/" + E(f.RemoteId) + "/messages", Encoding.ASCII.GetBytes(Convert.ToBase64String(raw)), "text/plain");
                    if (!r.Ok) return r.Error("Microsoft 365");
                    var nid = CalHttp.S(r.Json, "id"); if (nid != null) { try { g.Patch(nid, new Dictionary<string, object> { { "isRead", true } }); } catch { } }
                    job.Done++; if (changed != null) changed();
                }
                return null;
            }
            catch (OperationCanceledException) { return "stopped"; }
            catch (Exception x) { return x.Message; }
        }
    }
}
