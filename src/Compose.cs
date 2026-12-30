// Hallow Email - writing mail: rich text or plain, attachments, a signature per account, "Send as" addresses, drafts saved to the
// server's Drafts folder, Send later (queued on this PC - the app must be running at that time) and Undo send (held for a few seconds).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using MimeKit;

namespace HallowEmail
{
    public class ComposeState
    {
        public string Account, From, To, Cc, Bcc, Subject, Html, Text, InReplyTo; public List<string> References = new List<string>();
        public bool Rich = true; public uint DraftUid; public List<string[]> Files = new List<string[]>();   // name, base64 (in memory only)
        public int RemindDays; public DateTime? RemindAt; public bool RemindShown;   // 1.5: "Remind me if no reply" (FollowUps150.cs)
        // 1.6: ask for a read receipt; pictures in the text (cid, name, base64); one Message-ID for every draft save (Writing160.cs)
        public bool ReadReceipt; public List<string[]> Images = new List<string[]>(); public string MessageId;
        public bool Sign, Encrypt, SmimeSet;   // 1.7: S/MIME for this message (starts from the account's defaults; Smime170.cs)
        public bool PgpSign, PgpEncrypt, PgpAttach;   // 2.2: PGP for this message (PgpUi220.cs, Pgp220.cs)
        public static Profile Book;   // contact groups in To / Cc / Bcc become their members (ContactSync160.cs); set by the app
        public static ComposeState New(Controller c, string to)
        {
            var a = c.P.Accounts.FirstOrDefault(); var s = new ComposeState { Account = a == null ? null : a.Id, From = a == null ? null : a.Email, To = to ?? "", Subject = "" };
            if (!string.IsNullOrEmpty(to) && to.Contains("?")) { var q = to.Split(new[] { '?' }, 2); s.To = q[0]; foreach (var kv in q[1].Split('&').Select(x => x.Split(new[] { '=' }, 2)).Where(x => x.Length == 2)) { if (kv[0].Equals("subject", StringComparison.OrdinalIgnoreCase)) s.Subject = Uri.UnescapeDataString(kv[1]); if (kv[0].Equals("body", StringComparison.OrdinalIgnoreCase)) s.Text = Uri.UnescapeDataString(kv[1]); if (kv[0].Equals("cc", StringComparison.OrdinalIgnoreCase)) s.Cc = Uri.UnescapeDataString(kv[1]); } }
            return s;
        }
        // the MIME message (HTML + text alternative when rich)
        public MimeMessage Build(Account a)
        {
            var m = new MimeMessage();
            var from = string.IsNullOrEmpty(From) ? a.Email : From;
            m.From.Add(new MailboxAddress((Book == null ? null : SharedBoxes.NameFor(Book, a.Id, from)) ?? a.Name ?? "", from));   // 1.8: a shared mailbox's own name
            Add(m.To, Groups(To)); Add(m.Cc, Groups(Cc)); Add(m.Bcc, Groups(Bcc));
            if (ReadReceipt) m.Headers.Add("Disposition-Notification-To", new MailboxAddress(a.Name ?? "", from).ToString());   // 1.6
            m.Subject = Subject ?? "";
            if (!string.IsNullOrEmpty(InReplyTo)) m.InReplyTo = InReplyTo;
            foreach (var r in References) m.References.Add(r);
            var b = new BodyBuilder();
            if (Rich && !string.IsNullOrEmpty(Html)) { b.HtmlBody = "<!DOCTYPE html><html><body style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px\">" + Html + "</body></html>"; b.TextBody = Text ?? Privacy.ToText(Html); }
            else b.TextBody = Text ?? "";
            foreach (var f in Files) b.Attachments.Add(f[0], Convert.FromBase64String(f[1]));
            if (Rich && !string.IsNullOrEmpty(Html)) foreach (var im in Images) if (Html.Contains("cid:" + im[0])) { var r = b.LinkedResources.Add(im[1], Convert.FromBase64String(im[2])); r.ContentId = im[0]; }   // 1.6: pictures in the text
            m.Body = b.ToMessageBody();
            m.Headers.Add("X-Mailer", "Hallow Email " + Program.Version);
            if (!string.IsNullOrEmpty(MessageId)) m.MessageId = MessageId;
            if (string.IsNullOrEmpty(m.MessageId)) m.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId();   // 1.5: follow-ups wait for replies to it
            MessageId = m.MessageId;
            return m;
        }
        string Groups(string field) { if (Book == null) return field; string err; var r = ContactGroups.Expand(Book, field, out err); if (err != null) throw new FormatException(err); return r; }
        static void Add(InternetAddressList l, string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return;
            InternetAddressList p; if (InternetAddressList.TryParse(s.Replace(';', ','), out p)) l.AddRange(p.Mailboxes);
            else throw new FormatException("\"" + s + "\" isn't a list of email addresses.");
        }
        public static ComposeState FromMime(string account, MimeMessage m)
        {
            var s = new ComposeState { Account = account, To = m.To.ToString(), Cc = m.Cc.ToString(), Bcc = m.Bcc.ToString(), Subject = m.Subject, InReplyTo = m.InReplyTo, Html = HtmlBody(m.HtmlBody), Text = m.TextBody, Rich = m.HtmlBody != null, MessageId = m.MessageId, ReadReceipt = m.Headers.Contains("Disposition-Notification-To") };
            foreach (var r in m.BodyParts.OfType<MimePart>().Where(x => !x.IsAttachment && !string.IsNullOrEmpty(x.ContentId) && x.ContentType.MediaType == "image")) using (var ms = new MemoryStream()) { r.Content.DecodeTo(ms); s.Images.Add(new[] { r.ContentId, r.FileName ?? "image.png", Convert.ToBase64String(ms.ToArray()) }); }   // 1.6
            var f = m.From.Mailboxes.FirstOrDefault(); if (f != null) s.From = f.Address;
            s.References.AddRange(m.References);
            foreach (var a in m.Attachments.OfType<MimePart>()) using (var ms = new MemoryStream()) { a.Content.DecodeTo(ms); s.Files.Add(new[] { a.FileName ?? "attachment", Convert.ToBase64String(ms.ToArray()) }); }
            return s;
        }
        static string HtmlBody(string h) { if (h == null) return null; var m = Regex.Match(h, "<body[^>]*>(.*)</body>", RegexOptions.Singleline | RegexOptions.IgnoreCase); return m.Success ? m.Groups[1].Value : h; }
    }

    public partial class ComposeWindow : Window
    {
        readonly Controller c; ComposeState st;
        ComboBox fromBox; TextBox to, cc, bcc, subject, plain; RichTextBox rich; WrapPanel files; TextBlock msg; ToggleButton richToggle;
        bool sentOrDiscarded, dirty; string sigAccount; Canvas layer;
        public readonly List<AutoComplete> Completers = new List<AutoComplete>();   // 1.3: To / Cc / Bcc suggestions
        public Controller C { get { return c; } }
        public ComposeWindow(Controller c, ComposeState s)
        {
            this.c = c; st = s; sigAccount = s.Account;
            Ui.Dress(this, string.IsNullOrEmpty(s.Subject) ? "New email - Hallow Email" : s.Subject + " - Hallow Email", 820);
            SizeToContent = SizeToContent.Manual; Height = 680; MinWidth = 600; MinHeight = 460;
            if (c.Main != null && c.Main.IsVisible) { Owner = null; WindowStartupLocation = WindowStartupLocation.CenterScreen; }
            Rebuild();
            StartAutosave();   // 1.6: drafts keep saving while you write (Windows160.cs)
            Closing += (o, e) =>
            {
                if (sentOrDiscarded || Snap.On || !dirty) return;
                var r = MessageBoxResult.None;
                var keep = Dialogs.Three(this, "Keep this email?", "Save it to Drafts on the server, or throw it away?", "Save draft", "Discard", out r);
                if (r == MessageBoxResult.Cancel) { e.Cancel = true; return; }
                if (keep) SaveDraft(false);
            };
        }
        public void Rebuild()
        {
            if (fromBox != null) Collect();
            Ui.Restyle(this);
            var root = new DockPanel { Margin = new Thickness(20, 16, 20, 16) };
            layer = new Canvas { ClipToBounds = false }; Completers.Clear();   // 1.3: the address suggestions float on this layer
            // buttons (1.2): Send is the one accent action; Save draft / Send later are quiet; Discard sits apart on the left
            var bar = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
            var discard = Ui.Ghost("Discard", () => { sentOrDiscarded = true; Close(); }); discard.Margin = new Thickness(-10, 0, 12, 0); DockPanel.SetDock(discard, Dock.Left); bar.Children.Add(discard);
            msg = new TextBlock { Foreground = Ui.R("Muted"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            var right = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(right, Dock.Right);
            right.Children.Add(Ui.Ghost("Save draft", () => SaveDraft(true)));
            right.Children.Add(Ui.Ghost("Send later...", SendLater));
            right.Children.Add(RepeatButton());   // 1.9: repeating email
            // 1.5: Remind me if no reply - the choices fold out above the buttons
            var remind = Ui.Ghost(FollowUpUi.ComposeLabel(st), null, "Remind me if nobody replies"); remind.Content = Icons.WithText(st.RemindDays > 0 || st.RemindAt != null ? "bell" : "hourglass-half", FollowUpUi.ComposeLabel(st), 13, Ui.R(st.RemindDays > 0 || st.RemindAt != null ? "AccentBrush" : "Text"));
            System.Windows.Automation.AutomationProperties.SetName(remind, "Remind me if no reply");
            remind.Click += (o, e) => { Collect(); st.RemindShown = !st.RemindShown; Rebuild(); };
            right.Children.Insert(0, remind);
            var send = Ui.Btn("Send", () => Send(null), true); send.Margin = new Thickness(8, 0, 0, 0); send.MinWidth = 96; send.Padding = new Thickness(16, 8, 16, 8); right.Children.Add(send);
            bar.Children.Add(right); bar.Children.Add(msg);
            DockPanel.SetDock(bar, Dock.Bottom); root.Children.Add(bar);
            if (st.RemindShown) { var rp = FollowUpUi.ComposePanel(st, this, () => { Collect(); Rebuild(); }); DockPanel.SetDock(rp, Dock.Bottom); root.Children.Add(rp); }
            // fields
            var grid = new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) }); grid.ColumnDefinitions.Add(new ColumnDefinition());
            int row = 0;
            Func<string, FrameworkElement, TextBlock> line = (label, el) =>
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var t = Ui.Muted(label, 12.5); t.VerticalAlignment = VerticalAlignment.Center; Grid.SetRow(t, row); grid.Children.Add(t);
                el.Margin = new Thickness(0, 0, 0, 8); Grid.SetRow(el, row); Grid.SetColumn(el, 1); grid.Children.Add(el); row++;
                return t;
            };
            fromBox = new ComboBox { Style = Ui.S("Combo") };
            foreach (var a in c.P.Accounts) { foreach (var addr in new[] { a.Email }.Concat(a.SendAs ?? new List<string>())) fromBox.Items.Add(new ComboBoxItem { Content = (a.Name ?? "") + " <" + addr + ">" + (c.P.Accounts.Count > 1 ? "   (" + a.Display + ")" : ""), Tag = a.Id + "|" + addr, Style = Ui.S("ComboItem") }); }
            foreach (var sb in SharedBoxes.Senders(c.P)) { var acc = c.P.Find(sb.Account); if (acc == null) continue; fromBox.Items.Add(new ComboBoxItem { Content = (string.IsNullOrEmpty(sb.Name) ? sb.Address : sb.Name) + " <" + sb.Address + ">   (" + (sb.Send == "behalf" ? "on behalf, through " : "shared, through ") + acc.Display + ")", Tag = acc.Id + "|" + sb.Address, Style = Ui.S("ComboItem") }); }   // 1.8
            { var mk = Masks.Find(c.P, st.From); if (mk != null && !fromBox.Items.Cast<ComboBoxItem>().Any(x => (string)x.Tag == st.Account + "|" + mk.Address)) fromBox.Items.Add(new ComboBoxItem { Content = mk.Address + "   (masked, for " + Masks.SiteOf(mk) + ")", Tag = st.Account + "|" + mk.Address, Style = Ui.S("ComboItem"), ToolTip = "Your masked address - the reply goes out from it, so the site never sees your real address" }); }   // 2.1
            foreach (ComboBoxItem it in fromBox.Items) if ((string)it.Tag == st.Account + "|" + (st.From ?? "")) fromBox.SelectedItem = it;
            if (fromBox.SelectedItem == null) foreach (ComboBoxItem it in fromBox.Items) if (((string)it.Tag).StartsWith(st.Account + "|")) { fromBox.SelectedItem = it; break; }
            if (fromBox.SelectedItem == null && fromBox.Items.Count > 0) fromBox.SelectedIndex = 0;
            line("From", fromBox); System.Windows.Automation.AutomationProperties.SetName(fromBox, "From");
            fromBox.SelectionChanged += (o, e) => Dispatcher.BeginInvoke(new Action(FromChanged));
            // To, with Cc / Bcc folded away until they're wanted (or already filled in)
            to = Ui.Field(st.To);
            var toRow = new DockPanel();
            var ccBtn = Ui.Ghost("Cc / Bcc", null, "Add Cc and Bcc"); ccBtn.Margin = new Thickness(6, 0, 0, 0); DockPanel.SetDock(ccBtn, Dock.Right); toRow.Children.Add(ccBtn); toRow.Children.Add(to);
            line("To", toRow);
            cc = Ui.Field(st.Cc); var ccLabel = line("Cc", cc);
            bcc = Ui.Field(st.Bcc); var bccLabel = line("Bcc", bcc);
            Action<bool> showCc = on => { foreach (var x in new FrameworkElement[] { cc, ccLabel, bcc, bccLabel }) x.Visibility = on ? Visibility.Visible : Visibility.Collapsed; ccBtn.Visibility = on ? Visibility.Collapsed : Visibility.Visible; };
            showCc(ccShown || !string.IsNullOrWhiteSpace(st.Cc) || !string.IsNullOrWhiteSpace(st.Bcc));
            ccBtn.Click += (o, e) => { ccShown = true; showCc(true); cc.Focus(); };
            foreach (var f in new[] { to, cc, bcc }) { System.Windows.Automation.AutomationProperties.SetName(f, f == to ? "To" : f == cc ? "Cc" : "Bcc"); Completers.Add(new AutoComplete(f, layer, (typed, skip) => Contacts.Suggest(c.P, typed, 6, skip))); }
            subject = Ui.Field(st.Subject); line("Subject", subject); System.Windows.Automation.AutomationProperties.SetName(subject, "Subject");
            DockPanel.SetDock(grid, Dock.Top); root.Children.Add(grid);
            var chips = GroupChips(); if (chips != null) { DockPanel.SetDock(chips, Dock.Top); root.Children.Add(chips); }   // 1.6: contact groups as chips
            // toolbar: quiet formatting buttons, Attach / Signature, and the Rich text switch on the right
            var tools = new DockPanel { Margin = new Thickness(-8, 2, 0, 8) };
            richToggle = new SwitchToggle { Style = Ui.S("Pill"), Content = "Rich text", VerticalAlignment = VerticalAlignment.Top, IsChecked = st.Rich, ToolTip = "Off = plain text only" };
            richToggle.Click += (o, e) => { Collect(); st.Rich = richToggle.IsChecked == true; if (!st.Rich) { st.Text = st.Text ?? Privacy.ToText(st.Html ?? ""); } else if (string.IsNullOrEmpty(st.Html)) st.Html = TextToHtml(st.Text); Rebuild(); };
            DockPanel.SetDock(richToggle, Dock.Right); tools.Children.Add(richToggle);
            var tl = new WrapPanel();
            if (st.Rich)
            {
                foreach (var f in new[] { new object[] { "B", EditingCommands.ToggleBold, FontWeights.Bold, "Bold (Ctrl+B)" }, new object[] { "I", EditingCommands.ToggleItalic, FontWeights.Normal, "Italic (Ctrl+I)" }, new object[] { "U", EditingCommands.ToggleUnderline, FontWeights.Normal, "Underline (Ctrl+U)" }, new object[] { "List", EditingCommands.ToggleBullets, FontWeights.Normal, "Bullet list" } })
                {
                    var cmd = (RoutedUICommand)f[1];
                    var b = new Button { Style = Ui.S("Ghost"), Content = f[0], FontWeight = (FontWeight)f[2], MinWidth = 30, Margin = new Thickness(0, 0, 2, 0), Padding = new Thickness(8, 5, 8, 5), ToolTip = f[3] };
                    if ((string)f[0] == "I") b.FontStyle = FontStyles.Italic;
                    if ((string)f[0] == "U") b.Content = new TextBlock { Text = "U", TextDecorations = TextDecorations.Underline };
                    b.Click += (o, e) => { cmd.Execute(null, rich); rich.Focus(); };
                    tl.Children.Add(b);
                }
                tl.Children.Add(new Border { Width = 1, Height = 18, Background = Ui.R("LineDim"), Margin = new Thickness(6, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            }
            tl.Children.Add(Ui.Ghost("Attach...", AddFile));
            var sgb = Ui.Ghost("Signature", null, "Pick a signature"); sgb.Click += (o, e) => SignatureMenu(sgb); tl.Children.Add(sgb);   // 1.9: several signatures
            var tpl = Ui.Ghost("Templates", null, "Insert a template, or save this email as one"); tpl.Click += (o, e) => TemplateMenu(tpl); tl.Children.Add(tpl);
            WritingTools(tl);   // 1.6: table, picture, read receipt (Writing160.cs)
            tools.Children.Add(tl);
            DockPanel.SetDock(tools, Dock.Top); root.Children.Add(tools);
            files = new WrapPanel(); DockPanel.SetDock(files, Dock.Bottom); root.Children.Add(files); ShowFiles();
            // the editor: a rounded field, no inner frame
            var frame = new Border { Background = Ui.R("FieldBg"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(6) };
            if (st.Rich)
            {
                rich = new RichTextBox { Background = Brushes.Transparent, Foreground = Ui.R("Text"), BorderThickness = new Thickness(0), Padding = new Thickness(8), FontSize = 14, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, AcceptsTab = true, CaretBrush = Ui.R("AccentBrush"), FontFamily = (FontFamily)Application.Current.FindResource("BodyFont") };
                rich.Document = HtmlToDoc(st.Html ?? (st.Text == null ? SigStartHtml() : null) ?? TextToHtml(st.Text ?? Sig(true)), ImageData);   // 1.9: a formatted signature with its pictures
                rich.Document.Foreground = Ui.R("Text"); rich.TextChanged += (o, e) => dirty = true;
                SetupRich(rich);   // 1.6: spell check, pictures, @mentions (Writing160.cs)
                frame.Child = rich; plain = null;
            }
            else
            {
                plain = new TextBox { Text = st.Text ?? Sig(false), AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap, Background = Brushes.Transparent, Foreground = Ui.R("Text"), BorderThickness = new Thickness(0), Padding = new Thickness(8), FontSize = 14, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, CaretBrush = Ui.R("AccentBrush") };
                plain.TextChanged += (o, e) => dirty = true;
                SetupPlain(plain);   // 1.6: spell check
                frame.Child = plain; rich = null;
            }
            root.Children.Add(frame);
            foreach (var t in new[] { to, cc, bcc, subject }) t.TextChanged += (o, e) => dirty = true;
            Content = new Grid { Children = { root, layer } };
        }
        bool ccShown;
        string Sig(bool forHtml)
        {
            var sig = Templates.SigText(c.P.Find(st.Account)); return sig == null ? "" : "\n\n" + sig;
        }
        void InsertSignature()
        {
            Collect(); var a = Acc(); if (a == null || string.IsNullOrEmpty(a.Signature)) { Say("This account has no signature yet - add one in Settings > Accounts."); return; }
            if (st.Rich) st.Html = (st.Html ?? "") + Templates.SigHtml(a); else st.Text = (st.Text ?? "").TrimEnd() + "\n\n" + Templates.SigText(a);
            Rebuild();
        }
        // 1.3: picking another account swaps the signature in the text
        void FromChanged()
        {
            if (fromBox == null) return;
            var t = fromBox.SelectedItem as ComboBoxItem; if (t == null) return;
            var id = ((string)t.Tag).Split('|')[0]; if (id == sigAccount) return;
            var from = c.P.Find(sigAccount); var toA = c.P.Find(id); sigAccount = id;
            if (Templates.SigText(from) == null && Templates.SigText(toA) == null) return;
            Collect();
            if (st.Rich)
            {
                var o = Templates.SigHtml(from); var n = Templates.SigHtml(toA); var h = st.Html ?? "";
                if (o != "" && h.Contains(o)) st.Html = h.Replace(o, n);
                else if (o == "" && n != "") { var q = h.IndexOf("<blockquote>"); var on = q < 0 ? -1 : h.LastIndexOf("<p", q); st.Html = on > 0 ? h.Substring(0, on) + n + h.Substring(on) : h + n; }
                else return;
            }
            else { var nt = Templates.SwapSig(st.Text, from, toA); if (nt == (st.Text ?? "").Replace("\r\n", "\n")) return; st.Text = nt; }
            Rebuild(); Say("Signature changed to " + (toA != null ? toA.Display : "the new account") + "'s.");
        }
        // 1.3: Templates button - insert one at the cursor (and its subject when there is none yet), or save this email as one
        void TemplateMenu(Button b)
        {
            var menu = new ContextMenu { PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            List<Template> ts; lock (c.P) ts = c.P.Templates.OrderByDescending(x => x.Used).ThenBy(x => x.Name).ToList();
            if (ts.Count == 0) menu.Items.Add(new MenuItem { Header = "No templates yet", IsEnabled = false });
            foreach (var t in ts) { var tt = t; var mi = new MenuItem { Header = t.Name, ToolTip = TemplatesPage.Shorten(t.Body) }; mi.Click += (o, e) => InsertTemplate(tt); menu.Items.Add(mi); }
            menu.Items.Add(new Separator());
            var save = new MenuItem { Header = "Save this email as a template..." };
            save.Click += (o, e) => { Collect(); var t = new Template { Id = Templates.New(), Name = string.IsNullOrWhiteSpace(st.Subject) ? "New template" : st.Subject.Trim(), Subject = st.Subject, Body = (st.Text ?? "").Replace("\r\n", "\n").Trim() }; if (TemplatesPage.Edit(this, t, true)) Say("Saved as a template."); };
            menu.Items.Add(save);
            var manage = new MenuItem { Header = "Manage templates..." }; manage.Click += (o, e) => { if (c.Main != null) { c.Main.Activate(); c.Main.Show("templates"); } }; menu.Items.Add(manage);
            menu.IsOpen = true;
        }
        public void InsertTemplate(Template t)
        {
            var body = Templates.Fill(t.Body, Templates.FirstName(to.Text));
            if (string.IsNullOrWhiteSpace(subject.Text) && !string.IsNullOrWhiteSpace(t.Subject)) subject.Text = t.Subject;
            if (rich != null) { rich.Selection.Text = body; rich.Focus(); }
            else if (plain != null) { var i = plain.CaretIndex; plain.SelectedText = body; plain.CaretIndex = i + body.Length; plain.Focus(); }
            lock (c.P) t.Used++; c.P.Save(); dirty = true;
        }
        Account Acc() { var t = fromBox.SelectedItem as ComboBoxItem; var id = t == null ? st.Account : ((string)t.Tag).Split('|')[0]; return c.P.Find(id); }
        void Say(string s) { msg.Text = s; }
        void Collect()
        {
            var t = fromBox.SelectedItem as ComboBoxItem;
            if (t != null) { var p = ((string)t.Tag).Split(new[] { '|' }, 2); st.Account = p[0]; st.From = p[1]; }
            st.To = to.Text; st.Cc = cc.Text; st.Bcc = bcc.Text; st.Subject = subject.Text;
            if (rich != null) { st.Html = DocToHtml(rich.Document); st.Text = new TextRange(rich.Document.ContentStart, rich.Document.ContentEnd).Text; KeepImages(); }
            if (plain != null) st.Text = plain.Text;
        }
        void AddFile()
        {
            var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Attach files" };
            if (d.ShowDialog(this) != true) return;
            foreach (var f in d.FileNames)
            {
                var fi = new FileInfo(f); if (fi.Length > 25 * 1024 * 1024) { Say(fi.Name + " is over 25 MB - most providers refuse that."); continue; }
                st.Files.Add(new[] { fi.Name, Convert.ToBase64String(File.ReadAllBytes(f)) }); dirty = true;
            }
            ShowFiles();
        }
        void ShowFiles()
        {
            files.Children.Clear();
            foreach (var f in st.Files.ToList())
            {
                var ff = f; var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(Icons.WithText("paperclip", f[0] + "  (" + (f[1].Length * 3 / 4 / 1024) + " KB)", 11, Ui.R("Text")));
                var x = Ui.IconBtn("Remove", null, "Remove this attachment"); x.Padding = new Thickness(5); x.Margin = new Thickness(4, -2, -2, -2);
                x.Click += (o, e) => { st.Files.Remove(ff); ShowFiles(); }; sp.Children.Add(x);
                files.Children.Add(new Border { Child = sp, Background = Ui.R("PanelHi"), Padding = new Thickness(10, 4, 4, 4), Margin = new Thickness(0, 8, 6, 0), CornerRadius = new CornerRadius(12) });
            }
        }
        string Check(Account a)
        {
            if (a == null) return "Pick the account to send from.";
            if (string.IsNullOrWhiteSpace(st.To) && string.IsNullOrWhiteSpace(st.Cc) && string.IsNullOrWhiteSpace(st.Bcc)) return "Who is it to?";
            try { st.Build(a); } catch (Exception e) { return e.Message; }
            return null;
        }
        public void Send(DateTime? at)
        {
            Collect(); var a = Acc(); var err = Check(a); if (err != null) { Say(err); return; }
            if (string.IsNullOrWhiteSpace(st.Subject) && !Dialogs.Confirm(this, "Send without a subject?", "", "Send", false)) return;
            var msgObj = st.Build(a);
            if ((st.Sign || st.Encrypt) && (st.PgpSign || st.PgpEncrypt)) { Say("Use S/MIME or PGP for this email, not both - turn one of them off."); return; }   // 2.2
            var se = Smime.Apply(c.P, a, msgObj, st.Sign, st.Encrypt); if (se != null) { Say(se); return; }   // 1.7
            var pe = Pgp.Apply(c.P, c.S, msgObj, st.PgpSign, st.PgpEncrypt, st.PgpAttach, k => PgpUi.AskPass(this, k, "to sign this email")); if (pe != null) { Say(pe); return; }   // 2.2: PGP (and the Autocrypt header)
            bool undo = at == null && c.S.UndoSeconds > 0;
            var q = c.E.Queue(a, msgObj, at ?? DateTime.Now.AddSeconds(c.S.UndoSeconds), undo);
            FollowUpUi.AfterSend(c, a, msgObj, q, at ?? DateTime.Now, st);   // 1.5
            if (st.DraftUid != 0) { var uid = st.DraftUid; c.E.Do(a.Id, cl => { try { c.E.W(a.Id).DeleteFrom(cl, "drafts", uid); } catch { } }); }
            sentOrDiscarded = true;
            if (c.Main != null) { if (undo) c.Main.ShowUndo(q, c.S.UndoSeconds); c.Main.Say(at != null ? "Will be sent " + at.Value.ToString("ddd d MMM HH:mm") + " (Hallow Email needs to be running then)." : undo ? "Sending in " + c.S.UndoSeconds + " s - Undo is at the top." : "Sending..."); }
            Close();
        }
        void SendLater()
        {
            Collect(); var err = Check(Acc()); if (err != null) { Say(err); return; }
            var at = Dialogs.PickTime(this, "Send later", "It waits on this PC and goes out at that time - Hallow Email has to be running then (it sends anything overdue when it next starts).");
            if (at != null) Send(at);
        }
        void SaveDraft(bool stay)
        {
            Collect(); var a = Acc(); if (a == null) { Say("Pick an account first."); return; }
            MimeMessage m; try { m = st.Build(a); } catch (Exception e) { Say(e.Message); return; }
            Say("Saving to Drafts...");
            var old = st.DraftUid;
            uint nu; var e2 = c.E.SaveDraft(a.Id, m, old, out nu);
            if (e2 != null) { Say("Couldn't save the draft: " + e2); return; }
            st.DraftUid = nu;   // 1.6: the next save replaces this copy
            dirty = false; Say("Saved to Drafts on the server.");
            if (!stay) sentOrDiscarded = true;
        }

        // ---- reply / forward / reopen after Undo
        public static void Reply(Controller c, MailItem m, bool all) { Reply(c, m, all, null); }
        public static void Reply(Controller c, MailItem m, bool all, string start) { var s = ReplyState(c, m, all, start); if (s != null) new ComposeWindow(c, s).Show(); }
        // 1.6: the reply itself (Quick Steps, the new-mail note's Reply and the quick reply window use it too)
        public static ComposeState ReplyState(Controller c, MailItem m, bool all, string start)
        {
            var a = c.P.Find(m.Account); if (a == null) return null;
            var s = new ComposeState { Account = a.Id, From = a.Email };
            s.To = string.IsNullOrEmpty(m.ReplyTo) ? (string.IsNullOrEmpty(m.FromName) ? m.FromAddr : "\"" + m.FromName.Replace("\"", "") + "\" <" + m.FromAddr + ">") : m.ReplyTo;
            if (all)
            {
                var me = new HashSet<string>(new[] { a.Email }.Concat(a.SendAs ?? new List<string>()), StringComparer.OrdinalIgnoreCase);
                var others = new List<string>(); InternetAddressList l;
                foreach (var h in new[] { m.To, m.Cc }) if (h != null && InternetAddressList.TryParse(h, out l)) foreach (var x in l.Mailboxes) if (!me.Contains(x.Address) && !string.Equals(x.Address, m.FromAddr, StringComparison.OrdinalIgnoreCase)) others.Add(x.ToString());
                s.Cc = string.Join(", ", others.Distinct());
            }
            { var mk = Masks.To(c.P, m); if (mk != null && !mk.Off) s.From = mk.Address; }   // 2.1: mail to a masked address is answered from it
            s.Subject = Regex.IsMatch(m.Subject ?? "", @"^\s*re:", RegexOptions.IgnoreCase) ? m.Subject : "Re: " + m.Subject;
            s.InReplyTo = m.MessageId; if (m.References != null) s.References.AddRange(m.References); if (m.MessageId != null) s.References.Add(m.MessageId);
            var quote = (m.Text ?? m.Preview ?? "").Trim();
            var sigT = Signatures190.ReplyText(c.P, a);   // 1.3: the account's signature above the quote, and a quick reply's text on top (1.9: its reply signature)
            s.Html = (start != null ? TextToHtml(start) : "<p><br></p>") + (sigT != null ? Signatures190.ReplyHtml(c.P, a, s) : "") + "<p>" + System.Net.WebUtility.HtmlEncode("On " + m.When.ToString("ddd d MMM yyyy HH:mm") + ", " + m.Sender + " wrote:") + "</p><blockquote>" + System.Net.WebUtility.HtmlEncode(quote).Replace("\n", "<br>") + "</blockquote>";
            s.Text = (start ?? "") + (sigT != null ? "\n\n" + sigT : "") + "\n\nOn " + m.When.ToString("ddd d MMM yyyy HH:mm") + ", " + m.Sender + " wrote:\n" + string.Join("\n", quote.Split('\n').Select(x => "> " + x));
            return s;
        }
        public static void Forward(Controller c, MailItem m, BodyView v) { var s = ForwardState(c, m, v); if (s != null) new ComposeWindow(c, s).Show(); }
        public static ComposeState ForwardState(Controller c, MailItem m, BodyView v)
        {
            var a = c.P.Find(m.Account); if (a == null) return null;
            var s = new ComposeState { Account = a.Id, From = a.Email, Subject = Regex.IsMatch(m.Subject ?? "", @"^\s*(fwd?|fw):", RegexOptions.IgnoreCase) ? m.Subject : "Fwd: " + m.Subject };
            var head = "---------- Forwarded message ----------\nFrom: " + m.Sender + " <" + m.FromAddr + ">\nDate: " + m.When.ToString("ddd d MMM yyyy HH:mm") + "\nSubject: " + m.Subject + "\nTo: " + m.To + "\n\n";
            var fsig = Signatures190.ReplyText(c.P, a);   // 1.9: the reply / forward signature
            s.Text = (fsig != null ? "\n\n" + fsig : "") + "\n\n" + head + (v != null ? v.Text : m.Text);
            s.Html = "<p><br></p>" + (fsig != null ? Signatures190.ReplyHtml(c.P, a, s) : "") + "<p>" + System.Net.WebUtility.HtmlEncode(head).Replace("\n", "<br>") + "</p>" + System.Net.WebUtility.HtmlEncode(v != null ? v.Text ?? "" : m.Text ?? "").Replace("\n", "<br>");
            if (v != null) foreach (var at in v.Attachments) s.Files.Add(new[] { at.Name, Convert.ToBase64String(at.Data) });
            return s;
        }
        public static void Reopen(Controller c, Queued q)
        {
            new ComposeWindow(c, ReopenState(q, null)).Show();
        }
        // 2.3: a PGP email brought back by Undo opens as you wrote it - decrypted with your own key (asks to unlock if it has to), the real
        // subject instead of "...", Encrypt / Sign (PGP) on again, and your attached key not doubled
        public static ComposeState ReopenState(Queued q, Func<MyPgpKey, string> askPass)
        {
            Func<MimeMessage> load = () => { using (var ms = new MemoryStream(Convert.FromBase64String(q.Mime))) return MimeMessage.Load(ms); };
            var m = load(); PgpInfo pi = null; try { pi = Pgp.Open(m); } catch { }
            if (pi != null && pi.Locked)
            {
                var k = PgpStore.ByFp(pi.LockedFp);
                if (k != null && (askPass == null ? PgpUi.UnlockFlow(null, k, "to open your email again") : Pgp.Unlock(k, askPass(k) ?? ""))) { m = load(); try { pi = Pgp.Open(m); } catch { } }
            }
            bool hadKey = false;
            var root = m.Body as Multipart;
            if (pi != null && root != null) foreach (var kp in root.OfType<MimePart>().Where(x => x.IsAttachment && x.ContentType.MimeType.Equals("application/pgp-keys", StringComparison.OrdinalIgnoreCase)).ToList()) { root.Remove(kp); hadKey = true; }
            var s = ComposeState.FromMime(q.Account, m);
            if (pi != null)
            {
                s.PgpEncrypt = pi.Encrypted; s.PgpSign = pi.Signed; s.PgpAttach = hadKey;
                var inner = ProtectedHeaders.TrustedSubject(pi);
                if (inner != null) s.Subject = inner; else if (ProtectedHeaders.IsPlaceholder(s.Subject) && !string.IsNullOrEmpty(q.Subject)) s.Subject = q.Subject;
            }
            return s;
        }

        // ---- rich text <-> simple HTML (paragraphs, bold, italic, underline, bullet lists, links)
        public static string DocToHtml(FlowDocument d)
        {
            var sb = new StringBuilder(); foreach (var b in d.Blocks) Block(b, sb); return sb.ToString();
        }
        static void Block(Block b, StringBuilder sb)
        {
            var p = b as Paragraph; var l = b as List; var s = b as Section;
            if (b is Table) { TableHtml((Table)b, sb); return; }   // 1.6
            if (p != null) { sb.Append("<p style=\"margin:0 0 8px 0\">"); foreach (var i in p.Inlines) Inline(i, sb); sb.Append("</p>"); }
            else if (l != null) { sb.Append(l.MarkerStyle == TextMarkerStyle.Decimal ? "<ol>" : "<ul>"); foreach (var li in l.ListItems) { sb.Append("<li>"); foreach (var bb in li.Blocks) { var pp = bb as Paragraph; if (pp != null) foreach (var i in pp.Inlines) Inline(i, sb); else Block(bb, sb); } sb.Append("</li>"); } sb.Append(l.MarkerStyle == TextMarkerStyle.Decimal ? "</ol>" : "</ul>"); }
            else if (s != null) { sb.Append("<blockquote>"); foreach (var bb in s.Blocks) Block(bb, sb); sb.Append("</blockquote>"); }
        }
        static void Inline(Inline i, StringBuilder sb)
        {
            var r = i as Run; var span = i as Span; var lb = i as LineBreak;
            if (lb != null) { sb.Append("<br>"); return; }
            if (i is InlineUIContainer) { ImgHtml((InlineUIContainer)i, sb); return; }   // 1.6: a picture
            string open = "", close = "";
            if (i.FontWeight == FontWeights.Bold || i.FontWeight == FontWeights.SemiBold) { open += "<b>"; close = "</b>" + close; }
            if (i.FontStyle == FontStyles.Italic) { open += "<i>"; close = "</i>" + close; }
            if (i.TextDecorations != null && i.TextDecorations.Count > 0) { open += "<u>"; close = "</u>" + close; }
            var h = i as Hyperlink; if (h != null && h.NavigateUri != null) { open += "<a href=\"" + System.Net.WebUtility.HtmlEncode(h.NavigateUri.ToString()) + "\">"; close = "</a>" + close; }
            sb.Append(open);
            if (r != null) sb.Append(System.Net.WebUtility.HtmlEncode(r.Text).Replace("\n", "<br>"));
            else if (span != null) foreach (var x in span.Inlines) Inline(x, sb);
            sb.Append(close);
        }
        public static string TextToHtml(string t) { return string.Join("", (t ?? "").Replace("\r", "").Split('\n').Select(l => "<p style=\"margin:0 0 8px 0\">" + System.Net.WebUtility.HtmlEncode(l) + "</p>")); }
        // our own simple HTML back into the editor (anything fancier becomes text)
        public static FlowDocument HtmlToDoc(string html, Func<string, byte[]> image = null)
        {
            var d = new FlowDocument { PagePadding = new Thickness(0) };
            var tok = new MimeKit.Text.HtmlTokenizer(new StringReader(html ?? "")) { DecodeCharacterReferences = true };
            MimeKit.Text.HtmlToken t; Paragraph p = null; List list = null; bool b = false, it = false, u = false, inQuote = false;
            Table table = null; TableRow trow = null; TableCell cell = null; string href = null;   // 1.6: tables, links (@mentions)
            Func<Paragraph> P = () => { if (p == null) { p = new Paragraph { Margin = new Thickness(0, 0, 0, 8) }; if (inQuote) { p.BorderBrush = Brushes.Gray; p.BorderThickness = new Thickness(2, 0, 0, 0); p.Padding = new Thickness(8, 0, 0, 0); } if (cell != null) { p.Margin = new Thickness(0); cell.Blocks.Add(p); } else if (list != null) list.ListItems.Add(new ListItem(p)); else d.Blocks.Add(p); } return p; };
            while (tok.ReadNextToken(out t))
            {
                if (t.Kind == MimeKit.Text.HtmlTokenKind.Tag)
                {
                    var tag = (MimeKit.Text.HtmlTagToken)t; var n = tag.Name.ToLowerInvariant();
                    if (n == "p" || n == "div" || n == "li") { p = null; if (!tag.IsEndTag) P(); }
                    else if (n == "br") { P().Inlines.Add(new LineBreak()); }
                    else if (n == "b" || n == "strong") b = !tag.IsEndTag;
                    else if (n == "i" || n == "em") it = !tag.IsEndTag;
                    else if (n == "u") u = !tag.IsEndTag;
                    else if (n == "ul" || n == "ol") { p = null; if (tag.IsEndTag) list = null; else { list = new List { MarkerStyle = n == "ol" ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc, Margin = new Thickness(0, 0, 0, 8) }; d.Blocks.Add(list); } }
                    else if (n == "blockquote") { p = null; inQuote = !tag.IsEndTag; }
                    else if (n == "table") { p = null; if (tag.IsEndTag) { table = null; trow = null; cell = null; } else { table = NewTable(); d.Blocks.Add(table); } }
                    else if (n == "tr" && table != null) { p = null; cell = null; if (!tag.IsEndTag) { trow = new TableRow(); table.RowGroups[0].Rows.Add(trow); } }
                    else if ((n == "td" || n == "th") && trow != null) { p = null; if (tag.IsEndTag) cell = null; else { cell = NewCell(); trow.Cells.Add(cell); if (n == "th") b = true; } if (tag.IsEndTag && n == "th") b = false; }
                    else if (n == "img" && !tag.IsEndTag) { var src = Attr(tag, "src"); int wd; int.TryParse(Attr(tag, "width"), out wd); var data = src != null && src.StartsWith("cid:") && image != null ? image(src.Substring(4)) : null; if (data != null) { var ui = ImageInline(data, src.Substring(4), wd); if (ui != null) P().Inlines.Add(ui); } }
                    else if (n == "a") href = tag.IsEndTag ? null : Attr(tag, "href");
                }
                else if (t.Kind == MimeKit.Text.HtmlTokenKind.Data)
                {
                    var text = ((MimeKit.Text.HtmlDataToken)t).Data; if (text.Trim().Length == 0 && text.Contains("\n")) continue;
                    var r = new Run(text); if (b) r.FontWeight = FontWeights.Bold; if (it) r.FontStyle = FontStyles.Italic; if (u) r.TextDecorations = TextDecorations.Underline;
                    Uri hu; if (href != null && href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(href, UriKind.Absolute, out hu)) { var h = new Hyperlink(r) { NavigateUri = hu, FontWeight = r.FontWeight }; P().Inlines.Add(h); }
                    else P().Inlines.Add(r);
                }
            }
            if (d.Blocks.Count == 0) d.Blocks.Add(new Paragraph());
            return d;
        }
    }
}
