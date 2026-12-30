// Hallow Email 1.6 - better writing:
//  - spell check (WPF's own, in the language Windows uses), with suggestions, Ignore and "Add to dictionary" (your words are kept
//    in custom.lex in the app's data folder) in the right-click menu; Settings > Writing turns it off
//  - pictures in the text: paste or drag one in, right-click it for Small / Medium / Large / Original; sent inline (cid:)
//  - simple tables (Insert table)
//  - @mentions: type @ and a name, pick the person - they're added to To and shown as a bold link
//  - contact groups in To / Cc / Bcc show as chips under the fields
//  - Reply from the new-mail note: Email's own note (Settings > Notifications) has Reply, which opens a small quick-reply window
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MimeKit;

namespace HallowEmail
{
    public static class Spelling
    {
        public static string LexPath { get { return Path.Combine(MailSettings.Dir, "custom.lex"); } }
        static Uri LexUri(bool make)
        {
            try
            {
                var p = LexPath;
                if (!File.Exists(p)) { if (!make || MailSettings.Frozen) return null; Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllText(p, "", new UTF8Encoding(false)); }
                return new Uri(p);
            }
            catch { return null; }
        }
        public static List<string> Words() { try { return File.Exists(LexPath) ? File.ReadAllLines(LexPath).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#")).ToList() : new List<string>(); } catch { return new List<string>(); } }
        public static bool Add(string word)
        {
            word = (word ?? "").Trim(); if (word.Length == 0 || word.Length > 60 || word.Contains(" ") || MailSettings.Frozen) return false;
            if (Words().Contains(word)) return true;
            try { Directory.CreateDirectory(MailSettings.Dir); File.AppendAllText(LexPath, word + "\r\n", new UTF8Encoding(false)); return true; } catch { return false; }
        }
        public static void Setup(TextBoxBase box, bool on)
        {
            box.Language = XmlLanguage.GetLanguage(CultureInfo.CurrentUICulture.IetfLanguageTag);
            SpellCheck.SetIsEnabled(box, on);
            if (!on) return;
            var u = LexUri(true); var dicts = SpellCheck.GetCustomDictionaries(box);
            if (u != null && !dicts.Contains(u)) try { dicts.Add(u); } catch { }
        }
        // the dictionary file changed: WPF reads it again when it's removed and added back
        public static void Reload(TextBoxBase box) { var u = LexUri(false); if (u == null) return; var d = SpellCheck.GetCustomDictionaries(box); try { d.Remove(u); d.Add(u); } catch { } }
        // the right-click menu: suggestions, Ignore, Add to dictionary, then the usual edit commands
        public static ContextMenu Menu(TextBoxBase box, SpellingError err, string word)
        {
            var m = new ContextMenu();
            if (err != null)
            {
                var sug = err.Suggestions.Take(5).ToList();
                if (sug.Count == 0) m.Items.Add(new MenuItem { Header = "No suggestions", IsEnabled = false });
                foreach (var s in sug) { var ss = s; var mi = new MenuItem { Header = s, FontWeight = FontWeights.SemiBold }; mi.Click += (o, e) => err.Correct(ss); m.Items.Add(mi); }
                m.Items.Add(new Separator());
                var ig = new MenuItem { Header = "Ignore \"" + word + "\"" }; ig.Click += (o, e) => err.IgnoreAll(); m.Items.Add(ig);
                var add = new MenuItem { Header = "Add \"" + word + "\" to the dictionary" }; add.Click += (o, e) => { if (Add(word)) Reload(box); }; m.Items.Add(add);
                m.Items.Add(new Separator());
            }
            m.Items.Add(new MenuItem { Header = "Cut", Command = ApplicationCommands.Cut, CommandTarget = box });
            m.Items.Add(new MenuItem { Header = "Copy", Command = ApplicationCommands.Copy, CommandTarget = box });
            m.Items.Add(new MenuItem { Header = "Paste", Command = ApplicationCommands.Paste, CommandTarget = box });
            return m;
        }
    }

    public partial class ComposeWindow
    {
        public RichTextBox Editor { get { return rich; } }   // tests / snap
        public TextBox PlainEditor { get { return plain; } }
        public ComposeState State { get { Collect(); return st; } }

        // ---------------- spell check and the editor's extras
        void SetupPlain(TextBox box)
        {
            Spelling.Setup(box, c.S.SpellCheck);
            box.ContextMenuOpening += (o, e) => { var i = box.GetCharacterIndexFromPoint(Mouse.GetPosition(box), true); var err = i < 0 ? null : box.GetSpellingError(i); var word = err == null ? null : box.Text.Substring(box.GetSpellingErrorStart(i), box.GetSpellingErrorLength(i)); box.ContextMenu = Spelling.Menu(box, err, word); };
        }
        void SetupRich(RichTextBox box)
        {
            Spelling.Setup(box, c.S.SpellCheck);
            box.ContextMenuOpening += (o, e) =>
            {
                var pos = box.GetPositionFromPoint(Mouse.GetPosition(box), true) ?? box.CaretPosition;
                var img = Mouse.DirectlyOver as Image; if (img != null && img.Tag is string) { box.ContextMenu = ImageMenu(img); return; }
                var err = box.GetSpellingError(pos); var r = err == null ? null : box.GetSpellingErrorRange(pos);
                box.ContextMenu = Spelling.Menu(box, err, r == null ? null : r.Text);
            };
            // pictures: pasted or dropped in
            DataObject.AddPastingHandler(box, (o, e) =>
            {
                if (e.DataObject.GetDataPresent(DataFormats.Bitmap) && !e.DataObject.GetDataPresent(DataFormats.Rtf)) { var bmp = e.DataObject.GetData(DataFormats.Bitmap) as BitmapSource; if (bmp != null) { e.CancelCommand(); InsertImage(Png(bmp), "image.png"); } }
                else if (e.DataObject.GetDataPresent(DataFormats.FileDrop)) { var files = e.DataObject.GetData(DataFormats.FileDrop) as string[]; if (files != null && files.Any(IsImage)) { e.CancelCommand(); foreach (var f in files.Where(IsImage)) AddImageFile(f); } }
            });
            box.AllowDrop = true;
            box.PreviewDragOver += (o, e) => { var f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f != null && f.Any(IsImage)) { e.Effects = DragDropEffects.Copy; e.Handled = true; } };
            box.PreviewDrop += (o, e) =>
            {
                var f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f == null || !f.Any(IsImage)) return;
                var at = box.GetPositionFromPoint(e.GetPosition(box), true); if (at != null) box.CaretPosition = at;
                foreach (var x in f.Where(IsImage)) AddImageFile(x); e.Handled = true;
            };
            box.TextChanged += (o, e) => MentionCheck();
            box.PreviewKeyDown += MentionKey;
            box.LostKeyboardFocus += (o, e) => Dispatcher.BeginInvoke(new Action(() => { if (!box.IsKeyboardFocusWithin) HideMention(); }), DispatcherPriority.Input);
        }
        static bool IsImage(string f) { var x = (Path.GetExtension(f) ?? "").ToLowerInvariant(); return x == ".png" || x == ".jpg" || x == ".jpeg" || x == ".gif" || x == ".bmp"; }
        void AddImageFile(string f)
        {
            var fi = new FileInfo(f); if (fi.Length > 10 * 1024 * 1024) { Say(fi.Name + " is over 10 MB - attach it instead."); return; }
            InsertImage(File.ReadAllBytes(f), fi.Name);
        }
        static byte[] Png(BitmapSource b) { var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(b)); using (var ms = new MemoryStream()) { enc.Save(ms); return ms.ToArray(); } }
        // a picture at the caret, sent inline (cid:); public for the tests and snapshots
        public void InsertImage(byte[] data, string name)
        {
            if (rich == null) return;
            var cid = "img" + Guid.NewGuid().ToString("N").Substring(0, 10) + "@hallow-email";
            var ui = ImageInline(data, cid, 0); if (ui == null) { Say("That picture couldn't be read."); return; }
            st.Images.Add(new[] { cid, string.IsNullOrEmpty(name) ? "image.png" : name, Convert.ToBase64String(data) });
            var p = rich.CaretPosition.Paragraph;
            if (p == null) { p = new Paragraph(); rich.Document.Blocks.Add(p); p.Inlines.Add(ui); }
            else { var at = rich.CaretPosition.GetInsertionPosition(LogicalDirection.Forward); var run = at.Parent as Run; if (run != null && run.Parent == p) { var after = new TextRange(at, run.ContentEnd).Text; new TextRange(at, run.ContentEnd).Text = ""; p.Inlines.InsertAfter(run, ui); if (after.Length > 0) p.Inlines.InsertAfter(ui, new Run(after)); } else p.Inlines.Add(ui); }
            dirty = true; Say("Picture added - right-click it to change its size.");
        }
        public static InlineUIContainer ImageInline(byte[] data, string cid, int width)
        {
            try
            {
                var bi = new BitmapImage(); bi.BeginInit(); bi.StreamSource = new MemoryStream(data); bi.CacheOption = BitmapCacheOption.OnLoad; bi.EndInit(); bi.Freeze();
                var img = new Image { Source = bi, Tag = cid, Stretch = Stretch.Uniform, Cursor = Cursors.Arrow };
                img.Width = width > 0 ? width : Math.Min(480, bi.PixelWidth);
                return new InlineUIContainer(img) { BaselineAlignment = BaselineAlignment.Bottom };
            }
            catch { return null; }
        }
        ContextMenu ImageMenu(Image img)
        {
            var m = new ContextMenu(); var px = ((BitmapSource)img.Source).PixelWidth;
            foreach (var o in new[] { Tuple.Create("Small", 160), Tuple.Create("Medium", 320), Tuple.Create("Large", 480), Tuple.Create("Original size (" + px + " px)", px) })
            { var oo = o; var mi = new MenuItem { Header = o.Item1, IsCheckable = true, IsChecked = Math.Abs(img.Width - o.Item2) < 1 }; mi.Click += (s, e) => { img.Width = oo.Item2; dirty = true; }; m.Items.Add(mi); }
            m.Items.Add(new Separator());
            var rm = new MenuItem { Header = "Remove picture" }; rm.Click += (s, e) => { var ui = img.Parent as InlineUIContainer; if (ui != null && ui.Parent is Paragraph) ((Paragraph)ui.Parent).Inlines.Remove(ui); dirty = true; }; m.Items.Add(rm);
            return m;
        }
        byte[] ImageData(string cid) { var im = st.Images.FirstOrDefault(x => x[0] == cid); return im == null ? null : Convert.FromBase64String(im[2]); }
        void KeepImages() { var h = st.Html ?? ""; st.Images.RemoveAll(x => !h.Contains("cid:" + x[0])); }
        static void ImgHtml(InlineUIContainer ui, StringBuilder sb)
        {
            var img = ui.Child as Image; if (img == null || !(img.Tag is string)) return;
            sb.Append("<img src=\"cid:").Append(System.Net.WebUtility.HtmlEncode((string)img.Tag)).Append("\" width=\"").Append((int)Math.Round(img.Width)).Append("\" alt=\"\">");
        }
        static string Attr(MimeKit.Text.HtmlTagToken t, string name) { var a = t.Attributes.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)); return a == null ? null : a.Value; }

        // ---------------- tables
        static Table NewTable() { var t = new Table { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 8), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(0.5) }; t.RowGroups.Add(new TableRowGroup()); return t; }
        static TableCell NewCell() { return new TableCell { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(0.5), Padding = new Thickness(6, 3, 6, 3) }; }
        public void InsertTable(int rows, int cols)
        {
            if (rich == null) return;
            rows = Math.Max(1, Math.Min(20, rows)); cols = Math.Max(1, Math.Min(8, cols));
            var t = NewTable(); for (int i = 0; i < cols; i++) t.Columns.Add(new TableColumn());
            for (int r = 0; r < rows; r++) { var tr = new TableRow(); for (int i = 0; i < cols; i++) { var cl = NewCell(); cl.Blocks.Add(new Paragraph { Margin = new Thickness(0) }); tr.Cells.Add(cl); } t.RowGroups[0].Rows.Add(tr); }
            var p = rich.CaretPosition.Paragraph; var after = new Paragraph();
            if (p != null && p.Parent == rich.Document) { rich.Document.Blocks.InsertAfter(p, t); rich.Document.Blocks.InsertAfter(t, after); }
            else { rich.Document.Blocks.Add(t); rich.Document.Blocks.Add(after); }
            rich.CaretPosition = ((Paragraph)t.RowGroups[0].Rows[0].Cells[0].Blocks.FirstBlock).ContentStart; dirty = true; rich.Focus();
        }
        static void TableHtml(Table t, StringBuilder sb)
        {
            sb.Append("<table style=\"border-collapse:collapse;margin:0 0 8px 0\" cellpadding=\"6\">");
            foreach (var g in t.RowGroups) foreach (var r in g.Rows)
            {
                sb.Append("<tr>");
                foreach (var cl in r.Cells)
                {
                    sb.Append("<td style=\"border:1px solid #999;padding:4px 8px;vertical-align:top\">");
                    bool first = true; foreach (var b in cl.Blocks) { var p = b as Paragraph; if (p != null) { if (!first) sb.Append("<br>"); foreach (var i in p.Inlines) Inline(i, sb); first = false; } }
                    sb.Append("</td>");
                }
                sb.Append("</tr>");
            }
            sb.Append("</table>");
        }

        // ---------------- the toolbar's extras: table, picture, read receipt
        void WritingTools(WrapPanel tl)
        {
            if (st.Rich)
            {
                var tb = Ui.Ghost("Table", null, "Insert a table"); tb.Click += (o, e) =>
                {
                    var m = new ContextMenu { PlacementTarget = tb };
                    foreach (var sz in new[] { new[] { 2, 2 }, new[] { 3, 3 }, new[] { 4, 3 }, new[] { 5, 4 } }) { var s = sz; var mi = new MenuItem { Header = s[0] + " rows x " + s[1] + " columns" }; mi.Click += (x, y) => InsertTable(s[0], s[1]); m.Items.Add(mi); }
                    m.IsOpen = true;
                };
                tl.Children.Add(tb);
                tl.Children.Add(Ui.Ghost("Picture...", () =>
                {
                    var d = new Microsoft.Win32.OpenFileDialog { Filter = "Pictures|*.png;*.jpg;*.jpeg;*.gif;*.bmp", Title = "Insert a picture" };
                    if (d.ShowDialog(this) == true) AddImageFile(d.FileName);
                }, "Put a picture in the text (or paste / drag one in)"));
            }
            var rr = new SwitchToggle { Style = Ui.S("Pill"), Content = "Read receipt", IsChecked = st.ReadReceipt, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Ask for a read receipt (they can say no)", VerticalAlignment = VerticalAlignment.Center };
            rr.Click += (o, e) => { st.ReadReceipt = rr.IsChecked == true; dirty = true; };
            tl.Children.Add(rr);
            SmimePills(tl);   // 1.7
            PgpPills(tl);   // 2.2
        }

        // ---------------- contact groups as chips under the address fields
        FrameworkElement GroupChips()
        {
            if (ComposeState.Book == null) return null;
            var all = ContactGroups.In(c.P, st.To).Concat(ContactGroups.In(c.P, st.Cc)).Concat(ContactGroups.In(c.P, st.Bcc)).Distinct().ToList();
            var wp = new WrapPanel { Margin = new Thickness(64, -4, 0, 6) }; groupChips = wp;
            foreach (var g in all) wp.Children.Add(Chip(g));
            foreach (var f in new[] { to, cc, bcc }) f.TextChanged += (o, e) => RefreshChips();
            return wp;
        }
        WrapPanel groupChips;
        void RefreshChips()
        {
            if (groupChips == null) return; groupChips.Children.Clear();
            foreach (var g in ContactGroups.In(c.P, to.Text).Concat(ContactGroups.In(c.P, cc.Text)).Concat(ContactGroups.In(c.P, bcc.Text)).Distinct()) groupChips.Children.Add(Chip(g));
        }
        Border Chip(ContactGroup g)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(Icons.WithText("users", g.Name + "  -  " + g.Members.Count + (g.Members.Count == 1 ? " person" : " people"), 11.5, Ui.R("Text")));
            return new Border { Child = sp, Background = Ui.R("LilacBg"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0), CornerRadius = new CornerRadius(16), ToolTip = string.Join(", ", g.Members) + "\nSent to each of them (their addresses replace the group when the email goes)." };
        }

        // ---------------- @mentions
        Border mentionPop; StackPanel mentionRows; List<ContactPick> mentionPicks = new List<ContactPick>(); int mentionSel; string mentionWord;
        public bool MentionOpen { get { return mentionPop != null && mentionPop.Visibility == Visibility.Visible; } }
        public List<ContactPick> MentionPicks { get { return mentionPicks; } }
        void MentionCheck()
        {
            if (rich == null) return;
            var before = rich.CaretPosition.GetTextInRun(LogicalDirection.Backward) ?? "";
            var m = Regex.Match(before, @"(?:^|\s)@([\p{L}][\p{L}.'-]{0,29})$");
            if (!m.Success) { HideMention(); return; }
            mentionWord = m.Groups[1].Value; mentionPicks = Contacts.Suggest(c.P, mentionWord, 5); mentionSel = 0;
            if (mentionPicks.Count == 0) { HideMention(); return; }
            DrawMention();
        }
        void DrawMention()
        {
            if (mentionPop == null)
            {
                mentionRows = new StackPanel();
                mentionPop = new Border { Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(4), Child = mentionRows, Width = 280,
                    Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = Program.Light ? 0.18 : 0.45, Color = Colors.Black } };
                System.Windows.Automation.AutomationProperties.SetName(mentionPop, "People to mention");
                layer.Children.Add(mentionPop);
            }
            mentionRows.Children.Clear();
            for (int i = 0; i < mentionPicks.Count; i++)
            {
                var p = mentionPicks[i]; var ii = i; var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = "@" + p.Contact.Shown, FontWeight = FontWeights.SemiBold, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
                sp.Children.Add(new TextBlock { Text = p.Email, FontSize = 11.5, Foreground = Ui.R("Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
                var row = new Border { Child = sp, Padding = new Thickness(8, 4, 8, 4), CornerRadius = new CornerRadius(10), Background = i == mentionSel ? Ui.R("RowSel") : Brushes.Transparent, Cursor = Cursors.Hand };
                row.PreviewMouseLeftButtonDown += (o, e) => { e.Handled = true; Mention(ii); };
                mentionRows.Children.Add(row);
            }
            mentionPop.Visibility = Visibility.Visible;
            try { rich.UpdateLayout(); var r = rich.CaretPosition.GetCharacterRect(LogicalDirection.Backward); var pt = r.IsEmpty || double.IsInfinity(r.Left) || double.IsInfinity(r.Bottom) ? rich.TranslatePoint(new Point(16, 36), layer) : rich.TranslatePoint(new Point(r.Left, r.Bottom + 4), layer); if (double.IsNaN(pt.X) || double.IsInfinity(pt.X) || double.IsNaN(pt.Y) || double.IsInfinity(pt.Y)) pt = new Point(40, 120); Canvas.SetLeft(mentionPop, pt.X); Canvas.SetTop(mentionPop, pt.Y); } catch (InvalidOperationException) { }   // not laid out yet: somewhere sensible
        }
        void HideMention() { if (mentionPop != null) mentionPop.Visibility = Visibility.Collapsed; }
        void MentionKey(object o, KeyEventArgs e)
        {
            if (!MentionOpen) return;
            if (e.Key == Key.Down) { mentionSel = (mentionSel + 1) % mentionPicks.Count; DrawMention(); e.Handled = true; }
            else if (e.Key == Key.Up) { mentionSel = (mentionSel - 1 + mentionPicks.Count) % mentionPicks.Count; DrawMention(); e.Handled = true; }
            else if (e.Key == Key.Enter || e.Key == Key.Tab) { Mention(mentionSel); e.Handled = true; }
            else if (e.Key == Key.Escape) { HideMention(); e.Handled = true; }
        }
        // the pick: "@word" becomes a bold link to them, and they're added to To (when they aren't in To / Cc / Bcc yet)
        public void Mention(int i)
        {
            if (rich == null || i < 0 || i >= mentionPicks.Count) return; var p = mentionPicks[i]; HideMention();
            var caret = rich.CaretPosition; var start = caret.GetPositionAtOffset(-(mentionWord.Length + 1), LogicalDirection.Backward);
            if (start != null) new TextRange(start, caret).Text = "";
            var name = string.IsNullOrWhiteSpace(p.Contact.Name) ? p.Email : p.Contact.Name;
            var h = new Hyperlink(new Run("@" + name), rich.CaretPosition.GetInsertionPosition(LogicalDirection.Forward)) { NavigateUri = new Uri("mailto:" + p.Email), FontWeight = FontWeights.Bold };
            var next = h.ElementEnd.GetInsertionPosition(LogicalDirection.Forward); next.InsertTextInRun(" "); rich.CaretPosition = h.ElementEnd.GetPositionAtOffset(1) ?? h.ElementEnd;
            var inFields = Contacts.InField(to.Text + "," + cc.Text + "," + bcc.Text);
            if (!inFields.Contains(p.Email)) { var t = to.Text.Trim().TrimEnd(',', ';').Trim(); to.Text = (t.Length > 0 ? t + ", " : "") + p.Text; Say(name + " was added to To."); }
            dirty = true;
        }
        // tests: type "@sam" and pick the first suggestion
        public void TypeMention(string word) { if (rich == null) return; rich.CaretPosition = rich.Document.ContentEnd.GetInsertionPosition(LogicalDirection.Backward); rich.CaretPosition.InsertTextInRun(" @" + word); rich.CaretPosition = rich.CaretPosition.DocumentEnd.GetInsertionPosition(LogicalDirection.Backward); MentionCheck(); }
    }

    // ---------------- the new-mail note with Reply, and the quick reply window
    public static class MailToast
    {
        static readonly List<Window> open = new List<Window>();
        public static bool Want(Controller c, List<MailItem> l) { return c.S.ReplyNotes && l.Count(m => !m.Screened && m.SpamWhy == null) == 1 && !MailSettings.Headless && MailSettings.TestDir == null && !c.SnapMode; }
        public static FrameworkElement Body(MailItem m, Action reply, Action openIt, Action dismiss)
        {
            var sp = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var x = Ui.IconBtn("Dismiss", dismiss); x.Padding = new Thickness(6); x.Margin = new Thickness(0, -6, -8, 0); DockPanel.SetDock(x, Dock.Right); head.Children.Add(x);
            var ic = Icons.Make("envelope", 13, Ui.R("AccentBrush")); ic.Margin = new Thickness(0, 0, 8, 0); ic.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(ic);
            var cap = Ui.Caps("New mail"); cap.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(cap); sp.Children.Add(head);
            var who = Ui.T(m.Sender ?? m.FromAddr ?? "Someone", 14, true); who.TextTrimming = TextTrimming.CharacterEllipsis; sp.Children.Add(who);
            var subj = Ui.T(string.IsNullOrEmpty(m.Subject) ? "(no subject)" : m.Subject, 12.5, false, Ui.R("Text")); subj.TextTrimming = TextTrimming.CharacterEllipsis; subj.TextWrapping = TextWrapping.NoWrap; sp.Children.Add(subj);
            var prev = Ui.Muted(m.Preview ?? "", 12, 10); prev.MaxHeight = 34; prev.TextTrimming = TextTrimming.CharacterEllipsis; sp.Children.Add(prev);
            var row = new WrapPanel(); row.Children.Add(Ui.Btn("Reply", reply, true)); row.Children.Add(Ui.Ghost("Open", openIt)); row.Children.Add(Ui.Ghost("Dismiss", dismiss)); sp.Children.Add(row);
            return new Border { Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 12, 14, 12), Child = sp,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.35 } };
        }
        public static void Show(Controller c, MailItem m)
        {
            Window w = null; Action close = () => { if (w != null) w.Close(); };
            Action reply = () => { close(); QuickReply.Open(c, m); };
            Action openIt = () => { close(); c.ShowMain("inbox"); if (c.Main != null) { var cv = c.Main.Conversations().FirstOrDefault(v => v.Items.Any(i => i.Key == m.Key)); if (cv != null) c.Main.Open(m, cv); } };
            w = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true, ShowActivated = false, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, Width = 360, SizeToContent = SizeToContent.Height, Title = "Hallow Email" };
            Ui.Restyle(w); w.Background = Brushes.Transparent; w.FontSize = 12.5;
            w.Content = new Border { Padding = new Thickness(10), Child = Body(m, reply, openIt, close) };
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) }; t.Tick += (s, e) => { t.Stop(); if (w.IsVisible && !w.IsMouseOver) close(); else if (w.IsVisible) t.Start(); };
            w.Loaded += (s, e) => { Place(); t.Start(); }; w.Closed += (s, e) => { open.Remove(w); Place(); };
            open.Add(w); w.Show();
        }
        static void Place() { var wa = SystemParameters.WorkArea; double y = wa.Bottom - 8; foreach (var w in open.ToList()) { y -= w.ActualHeight; w.Left = wa.Right - w.Width - 8; w.Top = y; } }
    }
    public static class QuickReply
    {
        public static void Open(Controller c, MailItem m) { var w = Make(c, m); w.Show(); w.Activate(); }
        public static Window Make(Controller c, MailItem m)
        {
            var w = new Window(); Ui.Dress(w, "Reply - Hallow Email", 520); w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; w.Content = sp;
            sp.Children.Add(Ui.T("Reply to " + (m.Sender ?? m.FromAddr), 15, true, null, 2));
            var sub = Ui.Muted("Re: " + (m.Subject ?? ""), 12, 8); sub.TextTrimming = TextTrimming.CharacterEllipsis; sub.TextWrapping = TextWrapping.NoWrap; sp.Children.Add(sub);
            var q = new Border { Background = Ui.R("PanelHi"), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 10), Child = Ui.T((m.Preview ?? "").Length > 220 ? m.Preview.Substring(0, 220) + "..." : m.Preview ?? "", 12, false, Ui.R("TextSoft")) };
            sp.Children.Add(q);
            var box = Ui.Field(""); box.AcceptsReturn = true; box.TextWrapping = TextWrapping.Wrap; box.MinHeight = 110; box.MaxHeight = 260; TemplatesPage.Multi(box); box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; System.Windows.Automation.AutomationProperties.SetName(box, "Your reply");
            Spelling.Setup(box, c.S.SpellCheck); sp.Children.Add(box);
            var msg = Ui.Muted("", 12); msg.Margin = new Thickness(0, 6, 0, 0); sp.Children.Add(msg);
            var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
            var right = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(right, Dock.Right);
            right.Children.Add(Ui.Ghost("Open in full editor", () => { var s = ComposeWindow.ReplyState(c, m, false, box.Text); if (s != null) new ComposeWindow(c, s).Show(); w.Close(); }));
            var send = Ui.Btn("Send", () =>
            {
                if (box.Text.Trim().Length == 0) { msg.Text = "Write your reply first."; return; }
                var err = Send(c, m, box.Text); if (err != null) { msg.Text = err; msg.Foreground = Ui.R("Red"); return; } w.Close();
            }, true); send.Margin = new Thickness(8, 0, 0, 0); right.Children.Add(send);
            row.Children.Add(right); row.Children.Add(new Border());
            sp.Children.Add(row);
            w.Loaded += (s, e) => box.Focus();
            return w;
        }
        public static string Send(Controller c, MailItem m, string text)
        {
            var a = c.P.Find(m.Account); if (a == null) return "That account isn't here any more.";
            var s = ComposeWindow.ReplyState(c, m, false, text); if (s == null) return "Couldn't make the reply.";
            MimeMessage msg; try { msg = s.Build(a); } catch (Exception e) { return e.Message; }
            bool undo = c.S.UndoSeconds > 0; var q = c.E.Queue(a, msg, DateTime.Now.AddSeconds(c.S.UndoSeconds), undo);
            Contacts.LearnSent(c.P, s.To, s.Cc, DateTime.Now.ToString("s"));
            if (c.Main != null) { if (undo) c.Main.ShowUndo(q, c.S.UndoSeconds); c.Main.Say(undo ? "Sending in " + c.S.UndoSeconds + " s - Undo is at the top." : "Sending..."); }
            c.Log("quick reply"); return null;
        }
    }
}
