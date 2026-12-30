// Hallow Email 1.9 - signatures: several per account, each with a name; one for new mail and one for replies and forwards; a picker
// in compose (the Signature button); pictures inline (PNG / JPEG / GIF, up to 3, 100 KB each, sent as part of the email - never
// loaded from the web); and "Import from HTML..." for a signature made elsewhere - it's cleaned like incoming mail (no scripts,
// trackers or remote pictures; pictures pasted in as data stay). The old single signature (Account.Signature) becomes the first one,
// and Account.Signature keeps following the new-mail signature's text so everything that used it still works.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace HallowEmail
{
    [DataContract]
    public class SigDef
    {
        [DataMember] public string Id, Account, Name, Text, Html;
        [DataMember] public List<string[]> Images = new List<string[]>();   // cid, file name, base64
    }

    public static class Signatures190
    {
        public const int MaxImages = 3, MaxImageBytes = 100 * 1024;
        // once: each account's old signature becomes its first named one (new mail and replies)
        public static void Migrate(Profile p)
        {
            if (p.SignaturesMoved) return;
            foreach (var a in p.Accounts)
                if (!string.IsNullOrWhiteSpace(a.Signature) && !p.Signatures.Any(s => s.Account == a.Id))
                {
                    var d = new SigDef { Id = NewId(), Account = a.Id, Name = "Signature", Text = a.Signature.Replace("\r\n", "\n").TrimEnd() };
                    p.Signatures.Add(d); a.SigNew = d.Id; a.SigReply = d.Id;
                }
            p.SignaturesMoved = true;
        }
        public static string NewId() { return Guid.NewGuid().ToString("N").Substring(0, 10); }
        public static List<SigDef> Of(Profile p, string account) { lock (p) return p.Signatures.Where(s => s.Account == account).ToList(); }
        public static SigDef Find(Profile p, string id) { if (id == null) return null; lock (p) return p.Signatures.FirstOrDefault(s => s.Id == id); }
        public static SigDef ForNew(Profile p, Account a) { return a == null ? null : Find(p, a.SigNew); }
        public static SigDef ForReply(Profile p, Account a) { return a == null ? null : Find(p, a.SigReply); }
        public static string TextOf(SigDef d) { return d == null || string.IsNullOrWhiteSpace(d.Text) && string.IsNullOrWhiteSpace(d.Html) ? null : "-- \n" + (string.IsNullOrWhiteSpace(d.Text) ? Privacy.ToText(d.Html).Trim() : d.Text.Replace("\r\n", "\n").TrimEnd()); }
        public static string HtmlOf(SigDef d)
        {
            if (d == null) return "";
            if (!string.IsNullOrWhiteSpace(d.Html)) return "<p>-- </p>" + d.Html;
            var t = TextOf(d); return t == null ? "" : ComposeWindow.TextToHtml(t);
        }
        // replies and forwards: the reply signature (accounts without named signatures: the old one)
        public static string ReplyText(Profile p, Account a)
        {
            if (a == null) return null; if (Of(p, a.Id).Count == 0) return Templates.SigText(a);
            return TextOf(ForReply(p, a));
        }
        public static string ReplyHtml(Profile p, Account a, ComposeState s)
        {
            if (a == null) return ""; if (Of(p, a.Id).Count == 0) return Templates.SigHtml(a);
            var d = ForReply(p, a); AddImages(s, d); return HtmlOf(d);
        }
        public static void AddImages(ComposeState s, SigDef d)
        {
            if (s == null || d == null || d.Images == null) return;
            foreach (var im in d.Images) if (!s.Images.Any(x => x[0] == im[0])) s.Images.Add(new[] { im[0], im[1], im[2] });
        }
        // Account.Signature follows the new-mail signature (the plain text), so older code keeps working
        public static void Sync(Profile p, Account a)
        {
            var d = ForNew(p, a);
            a.Signature = d == null ? null : !string.IsNullOrWhiteSpace(d.Text) ? d.Text : d.Html != null ? Privacy.ToText(d.Html).Trim() : null;
        }

        // ---- pictures
        public static string ImageKind(byte[] b)
        {
            if (b == null || b.Length < 8) return null;
            if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "png";
            if (b[0] == 0xFF && b[1] == 0xD8) return "jpg";
            if (b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46) return "gif";
            return null;
        }
        public static string CheckImage(SigDef d, byte[] data)
        {
            if (ImageKind(data) == null) return "Use a PNG, JPEG or GIF picture.";
            if (data.Length > MaxImageBytes) return "That picture is " + (data.Length / 1024) + " KB - signature pictures can be up to " + (MaxImageBytes / 1024) + " KB (make it smaller first).";
            if (d.Images.Count >= MaxImages) return "A signature can have up to " + MaxImages + " pictures.";
            return null;
        }
        public static string AddImage(SigDef d, string name, byte[] data)
        {
            var err = CheckImage(d, data); if (err != null) return err;
            var cid = "sig" + NewId() + "@hallow.email";
            d.Images.Add(new[] { cid, string.IsNullOrEmpty(name) ? "picture." + ImageKind(data) : Path.GetFileName(name), Convert.ToBase64String(data) });
            var img = "<p><img src=\"cid:" + cid + "\" alt=\"\"></p>";
            if (string.IsNullOrWhiteSpace(d.Html)) d.Html = ComposeWindow.TextToHtml((d.Text ?? "").Replace("\r\n", "\n").TrimEnd()) + img; else d.Html += img;
            return null;
        }
        // "Import from HTML...": pictures pasted in as data: become part of the signature; web pictures are dropped; then it's cleaned like incoming mail
        public static string Import(SigDef d, string html, out int dropped)
        {
            dropped = 0; if (string.IsNullOrWhiteSpace(html)) return "Paste the signature's HTML first.";
            var imgs = new List<string[]>(); string err = null; int drops = 0;
            html = Regex.Replace(html, @"<img\b[^>]*>", m =>
            {
                var src = Regex.Match(m.Value, @"src\s*=\s*(""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase); var s = src.Success ? (src.Groups[2].Success ? src.Groups[2].Value : src.Groups[3].Value) : "";
                var dm = Regex.Match(s, @"^data:image/(png|jpe?g|gif);base64,([A-Za-z0-9+/=\s]+)$", RegexOptions.IgnoreCase);
                if (!dm.Success) { drops++; return ""; }
                byte[] data; try { data = Convert.FromBase64String(Regex.Replace(dm.Groups[2].Value, @"\s", "")); } catch { drops++; return ""; }
                var probe = new SigDef { Images = imgs.ToList() }; var e = CheckImage(probe, data); if (e != null) { err = err ?? e; drops++; return ""; }
                var cid = "sig" + NewId() + "@hallow.email"; imgs.Add(new[] { cid, "picture." + ImageKind(data), Convert.ToBase64String(data) });
                return "<img src=\"cid:" + cid + "\" alt=\"\">";
            }, RegexOptions.IgnoreCase);
            var clean = Privacy.Sanitize(html, false, c => "cid:" + c).Html ?? "";
            var normal = ComposeWindow.DocToHtml(ComposeWindow.HtmlToDoc(clean, cid => { var im = imgs.FirstOrDefault(x => x[0] == cid); return im == null ? null : Convert.FromBase64String(im[2]); }));
            if (imgs.Count > 0 && !normal.Contains("cid:")) foreach (var im in imgs) normal += "<p><img src=\"cid:" + im[0] + "\" alt=\"\"></p>";   // pictures the editor doesn't keep in place go at the end
            d.Html = normal; d.Images = imgs; d.Text = Privacy.ToText(normal).Trim();
            dropped = drops;
            return err;
        }
    }

    // ---------------- compose: the Signature button's menu
    public partial class ComposeWindow
    {
        void SignatureMenu(Button b)
        {
            var menu = new ContextMenu { PlacementTarget = b, Placement = PlacementMode.Bottom };
            var a = Acc(); var list = a == null ? new List<SigDef>() : Signatures190.Of(c.P, a.Id);
            foreach (var d in list) { var dd = d; var mi = new MenuItem { Header = d.Name ?? "Signature" }; mi.Click += (o, e) => InsertSig(dd); menu.Items.Add(mi); }
            if (list.Count == 0 && a != null && !string.IsNullOrWhiteSpace(a.Signature)) { var mi = new MenuItem { Header = "Signature" }; mi.Click += (o, e) => InsertSignature(); menu.Items.Add(mi); }
            if (menu.Items.Count > 0) { var none = new MenuItem { Header = "No signature" }; none.Click += (o, e) => InsertSig(null); menu.Items.Add(none); menu.Items.Add(new Separator()); }
            var man = new MenuItem { Header = "Signatures..." }; man.Click += (o, e) => { if (a != null) { SignaturesUi.Manage(c, this, a); } }; menu.Items.Add(man);
            menu.IsOpen = true;
        }
        // swaps whichever of this account's signatures is in the text for the one picked (or none)
        public void InsertSig(SigDef d)
        {
            Collect(); var a = Acc(); if (a == null) return;
            var all = Signatures190.Of(c.P, a.Id);
            if (st.Rich)
            {
                var h = st.Html ?? "";
                foreach (var o in all) { var oh = Signatures190.HtmlOf(o); if (oh != "" && h.Contains(oh)) { h = h.Replace(oh, ""); break; } }
                if (d != null)
                {
                    var nh = Signatures190.HtmlOf(d); Signatures190.AddImages(st, d);
                    var q = h.IndexOf("<blockquote>"); var on = q < 0 ? -1 : h.LastIndexOf("<p", q);
                    h = on > 0 ? h.Substring(0, on) + nh + h.Substring(on) : h + nh;
                }
                st.Html = h;
            }
            else
            {
                var t = (st.Text ?? "").Replace("\r\n", "\n");
                foreach (var o in all) { var ot = Signatures190.TextOf(o); if (ot != null && t.Contains(ot)) { t = t.Replace("\n\n" + ot, "").Replace(ot, ""); break; } }
                var nt = Signatures190.TextOf(d);
                if (nt != null) { var m = Regex.Match(t, @"\n\nOn [^\n]+ wrote:\n|\n\n---------- Forwarded message"); t = m.Success ? t.Substring(0, m.Index) + "\n\n" + nt + t.Substring(m.Index) : t.TrimEnd() + "\n\n" + nt; }
                st.Text = t;
            }
            Rebuild(); Say(d == null ? "Signature taken out." : "Signature: " + (d.Name ?? "Signature") + ".");
        }
        // a new email in rich mode: the new-mail signature with its pictures
        string SigStartHtml()
        {
            var a = c.P.Find(st.Account); var d = Signatures190.ForNew(c.P, a);
            if (d == null || string.IsNullOrWhiteSpace(d.Html)) return null;
            Signatures190.AddImages(st, d); return "<p><br></p>" + Signatures190.HtmlOf(d);
        }
    }

    // ---------------- managing them (Templates page, Settings > Accounts, compose)
    public static class SignaturesUi
    {
        public static FrameworkElement Card(MainWindow w)
        {
            var P = w.c.P; var sp = new StackPanel();
            sp.Children.Add(Ui.Caps("Signatures")); sp.Children.Add(new Border { Height = 10 });
            foreach (var a in P.Accounts)
            {
                var aa = a; var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var nb = Ui.Ghost("New signature", () => { Edit(w.c, w, aa, null); w.Show(w.Page); }); DockPanel.SetDock(nb, Dock.Right); head.Children.Add(nb);
                var ht = Ui.T(a.Display + "  -  " + a.Email, 13, true); ht.VerticalAlignment = VerticalAlignment.Center; ht.TextTrimming = TextTrimming.CharacterEllipsis; head.Children.Add(ht);
                sp.Children.Add(head);
                sp.Children.Add(List(w.c, w, aa, () => w.Show(w.Page)));
            }
            if (P.Accounts.Count == 0) sp.Children.Add(Ui.Muted("Add an account first.", 12.5));
            sp.Children.Add(Ui.Muted("Each account can have several signatures: one goes on new mail, one on replies and forwards, and the Signature button in a new email swaps between them. They change by themselves when you pick another From account.", 11.5, 0));
            var card = Ui.Card(sp); card.Margin = new Thickness(0, 12, 0, 0); return card;
        }
        public static FrameworkElement List(Controller c, Window owner, Account a, Action changed)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            var list = Signatures190.Of(c.P, a.Id);
            if (list.Count == 0) sp.Children.Add(Ui.Muted("No signature", 12));
            foreach (var d in list)
            {
                var dd = d; var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top }; DockPanel.SetDock(btns, Dock.Right);
                btns.Children.Add(Ui.Ghost("Edit", () => { Edit(c, owner, a, dd); if (changed != null) changed(); }));
                btns.Children.Add(Ui.Ghost("Remove", () =>
                {
                    if (!Dialogs.Confirm(owner, "Remove the signature \"" + (dd.Name ?? "Signature") + "\"?", "Mail you already sent keeps it.", "Remove", true)) return;
                    lock (c.P) c.P.Signatures.Remove(dd); if (a.SigNew == dd.Id) a.SigNew = null; if (a.SigReply == dd.Id) a.SigReply = null; Signatures190.Sync(c.P, a); c.P.Save(); if (changed != null) changed();
                }));
                row.Children.Add(btns);
                var info = new StackPanel();
                var nm = new WrapPanel(); nm.Children.Add(Ui.T(d.Name ?? "Signature", 12.5, true));
                var chips = new WrapPanel { Margin = new Thickness(8, 0, 0, 0) };
                foreach (var o in new[] { new[] { "new", "New mail" }, new[] { "reply", "Replies" } })
                {
                    var kind = o[0]; bool on = kind == "new" ? a.SigNew == d.Id : a.SigReply == d.Id;
                    var t = new SwitchToggle { Style = Ui.S("Chip"), Content = o[1], IsChecked = on, Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(8, 1, 8, 1), FontSize = 11, ToolTip = on ? "Used for " + o[1].ToLowerInvariant() + " - click to stop" : "Use it for " + o[1].ToLowerInvariant() };
                    System.Windows.Automation.AutomationProperties.SetName(t, (d.Name ?? "Signature") + " for " + o[1]);
                    t.Click += (s, e) => { if (kind == "new") a.SigNew = on ? null : dd.Id; else a.SigReply = on ? null : dd.Id; Signatures190.Sync(c.P, a); c.P.Save(); if (changed != null) changed(); };
                    chips.Children.Add(t);
                }
                nm.Children.Add(chips); info.Children.Add(nm);
                var prev = Signatures190.TextOf(d) ?? ""; prev = prev.StartsWith("-- \n") ? prev.Substring(4) : prev;
                info.Children.Add(new TextBlock { Text = prev, FontSize = 12, Foreground = Ui.R("TextSoft"), TextWrapping = TextWrapping.Wrap, MaxHeight = 64, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
                if (d.Images.Count > 0) info.Children.Add(Ui.Muted(d.Images.Count + " picture" + (d.Images.Count == 1 ? "" : "s"), 11, 0));
                row.Children.Add(info); sp.Children.Add(row);
            }
            return sp;
        }
        // a small window listing one account's signatures (compose and Settings > Accounts)
        public static void Manage(Controller c, Window owner, Account a) { ManageWindow(c, owner, a).ShowDialog(); }
        public static Window ManageWindow(Controller c, Window owner, Account a)
        {
            var win = Dialogs.Make("Signatures - Hallow Email", 520, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = sp;
            Action draw = null; draw = () =>
            {
                sp.Children.Clear();
                var head = new DockPanel(); var nb = Ui.Ghost("New signature", () => { Edit(c, win, a, null); draw(); }); DockPanel.SetDock(nb, Dock.Right); head.Children.Add(nb);
                head.Children.Add(Ui.T("Signatures for " + a.Display, 15, true, null, 8)); sp.Children.Add(head);
                sp.Children.Add(new ScrollViewer { Content = List(c, win, a, draw), MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
                var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
                var close = Ui.Btn("Close", () => win.Close(), true); close.Margin = new Thickness(0); row.Children.Add(close); sp.Children.Add(row);
            };
            draw(); return win;
        }
        public static Window EditorWindow(Controller c, Window owner, Account a, SigDef d, Action<SigDef> saved)
        {
            bool fresh = d == null; var work = new SigDef { Id = fresh ? Signatures190.NewId() : d.Id, Account = a.Id, Name = fresh ? (Signatures190.Of(c.P, a.Id).Count == 0 ? "Signature" : "Signature " + (Signatures190.Of(c.P, a.Id).Count + 1)) : d.Name, Text = fresh ? "" : d.Text, Html = fresh ? null : d.Html, Images = fresh ? new List<string[]>() : d.Images.Select(x => x.ToArray()).ToList() };
            var win = Dialogs.Make("Signature - Hallow Email", 520, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Action draw = null; TextBlock msg = null;
            draw = () =>
            {
                sp.Children.Clear();
                sp.Children.Add(Ui.T((fresh ? "New signature" : "Edit signature") + " - " + a.Display, 15, true, null, 10));
                sp.Children.Add(Ui.Muted("Name", 12, 4));
                var name = Ui.Field(work.Name ?? ""); System.Windows.Automation.AutomationProperties.SetName(name, "Signature name"); name.TextChanged += (o, e) => work.Name = name.Text; sp.Children.Add(name);
                sp.Children.Add(Ui.Muted(work.Html != null ? "Text (the plain-text copy - the formatted one is below)" : "Text", 12, 4)); ((TextBlock)sp.Children[sp.Children.Count - 1]).Margin = new Thickness(0, 10, 0, 4);
                var body = Ui.Field((work.Text ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n")); body.AcceptsReturn = true; body.TextWrapping = TextWrapping.Wrap; body.MinHeight = 90; TemplatesPage.Multi(body);
                System.Windows.Automation.AutomationProperties.SetName(body, "Signature text"); body.TextChanged += (o, e) => work.Text = body.Text.Replace("\r\n", "\n"); sp.Children.Add(body);
                if (work.Html != null)
                {
                    var prev = new RichTextBox { IsReadOnly = true, Document = ComposeWindow.HtmlToDoc(work.Html, cid => { var im = work.Images.FirstOrDefault(x => x[0] == cid); return im == null ? null : Convert.FromBase64String(im[2]); }), Background = Ui.R("Bg"), Foreground = Ui.R("Text"), BorderThickness = new Thickness(0), Padding = new Thickness(8), MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 8, 0, 0) };
                    System.Windows.Automation.AutomationProperties.SetName(prev, "Formatted signature");
                    sp.Children.Add(new Border { CornerRadius = new CornerRadius(12), Background = Ui.R("Bg"), Child = prev, Margin = new Thickness(0, 8, 0, 0) });
                }
                var tools = new WrapPanel { Margin = new Thickness(-10, 8, 0, 0) };
                tools.Children.Add(Ui.Ghost("Add picture...", () =>
                {
                    var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Pictures (*.png;*.jpg;*.jpeg;*.gif)|*.png;*.jpg;*.jpeg;*.gif" };
                    if (dlg.ShowDialog(win) != true) return; byte[] data; try { data = File.ReadAllBytes(dlg.FileName); } catch (Exception ex) { msg.Text = ex.Message; return; }
                    var err = Signatures190.AddImage(work, dlg.FileName, data); if (err != null) { msg.Text = err; return; } draw();
                }, "PNG, JPEG or GIF, up to 100 KB - sent inside the email"));
                tools.Children.Add(Ui.Ghost("Import from HTML...", () =>
                {
                    var h = AskHtml(win); if (h == null) return; int dropped;
                    var err = Signatures190.Import(work, h, out dropped); draw();
                    msg.Text = (err ?? "Imported and cleaned.") + (dropped > 0 ? " " + dropped + " picture" + (dropped == 1 ? " wasn't" : "s weren't") + " kept (pictures from the web, or too big)." : "");
                }, "Paste a signature's HTML - it's cleaned like incoming mail"));
                if (work.Html != null) tools.Children.Add(Ui.Ghost("Remove formatting", () => { work.Html = null; work.Images.Clear(); draw(); }, "Keep only the text"));
                sp.Children.Add(tools);
                msg = Ui.Muted("", 12, 0); msg.TextWrapping = TextWrapping.Wrap; msg.Margin = new Thickness(0, 6, 0, 0); sp.Children.Add(msg);
                var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
                row.Children.Add(Ui.Btn("Cancel", () => win.Close()));
                var save = Ui.Btn("Save signature", () =>
                {
                    if (string.IsNullOrWhiteSpace(work.Text) && string.IsNullOrWhiteSpace(work.Html)) { msg.Text = "Write the signature first."; return; }
                    work.Name = string.IsNullOrWhiteSpace(work.Name) ? "Signature" : work.Name.Trim(); work.Text = (work.Text ?? "").TrimEnd();
                    if (work.Html != null) work.Images = work.Images.Where(im => work.Html.Contains("cid:" + im[0])).ToList();
                    lock (c.P)
                    {
                        if (fresh) c.P.Signatures.Add(work); else { d.Name = work.Name; d.Text = work.Text; d.Html = work.Html; d.Images = work.Images; }
                        var mine = fresh ? work : d;
                        if (a.SigNew == null) a.SigNew = mine.Id; if (a.SigReply == null) a.SigReply = mine.Id;
                    }
                    Signatures190.Sync(c.P, a); c.P.Save(); if (saved != null) saved(fresh ? work : d); win.Close();
                }, true); save.Margin = new Thickness(0); row.Children.Add(save);
                sp.Children.Add(row);
            };
            draw(); return win;
        }
        public static void Edit(Controller c, Window owner, Account a, SigDef d) { var w = EditorWindow(c, owner, a, d, null); w.ShowDialog(); }
        static string AskHtml(Window owner)
        {
            var w = Dialogs.Make("Hallow Email", 520, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; w.Content = sp;
            sp.Children.Add(Ui.T("Import a signature from HTML", 15, true, null, 6));
            sp.Children.Add(Ui.Muted("Paste the HTML of a signature (from another mail app or a signature maker). Scripts, styles that track you and pictures from the web are taken out; pictures pasted in as data stay (up to 3, 100 KB each).", 12, 10));
            var f = Ui.Field(""); f.AcceptsReturn = true; f.TextWrapping = TextWrapping.Wrap; f.MinHeight = 140; f.MaxHeight = 260; f.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; TemplatesPage.Multi(f); System.Windows.Automation.AutomationProperties.SetName(f, "Signature HTML"); sp.Children.Add(f);
            string r = null; var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            row.Children.Add(Ui.Btn("Cancel", () => w.Close()));
            var ok = Ui.Btn("Import", () => { r = f.Text; w.Close(); }, true); ok.Margin = new Thickness(0); row.Children.Add(ok); sp.Children.Add(row);
            w.Loaded += (s, e) => f.Focus(); w.ShowDialog(); return r;
        }
    }
}
