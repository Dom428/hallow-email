// Hallow Email 1.5 - back up: Settings > Backup exports a folder, or a whole account, to .mbox files (the common format other mail apps
// import), straight from the server, one message at a time to disk - with progress, Stop, and a sidecar file (<name>.mbox.progress)
// so a stopped or interrupted export picks up where it left off. Import reads an .mbox file or a folder of .eml files and, after asking
// (with the count), adds them to the folder you pick on the server (IMAP APPEND), skipping any already there (same Message-ID).
// It uses its own connection, so syncing and reading carry on meanwhile.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MimeKit;

namespace HallowEmail
{
    // ---- the mbox format (mboxrd): a "From " line before each message, lines starting with ">*From " get one more ">"
    public static class Mbox
    {
        static readonly byte[] Nl = { (byte)'\n' };
        public static string FromLine(DateTime when) { return "From MAILER-DAEMON " + when.ToUniversalTime().ToString("ddd MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture); }
        public static void Write(Stream s, byte[] raw, DateTime when)
        {
            var fl = Encoding.ASCII.GetBytes(FromLine(when == DateTime.MinValue ? DateTime.Now : when) + "\n"); s.Write(fl, 0, fl.Length);
            int i = 0, n = raw.Length; bool lastNl = true;
            while (i < n)
            {
                int e = Array.IndexOf(raw, (byte)'\n', i); int end = e < 0 ? n : e; int len = end - i; if (len > 0 && raw[end - 1] == '\r') len--;
                if (IsFrom(raw, i, len)) s.WriteByte((byte)'>');
                s.Write(raw, i, len); s.Write(Nl, 0, 1); lastNl = true;
                i = e < 0 ? n : e + 1;
            }
            if (!lastNl) s.Write(Nl, 0, 1);
            s.Write(Nl, 0, 1);   // a blank line between messages
        }
        // ">>From " or "From " at the start of a line
        static bool IsFrom(byte[] b, int i, int len)
        {
            int j = i; while (j < i + len && b[j] == '>') j++;
            return i + len - j >= 5 && b[j] == 'F' && b[j + 1] == 'r' && b[j + 2] == 'o' && b[j + 3] == 'm' && b[j + 4] == ' ';
        }
        // the messages in an .mbox file, one at a time (CRLF line ends, escaping undone)
        public static IEnumerable<byte[]> Read(string path, CancellationToken ct = default(CancellationToken))
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            {
                var cur = new MemoryStream(); bool any = false; bool prevBlank = true; var line = new MemoryStream();
                int c;
                Func<byte[]> finish = () =>
                {
                    var b = cur.ToArray(); int n = b.Length;
                    if (n >= 2 && b[n - 2] == '\r' && b[n - 1] == '\n') n -= 2;   // the blank line before the next "From "
                    var r = new byte[n]; Array.Copy(b, r, n); return r;
                };
                while (true)
                {
                    c = fs.ReadByte();
                    if (c != -1 && c != '\n') { line.WriteByte((byte)c); continue; }
                    if (c == -1 && line.Length == 0) break;
                    var l = line.ToArray(); int len = l.Length; if (len > 0 && l[len - 1] == '\r') len--;
                    line.SetLength(0);
                    bool from = len >= 5 && l[0] == 'F' && l[1] == 'r' && l[2] == 'o' && l[3] == 'm' && l[4] == ' ';
                    if (from && (prevBlank || !any))
                    {
                        if (any && cur.Length > 0) { ct.ThrowIfCancellationRequested(); yield return finish(); }
                        cur = new MemoryStream(); any = true; prevBlank = false;
                    }
                    else if (any)
                    {
                        int off = 0; if (len > 0 && l[0] == '>' && IsFrom(l, 0, len)) off = 1;
                        cur.Write(l, off, len - off); cur.WriteByte((byte)'\r'); cur.WriteByte((byte)'\n');
                        prevBlank = len == 0;
                    }
                    if (c == -1) break;
                }
                if (any && cur.Length > 0) yield return finish();
            }
        }
        public static int Count(string path) { int n = 0; foreach (var m in Read(path)) n++; return n; }
    }

    public class BackupJob
    {
        public string Kind, What; public volatile int Done, Total, Skipped; public volatile bool Finished; public string Error, Result;
        public readonly CancellationTokenSource Cts = new CancellationTokenSource();
        public bool Stopped { get { return Cts.IsCancellationRequested; } }
    }

    public static class Backup
    {
        public static BackupJob Current;   // the one running (or the last one), shown in Settings
        public static ImapClient Connect(Engine e, Account a, CancellationToken ct)
        {
            if (GraphMail.Is(a)) throw new InvalidOperationException("Backup works with IMAP accounts - Microsoft 365 work accounts aren't backed up yet (your mail stays safe on Microsoft's servers).");   // 1.7
            var c = new ImapClient { Timeout = 60000 }; ProtonBridge.Secure(c, a, a.ImapHost);   // 2.2
            c.Connect(a.ImapHost, a.ImapPort, Engine.Sec(a.ImapSecurity, a.ImapHost), ct);
            var mech = e.Mechanism(a); if (mech != null) c.Authenticate(mech, ct); else c.Authenticate(a.UserName ?? a.Email, Secrets.Get("pw:" + a.Id) ?? "", ct);
            return c;
        }
        // which folders a whole-account backup takes (not Trash / Spam, and not Gmail's All Mail copy of everything)
        public static List<FolderInfo> Folders(Engine e, Account a)
        {
            List<FolderInfo> l; var idx = e.Store.Index(a.Id); lock (e.Store.Lock) l = idx.Folders.ToList();
            return l.Where(f => f.Role != "trash" && f.Role != "junk" && f.Role != "all").OrderBy(f => f.Role == "inbox" ? 0 : 1).ThenBy(f => f.Name).ToList();
        }
        public static string FileFor(Account a, string folder, bool withAccount)
        {
            var s = new FolderInfo { Name = folder }.Short;
            return AttachmentActions.SafeName((withAccount ? a.Display + " - " : "") + (folder.Contains("/") || folder.Contains(".") ? folder.Replace('/', '-').Replace('.', '-') : s), "mail") + ".mbox";
        }

        // ---- the sidecar: how far an export got
        public class Mark { public string Folder; public uint Validity, LastUid; public long Bytes; public int Done; }
        public static string MarkPath(string path) { return path + ".progress"; }
        public static Mark LoadMark(string path)
        {
            try
            {
                var l = File.ReadAllLines(MarkPath(path)); if (l.Length < 5) return null;
                return new Mark { Folder = l[0], Validity = uint.Parse(l[1]), LastUid = uint.Parse(l[2]), Bytes = long.Parse(l[3]), Done = int.Parse(l[4]) };
            }
            catch { return null; }
        }
        static void SaveMark(string path, Mark m) { File.WriteAllLines(MarkPath(path), new[] { m.Folder, m.Validity.ToString(), m.LastUid.ToString(), m.Bytes.ToString(), m.Done.ToString() }); }

        // one folder to one .mbox file; resumes when the sidecar matches. null = done, otherwise what went wrong ("stopped" when cancelled)
        public static string ExportFolder(ImapClient c, string folder, string path, BackupJob job, Action changed)
        {
            var ct = job.Cts.Token;
            var f = c.GetFolder(folder, ct); f.Open(FolderAccess.ReadOnly, ct);
            var uids = f.Search(SearchQuery.All, ct).OrderBy(u => u.Id).ToList();
            var mark = LoadMark(path); FileStream fs;
            if (mark != null && mark.Folder == folder && mark.Validity == f.UidValidity && File.Exists(path) && new FileInfo(path).Length >= mark.Bytes)
            {
                fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read); fs.SetLength(mark.Bytes); fs.Seek(0, SeekOrigin.End);
                uids = uids.Where(u => u.Id > mark.LastUid).ToList(); job.Done += mark.Done; job.Total += mark.Done;
            }
            else { fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read); mark = new Mark { Folder = folder, Validity = f.UidValidity }; }
            job.Total += uids.Count; if (changed != null) changed();
            using (fs)
            {
                SaveMark(path, mark);
                for (int i = 0; i < uids.Count; i += 50)
                {
                    var batch = uids.Skip(i).Take(50).ToList();
                    var dates = new Dictionary<uint, DateTime>();
                    foreach (var s in f.Fetch(batch, MessageSummaryItems.UniqueId | MessageSummaryItems.InternalDate, ct)) if (s.InternalDate.HasValue) dates[s.UniqueId.Id] = s.InternalDate.Value.UtcDateTime;
                    foreach (var u in batch)
                    {
                        if (ct.IsCancellationRequested) { fs.Flush(); return "stopped"; }
                        byte[] raw; using (var st = f.GetStream(u, string.Empty, ct)) using (var ms = new MemoryStream()) { st.CopyTo(ms); raw = ms.ToArray(); }
                        DateTime d; if (!dates.TryGetValue(u.Id, out d)) d = DateTime.Now;
                        Mbox.Write(fs, raw, d); fs.Flush();
                        mark.LastUid = u.Id; mark.Bytes = fs.Length; mark.Done++; SaveMark(path, mark);
                        job.Done++; if (changed != null) changed();
                    }
                }
            }
            try { File.Delete(MarkPath(path)); } catch { }
            return null;
        }
        // a folder (folder != null: to the file at path) or the whole account (folder == null: one .mbox per folder in the directory path)
        public static string Export(Engine e, Account a, string folder, string path, BackupJob job, Action changed)
        {
            if (a.Id == LocalFolders.Id) return LocalFolders.Export(e.Store, folder, path, job, changed);   // 1.8: a folder On this PC
            if (GraphMail.Is(a)) return GraphBackup.Export(e, a, folder, path, job, changed);   // 1.8: Microsoft 365 ($value MIME)
            try
            {
                using (var c = Connect(e, a, job.Cts.Token))
                {
                    if (folder != null) return ExportFolder(c, folder, path, job, changed);
                    foreach (var f in Folders(e, a))
                    {
                        var r = ExportFolder(c, f.Name, Path.Combine(path, FileFor(a, f.Name, false)), job, changed);
                        if (r != null) return r;
                    }
                    c.Disconnect(true);
                }
                return null;
            }
            catch (OperationCanceledException) { return "stopped"; }
            catch (Exception x) { return x.Message; }
        }

        // ---- import
        public static List<string> EmlFiles(string dir) { return Directory.GetFiles(dir, "*.eml").OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(); }
        // the messages from a source: an .mbox file, one .eml file, or a folder of .eml files
        public static IEnumerable<byte[]> Messages(string source, CancellationToken ct = default(CancellationToken))
        {
            if (Directory.Exists(source)) { foreach (var f in EmlFiles(source)) { ct.ThrowIfCancellationRequested(); yield return File.ReadAllBytes(f); } yield break; }
            if (source.EndsWith(".eml", StringComparison.OrdinalIgnoreCase)) { yield return File.ReadAllBytes(source); yield break; }
            foreach (var m in Mbox.Read(source, ct)) yield return m;
        }
        public static string IdOf(byte[] raw)
        {
            try { using (var ms = new MemoryStream(raw)) { var h = HeaderList.Load(ms); var id = h[HeaderId.MessageId]; return string.IsNullOrWhiteSpace(id) ? null : MimeKit.Utils.MimeUtils.EnumerateReferences(id).FirstOrDefault() ?? id.Trim().Trim('<', '>'); } }
            catch { return null; }
        }
        public class Plan { public int Count, Dupes; public HashSet<string> There = new HashSet<string>(); public string Error; }
        // how many, and how many are already in the destination (by Message-ID: the cache, then the server's headers)
        public static Plan PlanImport(Engine e, Account a, string folder, string source, CancellationToken ct)
        {
            if (a.Id == LocalFolders.Id) return LocalFolders.PlanImport(e.Store, folder, source, ct);   // 1.8
            if (GraphMail.Is(a)) return GraphBackup.PlanImport(e, a, folder, source, ct);
            var p = new Plan();
            try
            {
                foreach (var i in e.Store.All().Where(i => i.Account == a.Id && i.Folder == folder && !string.IsNullOrEmpty(i.MessageId))) p.There.Add(i.MessageId);
                using (var c = Connect(e, a, ct))
                {
                    var f = c.GetFolder(folder, ct); f.Open(FolderAccess.ReadOnly, ct);
                    var uids = f.Search(SearchQuery.All, ct);
                    for (int i = 0; i < uids.Count; i += 200)
                        foreach (var s in f.Fetch(uids.Skip(i).Take(200).ToList(), MessageSummaryItems.UniqueId | MessageSummaryItems.Headers, ct))
                        { var id = s.Headers == null ? null : s.Headers[HeaderId.MessageId]; if (!string.IsNullOrWhiteSpace(id)) p.There.Add(MimeKit.Utils.MimeUtils.EnumerateReferences(id).FirstOrDefault() ?? id.Trim().Trim('<', '>')); }
                    c.Disconnect(true);
                }
                var seen = new HashSet<string>();
                foreach (var raw in Messages(source, ct)) { p.Count++; var id = IdOf(raw); if (id != null && (p.There.Contains(id) || !seen.Add(id))) p.Dupes++; }
            }
            catch (OperationCanceledException) { p.Error = "stopped"; }
            catch (Exception x) { p.Error = x.Message; }
            return p;
        }
        // adds them (read, with their own dates); skips the ones already there
        public static string Import(Engine e, Account a, string folder, string source, Plan plan, BackupJob job, Action changed)
        {
            if (a.Id == LocalFolders.Id) return LocalFolders.Import(e.Store, e.P, folder, source, plan, job, changed);   // 1.8
            if (GraphMail.Is(a)) return GraphBackup.Import(e, a, folder, source, plan, job, changed);
            var ct = job.Cts.Token; job.Total = plan.Count; if (changed != null) changed();
            try
            {
                using (var c = Connect(e, a, ct))
                {
                    var f = c.GetFolder(folder, ct); var there = new HashSet<string>(plan.There);
                    foreach (var raw in Messages(source, ct))
                    {
                        if (ct.IsCancellationRequested) return "stopped";
                        var id = IdOf(raw);
                        if (id != null && !there.Add(id)) { job.Skipped++; job.Done++; if (changed != null) changed(); continue; }
                        MimeMessage msg; using (var ms = new MemoryStream(raw)) msg = MimeMessage.Load(ms, ct);
                        var when = msg.Date == DateTimeOffset.MinValue ? DateTimeOffset.Now : msg.Date;
                        f.Append(msg, MessageFlags.Seen, when, ct);
                        job.Done++; if (changed != null) changed();
                    }
                    c.Disconnect(true);
                }
                return null;
            }
            catch (OperationCanceledException) { return "stopped"; }
            catch (Exception x) { return x.Message; }
        }
    }

    // ---- Settings > Backup
    public static class BackupUi
    {
        public static UIElement[] Items(MainWindow w)
        {
            var c = w.c;
            var row = new WrapPanel { Margin = new Thickness(-10, 4, 0, 0) };
            row.Children.Add(Ui.Ghost("Export to .mbox...", () => ExportDialog(w), "Save a folder or a whole account as .mbox files"));
            row.Children.Add(Ui.Ghost("Import mail...", () => ImportDialog(w), "Add mail from an .mbox file or a folder of .eml files to a folder on the server"));
            if (c.P.Accounts.Count == 0) foreach (Button b in row.Children) b.IsEnabled = false;
            return new UIElement[] {
                Ui.Muted("Export copies mail from the server into .mbox files (most mail apps can read them). Stop any time - it picks up where it left off next time. Import adds an .mbox file or a folder of .eml files to a folder on the server, after asking; messages already there are skipped.", 12, 6),
                row, Progress(w) };
        }
        // the running (or last) job: what, how far, Stop
        public static FrameworkElement Progress(MainWindow w)
        {
            var host = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            Action draw = () =>
            {
                host.Children.Clear(); var j = Backup.Current; if (j == null) return;
                var text = j.Finished ? j.Result : j.What + " - " + j.Done + (j.Total > 0 ? " of " + j.Total : "") + (j.Skipped > 0 ? " (" + j.Skipped + " already there)" : "") + (j.Stopped ? " - stopping..." : "");
                var dp = new DockPanel();
                if (!j.Finished) { var st = Ui.Ghost("Stop", () => j.Cts.Cancel(), "Stop - an export picks up where it left off next time"); st.Margin = new Thickness(8, -4, -10, -4); DockPanel.SetDock(st, Dock.Right); dp.Children.Add(st); }
                var t = Ui.T(text, 12, false, Ui.R(j.Error != null && j.Error != "stopped" ? "Amber" : "Text")); t.VerticalAlignment = VerticalAlignment.Center; dp.Children.Add(t);
                host.Children.Add(dp);
                if (!j.Finished || j.Total > 0) host.Children.Add(CleanupDialog.Bar(j.Total == 0 ? 0 : (double)j.Done / j.Total));
            };
            draw();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            timer.Tick += (s, e) => draw();
            host.Loaded += (s, e) => { if (!Snap.On) timer.Start(); }; host.Unloaded += (s, e) => timer.Stop();
            return host;
        }
        static bool Busy(MainWindow w) { var j = Backup.Current; if (j != null && !j.Finished) { w.Say("A backup is already running - wait for it or press Stop."); return true; } return false; }
        // pick an account and a folder ("" = the whole account)
        static Tuple<Account, string> Pick(MainWindow w, string title, string text, bool whole)
        {
            var c = w.c; var win = Dialogs.Make("Hallow Email", 460, w); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = sp;
            sp.Children.Add(Ui.T(title, 15, true, null, 6)); sp.Children.Add(Ui.Muted(text, 12, 12));
            var acc = new ComboBox { Style = Ui.S("Combo"), Margin = new Thickness(0, 0, 0, 8) }; System.Windows.Automation.AutomationProperties.SetName(acc, "Account");
            foreach (var a in c.P.Accounts) acc.Items.Add(new ComboBoxItem { Content = a.Display + "  -  " + a.Email, Tag = a, Style = Ui.S("ComboItem") });
            if (LocalFolders.Folders(c.Store).Count > 0) acc.Items.Add(new ComboBoxItem { Content = LocalFolders.Title + "  -  folders kept only on this PC", Tag = LocalFolders.Pseudo, Style = Ui.S("ComboItem") });   // 1.8
            var fold = new ComboBox { Style = Ui.S("Combo") }; System.Windows.Automation.AutomationProperties.SetName(fold, "Folder");
            Action fill = () =>
            {
                fold.Items.Clear(); var a = (Account)((ComboBoxItem)acc.SelectedItem).Tag;
                if (whole && a.Id != LocalFolders.Id) fold.Items.Add(new ComboBoxItem { Content = "The whole account (every folder but Trash and Spam)", Tag = "", Style = Ui.S("ComboItem") });
                List<FolderInfo> fs; var idx = c.Store.Index(a.Id); lock (c.Store.Lock) fs = idx.Folders.ToList();
                foreach (var f in fs.Where(f => f.Role != "all").OrderBy(f => f.Role == "inbox" ? 0 : 1).ThenBy(f => f.Name)) fold.Items.Add(new ComboBoxItem { Content = f.Name.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? "Inbox" : f.Name, Tag = f.Name, Style = Ui.S("ComboItem") });
                if (fold.Items.Count > 0) fold.SelectedIndex = 0;
            };
            acc.SelectionChanged += (s, e) => fill(); if (acc.Items.Count > 0) acc.SelectedIndex = 0;
            sp.Children.Add(acc); sp.Children.Add(fold);
            Tuple<Account, string> r = null;
            var row = new WrapPanel { Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            row.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            var ok = Ui.Btn("Next...", () => { if (acc.SelectedItem == null || fold.SelectedItem == null) return; r = Tuple.Create((Account)((ComboBoxItem)acc.SelectedItem).Tag, (string)((ComboBoxItem)fold.SelectedItem).Tag); win.Close(); }, true); ok.Margin = new Thickness(0); row.Children.Add(ok);
            sp.Children.Add(row); win.ShowDialog(); return r;
        }
        internal static void Run(MainWindow w, BackupJob j, Func<Action, string> work, Func<string> done, bool wait = false)   // 2.0: Moving in uses it too (wait: tests)
        {
            Backup.Current = j; var ui = w.Dispatcher;
            if (wait) { string e; try { e = work(null); } catch (Exception x) { e = x.Message; } j.Error = e; j.Result = e == "stopped" ? j.What + " - stopped after " + j.Done + "." : e != null ? j.What + " - stopped: " + e : done(); j.Finished = true; w.Say(j.Result); return; }
            new Thread(() =>
            {
                string err; try { err = work(null); } catch (Exception x) { err = x.Message; }
                ui.BeginInvoke(new Action(() => { j.Error = err; j.Result = err == "stopped" ? j.What + " - stopped after " + j.Done + "." : err != null ? j.What + " - stopped: " + err : done(); j.Finished = true; w.Say(j.Result); w.MailChanged(); }));
            }) { IsBackground = true, Name = "backup" }.Start();
        }
        public static void ExportDialog(MainWindow w)
        {
            if (Busy(w)) return;
            var p = Pick(w, "Export to .mbox", "Pick a folder - or the whole account, which saves one .mbox per folder into a folder you choose.", true); if (p == null) return;
            var a = p.Item1; var folder = p.Item2; string path;
            if (folder == "")
            {
                using (var d = new System.Windows.Forms.FolderBrowserDialog { Description = "Where should the .mbox files go?", ShowNewFolderButton = true })
                { if (d.ShowDialog() != System.Windows.Forms.DialogResult.OK) return; path = d.SelectedPath; }
            }
            else
            {
                var d = new Microsoft.Win32.SaveFileDialog { FileName = Backup.FileFor(a, folder, true), Filter = "Mailbox (*.mbox)|*.mbox", Title = "Export to .mbox", OverwritePrompt = false };
                if (d.ShowDialog(w) != true) return; path = d.FileName;
                var mk = Backup.LoadMark(path);
                if (mk == null && File.Exists(path) && !Dialogs.Confirm(w, "Replace " + Path.GetFileName(path) + "?", "There's already a file with that name. Exporting writes a new one in its place.", "Replace it", true)) return;
                if (mk != null) w.Say("Picking up where the last export stopped (" + mk.Done + " already saved).");
            }
            var j = new BackupJob { Kind = "export", What = "Exporting " + (folder == "" ? a.Display : a.Display + " - " + new FolderInfo { Name = folder }.Short) };
            Run(w, j, ch => Backup.Export(w.c.E, a, folder == "" ? null : folder, path, j, ch), () => j.What.Replace("Exporting", "Exported") + ": " + j.Done + " message" + (j.Done == 1 ? "" : "s") + " saved to " + path + ".");
        }
        public static void ImportDialog(MainWindow w)
        {
            if (Busy(w)) return;
            var p = Pick(w, "Import mail", "Which folder on the server should the mail go to? It's added there as read, with its own dates.", false); if (p == null) return;
            string source = null;
            MessageBoxResult r; Dialogs.Three(w, "Import from", "An .mbox file (from an export, Thunderbird, Google Takeout...) or a folder of .eml files.", ".mbox file...", "Folder of .eml files...", out r);
            if (r == MessageBoxResult.Yes) { var d = new Microsoft.Win32.OpenFileDialog { Filter = "Mailbox or message (*.mbox;*.mbx;*.eml)|*.mbox;*.mbx;*.eml|All files (*.*)|*.*", Title = "Import mail" }; if (d.ShowDialog(w) == true) source = d.FileName; }
            else if (r == MessageBoxResult.No) using (var d = new System.Windows.Forms.FolderBrowserDialog { Description = "The folder with the .eml files", ShowNewFolderButton = false }) { if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) source = d.SelectedPath; }
            if (source == null) return;
            var a = p.Item1; var folder = p.Item2; var where = a.Display + " - " + new FolderInfo { Name = folder }.Short;
            w.Say("Counting the messages...");
            var ui = w.Dispatcher; var cts = new CancellationTokenSource();
            new Thread(() =>
            {
                var plan = Backup.PlanImport(w.c.E, a, folder, source, cts.Token);
                ui.BeginInvoke(new Action(() =>
                {
                    if (plan.Error != null) { w.Say("Couldn't read it: " + plan.Error); return; }
                    var add = plan.Count - plan.Dupes;
                    if (add <= 0) { Dialogs.Info(w, "Nothing to import", plan.Count == 0 ? "No messages found in " + Path.GetFileName(source) + "." : "All " + plan.Count + " are already in " + where + "."); return; }
                    if (!Dialogs.Confirm(w, "Add " + add + " message" + (add == 1 ? "" : "s") + " to " + where + "?", (plan.Dupes > 0 ? plan.Dupes + " already there are skipped. " : "") + "They're added on the server as read. You can stop part way.", "Import", false)) return;
                    var j = new BackupJob { Kind = "import", What = "Importing into " + where };
                    Run(w, j, ch => Backup.Import(w.c.E, a, folder, source, plan, j, ch), () => { w.c.E.SyncNow(); return "Imported " + (j.Done - j.Skipped) + " message" + (j.Done - j.Skipped == 1 ? "" : "s") + " into " + where + (j.Skipped > 0 ? " (" + j.Skipped + " already there)" : "") + "."; });
                }));
            }) { IsBackground = true, Name = "import plan" }.Start();
        }
    }
}
