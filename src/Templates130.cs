// Hallow Email 1.3 - templates and quick replies, and signatures per account.
// A template is a name, an optional subject and some text ("{first name}" becomes the first recipient's first name). In a new email
// the Templates button inserts one where the cursor is; in the reader, Quick reply opens a reply that starts with it (nothing is sent
// until you press Send). Each account has its own signature: it's added to new mail, replies and forwards, and swaps when you change
// the From account. Templates are kept encrypted in profile.bin with the rest of your settings.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MimeKit;

namespace HallowEmail
{
    [DataContract]
    public class Template
    {
        [DataMember] public string Id; [DataMember] public string Name; [DataMember] public string Subject; [DataMember] public string Body;
        [DataMember] public int Used;
    }

    public static class Templates
    {
        // a few quick replies to start with (the first time 1.3 runs); change or delete them freely
        public static void Seed(Profile p)
        {
            lock (p)
            {
                if (p.TemplatesSeeded) return;
                p.TemplatesSeeded = true;
                if (p.Templates.Count > 0) return;
                p.Templates.Add(new Template { Id = New(), Name = "Thanks!", Body = "Thanks, {first name}!" });
                p.Templates.Add(new Template { Id = New(), Name = "Got it - I'll get back to you", Body = "Hi {first name},\n\nGot it, thanks - I'll get back to you soon." });
                p.Templates.Add(new Template { Id = New(), Name = "Sounds good", Body = "Sounds good to me." });
            }
        }
        public static string New() { return Guid.NewGuid().ToString("N").Substring(0, 10); }
        // "{first name}" -> the first recipient's first name (or nothing, and the comma before it goes too)
        public static string Fill(string body, string firstName)
        {
            var b = (body ?? "").Replace("\r\n", "\n");
            if (string.IsNullOrWhiteSpace(firstName)) { b = Regex.Replace(b, @"[ ,]*\{first name\}", "", RegexOptions.IgnoreCase); return b; }
            return Regex.Replace(b, @"\{first name\}", firstName.Trim(), RegexOptions.IgnoreCase);
        }
        public static string FirstName(string field)
        {
            InternetAddressList l; if (string.IsNullOrWhiteSpace(field) || !InternetAddressList.TryParse(field.Replace(';', ','), out l)) return null;
            var mb = l.Mailboxes.FirstOrDefault(); if (mb == null) return null;
            var n = (mb.Name ?? "").Trim(); if (n.Length == 0 || n.Contains("@")) return null;
            if (n.Contains(",")) n = n.Split(',')[1].Trim();   // "Lee, Sam"
            return n.Split(' ')[0];
        }
        // ---- signatures: the plain-text block that goes under "-- " (RFC 3676 signature separator)
        public static string SigText(Account a) { return a == null || string.IsNullOrWhiteSpace(a.Signature) ? null : "-- \n" + a.Signature.Replace("\r\n", "\n").TrimEnd(); }
        public static string SigHtml(Account a) { var t = SigText(a); return t == null ? "" : ComposeWindow.TextToHtml(t); }
        // the plain body with the old account's signature swapped for the new one's (returns the text unchanged when it isn't there)
        public static string SwapSig(string text, Account from, Account to)
        {
            var t = (text ?? "").Replace("\r\n", "\n"); var o = SigText(from); var n = SigText(to);
            if (o != null) { var i = t.LastIndexOf(o, StringComparison.Ordinal); if (i < 0) return t; var head = t.Substring(0, i); if (n == null) head = head.TrimEnd('\n', ' '); return head + (n ?? "") + t.Substring(i + o.Length); }
            if (n == null) return t;
            var q = Regex.Match(t, @"\n\nOn [^\n]+ wrote:\n");   // a reply's quote: the signature goes above it
            return q.Success ? t.Substring(0, q.Index) + "\n\n" + n + t.Substring(q.Index) : t.TrimEnd() + "\n\n" + n;
        }
    }

    // ---------------- Tools > Templates (and every account's signature)
    public static class TemplatesPage
    {
        public static FrameworkElement Build(MainWindow w)
        {
            var c = w.c; var P = c.P;
            var sp = new StackPanel { Margin = new Thickness(32, 24, 32, 32), MaxWidth = 960, HorizontalAlignment = HorizontalAlignment.Left };
            sp.Children.Add(Ui.T("Templates and signatures", 22, true, null, 4));
            sp.Children.Add(Ui.Muted("Templates are ready-made text: insert one while writing (Templates button), or answer in two clicks with Quick reply in the reader. \"{first name}\" becomes the first recipient's first name. Nothing is ever sent until you press Send.", 12, 20));
            var add = Ui.Btn("New template", () => Edit(w, new Template { Id = Templates.New() }, true)); add.HorizontalAlignment = HorizontalAlignment.Left; add.Margin = new Thickness(0, 0, 0, 12);
            sp.Children.Add(add);
            List<Template> l; lock (P) l = P.Templates.ToList();
            if (l.Count == 0) sp.Children.Add(Ui.Muted("No templates yet.", 12.5, 12));
            foreach (var t in l)
            {
                var tt = t; var row = new DockPanel();
                var b = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top }; DockPanel.SetDock(b, Dock.Right);
                b.Children.Add(Ui.Ghost("Edit", () => Edit(w, tt, false)));
                b.Children.Add(Ui.Danger("Delete", () => { if (!Dialogs.Confirm(w, "Delete the template \"" + tt.Name + "\"?", "Mail you already wrote with it isn't changed.", "Delete", true)) return; lock (P) P.Templates.Remove(tt); P.Save(); w.Show("templates"); }));
                row.Children.Add(b);
                var info = new StackPanel(); info.Children.Add(Ui.T(t.Name, 13.5, true));
                if (!string.IsNullOrWhiteSpace(t.Subject)) info.Children.Add(Ui.Muted("Subject: " + t.Subject, 12));
                var body = (t.Body ?? "").Replace("\r", "").Replace("\n", "  "); info.Children.Add(new TextBlock { Text = body, FontSize = 12, Foreground = Ui.R("TextSoft"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
                row.Children.Add(info);
                var card = Ui.Card(row, 12); card.Margin = new Thickness(0, 0, 0, 8); sp.Children.Add(card);
            }
            // signatures
            var sigs = new StackPanel();
            foreach (var a in P.Accounts)
            {
                var aa = a; var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
                var e = Ui.Ghost("Edit", () => EditSignature(w, aa)); e.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(e, Dock.Right); row.Children.Add(e);
                var info = new StackPanel(); info.Children.Add(Ui.T(a.Display + "  -  " + a.Email, 13, true));
                info.Children.Add(string.IsNullOrWhiteSpace(a.Signature) ? Ui.Muted("No signature", 12) : new TextBlock { Text = a.Signature, FontSize = 12, Foreground = Ui.R("TextSoft"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
                row.Children.Add(info); sigs.Children.Add(row);
            }
            if (P.Accounts.Count == 0) sigs.Children.Add(Ui.Muted("Add an account first.", 12.5));
            sigs.Children.Add(Ui.Muted("Each account's signature is added to new mail, replies and forwards from it, and swaps by itself when you pick another From account.", 11.5, 0));
            var card2 = Ui.Card(new StackPanel { Children = { Ui.Caps("Signatures"), new Border { Height = 10 }, sigs } }); card2.Margin = new Thickness(0, 12, 0, 0); sp.Children.Add(card2);
            return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }
        public static Window EditWindow(Controller c, Template t, bool isNew, Action<bool> done)
        {
            var win = Dialogs.Make("Template - Hallow Email", 520, c.Main);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(Ui.T(isNew ? "New template" : "Edit template", 16, true, null, 10));
            Func<string, FrameworkElement, FrameworkElement> line = (l, el) => { var s2 = new StackPanel { Margin = new Thickness(0, 0, 0, 10) }; var tl = Ui.Muted(l, 12); tl.Margin = new Thickness(0, 0, 0, 4); s2.Children.Add(tl); s2.Children.Add(el); AutomationProperties.SetName(el, l); return s2; };
            var name = Ui.Field(t.Name ?? ""); sp.Children.Add(line("Name (what the menu shows)", name));
            var subj = Ui.Field(t.Subject ?? ""); sp.Children.Add(line("Subject (optional - used when the email has none yet)", subj));
            var body = Ui.Field((t.Body ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n")); body.AcceptsReturn = true; body.TextWrapping = TextWrapping.Wrap; body.MinHeight = 140; Multi(body); body.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; body.MaxHeight = 320;
            sp.Children.Add(line("Text  ({first name} = the first recipient's first name)", body));
            var msg = Ui.Muted("", 12); msg.Foreground = Ui.R("Red"); sp.Children.Add(msg);
            var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Right }; bool ok = false;
            row.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            var save = Ui.Btn("Save template", () =>
            {
                if (string.IsNullOrWhiteSpace(body.Text)) { msg.Text = "Write the text first."; return; }
                lock (c.P) { t.Name = string.IsNullOrWhiteSpace(name.Text) ? Shorten(body.Text) : name.Text.Trim(); t.Subject = string.IsNullOrWhiteSpace(subj.Text) ? null : subj.Text.Trim(); t.Body = body.Text.Replace("\r\n", "\n").TrimEnd(); if (!c.P.Templates.Contains(t)) c.P.Templates.Add(t); }
                c.P.Save(); ok = true; win.Close();
            }, true); save.Margin = new Thickness(0); row.Children.Add(save);
            sp.Children.Add(row); win.Content = sp;
            win.Loaded += (s, e) => (isNew ? (Control)name : body).Focus();
            win.Closed += (s, e) => { if (done != null) done(ok); };
            return win;
        }
        // a multi-line field: text from the top (the Field style centres one line), a little air above and below
        public static void Multi(TextBox t)
        {
            t.VerticalContentAlignment = VerticalAlignment.Top; t.ApplyTemplate();
            var sv = t.Template == null ? null : t.Template.FindName("PART_ContentHost", t) as ScrollViewer;
            if (sv != null) { sv.VerticalAlignment = VerticalAlignment.Stretch; sv.Margin = new Thickness(0, 7, 0, 7); }
        }
        // a full-width row button for pick lists (Merge with..., Run now...)
        public static Button Row()
        {
            return new Button { Style = Ui.S("Head"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = Ui.R("PanelHi"), Margin = new Thickness(0, 0, 0, 4), Padding = new Thickness(4) };
        }
        public static string Shorten(string s) { var t = Regex.Replace(s ?? "", @"\s+", " ").Trim(); return t.Length > 40 ? t.Substring(0, 40) + "..." : t; }
        public static bool Edit(Window owner, Template t, bool isNew)
        {
            var c = Owner(owner); bool ok = false;
            var win = EditWindow(c, t, isNew, r => ok = r); if (owner != null && owner.IsVisible) { win.Owner = owner; win.WindowStartupLocation = WindowStartupLocation.CenterOwner; } win.ShowDialog();
            var mw = owner as MainWindow; if (ok && mw != null) { mw.Say("Template saved: " + t.Name + "."); if (mw.Page == "templates") mw.Show("templates"); }
            return ok;
        }
        static Controller Owner(Window w) { var mw = w as MainWindow; if (mw != null) return mw.c; var cw = w as ComposeWindow; return cw != null ? cw.C : null; }
        public static Window SignatureWindow(Controller c, Account a, Action<bool> done)
        {
            var win = Dialogs.Make("Signature - Hallow Email", 500, c.Main);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(Ui.T("Signature for " + a.Display, 16, true, null, 4));
            sp.Children.Add(Ui.Muted(a.Email + " - added under \"-- \" to new mail, replies and forwards from this account. Plain text; leave it empty for none.", 12, 10));
            var body = Ui.Field((a.Signature ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n")); body.AcceptsReturn = true; body.TextWrapping = TextWrapping.Wrap; body.MinHeight = 110; Multi(body); AutomationProperties.SetName(body, "Signature");
            sp.Children.Add(body);
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right }; bool ok = false;
            row.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            var save = Ui.Btn("Save signature", () => { a.Signature = string.IsNullOrWhiteSpace(body.Text) ? null : body.Text.Replace("\r\n", "\n").TrimEnd(); c.P.Save(); ok = true; win.Close(); }, true); save.Margin = new Thickness(0); row.Children.Add(save);
            sp.Children.Add(row); win.Content = sp;
            win.Loaded += (s, e) => body.Focus(); win.Closed += (s, e) => { if (done != null) done(ok); };
            return win;
        }
        public static void EditSignature(MainWindow w, Account a)
        {
            bool ok = false; var win = SignatureWindow(w.c, a, r => ok = r); win.Owner = w; win.WindowStartupLocation = WindowStartupLocation.CenterOwner; win.ShowDialog();
            if (ok) { w.Say("Signature saved for " + a.Display + "."); if (w.Page == "templates" || w.Page == "settings") w.Show(w.Page); }
        }
        // the reader's Quick reply: a reply that starts with the template (opens the editor - never sends by itself)
        public static void QuickReplyMenu(Button b, MainWindow w, MailItem m)
        {
            var c = w.c; var menu = new ContextMenu { PlacementTarget = b };
            List<Template> l; lock (c.P) l = c.P.Templates.ToList();
            foreach (var t in l.OrderByDescending(x => x.Used).ThenBy(x => x.Name))
            {
                var tt = t; var mi = new MenuItem { Header = t.Name, ToolTip = Shorten(t.Body) };
                mi.Click += (s, e) => { lock (c.P) tt.Used++; c.P.Save(); ComposeWindow.Reply(c, m, false, Templates.Fill(tt.Body, FirstOf(m))); };
                menu.Items.Add(mi);
            }
            if (l.Count > 0) menu.Items.Add(new Separator());
            var manage = new MenuItem { Header = "Manage templates..." }; manage.Click += (s, e) => w.Show("templates"); menu.Items.Add(manage);
            menu.IsOpen = true;
        }
        public static string FirstOf(MailItem m)
        {
            var n = (m.FromName ?? "").Trim(); if (n.Length == 0 || n.Contains("@")) return null;
            if (n.Contains(",")) n = n.Split(',')[1].Trim();
            return n.Split(' ')[0];
        }
    }
}
