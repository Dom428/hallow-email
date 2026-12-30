// Hallow Email 1.5 - the Attachments view: every attachment in the mail on this PC, across accounts (name, type, size, sender, date),
// with filters (Images / PDFs / Documents / Archives / Other), a search by name and newest / largest first. Open goes through the same
// safety flags and Microsoft Defender scan as the reader; Save as... and Show the email are there too. Messages whose bodies aren't
// cached list their attachments from the server's BODYSTRUCTURE (fetched with the headers since 1.5); older ones say "open the email
// to load". Opening an attachment here doesn't mark the mail as read.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace HallowEmail
{
    // opening and saving an attachment (the reader and the Attachments view): flagged ones ask first, everything is scanned first
    public static class AttachmentActions
    {
        public static string TempDir { get { return Path.Combine(MailSettings.Dir, "open"); } }
        public static Action<string> Opened;   // tests: the file that Windows would have opened
        public static void Open(MainWindow w, AttachPart a)
        {
            if (a.Info.Dangerous && !Dialogs.Confirm(w, "Open " + a.Name + "?", string.Join("\n", a.Info.Flags.Select(f => "- " + f.Text)) + "\n\nOnly open it if you were expecting it from this sender. It's scanned for viruses first.", "Scan and open", true)) return;
            string path; try { path = Write(a); } catch (Exception e) { w.Say("Couldn't save it: " + e.Message); return; }
            w.Say("Scanning " + a.Name + " for viruses...");
            Task.Factory.StartNew(() => { bool clean; var msg = Defender.Scan(path, out clean); return Tuple.Create(clean, msg); }).ContinueWith(t =>
            {
                var r = t.Result; w.Say(r.Item2);
                if (!r.Item1) { try { File.Delete(path); } catch { } Dialogs.Info(w, "Not opened", r.Item2); return; }
                if (Opened != null) { Opened(path); return; }
                if (MailSettings.TestDir != null) return;
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception e) { w.Say("Windows couldn't open it: " + e.Message); }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        public static string Write(AttachPart a)
        {
            Directory.CreateDirectory(TempDir);
            foreach (var old in Directory.GetFiles(TempDir)) try { if (File.GetCreationTime(old) < DateTime.Now.AddDays(-1)) File.Delete(old); } catch { }
            var p = Path.Combine(TempDir, SafeName(a.Name, "attachment")); var name = Path.GetFileName(p);
            for (int i = 2; File.Exists(p); i++) p = Path.Combine(TempDir, Path.GetFileNameWithoutExtension(name) + " (" + i + ")" + Path.GetExtension(name));
            File.WriteAllBytes(p, a.Data); return p;
        }
        public static string SafeName(string name, string fallback)
        {
            var n = string.Join("_", (name ?? "").Split(Path.GetInvalidFileNameChars())).Replace("‮", "").Trim().TrimEnd('.');
            if (n.Length > 120) n = n.Substring(0, 120).Trim();
            return n.Length == 0 ? fallback : n;
        }
        public static void SaveAs(MainWindow w, AttachPart a)
        {
            var d = new Microsoft.Win32.SaveFileDialog { FileName = SafeName(a.Name, "attachment"), Title = "Save attachment" };
            if (d.ShowDialog(w) != true) return;
            try { File.WriteAllBytes(d.FileName, a.Data); w.Say("Saved. " + (a.Info.Flags.Count > 0 ? "Careful with it: " + a.Info.Flags[0].Text : "")); } catch (Exception e) { w.Say("Couldn't save it: " + e.Message); }
        }
        // the whole message without marking it read: the cache, or the server (BODY.PEEK)
        public static BodyView Load(Engine e, MailItem m, out string err)
        {
            err = null; var raw = e.Store.Body(m);
            if (raw == null)
            {
                var wk = e.W(m.Account); if (wk == null) { err = "The account is offline, and this message isn't on this PC yet."; return null; }
                raw = wk.Run(c => wk.FetchBody(c, m), 60000, out err) as byte[];
                if (raw == null) { if (err == null) err = "Couldn't download the message."; return null; }
            }
            try { return Parse.Body(raw); } catch (Exception x) { err = "The message couldn't be read: " + x.Message; return null; }
        }
        // the part a row stands for: same position and name, or the first with that name
        public static AttachPart Find(BodyView v, AttMeta p, int index)
        {
            if (v == null || p == null) return null;
            if (index >= 0 && index < v.Attachments.Count && v.Attachments[index].Name == p.Name) return v.Attachments[index];
            return v.Attachments.FirstOrDefault(a => a.Name == p.Name);
        }
    }

    public static class AttachmentsPage
    {
        public static string Filter = "all", Query = "", Sort = "date";
        public static readonly string[][] Filters = { new[] { "all", "All" }, new[] { "images", "Images" }, new[] { "pdfs", "PDFs" }, new[] { "documents", "Documents" }, new[] { "archives", "Archives" }, new[] { "other", "Other" } };
        public class Row { public MailItem Mail; public AttMeta Part; public int Index; public string Kind; }
        static readonly HashSet<string> Img = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".heif", ".bmp", ".tif", ".tiff", ".svg", ".avif" };
        static readonly HashSet<string> Docs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".doc", ".docx", ".docm", ".odt", ".rtf", ".txt", ".md", ".xls", ".xlsx", ".xlsm", ".ods", ".csv", ".ppt", ".pptx", ".pptm", ".odp", ".pages", ".numbers", ".key", ".epub" };
        static readonly HashSet<string> Arch = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".cab", ".z", ".arj", ".ace", ".iso", ".img" };
        // what kind of file: by its real (last) extension first, so "invoice.pdf.exe" is not a PDF
        public static string Kind(string name, string type)
        {
            var ext = Path.GetExtension((name ?? "").Trim().TrimEnd('.', ' ')); type = (type ?? "").ToLowerInvariant();
            if (ext.Length > 1)
            {
                if (Img.Contains(ext)) return "images"; if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return "pdfs";
                if (Docs.Contains(ext)) return "documents"; if (Arch.Contains(ext)) return "archives";
                return "other";
            }
            if (type.StartsWith("image/")) return "images"; if (type == "application/pdf") return "pdfs";
            if (type.Contains("zip") || type.Contains("compressed") || type.Contains("x-tar")) return "archives";
            if (type.StartsWith("text/") || type.Contains("word") || type.Contains("excel") || type.Contains("spreadsheet") || type.Contains("presentation") || type.Contains("opendocument")) return "documents";
            return "other";
        }
        public static string KindTitle(string k) { switch (k) { case "images": return "Image"; case "pdfs": return "PDF"; case "documents": return "Document"; case "archives": return "Archive"; default: return "File"; } }
        static string Icon(string k) { switch (k) { case "images": return "image"; case "archives": return "file-zipper"; case "pdfs": case "documents": return "file"; default: return "paperclip"; } }
        public static string Size(long b) { return b < 1024 ? b + " B" : b < 1048576 ? (b / 1024.0).ToString("0") + " KB" : (b / 1048576.0).ToString("0.0") + " MB"; }

        public static List<Row> Rows(IEnumerable<MailItem> items, string filter, string query, string sort)
        {
            var r = new List<Row>(); var q = (query ?? "").Trim();
            foreach (var m in items)
            {
                if (m.Parts != null && m.Parts.Count > 0)
                    for (int i = 0; i < m.Parts.Count; i++)
                    {
                        var p = m.Parts[i]; var k = Kind(p.Name, p.Type);
                        if (filter != "all" && filter != k) continue;
                        if (q.Length > 0 && (p.Name ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        r.Add(new Row { Mail = m, Part = p, Index = i, Kind = k });
                    }
                else if (m.HasAttachments && m.Parts == null && !m.BodyCached && filter == "all")
                {
                    if (q.Length > 0 && (m.Subject ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 && (m.Sender ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    r.Add(new Row { Mail = m, Index = -1, Kind = "unknown" });
                }
            }
            return sort == "size" ? r.OrderByDescending(x => x.Part == null ? -1 : x.Part.Size).ThenByDescending(x => x.Mail.When).ToList() : r.OrderByDescending(x => x.Mail.When).ThenBy(x => x.Index).ToList();
        }
        // 1.4 caches have bodies but no attachment list yet: read them once, in the background
        static bool filling;
        public static int Backfill(MailStore store, int max)
        {
            int n = 0;
            foreach (var m in store.All().Where(i => i.HasAttachments && i.BodyCached && i.Parts == null).Take(max))
            {
                try { var raw = store.Body(m); if (raw == null) continue; var v = Parse.Body(raw); m.Parts = v.Attachments.Select(a => new AttMeta { Name = a.Name, Type = a.Type, Size = a.Data.LongLength }).ToList(); m.PartsFromBody = true; store.Put(m); n++; } catch { }
            }
            return n;
        }

        public static FrameworkElement Build(MainWindow w)
        {
            var c = w.c; var all = c.Store.All();
            if (!Snap.On && !filling && all.Any(i => i.HasAttachments && i.BodyCached && i.Parts == null))
            {
                filling = true;
                Task.Factory.StartNew(() => { var n = Backfill(c.Store, 2000); if (n > 0) foreach (var a in c.P.Accounts.ToList()) try { c.Store.Save(a.Id); } catch { } return n; })
                    .ContinueWith(t => { filling = false; if (t.Result > 0 && w.Page == "attachments") w.Show("attachments"); }, TaskScheduler.FromCurrentSynchronizationContext());
            }
            var root = new DockPanel();
            var top = new StackPanel { Margin = new Thickness(32, 24, 32, 8) };
            top.Children.Add(Ui.T("Attachments", 22, true, null, 4));
            top.Children.Add(Ui.Muted("Every attachment in the mail on this PC, across your accounts. Opening one checks it first and scans it for viruses.", 12, 14));
            // search by name
            var search = new TextBox { Text = Query, Style = Ui.S("Search"), MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left, Width = 520 };
            System.Windows.Automation.AutomationProperties.SetName(search, "Search attachments by name");
            var mag = Icons.Make("magnifying-glass", 13, Ui.R("Muted")); mag.HorizontalAlignment = HorizontalAlignment.Left; mag.Margin = new Thickness(12, 0, 0, 0); mag.VerticalAlignment = VerticalAlignment.Center; mag.IsHitTestVisible = false;
            var hint = new TextBlock { Text = "Search by name", Foreground = Ui.R("Muted"), FontSize = 13, Margin = new Thickness(34, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Visibility = string.IsNullOrEmpty(Query) ? Visibility.Visible : Visibility.Collapsed };
            var sg = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) }; sg.Children.Add(search); sg.Children.Add(hint); sg.Children.Add(mag);
            top.Children.Add(sg);
            // filters and the order
            var chips = new DockPanel();
            var sort = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(sort, Dock.Right);
            foreach (var o in new[] { new[] { "date", "Newest first" }, new[] { "size", "Largest first" } })
            {
                var oo = o[0]; var t = new SwitchToggle { Style = Ui.S("Pill"), Content = o[1], IsChecked = Sort == oo, Margin = new Thickness(4, 0, 0, 4) };
                t.Click += (s, e) => { Sort = oo; w.Show("attachments"); }; sort.Children.Add(t);
            }
            chips.Children.Add(sort);
            var fl = new WrapPanel();
            var rowsAll = Rows(all, "all", Query, Sort);
            foreach (var f in Filters)
            {
                var ff = f[0]; int n = ff == "all" ? rowsAll.Count : rowsAll.Count(x => x.Kind == ff);
                var t = new SwitchToggle { Style = Ui.S("Pill"), Content = f[1] + (n > 0 ? "  " + n : ""), IsChecked = Filter == ff, Margin = new Thickness(0, 0, 2, 4) };
                t.Click += (s, e) => { Filter = ff; w.Show("attachments"); }; fl.Children.Add(t);
            }
            chips.Children.Add(fl);
            top.Children.Add(chips);
            DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
            var list = new StackPanel { Margin = new Thickness(24, 0, 24, 24) };
            Action fill = () =>
            {
                list.Children.Clear();
                var rows = Rows(all, Filter, Query, Sort);
                if (rows.Count == 0) { var none = Ui.Muted(all.Any(i => i.HasAttachments) ? "Nothing matches." : "No attachments in the mail on this PC yet.", 12.5, 0); none.Margin = new Thickness(8, 8, 0, 0); list.Children.Add(none); }
                bool many = c.P.Accounts.Count > 1;
                foreach (var r in rows.Take(300)) list.Children.Add(RowView(w, r, many));
                if (rows.Count > 300) { var more = Ui.Muted("Showing the first 300 of " + rows.Count + " - search by name to find the rest.", 11.5, 0); more.Margin = new Thickness(8, 8, 0, 0); list.Children.Add(more); }
            };
            fill();
            search.TextChanged += (s, e) => { Query = search.Text; hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; fill(); };
            root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            return root;
        }
        public static string HoverKey;   // snap only
        static FrameworkElement RowView(MainWindow w, Row r, bool many)
        {
            var c = w.c; var m = r.Mail;
            var dp = new DockPanel { Margin = new Thickness(10, 8, 10, 8) };
            var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(acts, Dock.Right);
            if (r.Part != null)
            {
                acts.Children.Add(Ui.Ghost("Open", () => OpenPart(w, m, r.Part, r.Index), "Check it, scan it for viruses and open it"));
                acts.Children.Add(Ui.Ghost("Save as...", () => SavePart(w, m, r.Part, r.Index)));
            }
            acts.Children.Add(Ui.Ghost("Show the email", () => ShowEmail(w, m)));
            dp.Children.Add(acts);
            var danger = r.Part != null && Attachments.Inspect(r.Part.Name, null).Dangerous;
            var tile = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(12), Background = Ui.R(danger ? "RedBg" : "PanelHi"), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = Icons.Make(danger ? "triangle-exclamation" : r.Part == null ? "paperclip" : Icon(r.Kind), 15, Ui.R(danger ? "Red" : "Muted")) };
            ((FrameworkElement)tile.Child).HorizontalAlignment = HorizontalAlignment.Center; ((FrameworkElement)tile.Child).VerticalAlignment = VerticalAlignment.Center;
            dp.Children.Add(tile);
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = r.Part != null ? r.Part.Name : (string.IsNullOrEmpty(m.Subject) ? "(no subject)" : m.Subject);
            info.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.R(danger ? "Red" : "Text") });
            var acc = many ? c.P.Find(m.Account) : null;
            var line = r.Part != null ? KindTitle(r.Kind) + "  -  " + Size(r.Part.Size) + "  -  " + (m.Sender ?? "") + "  -  " + MainWindow.When(m.When) + (acc != null ? "  -  " + acc.Display : "") + (r.Mail.PartsFromBody ? "" : "  -  not downloaded yet")
                                      : "Attachments not loaded yet - open the email to load them  -  " + (m.Sender ?? "") + "  -  " + MainWindow.When(m.When);
            info.Children.Add(new TextBlock { Text = line, FontSize = 11.5, Foreground = Ui.R("Muted"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
            dp.Children.Add(info);
            var row = new Border { Child = dp, CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, Margin = new Thickness(0, 1, 0, 1) };
            acts.Opacity = 0.0;   // actions show under the mouse (and stay reachable with the keyboard)
            row.MouseEnter += (s, e) => { row.Background = Ui.R("RowHover"); acts.Opacity = 1; };
            row.MouseLeave += (s, e) => { row.Background = Brushes.Transparent; acts.Opacity = 0; };
            row.IsKeyboardFocusWithinChanged += (s, e) => acts.Opacity = row.IsKeyboardFocusWithin || row.IsMouseOver ? 1 : 0;
            if (Snap.On && HoverKey == m.Key + "|" + r.Index) { row.Background = Ui.R("RowHover"); acts.Opacity = 1; }
            row.MouseLeftButtonUp += (s, e) => { if (e.OriginalSource is FrameworkElement && FindButton((DependencyObject)e.OriginalSource) == null) ShowEmail(w, m); };
            row.Cursor = Cursors.Hand;
            return row;
        }
        static Button FindButton(DependencyObject d) { while (d != null && !(d is Button)) d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d); return d as Button; }
        static AttachPart Get(MainWindow w, MailItem m, AttMeta p, int index)
        {
            if (!m.BodyCached) w.Say("Downloading the email...");
            string err; var v = AttachmentActions.Load(w.c.E, m, out err);
            if (v == null) { w.Say(err); return null; }
            var a = AttachmentActions.Find(v, p, index); if (a == null) { w.Say("That attachment isn't in the email any more."); return null; }
            return a;
        }
        public static void OpenPart(MainWindow w, MailItem m, AttMeta p, int index) { var a = Get(w, m, p, index); if (a != null) AttachmentActions.Open(w, a); }
        public static void SavePart(MainWindow w, MailItem m, AttMeta p, int index) { var a = Get(w, m, p, index); if (a != null) AttachmentActions.SaveAs(w, a); }
        // the message in its folder, open in the reader
        public static void ShowEmail(MainWindow w, MailItem m)
        {
            w.Query = ""; w.Show("folder:" + m.Account + "|" + m.Folder);
            var cv = w.Conversations().FirstOrDefault(x => x.Items.Any(i => i.Key == m.Key));
            if (cv != null) w.Open(cv.Items.First(i => i.Key == m.Key), cv);
        }
    }
}
