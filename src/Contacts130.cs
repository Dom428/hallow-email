// Hallow Email 1.3 - contacts: an address book built from the mail you send and receive (kept encrypted in profile.bin), To / Cc / Bcc
// autocomplete, and the Contacts page with a contact card (recent mail with that person, write, edit, favourite, merge, delete).
// Learning: people you write to, and senders sorted into People (not newsletters, notifications, spam or no-reply addresses).
// A contact you deleted isn't added back by itself; one you edited keeps your name for them.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using MimeKit;

namespace HallowEmail
{
    [DataContract]
    public class Contact
    {
        [DataMember] public string Id;
        [DataMember] public string Name;
        [DataMember] public List<string> Emails = new List<string>();   // lower case; the first is the main one
        [DataMember] public bool Favourite;
        [DataMember] public string Note;
        [DataMember] public bool Edited;      // the user changed it: learning doesn't rename it
        [DataMember] public int Sent;         // mail you sent them
        [DataMember] public int Received;     // mail they sent you
        [DataMember] public string Last;      // newest mail either way (ISO, local)
        [DataMember] public string Added;
        // 1.6: synced address books (ContactSync160.cs) - the extra fields they carry, where this contact lives on each server, and edits to send
        [DataMember] public string Phone; [DataMember] public string Company; [DataMember] public string Photo;   // Photo: base64 JPEG / PNG (only with Settings > Contact photos)
        [DataMember] public List<ContactLink> Links = new List<ContactLink>();
        [DataMember] public bool Dirty; [DataMember] public string Updated;
        [DataMember] public string Birthday;   // 1.8: "yyyy-MM-dd" or "--MM-dd" (no year) - the Birthdays calendar (CalExtras180.cs)
        public string Email { get { return Emails != null && Emails.Count > 0 ? Emails[0] : ""; } }
        public string Shown { get { return string.IsNullOrWhiteSpace(Name) ? Email : Name; } }
        public DateTime LastWhen { get { DateTime d; return Last != null && DateTime.TryParse(Last, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d) ? d : DateTime.MinValue; } }
        public bool Has(string addr) { return addr != null && Emails.Any(e => string.Equals(e, addr.Trim(), StringComparison.OrdinalIgnoreCase)); }
    }

    public class ContactPick { public Contact Contact; public string Email; public ContactGroup Group;   // 1.6: a contact group to send to
        public string Text { get { return Group != null ? ContactGroups.Token(Group) : string.IsNullOrWhiteSpace(Contact.Name) ? Email : new MailboxAddress(Contact.Name, Email).ToString(); } } }

    public static class Contacts
    {
        static readonly Regex NoReply = new Regex(@"^(no-?reply|do-?not-?reply|donotreply|notifications?|notify|alerts?|mailer-daemon|postmaster|bounces?|news(letter)?|info-noreply|automated|unsubscribe)([@+._-]|$)", RegexOptions.IgnoreCase);
        public static bool Valid(string a) { return a != null && Regex.IsMatch(a.Trim(), @"^[^@\s,;<>""]+@[^@\s,;<>""]+\.[^@\s,;<>""]+$"); }
        static string CleanName(string name, string addr)
        {
            var n = (name ?? "").Trim().Trim('"', '\'').Trim();
            if (n.Length == 0 || n.Contains("@") || n.Equals(addr, StringComparison.OrdinalIgnoreCase)) return null;
            return n.Length > 80 ? n.Substring(0, 80) : n;
        }
        static HashSet<string> Mine(Profile p)
        {
            var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in p.Accounts) { if (a.Email != null) s.Add(a.Email); if (a.SendAs != null) foreach (var x in a.SendAs) s.Add(x); }
            return s;
        }
        public static Contact Find(Profile p, string addr) { if (string.IsNullOrEmpty(addr)) return null; lock (p) return p.Contacts.FirstOrDefault(c => c.Has(addr)); }
        public static Contact Get(Profile p, string id) { lock (p) return p.Contacts.FirstOrDefault(c => c.Id == id); }

        // one address seen in mail (sent = you wrote to them); returns the contact, or null when it isn't kept
        public static Contact Learn(Profile p, string addr, string name, bool sent, string when)
        {
            var a = (addr ?? "").Trim().ToLowerInvariant();
            if (!Valid(a)) return null;
            lock (p)
            {
                if (p.ContactsHidden.Contains(a) || Mine(p).Contains(a)) return null;
                if (!sent && NoReply.IsMatch(a)) return null;
                var c = p.Contacts.FirstOrDefault(x => x.Has(a));
                if (c == null) { c = new Contact { Id = Guid.NewGuid().ToString("N").Substring(0, 10), Emails = new List<string> { a }, Added = DateTime.Now.ToString("s") }; p.Contacts.Add(c); }
                var n = CleanName(name, a); if (n != null && !c.Edited) c.Name = n;
                if (sent) c.Sent++; else c.Received++;
                if (when != null && (c.Last == null || string.CompareOrdinal(when, c.Last) > 0)) c.Last = when;
                return c;
            }
        }
        public static void LearnReceived(Profile p, MailItem m)
        {
            if (m == null || string.IsNullOrEmpty(m.FromAddr) || (m.Category ?? "people") != "people" || m.Screened || !string.IsNullOrEmpty(m.ListUnsubscribe)) return;
            Learn(p, m.FromAddr, m.FromName, false, m.Date);
        }
        public static void LearnSent(Profile p, string to, string cc, string when)
        {
            foreach (var h in new[] { to, cc })
            {
                InternetAddressList l; if (string.IsNullOrWhiteSpace(h) || !InternetAddressList.TryParse(h, out l)) continue;
                foreach (var mb in l.Mailboxes) Learn(p, mb.Address, mb.Name, true, when);
            }
        }
        // the first start of 1.3: everything already in the cache (and everyone you've written to)
        public static int Rebuild(Profile p, MailStore store)
        {
            int before; lock (p) before = p.Contacts.Count;
            foreach (var a in p.Accounts.ToList())
            {
                var idx = store.Index(a.Id); Dictionary<string, string> roles; List<MailItem> items;
                lock (store.Lock) { roles = idx.Folders.ToDictionary(f => f.Name, f => f.Role); items = idx.Items.ToList(); }
                foreach (var m in items.OrderBy(i => i.Date))
                {
                    string r; roles.TryGetValue(m.Folder, out r);
                    if (r == "sent") LearnSent(p, m.To, m.Cc, m.Date);
                    else if (r != "junk" && r != "trash" && r != "drafts" && string.IsNullOrEmpty(m.SpamWhy)) LearnReceived(p, m);
                }
            }
            List<string> trusted; lock (p) trusted = p.Trusted.ToList();
            foreach (var t in trusted) if (Find(p, t) == null) Learn(p, t, null, true, null);
            lock (p) { p.ContactsBuilt = true; return p.Contacts.Count - before; }
        }

        // ---- autocomplete: favourites first, then the people you write to most, then the newest
        public static double Score(Contact c) { return (c.Favourite ? 100000 : 0) + c.Sent * 3 + c.Received + Math.Max(0, 60 - (DateTime.Now - c.LastWhen).TotalDays) / 10.0; }
        public static List<ContactPick> Suggest(Profile p, string typed, int max = 6, ICollection<string> skip = null)
        {
            var q = (typed ?? "").Trim().Trim('"').ToLowerInvariant(); var r = new List<ContactPick>();
            if (q.Length == 0) return r;
            r.AddRange(ContactGroups.Suggest(p, typed));   // 1.6: contact groups first
            List<Contact> all; lock (p) all = p.Contacts.ToList();
            foreach (var c in all.OrderByDescending(Score))
            {
                var name = (c.Name ?? "").ToLowerInvariant();
                bool byName = name.StartsWith(q) || Regex.Split(name, @"[\s.,'-]+").Any(w => w.Length > 0 && w.StartsWith(q));
                foreach (var e in c.Emails)
                {
                    if (skip != null && skip.Contains(e)) continue;
                    bool byMail = e.StartsWith(q) || e.Split('@', '.', '_', '-', '+').Any(w => w.Length > 0 && w.StartsWith(q));
                    if (byName || byMail) { r.Add(new ContactPick { Contact = c, Email = e }); if (byName) break; }
                }
                if (r.Count >= max) break;
            }
            return r.Take(max).ToList();
        }
        // addresses already in a To / Cc field
        public static HashSet<string> InField(string text)
        {
            var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Regex.Matches(text ?? "", @"[^\s<>,;""]+@[^\s<>,;""]+")) s.Add(m.Value.Trim().ToLowerInvariant());
            return s;
        }

        // ---- the card: recent mail with them (from them, or to them)
        public static List<MailItem> Recent(IEnumerable<MailItem> items, Contact c, int n)
        {
            var mails = c.Emails;
            return items.Where(i => mails.Any(e => string.Equals(i.FromAddr, e, StringComparison.OrdinalIgnoreCase) || (i.To ?? "").IndexOf(e, StringComparison.OrdinalIgnoreCase) >= 0 || (i.Cc ?? "").IndexOf(e, StringComparison.OrdinalIgnoreCase) >= 0))
                .GroupBy(i => i.Account + "|" + (i.MessageId ?? i.Key)).Select(g => g.First())
                .OrderByDescending(i => i.When).Take(n).ToList();
        }
        // ---- the same name twice ("Sam Lee" at home and at work): offered for merging
        public static List<List<Contact>> Duplicates(Profile p)
        {
            lock (p) return p.Contacts.Where(c => (c.Name ?? "").Trim().Length > 2).GroupBy(c => Regex.Replace(c.Name.Trim().ToLowerInvariant(), @"\s+", " ")).Where(g => g.Count() > 1).Select(g => g.ToList()).ToList();
        }
        public static void Merge(Profile p, Contact keep, Contact other)
        {
            if (keep == null || other == null || keep == other) return;
            lock (p)
            {
                foreach (var e in other.Emails) if (!keep.Has(e)) keep.Emails.Add(e);
                if (string.IsNullOrWhiteSpace(keep.Name)) keep.Name = other.Name;
                keep.Favourite |= other.Favourite; keep.Edited = true;
                if (!string.IsNullOrWhiteSpace(other.Note)) keep.Note = string.IsNullOrWhiteSpace(keep.Note) ? other.Note : keep.Note + "\n" + other.Note;
                keep.Sent += other.Sent; keep.Received += other.Received;
                // 1.6: the merged contact is sent to its address books; the other one's server copies go
                if (other.Links != null) p.ContactDeletes.AddRange(other.Links.Where(l => keep.Links == null || !keep.Links.Any(k => k.Account == l.Account && k.Book == l.Book && k.RemoteId == l.RemoteId)));
                if (string.IsNullOrWhiteSpace(keep.Phone)) keep.Phone = other.Phone; if (string.IsNullOrWhiteSpace(keep.Company)) keep.Company = other.Company; if (keep.Photo == null) keep.Photo = other.Photo;
                keep.Dirty = true; keep.Updated = DateTime.UtcNow.ToString("o");
                if (other.Last != null && (keep.Last == null || string.CompareOrdinal(other.Last, keep.Last) > 0)) keep.Last = other.Last;
                p.Contacts.Remove(other);
            }
        }
        public static void Delete(Profile p, Contact c)
        {
            lock (p) { p.Contacts.Remove(c); foreach (var e in c.Emails) if (!p.ContactsHidden.Contains(e)) p.ContactsHidden.Add(e); if (c.Links != null) p.ContactDeletes.AddRange(c.Links); }   // 1.6: and from its address books
        }
        // add / edit by hand: returns an error, or null
        public static string Save(Profile p, Contact c, string name, string emails, string note, bool fav)
        {
            var list = (emails ?? "").Split(',', ';', '\n', ' ').Select(x => x.Trim().Trim('<', '>').ToLowerInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (list.Count == 0) return "Give them at least one email address.";
            var bad = list.FirstOrDefault(x => !Valid(x)); if (bad != null) return "\"" + bad + "\" isn't an email address.";
            lock (p)
            {
                var clash = p.Contacts.FirstOrDefault(x => x != c && list.Any(x.Has));
                if (clash != null) return list.First(clash.Has) + " already belongs to " + clash.Shown + " - use Merge instead.";
                c.Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim(); c.Emails = list; c.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(); c.Favourite = fav; c.Edited = true;
                c.Dirty = true; c.Updated = DateTime.UtcNow.ToString("o");   // 1.6: sent to its address book at the next sync
                if (c.Id == null) c.Id = Guid.NewGuid().ToString("N").Substring(0, 10);
                if (c.Added == null) c.Added = DateTime.Now.ToString("s");
                if (!p.Contacts.Contains(c)) p.Contacts.Add(c);
                foreach (var e in list) p.ContactsHidden.Remove(e);
            }
            return null;
        }
    }

    // ---------------- To / Cc / Bcc autocomplete: a suggestion list under the field (an overlay in the window - it shows up in --snap
    // pictures too). Up / Down pick, Enter or Tab adds, Esc closes; a click adds. Screen readers hear how many suggestions there are.
    public class AutoComplete
    {
        readonly TextBox box; readonly Canvas layer; readonly Func<string, ICollection<string>, List<ContactPick>> source;
        readonly Border pop; readonly StackPanel rows; List<ContactPick> picks = new List<ContactPick>(); int sel = -1; bool setting;
        public bool Open { get { return pop.Visibility == Visibility.Visible; } }
        public List<ContactPick> Picks { get { return picks; } }
        public AutoComplete(TextBox box, Canvas layer, Func<string, ICollection<string>, List<ContactPick>> source)
        {
            this.box = box; this.layer = layer; this.source = source;
            rows = new StackPanel();
            pop = new Border { Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(4), Child = rows, Visibility = Visibility.Collapsed,
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = Program.Light ? 0.18 : 0.45, Color = Colors.Black } };
            AutomationProperties.SetName(pop, "Suggestions");
            layer.Children.Add(pop);
            AutomationProperties.SetHelpText(box, "Type a name or address; suggestions from your contacts appear below. Up and Down choose, Enter adds.");
            box.TextChanged += (s, e) => { if (!setting) Refresh(); };
            box.PreviewKeyDown += Key;
            box.LostKeyboardFocus += (s, e) => box.Dispatcher.BeginInvoke(new Action(() => { if (!box.IsKeyboardFocusWithin) Hide(); }), System.Windows.Threading.DispatcherPriority.Input);
            layer.LayoutUpdated += (s, e) => Place();
        }
        // the part being typed: from the last comma before the caret to the next comma
        public static void Token(string text, int caret, out int start, out int end)
        {
            caret = Math.Max(0, Math.Min(caret, text.Length));
            start = text.LastIndexOfAny(new[] { ',', ';' }, Math.Max(0, caret - 1)); start = caret == 0 ? 0 : start + 1;
            end = text.IndexOfAny(new[] { ',', ';' }, caret); if (end < 0) end = text.Length;
        }
        public static string Insert(string text, int caret, string pick, out int newCaret)
        {
            int s, e; Token(text, caret, out s, out e);
            var before = text.Substring(0, s).TrimEnd(); var after = text.Substring(e).TrimStart(',', ';', ' ');
            var head = before.Length == 0 ? "" : before + " ";
            var r = head + pick + ", "; newCaret = r.Length; return r + after;
        }
        public void Refresh() { RefreshFor(box.Text, box.CaretIndex); }
        public void RefreshFor(string text, int caret)
        {
            int s, e; Token(text, caret, out s, out e);
            var typed = text.Substring(s, Math.Max(0, Math.Min(caret, text.Length) - s)).Trim();
            picks = typed.Length == 0 || typed.Contains("@") && typed.EndsWith(">") ? new List<ContactPick>() : source(typed, Contacts.InField(text));
            sel = picks.Count > 0 ? 0 : -1; Draw();
        }
        void Draw()
        {
            rows.Children.Clear();
            if (picks.Count == 0) { Hide(); return; }
            for (int i = 0; i < picks.Count; i++)
            {
                var p = picks[i]; var ii = i;
                var dp = new DockPanel();
                var init = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = Ui.R("PanelHi"), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = p.Contact.Shown.Substring(0, 1).ToUpperInvariant(), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("TextSoft"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                dp.Children.Add(init);
                if (p.Contact.Favourite) { var st = Icons.Make("star", 11, Ui.R("Amber")); st.Margin = new Thickness(8, 0, 2, 0); DockPanel.SetDock(st, Dock.Right); dp.Children.Add(st); }
                var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                t.Children.Add(new TextBlock { Text = p.Contact.Shown, FontWeight = FontWeights.SemiBold, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
                if (!string.IsNullOrWhiteSpace(p.Contact.Name)) t.Children.Add(new TextBlock { Text = p.Email, FontSize = 11.5, Foreground = Ui.R("Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
                dp.Children.Add(t);
                var row = new Border { Child = dp, Padding = new Thickness(8, 5, 8, 5), CornerRadius = new CornerRadius(10), Background = i == sel ? Ui.R("RowSel") : Brushes.Transparent, Cursor = Cursors.Hand };
                AutomationProperties.SetName(row, p.Contact.Shown + (string.IsNullOrWhiteSpace(p.Contact.Name) ? "" : ", " + p.Email) + (p.Contact.Favourite ? ", favourite" : ""));
                row.MouseEnter += (s, e) => { if (sel != ii) { sel = ii; Draw(); } };
                row.PreviewMouseLeftButtonDown += (s, e) => { e.Handled = true; Accept(ii); };
                rows.Children.Add(row);
            }
            pop.Visibility = Visibility.Visible; Place();
            AutomationProperties.SetItemStatus(box, picks.Count + " suggestion" + (picks.Count == 1 ? "" : "s"));
        }
        void Place()
        {
            if (pop.Visibility != Visibility.Visible || !box.IsVisible && !Snap.On || PresentationSource.FromVisual(box) == null && !Snap.On) return;
            try
            {
                var pt = box.TranslatePoint(new Point(0, box.ActualHeight + 4), layer);
                if (Math.Abs(Canvas.GetLeft(pop) - pt.X) > 0.5 || double.IsNaN(Canvas.GetLeft(pop))) Canvas.SetLeft(pop, pt.X);
                if (Math.Abs(Canvas.GetTop(pop) - pt.Y) > 0.5 || double.IsNaN(Canvas.GetTop(pop))) Canvas.SetTop(pop, pt.Y);
                var w = Math.Max(260, Math.Min(box.ActualWidth, 460)); if (Math.Abs(pop.Width - w) > 0.5 || double.IsNaN(pop.Width)) pop.Width = w;
            }
            catch (InvalidOperationException) { }
        }
        public void PlaceForSnap() { if (pop.Visibility != Visibility.Visible) return; try { var pt = box.TranslatePoint(new Point(0, box.ActualHeight + 4), layer); Canvas.SetLeft(pop, pt.X); Canvas.SetTop(pop, pt.Y); pop.Width = Math.Max(260, Math.Min(box.ActualWidth, 460)); } catch (InvalidOperationException) { } }
        public void Hide() { pop.Visibility = Visibility.Collapsed; picks = new List<ContactPick>(); sel = -1; AutomationProperties.SetItemStatus(box, ""); }
        void Key(object s, KeyEventArgs e)
        {
            if (!Open) return;
            if (e.Key == System.Windows.Input.Key.Down) { sel = (sel + 1) % picks.Count; Draw(); e.Handled = true; }
            else if (e.Key == System.Windows.Input.Key.Up) { sel = (sel - 1 + picks.Count) % picks.Count; Draw(); e.Handled = true; }
            else if ((e.Key == System.Windows.Input.Key.Enter || e.Key == System.Windows.Input.Key.Tab) && sel >= 0) { Accept(sel); e.Handled = true; }
            else if (e.Key == System.Windows.Input.Key.Escape) { Hide(); e.Handled = true; }
        }
        public void Accept(int i)
        {
            if (i < 0 || i >= picks.Count) return;
            int caret; var t = Insert(box.Text, box.CaretIndex, picks[i].Text, out caret);
            setting = true; box.Text = t; box.CaretIndex = Math.Min(caret, t.Length); setting = false;
            Hide(); box.Focus();
        }
    }

    // ---------------- the Contacts page and its card
    public static class ContactsPage
    {
        public static string SelectedId, Filter = "";
        public static FrameworkElement Build(MainWindow w)
        {
            var c = w.c; var P = c.P;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 300, MaxWidth = 420 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            // the list
            var left = new DockPanel();
            var top = new StackPanel { Margin = new Thickness(16, 16, 16, 6) };
            var title = new DockPanel();
            var add = Ui.IconBtn("New contact", () => Edit(w, new Contact(), true)); add.Margin = new Thickness(0); DockPanel.SetDock(add, Dock.Right); title.Children.Add(add);
            var grp = Ui.IconBtn("Groups...", () => ContactGroupsUi.Manage(w), "Contact groups you can send to in one go"); grp.Margin = new Thickness(0); DockPanel.SetDock(grp, Dock.Right); title.Children.Add(grp);   // 1.6
            var tt = Ui.T("Contacts", 18, true); tt.VerticalAlignment = VerticalAlignment.Center; title.Children.Add(tt);
            top.Children.Add(title);
            top.Children.Add(Ui.Muted("Built from the mail you send and receive. Kept encrypted on this PC.", 11.5, 0));
            var search = new TextBox { Text = Filter, Style = Ui.S("Search"), Margin = new Thickness(0, 12, 0, 8) }; AutomationProperties.SetName(search, "Search contacts");
            var mag = Icons.Make("magnifying-glass", 13, Ui.R("Muted")); mag.HorizontalAlignment = HorizontalAlignment.Left; mag.Margin = new Thickness(12, 12, 0, 0); mag.VerticalAlignment = VerticalAlignment.Center; mag.IsHitTestVisible = false;
            var hint = new TextBlock { Text = "Search contacts", Foreground = Ui.R("Muted"), FontSize = 13, Margin = new Thickness(34, 12, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Visibility = string.IsNullOrEmpty(Filter) ? Visibility.Visible : Visibility.Collapsed };
            top.Children.Add(new Grid { Children = { search, hint, mag } });
            DockPanel.SetDock(top, Dock.Top); left.Children.Add(top);
            var list = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            left.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            grid.Children.Add(left);
            var card = new Border { Background = Ui.R("Panel") }; Grid.SetColumn(card, 1); grid.Children.Add(card);
            Action fill = null;
            fill = () =>
            {
                list.Children.Clear();
                List<Contact> all; lock (P) all = P.Contacts.ToList();
                var q = (Filter ?? "").Trim().ToLowerInvariant();
                var shown = all.Where(x => q.Length == 0 || (x.Name ?? "").ToLowerInvariant().Contains(q) || x.Emails.Any(e => e.Contains(q)) || (x.Note ?? "").ToLowerInvariant().Contains(q))
                    .OrderByDescending(x => x.Favourite).ThenBy(x => x.Shown, StringComparer.CurrentCultureIgnoreCase).ToList();
                if (q.Length == 0)
                    foreach (var d in Contacts.Duplicates(P).Take(2))
                    {
                        var dd = d; var box = new StackPanel();
                        box.Children.Add(Ui.T(d[0].Name + " is here " + d.Count + " times (" + string.Join(", ", d.Select(x => x.Email)) + ").", 12, false, Ui.R("Text")));
                        var b = Ui.Ghost("Merge them", () => { foreach (var x in dd.Skip(1)) Contacts.Merge(P, dd[0], x); P.Save(); SelectedId = dd[0].Id; w.Say("Merged into one contact: " + dd[0].Shown + "."); w.Show("contacts"); }); b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(-10, 4, 0, 0);
                        box.Children.Add(b);
                        list.Children.Add(new Border { Child = box, Background = Ui.R("Panel"), Padding = new Thickness(14, 10, 14, 8), Margin = new Thickness(16, 0, 16, 8), CornerRadius = new CornerRadius(16) });
                    }
                if (shown.Count == 0) { var m = Ui.Muted(all.Count == 0 ? "No contacts yet. They appear as you write to people and get mail from them - or add one with +." : "Nobody matches that.", 12.5); m.Margin = new Thickness(16, 12, 16, 0); list.Children.Add(m); }
                bool favHead = false, restHead = false;
                foreach (var x in shown)
                {
                    if (x.Favourite && !favHead) { favHead = true; list.Children.Add(Head("Favourites")); }
                    if (!x.Favourite && favHead && !restHead) { restHead = true; list.Children.Add(Head("Everyone")); }
                    list.Children.Add(Row(w, x, () => { SelectedId = x.Id; fill(); }));
                }
                var cur = shown.FirstOrDefault(x => x.Id == SelectedId) ?? (SelectedId == null ? shown.FirstOrDefault() : all.FirstOrDefault(x => x.Id == SelectedId)) ?? shown.FirstOrDefault();
                if (cur != null && SelectedId == null) SelectedId = cur.Id;
                card.Child = cur == null ? Empty() : Card(w, cur);
            };
            search.TextChanged += (s, e) => { Filter = search.Text; hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; fill(); };
            fill();
            return grid;
        }
        static TextBlock Head(string t) { var h = Ui.Caps(t); h.Margin = new Thickness(20, 10, 16, 4); return h; }
        static FrameworkElement Empty()
        {
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var ic = Icons.Make("users", 42, Ui.R("Faint")); ic.Margin = new Thickness(0, 0, 0, 12); sp.Children.Add(ic);
            sp.Children.Add(new TextBlock { Text = "Pick someone to see their card", Foreground = Ui.R("Muted"), HorizontalAlignment = HorizontalAlignment.Center });
            return sp;
        }
        static Border Avatar(string shown, double size)
        {
            return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Ui.R("PanelHi"), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = string.IsNullOrEmpty(shown) ? "?" : shown.Substring(0, 1).ToUpperInvariant(), FontSize = size * 0.42, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("TextSoft"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        }
        static FrameworkElement Row(MainWindow w, Contact x, Action pick)
        {
            bool sel = x.Id == SelectedId;
            var dp = new DockPanel { Margin = new Thickness(12, 8, 12, 8) };
            var av = Avatar(x.Shown, 30); av.Margin = new Thickness(0, 0, 12, 0); dp.Children.Add(av);
            if (x.Favourite) { var st = Icons.Make("star", 11, Ui.R("Amber")); st.Margin = new Thickness(8, 0, 0, 0); DockPanel.SetDock(st, Dock.Right); dp.Children.Add(st); }
            var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            t.Children.Add(new TextBlock { Text = x.Shown, FontSize = 13, FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis });
            if (!string.IsNullOrWhiteSpace(x.Name)) t.Children.Add(new TextBlock { Text = x.Email + (x.Emails.Count > 1 ? "  +" + (x.Emails.Count - 1) : ""), FontSize = 11.5, Foreground = Ui.R("Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
            dp.Children.Add(t);
            var b = new Button { Style = Ui.S("Head"), Content = dp, HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(8, 1, 8, 1), Padding = new Thickness(0) };
            if (sel) b.Background = Ui.R("RowSel");
            AutomationProperties.SetName(b, x.Shown + (x.Favourite ? ", favourite" : ""));
            b.Click += (s, e) => pick();
            return b;
        }
        public static FrameworkElement Card(MainWindow w, Contact x)
        {
            var c = w.c; var P = c.P;
            var sp = new StackPanel { Margin = new Thickness(28, 22, 28, 24) };
            var head = new DockPanel();
            var av0 = Avatar(x.Shown, 56); av0.Margin = new Thickness(0, 0, 16, 0); var av = ContactGroupsUi.Photo(x, av0, 56); head.Children.Add(av);   // 1.6: a synced photo
            var fav = Ui.IconBtn(x.Favourite ? "Remove from favourites" : "Add to favourites", () => { lock (P) x.Favourite = !x.Favourite; x.Edited = true; P.Save(); w.Show("contacts"); });
            fav.Foreground = Ui.R(x.Favourite ? "Amber" : "Muted"); fav.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(fav, Dock.Right); head.Children.Add(fav);
            if (x.Emails.Count > 0) { var vip = Vips.Star(w, x.Emails[0], x.Shown, () => w.Show("contacts")); vip.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(vip, Dock.Right); head.Children.Add(vip); }   // 1.9: VIP
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(new TextBlock { Text = x.Shown, FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            foreach (var e in x.Emails) names.Children.Add(new TextBox { Text = e, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Ui.R("Muted"), FontSize = 12.5, Padding = new Thickness(0) });
            head.Children.Add(names);
            sp.Children.Add(head);
            // how much mail goes each way
            var stats = new List<string>();
            if (x.Sent > 0) stats.Add("You wrote " + Times(x.Sent)); if (x.Received > 0) stats.Add("they wrote " + Times(x.Received));
            if (x.LastWhen != DateTime.MinValue) stats.Add("last mail " + MainWindow.When(x.LastWhen));
            if (stats.Count > 0) { var s0 = string.Join("  -  ", stats); sp.Children.Add(Ui.Muted(char.ToUpperInvariant(s0[0]) + s0.Substring(1), 12, 0)); ((FrameworkElement)sp.Children[sp.Children.Count - 1]).Margin = new Thickness(72, 8, 0, 0); }
            ContactGroupsUi.CardExtras(sp, c, x);   // 1.6: phone, company, which address books
            if (!string.IsNullOrWhiteSpace(x.Note)) { var n = Ui.T(x.Note, 12.5, false, Ui.R("TextSoft")); n.Margin = new Thickness(72, 8, 0, 0); sp.Children.Add(n); }
            var acts = new WrapPanel { Margin = new Thickness(66, 14, 0, 6) };
            acts.Children.Add(Ui.Btn("Write email", () => c.Compose(new ContactPick { Contact = x, Email = x.Email }.Text)));
            acts.Children.Add(Ui.Ghost("Edit", () => Edit(w, x, false)));
            acts.Children.Add(Ui.Ghost("Merge...", () => MergeWith(w, x)));
            acts.Children.Add(Ui.Ghost("Show all mail", () => ShowMail(w, x, null)));
            if (x.Emails.Count > 0) acts.Children.Add(Ui.Ghost("Clean up mail...", () => CleanupDialog.Open(w, x.Email, x.Shown), "Archive or trash their mail in one go (asks first, can be undone)"));   // 1.5
            acts.Children.Add(Ui.Danger("Delete", () =>
            {
                if (!Dialogs.Confirm(w, "Delete " + x.Shown + " from your contacts?", "Your mail with them stays. Hallow Email won't add them back by itself - add them again with + if you change your mind.", "Delete", true)) return;
                Contacts.Delete(P, x); P.Save(); SelectedId = null; w.Say(x.Shown + " was removed from your contacts."); w.Show("contacts");
            }));
            sp.Children.Add(acts);
            // recent mail
            var recent = Contacts.Recent(c.Store.All(), x, 12);
            var cap = Ui.Caps("Recent mail with " + (string.IsNullOrWhiteSpace(x.Name) ? "them" : x.Name.Split(' ')[0])); cap.Margin = new Thickness(0, 18, 0, 6); sp.Children.Add(cap);
            if (recent.Count == 0) sp.Children.Add(Ui.Muted("Nothing in the mail on this PC yet.", 12, 0));
            bool many = P.Accounts.Count > 1;
            foreach (var m in recent)
            {
                var mm = m; bool fromThem = x.Has(m.FromAddr);
                var dp = new DockPanel();
                var d = new TextBlock { Text = MainWindow.When(m.When), FontSize = 11.5, Foreground = Ui.R("Muted"), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(d, Dock.Right); dp.Children.Add(d);
                var ic = Icons.Make(fromThem ? "inbox" : "paper-plane", 12, Ui.R("Muted")); ic.Margin = new Thickness(0, 0, 10, 0); ic.VerticalAlignment = VerticalAlignment.Center; ic.ToolTip = fromThem ? "From them" : "From you"; dp.Children.Add(ic);
                var t = new StackPanel();
                t.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(m.Subject) ? "(no subject)" : m.Subject, FontSize = 12.5, FontWeight = m.Seen ? FontWeights.Normal : FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                var acc = P.Find(m.Account);
                var sub = (m.Preview ?? "") ; if (many && acc != null) sub = acc.Display + "  -  " + sub;
                if (sub.Length > 0) t.Children.Add(new TextBlock { Text = sub, FontSize = 11.5, Foreground = Ui.R("Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
                dp.Children.Add(t);
                var b = new Button { Style = Ui.S("Head"), Content = dp, HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(-8, 0, -8, 2), Padding = new Thickness(8, 6, 8, 6) };
                AutomationProperties.SetName(b, (fromThem ? "From them: " : "From you: ") + (m.Subject ?? "") + ", " + MainWindow.When(m.When));
                b.Click += (s, e) => ShowMail(w, x, mm);
                sp.Children.Add(b);
            }
            return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }
        static string Times(int n) { return n == 1 ? "once" : n == 2 ? "twice" : n + " times"; }
        // mail with them: the inbox's search ("with:" = from, to or cc), opened at one message when asked
        public static void ShowMail(MainWindow w, Contact x, MailItem open)
        {
            var e = open == null ? x.Email : x.Emails.FirstOrDefault(a => string.Equals(open.FromAddr, a, StringComparison.OrdinalIgnoreCase) || (open.To ?? "").IndexOf(a, StringComparison.OrdinalIgnoreCase) >= 0 || (open.Cc ?? "").IndexOf(a, StringComparison.OrdinalIgnoreCase) >= 0) ?? x.Email;
            w.Query = "with:" + e; w.Tab = "all"; w.Show("inbox");
            if (open == null) return;
            var cv = w.Conversations().FirstOrDefault(v => v.Items.Any(i => i.Key == open.Key));
            if (cv != null) w.Open(cv.Items.First(i => i.Key == open.Key), cv);
        }
        // the reader's sender: their card (added first when they aren't a contact yet - after asking)
        public static void OpenFor(MainWindow w, string addr, string name)
        {
            var c = w.c; var x = Contacts.Find(c.P, addr);
            if (x == null)
            {
                x = new Contact { Name = name, Emails = new List<string> { (addr ?? "").ToLowerInvariant() } };
                if (!Edit(w, x, true)) return;
            }
            SelectedId = x.Id; Filter = ""; w.Show("contacts");
        }
        public static Window EditWindow(Controller c, Contact x, bool isNew, Action<bool> done)
        {
            var win = Dialogs.Make("Contact - Hallow Email", 480, c.Main);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(Ui.T(isNew ? "New contact" : "Edit " + x.Shown, 16, true, null, 10));
            Func<string, FrameworkElement, FrameworkElement> line = (l, el) => { var s2 = new StackPanel { Margin = new Thickness(0, 0, 0, 10) }; var t = Ui.Muted(l, 12); t.Margin = new Thickness(0, 0, 0, 4); s2.Children.Add(t); s2.Children.Add(el); AutomationProperties.SetName(el, l); return s2; };
            var name = Ui.Field(x.Name ?? ""); sp.Children.Add(line("Name", name));
            var mails = Ui.Field(string.Join(", ", x.Emails)); sp.Children.Add(line("Email addresses (the first is the main one; separate with commas)", mails));
            var note = Ui.Field(x.Note ?? ""); note.AcceptsReturn = true; note.TextWrapping = TextWrapping.Wrap; note.MinHeight = 60; TemplatesPage.Multi(note); sp.Children.Add(line("Note (only on this PC)", note));
            var bday = Ui.Field(x.Birthday ?? ""); sp.Children.Add(line("Birthday (optional, like 1990-05-12 or --05-12 without the year)", bday));   // 1.8
            var fav = Ui.Switch("Favourite - first in suggestions and the list", x.Favourite, null); sp.Children.Add(fav);
            var msg = Ui.Muted("", 12); msg.Foreground = Ui.R("Red"); msg.Margin = new Thickness(0, 6, 0, 0); sp.Children.Add(msg);
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            bool ok = false;
            row.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            var save = Ui.Btn("Save contact", () => { string bd = null; if (!string.IsNullOrWhiteSpace(bday.Text)) { bd = CalExtras.Birthday(bday.Text); if (bd == null) { msg.Text = "That birthday isn't a date - use 1990-05-12 or --05-12."; return; } } var err =Contacts.Save(c.P, x, name.Text, mails.Text, note.Text, fav.IsChecked == true); if (err != null) { msg.Text = err; return; } if (x.Birthday != bd) { x.Birthday = bd; x.Dirty = true; } c.P.Save(); ok = true; win.Close(); }, true); save.Margin = new Thickness(0); row.Children.Add(save);
            sp.Children.Add(row); win.Content = sp;
            win.Loaded += (s, e) => (isNew && string.IsNullOrEmpty(x.Name) ? name : name).Focus();
            win.Closed += (s, e) => { if (done != null) done(ok); };
            return win;
        }
        public static bool Edit(MainWindow w, Contact x, bool isNew)
        {
            bool ok = false; var win = EditWindow(w.c, x, isNew, r => ok = r); win.Owner = w; win.WindowStartupLocation = WindowStartupLocation.CenterOwner; win.ShowDialog();
            if (ok) { SelectedId = x.Id; w.Say("Saved " + x.Shown + "."); if (w.Page == "contacts") w.Show("contacts"); }
            return ok;
        }
        public static Window MergeWindow(Controller c, Contact x, Action<Contact> picked)
        {
            var win = Dialogs.Make("Merge - Hallow Email", 460, c.Main);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(Ui.T("Merge " + x.Shown + " with...", 15, true, null, 6));
            sp.Children.Add(Ui.Muted("Their addresses, notes and counts join " + x.Shown + "'s card; the other card goes away. Your mail isn't touched.", 12, 10));
            List<Contact> others; lock (c.P) others = c.P.Contacts.Where(o => o != x).ToList();
            var first = (x.Name ?? "").Split(' ')[0].ToLowerInvariant();
            var list = new StackPanel(); Contact pick = null;
            foreach (var o in others.OrderByDescending(o => first.Length > 1 && (o.Name ?? "").ToLowerInvariant().StartsWith(first)).ThenBy(o => o.Shown, StringComparer.CurrentCultureIgnoreCase).Take(200))
            {
                var oo = o; var b = TemplatesPage.Row();
                var dp = new DockPanel(); var e = Ui.Muted(o.Email, 11.5); e.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(e, Dock.Right); dp.Children.Add(e); dp.Children.Add(new TextBlock { Text = o.Shown, TextTrimming = TextTrimming.CharacterEllipsis });
                b.Content = dp; AutomationProperties.SetName(b, o.Shown + ", " + o.Email);
                b.Click += (s, ev) => { pick = oo; win.Close(); }; list.Children.Add(b);
            }
            if (others.Count == 0) list.Children.Add(Ui.Muted("There's nobody else to merge with yet.", 12.5));
            sp.Children.Add(new ScrollViewer { Content = list, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right }; var cn = Ui.Btn("Cancel", () => win.Close()); cn.Margin = new Thickness(0); row.Children.Add(cn); sp.Children.Add(row);
            win.Content = sp; win.Closed += (s, e) => { if (picked != null) picked(pick); };
            return win;
        }
        static void MergeWith(MainWindow w, Contact x)
        {
            Contact pick = null; var win = MergeWindow(w.c, x, p => pick = p); win.Owner = w; win.WindowStartupLocation = WindowStartupLocation.CenterOwner; win.ShowDialog();
            if (pick == null) return;
            if (!Dialogs.Confirm(w, "Merge " + pick.Shown + " into " + x.Shown + "?", "One card with " + string.Join(", ", x.Emails.Concat(pick.Emails).Distinct()) + ".", "Merge", false)) return;
            Contacts.Merge(w.c.P, x, pick); w.c.P.Save(); SelectedId = x.Id; w.Say("Merged."); w.Show("contacts");
        }
    }
}
