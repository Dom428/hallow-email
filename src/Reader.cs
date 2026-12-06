// Hallow Email - the reading pane. HTML mail is cleaned first (Privacy.cs) and then shown in a locked-down Microsoft Edge WebView2:
// scripts off, no context-menu "inspect", no autofill, every network request refused except https images you allowed for that sender
// (and never a tracker), links never navigate inside it - a click asks first and opens your browser. Without WebView2 (or with
// Settings > "Always show mail as text") a plain-text view is used. Phishing hints, the privacy bar and attachment flags sit above it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace HallowEmail
{
    public partial class Reader : IDisposable
    {
        readonly MainWindow w; readonly Controller c;
        public readonly DockPanel Root = new DockPanel();
        MailItem item; BodyView body; CleanHtml clean; bool remoteOk; List<MailItem> conversation;
        public MailItem Item { get { return item; } }      // 1.5: save / print / the shortcuts
        public BodyView Body { get { return body; } }
        public List<MailItem> Conversation { get { return conversation ?? (item == null ? new List<MailItem>() : new List<MailItem> { item }); } }
        WebView2 web; bool webReady; static bool? webAvailable; static CoreWebView2Environment env;
        public string LastHtml;   // tests / snap
        ScrollViewer notes;
        public Reader(MainWindow w)
        {
            this.w = w; c = w.c;
            Root.Background = Ui.R("Panel");   // the reader sits on the lighter surface (no line between it and the list)
            Root.SizeChanged += (s, e) => { if (notes != null) notes.MaxHeight = Math.Max(300, Root.ActualHeight * 0.62); };
            Root.Children.Add(Empty());
        }
        FrameworkElement Empty()
        {
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var ic = Icons.Make("envelope-open", 42, Ui.R("Faint")); ic.Margin = new Thickness(0, 0, 0, 12); sp.Children.Add(ic);
            sp.Children.Add(new TextBlock { Text = "Pick a message to read it", Foreground = Ui.R("Muted"), HorizontalAlignment = HorizontalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = "Remote images and trackers stay blocked until you allow them.", Foreground = Ui.R("Muted"), FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
            return sp;
        }
        public static bool WebView2Available()
        {
            if (webAvailable.HasValue) return webAvailable.Value;
            try { webAvailable = !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); } catch { webAvailable = false; }
            return webAvailable.Value;
        }

        public void Show(MailItem m, List<MailItem> conv)
        {
            item = m; body = null; clean = null; conversation = conv;
            string err; body = c.E.Open(m, out err);
            if (body == null) { Root.Children.Clear(); Root.Children.Add(Ui.Muted(err ?? "Couldn't open it.", 12.5, 0)); ((FrameworkElement)Root.Children[0]).Margin = new Thickness(24); return; }
            m = c.Store.Find(m.Key) ?? m; item = m;
            bool first; lock (c.P) first = c.P.Known.Count(k => k == (m.FromAddr ?? "").ToLowerInvariant()) == 0 || c.Store.All().Count(i => string.Equals(i.FromAddr, m.FromAddr, StringComparison.OrdinalIgnoreCase)) <= 1;
            lock (c.P) remoteOk = m.FromAddr != null && c.P.ImageSenders.Contains(m.FromAddr.ToLowerInvariant());
            Build(m, conv, first);
        }

        void Build(MailItem m, List<MailItem> conv, bool firstTime)
        {
            Root.Children.Clear();
            var top = new StackPanel { Margin = new Thickness(24, 14, 24, 8) };
            // actions (1.2): Reply / Reply all / Forward as quiet text buttons on the left; Archive, Delete, Snooze and the More menu
            // as icon buttons on the right. Spam, labels, moving and the rest are in More; the star sits next to the subject.
            bool inJunk = w.Page == "spam" || !string.IsNullOrEmpty(m.SpamWhy) && m.Folder.ToLowerInvariant().Contains("junk") || m.Folder.ToLowerInvariant().Contains("spam");
            var bar = new DockPanel { Margin = new Thickness(-10, 0, -8, 12) };
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top }; DockPanel.SetDock(right, Dock.Right);
            right.Children.Add(Ui.IconBtn("Archive", () => Act(() => c.E.Archive(m)), "Archive (E)"));
            right.Children.Add(Ui.IconBtn("Delete", () => Act(() => c.E.Trash(m)), "Delete - to Trash (Del)"));
            var snooze = Ui.IconBtn("Snooze", null, "Snooze"); snooze.Click += (s, e) => SnoozeMenu(snooze, m); right.Children.Add(snooze);
            var more = Ui.IconBtn("More actions", null); more.Click += (s, e) => MoreMenu(more, m, inJunk); right.Children.Add(more);
            if (!PoppedOut) right.Children.Add(Ui.IconBtn("Pop out", () => WindowsUi.PopOut(w, m, conv), "Open in its own window (Shift+Enter)"));   // 1.6
            bar.Children.Add(right);
            var acts = new WrapPanel();
            acts.Children.Add(Ui.Ghost("Reply", () => ComposeWindow.Reply(c, m, false), "Reply (Ctrl+R)"));
            acts.Children.Add(Ui.Ghost("Reply all", () => ComposeWindow.Reply(c, m, true)));
            acts.Children.Add(Ui.Ghost("Forward", () => ComposeWindow.Forward(c, m, body)));
            var qr = Ui.Ghost("Quick reply", null, "Reply with one of your templates"); qr.Click += (s, e) => TemplatesPage.QuickReplyMenu(qr, w, m); acts.Children.Add(qr);   // 1.3
            if (!string.IsNullOrEmpty(m.ListUnsubscribe))   // 1.3: one click away, and it always asks first
            {
                bool done; lock (c.P) done = c.P.Unsubscribed.ContainsKey((m.FromAddr ?? "").ToLowerInvariant());
                var ub = Ui.Ghost(done ? "Unsubscribed" : "Unsubscribe", () => PageBuilder.UnsubscribeOne(w, m.FromAddr, m.Sender, m.ListUnsubscribe, m.ListUnsubscribePost, m.Account), done ? "You asked to unsubscribe from this sender - click to try again" : "Stop getting this mailing list (asks first)");
                if (done) ub.Foreground = Ui.R("Muted");
                acts.Children.Add(ub);
            }
            if (inJunk) acts.Children.Add(Ui.Ghost("Not spam", () => Act(() => c.E.MarkSpam(m, false))));
            bar.Children.Add(acts);
            top.Children.Add(bar);
            if (m.Screened)
            {
                var scr = new WrapPanel();
                scr.Children.Add(new TextBlock { Text = "First mail from " + m.FromAddr + ". Let them in?", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0), TextWrapping = TextWrapping.Wrap });
                scr.Children.Add(Ui.Btn("Yes, let them in", () => PageBuilder.ScreenerAnswer(w, m, true)));
                scr.Children.Add(Ui.Ghost("No - archive their mail", () => PageBuilder.ScreenerAnswer(w, m, false)));
                var sb = Bar(scr, "Lilac", "Bg"); sb.Margin = new Thickness(0, 0, 0, 14); top.Children.Add(sb);
            }
            // the subject, with the star beside it
            var subj = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
            var star = Ui.IconBtn(m.Flagged ? "Remove star" : "Star", () => { c.E.SetStar(m, !m.Flagged); Build(m, conv, firstTime); });
            star.Foreground = Ui.R(m.Flagged ? "Amber" : "Muted"); star.VerticalAlignment = VerticalAlignment.Top; star.Margin = new Thickness(8, 0, -8, 0); DockPanel.SetDock(star, Dock.Right); subj.Children.Add(star);
            subj.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(m.Subject) ? "(no subject)" : m.Subject, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            top.Children.Add(subj);
            // who: an initial, the name, the address and the date
            var who = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var shown = string.IsNullOrEmpty(m.FromName) ? m.FromAddr ?? "" : m.FromName;
            var init = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Background = Ui.R("PanelHi"), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = shown.Length > 0 ? shown.Substring(0, 1).ToUpperInvariant() : "?", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("TextSoft"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            init.Cursor = Cursors.Hand; init.ToolTip = "Contact card"; init.MouseLeftButtonUp += (s, e) => ContactsPage.OpenFor(w, m.FromAddr, m.FromName);   // 1.3
            DockPanel.SetDock(init, Dock.Left); who.Children.Add(init);
            var date = Ui.Muted(m.When.ToString("ddd d MMM yyyy, HH:mm"), 11.5); date.Margin = new Thickness(12, 2, 0, 0); date.TextWrapping = TextWrapping.NoWrap; DockPanel.SetDock(date, Dock.Right); who.Children.Add(date);
            var wsp = new StackPanel();
            var from = new WrapPanel();
            var nameBtn = new Button { Style = Ui.S("Head"), Content = new TextBlock { Text = shown, FontWeight = FontWeights.SemiBold, FontSize = 13 }, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 0), ToolTip = "Contact card", Cursor = Cursors.Hand, Foreground = Ui.R("Text") };
            System.Windows.Automation.AutomationProperties.SetName(nameBtn, "Contact card for " + shown); nameBtn.Click += (s, e) => ContactsPage.OpenFor(w, m.FromAddr, m.FromName); from.Children.Add(nameBtn);
            from.Children.Add(new TextBlock { Text = m.FromAddr ?? "", Foreground = Ui.R("Muted"), FontSize = 12, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 1) });
            if (!string.IsNullOrEmpty(m.FromAddr) && !c.E.IsMine(m.FromAddr)) { var vb = Vips.Star(w, m.FromAddr, m.FromName, () => Build(m, conv, firstTime)); vb.Padding = new Thickness(4); vb.Margin = new Thickness(4, -4, 0, -4); vb.VerticalAlignment = VerticalAlignment.Center; from.Children.Add(vb); }   // 1.9: VIP
            wsp.Children.Add(from);
            var acc = c.P.Find(m.Account);
            var to = Ui.Muted("To " + (m.To ?? "") + (string.IsNullOrEmpty(m.Cc) ? "" : "  Cc " + m.Cc) + (acc != null && c.P.Accounts.Count > 1 ? "   in " + acc.Display : ""), 11.5, 0); to.Margin = new Thickness(0, 2, 0, 0);
            wsp.Children.Add(to);
            who.Children.Add(wsp);
            top.Children.Add(who);
            var focusLine = FocusSort.Line(w, m); if (focusLine != null) { ((FrameworkElement)focusLine).Margin = new Thickness(48, 0, 0, 4); top.Children.Add(focusLine); }   // 1.9: Focused / Other, and why
            var rap = ReadAloudPanel(m); if (rap != null) top.Children.Add(rap);   // 1.9: read aloud
            foreach (var sc in SmartCards.ForReader(w, m, body, () => Build(m, conv, firstTime))) top.Children.Add(sc);   // 1.9: deliveries, trips, bookings, bills
            var labels = c.E.LabelsOf(m).Union(GmailLabels.UserLabels(m)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();   // 1.7: Gmail's labels too
            var tpill = TaskUi.Pill(m);   // 1.6: flagged as a task
            if (labels.Count > 0 || tpill != null) { var lp = new WrapPanel { Margin = new Thickness(48, 0, 0, 4) }; foreach (var l in labels) lp.Children.Add(CategoryList.Find(c.P, l) != null ? (UIElement)CategoryList.Pill(c.P, l, false) : Ui.Pill(l, "Lilac", "LilacBg"));   /* 1.8: colour categories */ if (tpill != null) lp.Children.Add(Ui.Pill(tpill.Item1, tpill.Item2, tpill.Item3)); top.Children.Add(lp); }
            var rcp = Receipts.Bar(w, m, () => Build(m, conv, firstTime)); if (rcp != null) top.Children.Add(rcp);   // 1.6: they asked for a read receipt
            var sec = SmimeUi.Card(w, m, body); if (sec != null) top.Children.Add(sec);   // 1.7: signed / encrypted (S/MIME)
            // 1.5: waiting for a reply / came back with no reply / a reminder; pinned or muted
            var fb = FollowUpUi.Banner(w, m, () => Build(m, conv, firstTime)); if (fb != null) top.Children.Add(fb);
            var convList = conv ?? new List<MailItem> { m };
            if (c.E.IsMuted(convList))
            {
                var mp = new WrapPanel(); var mi = Icons.Make("bell-slash", 13, Ui.R("Muted")); mi.Margin = new Thickness(0, 1, 8, 0); mi.VerticalAlignment = VerticalAlignment.Center; mp.Children.Add(mi);
                var mt = Ui.T("Muted - new replies skip your inbox and don't notify you.", 12, false, Ui.R("Text")); mt.VerticalAlignment = VerticalAlignment.Center; mp.Children.Add(mt);
                var ub = Ui.Ghost("Unmute", () => { c.E.Unmute(convList); w.Say("Unmuted - new replies come to your inbox again."); Build(m, conv, firstTime); }); ub.Margin = new Thickness(8, -5, 0, -5); mp.Children.Add(ub);
                top.Children.Add(Bar(mp, "Lilac", "LilacBg"));
            }
            if (c.E.IsIgnored(convList))   // 1.9
            {
                var ip = new WrapPanel(); var ii = Icons.Make("eye-slash", 13, Ui.R("Muted")); ii.Margin = new Thickness(0, 1, 8, 0); ii.VerticalAlignment = VerticalAlignment.Center; ip.Children.Add(ii);
                var it2 = Ui.T("Ignored - this conversation and new replies to it go to Trash.", 12, false, Ui.R("Text")); it2.VerticalAlignment = VerticalAlignment.Center; ip.Children.Add(it2);
                var sb2 = Ui.Ghost("Stop ignoring", () => w.IgnoreConv(convList)); sb2.Margin = new Thickness(8, -5, 0, -5); ip.Children.Add(sb2);
                top.Children.Add(Bar(ip, "Lilac", "LilacBg"));
            }
            // 1.3: a calendar invite - when (in your time zone), where, who, and Accept / Tentative / Decline / Add to calendar
            if (body.Calendar != null) { var inv = Invites.Parse(body.Calendar); if (inv != null) top.Children.Add(InviteCard.Make(w, m, inv, () => Build(m, conv, firstTime))); }
            // the conversation
            if (conv != null && conv.Count > 1)
            {
                var cp = new StackPanel { Margin = new Thickness(0, 8, 0, 4) };
                var cap = Ui.Caps(conv.Count + " messages in this conversation"); cap.Margin = new Thickness(0, 0, 0, 4); cp.Children.Add(cap);
                foreach (var x in conv.Take(12))
                {
                    var xx = x; bool cur = x.Key == m.Key;
                    var line = new DockPanel();
                    var d = new TextBlock { Text = MainWindow.When(x.When), Foreground = Ui.R("Muted"), Margin = new Thickness(12, 0, 0, 0) }; DockPanel.SetDock(d, Dock.Right); line.Children.Add(d);
                    line.Children.Add(new TextBlock { Text = x.Sender + (x.Seen ? "" : "  (new)"), FontWeight = cur || !x.Seen ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Ui.R(cur ? "Text" : "TextSoft"), TextTrimming = TextTrimming.CharacterEllipsis });
                    var b = new Button { Style = Ui.S("Head"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = line, Margin = new Thickness(-8, 0, -8, 0) };
                    if (cur) b.Background = Ui.R("PanelHi");
                    b.Click += (s, e) => { w.Current = xx.Key; Show(xx, conv); };
                    cp.Children.Add(b);
                }
                top.Children.Add(cp);
            }
            // spam reason, phishing hints
            if (!string.IsNullOrEmpty(m.SpamWhy)) top.Children.Add(Bar(Ui.T("Why is this spam? " + m.SpamWhy, 12, false, Ui.R("Text")), "Red", "RedBg"));
            foreach (var h in Phish.Check(m, firstTime))
            {
                var key = h.Level == "red" ? "Red" : h.Level == "amber" ? "Amber" : h.Level == "green" ? "Green" : "Lilac";
                var icon = h.Level == "red" || h.Level == "amber" ? "triangle-exclamation" : h.Level == "green" ? "circle-check" : "circle-info";
                var dp = new DockPanel(); var ic = Icons.Make(icon, 13, Ui.R(key)); ic.Margin = new Thickness(0, 1, 8, 0); ic.VerticalAlignment = VerticalAlignment.Top; dp.Children.Add(ic);
                dp.Children.Add(Ui.T(h.Text, 12, false, Ui.R("Text")));
                top.Children.Add(Bar(dp, key, key + "Bg"));
            }
            // privacy
            if (body.Html != null)
            {
                Func<string, string> cid = id => { string d; return body.Cid.TryGetValue(id, out d) ? d : null; };
                clean = Privacy.Sanitize(body.Html, remoteOk, cid, !Program.Light);
                var pv = new WrapPanel();
                var msg = clean.Trackers > 0 ? clean.Trackers + " tracker" + (clean.Trackers == 1 ? "" : "s") + " blocked" + (clean.TrackerHosts.Count > 0 ? " (" + string.Join(", ", clean.TrackerHosts.Take(3)) + ")" : "") : "No trackers found";
                var imgs = clean.RemoteImages - clean.Trackers;
                if (!remoteOk && imgs > 0) msg += " - " + imgs + " remote image" + (imgs == 1 ? "" : "s") + " blocked";
                else if (remoteOk) msg += " - images from this sender are on";
                var pdp = new DockPanel(); var sh = Icons.Make("shield-halved", 13, Ui.R("Green")); sh.Margin = new Thickness(0, 0, 8, 0); pdp.Children.Add(sh); var pt = Ui.T(msg, 12, false, Ui.R("Text")); pt.VerticalAlignment = VerticalAlignment.Center; pdp.Children.Add(pt); pdp.VerticalAlignment = VerticalAlignment.Center;
                pv.Children.Add(pdp);
                if (!remoteOk && imgs > 0) { var lb = Ui.Ghost("Load images from this sender", () => SetImages(m, true, conv, firstTime)); lb.Margin = new Thickness(8, -5, 0, -5); pv.Children.Add(lb); }
                else if (remoteOk) { var lb = Ui.Ghost("Block images again", () => SetImages(m, false, conv, firstTime)); lb.Margin = new Thickness(8, -5, 0, -5); pv.Children.Add(lb); }
                top.Children.Add(Bar(pv, "Green", "GreenBg"));
                var mm = clean.Mismatches;
                if (mm.Count > 0) top.Children.Add(Bar(Ui.T(mm.Count + " link" + (mm.Count == 1 ? "" : "s") + " say one site but go to another - e.g. \"" + Trim(mm[0].Text, 40) + "\" really goes to " + mm[0].Host + ". Hover a link to see where it goes.", 12, false, Ui.R("Text")), "Amber", "AmberBg"));
            }
            // attachments
            if (body.Attachments.Count > 0)
            {
                var ap = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
                foreach (var a in body.Attachments)
                {
                    var aa = a; var row = new DockPanel();
                    var btns = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(btns, Dock.Right);
                    btns.Children.Add(Ui.Ghost("Open", () => OpenAttachment(aa), "Scan for viruses and open"));
                    btns.Children.Add(Ui.Ghost("Save as...", () => SaveAttachment(aa)));
                    row.Children.Add(btns);
                    var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    info.Children.Add(Icons.WithText(a.Info.Dangerous ? "triangle-exclamation" : "paperclip", a.Name + "  (" + Size(a.Data.Length) + ")", 12, Ui.R(a.Info.Dangerous ? "Red" : "Text")));
                    foreach (var f in a.Info.Flags) info.Children.Add(new TextBlock { Text = f.Text, FontSize = 11.5, Foreground = Ui.R(f.Level == "red" ? "Red" : "Amber"), Margin = new Thickness(19, 0, 0, 0), TextWrapping = TextWrapping.Wrap });
                    row.Children.Add(info); ap.Children.Add(new Border { Child = row, Background = Ui.R("Bg"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 6, 6, 6), Margin = new Thickness(0, 0, 0, 6) });
                }
                top.Children.Add(ap);
            }
            var topScroll = new ScrollViewer { Content = top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(300, Root.ActualHeight * 0.62) };
            notes = topScroll;   // the notes above the mail get most of a tall pane (see the constructor)
            DockPanel.SetDock(topScroll, Dock.Top); Root.Children.Add(topScroll);
            Root.Children.Add(BodyHost());
        }
        static string Trim(string s, int n) { s = s ?? ""; return s.Length > n ? s.Substring(0, n) + "..." : s; }
        static string Size(long b) { return b < 1024 ? b + " B" : b < 1048576 ? (b / 1024.0).ToString("0") + " KB" : (b / 1048576.0).ToString("0.0") + " MB"; }
        // a note above the mail (1.2): rounded, no side rule; good news (green / info) sits on the plain surface with a coloured icon,
        // only warnings (red / amber) keep their tint
        Border Bar(UIElement child, string fg, string bg) { return new Border { Child = child, Background = Ui.R(fg == "Green" || fg == "Lilac" ? "Bg" : bg), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 4, 0, 4) }; }
        void SetImages(MailItem m, bool on, List<MailItem> conv, bool first)
        {
            var a = (m.FromAddr ?? "").ToLowerInvariant(); if (a.Length == 0) return;
            lock (c.P) { c.P.ImageSenders.Remove(a); if (on) c.P.ImageSenders.Add(a); }
            c.P.Save(); remoteOk = on; Build(m, conv, first);
        }

        // ---------------- the body
        FrameworkElement BodyHost()
        {
            var html = body.Html != null ? clean.Html : Privacy.TextToHtml(body.Text ?? "", !Program.Light);
            LastHtml = html;
            if (Snap.On || c.S.SafeTextView || !WebView2Available()) return TextView();
            var host = new Grid { Background = Ui.R("Panel") };
            if (web == null)
            {
                web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(Program.Light ? 0xFF : 0x1C, Program.Light ? 0xFF : 0x17, Program.Light ? 0xFF : 0x26) };
                Init(html);
            }
            else { var p = web.Parent as Panel; if (p != null) p.Children.Remove(web); if (webReady) web.CoreWebView2.NavigateToString(html); }
            host.Children.Add(web);
            return host;
        }
        FrameworkElement TextView()
        {
            var text = body.Text ?? Privacy.ToText(body.Html ?? "");
            var tb = new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Ui.R("Panel"), Foreground = Ui.R("Text"), FontSize = 13.5, Padding = new Thickness(0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = (FontFamily)Application.Current.FindResource("BodyFont") };
            return new Border { Child = tb, Margin = new Thickness(72, 8, 24, 16) };   // lined up under the sender's name, no frame
        }
        async void Init(string html)
        {
            try
            {
                await SharedEnv();
                await web.EnsureCoreWebView2Async(env);
                Lockdown(web.CoreWebView2, env, () => remoteOk, u => w.Dispatcher.BeginInvoke(new Action(() => Link(u))));
                webReady = true;
                web.CoreWebView2.NavigateToString(LastHtml ?? html);
            }
            catch (Exception e) { c.Log("WebView2: " + e.Message); webAvailable = false; if (item != null) { Root.Children.RemoveAt(Root.Children.Count - 1); Root.Children.Add(TextView()); } }
        }
        // one WebView2 environment for the reader, the PDF maker and the print window (1.5)
        public static async Task<CoreWebView2Environment> SharedEnv()
        {
            if (env == null)
            {
                var data = Path.Combine(MailSettings.TestDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HallowEmail"), "WebView2");
                var opt = new CoreWebView2EnvironmentOptions("--disable-background-networking --disable-sync --no-pings");
                var made = await CoreWebView2Environment.CreateAsync(null, data, opt);
                if (env == null) env = made;
            }
            return env;
        }
        // the reader's WebView2 rules (also used by the tests): scripts off, nothing remote unless allowed, links never navigate here
        public static void Lockdown(CoreWebView2 cw, CoreWebView2Environment env, Func<bool> remoteOk, Action<string> link)
        {
            var st = cw.Settings;
            st.IsScriptEnabled = false; st.IsWebMessageEnabled = false; st.AreHostObjectsAllowed = false; st.AreDevToolsEnabled = false;
            st.IsStatusBarEnabled = true;   // a link's real address shows at the bottom on hover
            st.IsGeneralAutofillEnabled = false; st.IsPasswordAutosaveEnabled = false; st.AreBrowserAcceleratorKeysEnabled = false; st.IsBuiltInErrorPageEnabled = false;
            try { cw.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.Strict; } catch { }
            cw.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            cw.WebResourceRequested += (s, e) =>
            {
                var u = e.Request.Uri; Uri uri;
                bool ok = remoteOk() && Uri.TryCreate(u, UriKind.Absolute, out uri) && uri.Scheme == "https" && e.ResourceContext == CoreWebView2WebResourceContext.Image && !Privacy.IsTracker(u, -1, -1, null);
                if (!ok) e.Response = env.CreateWebResourceResponse(null, 403, "Blocked by Hallow Email", "");
            };
            cw.NavigationStarting += (s, e) =>
            {
                if (e.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || e.Uri == "about:blank") return;
                e.Cancel = true; link(e.Uri);
            };
            cw.NewWindowRequested += (s, e) => { e.Handled = true; link(e.Uri); };
            cw.DownloadStarting += (s, e) => { e.Cancel = true; };
            cw.PermissionRequested += (s, e) => { e.State = CoreWebView2PermissionState.Deny; };
        }
        // a click on a link: mailto opens a new email; web links ask first (and say so when the text named another site)
        void Link(string url)
        {
            if (url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) { c.Compose(Uri.UnescapeDataString(url.Substring(7))); return; }
            if (!Privacy.SafeLink(url)) { w.Say("That link was blocked (it isn't a web or mail address)."); return; }
            var host = Privacy.HostOf(url);
            var lc = clean == null ? null : clean.Links.FirstOrDefault(l => l.Href == url && l.Mismatch);
            var text = "It opens in your web browser:\n" + url + (lc != null ? "\n\nCareful: the link's text says " + lc.TextHost + ", but it really goes to " + host + "." : "");
            if (!Dialogs.Confirm(w, "Open " + host + "?", text, "Open in browser", lc != null)) return;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch (Exception e) { w.Say("Couldn't open it: " + e.Message); }
        }

        // ---------------- attachments: flagged ones ask first; everything is scanned with Microsoft Defender before it opens (Attach150.cs)
        void OpenAttachment(AttachPart a) { AttachmentActions.Open(w, a); }
        void SaveAttachment(AttachPart a) { AttachmentActions.SaveAs(w, a); }

        void SnoozeMenu(Button b, MailItem m)
        {
            var menu = new ContextMenu { PlacementTarget = b };
            SnoozeChoices.Fill(menu, w, m, null);   // 1.3: shared with the list's right-click menu
            menu.IsOpen = true;
        }
        void MoreMenu(Button b, MailItem m, bool inJunk)
        {
            var menu = MoreItems(m, inJunk); menu.PlacementTarget = b;
            menu.IsOpen = true;
        }
        // the More menu (1.5: pin, mute, remind me, clean up, save, print added); public for the snapshots
        public ContextMenu MoreItems(MailItem m, bool inJunk)
        {
            var menu = new ContextMenu();
            Action<string, Action> add = (t, a) => { var mi = new MenuItem { Header = t }; mi.Click += (s, e) => a(); menu.Items.Add(mi); };
            add(inJunk ? "Not spam" : "Spam", () => Act(() => c.E.MarkSpam(m, !inJunk)));
            add("Mark as unread", () => { c.E.SetSeen(m, false); w.Current = null; w.MailChanged(); });
            add("Move to folder...", () => { var f = Dialogs.PickFolder(w, c, m.Account); if (f != null) Act(() => c.E.Move(m, null, f)); });
            if (m.GmId != 0) add("Gmail labels...", () => { GmailLabels.Open(w, m); Show(m, null); });   // 1.7
            menu.Items.Add(CategoryList.Menu(w, new List<MailItem> { m }, () => { if (item != null && item.Key == m.Key) Build(m, conversation, false); w.MailChanged(); }));   // 1.8
            if (!LocalFolders.Is(m)) { menu.Items.Add(LocalFolders.Menu(w, m, false)); menu.Items.Add(LocalFolders.Menu(w, m, true)); } else menu.Items.Add(LocalFolders.BackMenu(w, m));
            add("Add a label...", () => { var l = Dialogs.Ask(w, "Add a label", "A label is kept on this PC (and on the server too when your mail server supports labels).", ""); if (string.IsNullOrWhiteSpace(l)) return; c.E.AddLabel(m, l.Trim()); c.P.Save(); c.E.Do(m.Account, cl => c.E.W(m.Account).Keywords(cl, m, new List<string> { l.Trim() })); Show(m, null); });
            add("Create rule from this email...", () => PageBuilder.EditRule(w, Rules.FromMail(m), true));
            foreach (var cat in Sorter.Categories) { var cc = cat; if (cc != (m.Category ?? "people")) add("Always show this sender in " + Sorter.Title(cc), () => w.MoveSender(m, cc)); }
            add("Select all from this sender", () => w.SelectSender(m.FromAddr));
            add("Contact card", () => ContactsPage.OpenFor(w, m.FromAddr, m.FromName));
            if (!string.IsNullOrEmpty(m.ListUnsubscribe)) add("Unsubscribe...", () => PageBuilder.UnsubscribeOne(w, m.FromAddr, m.Sender, m.ListUnsubscribe, m.ListUnsubscribePost, m.Account));
            add("Show the headers", () => Dialogs.Info(w, "Headers", HeadersText(m)));
            // 1.5
            menu.Items.Add(new Separator());
            var conv = conversation ?? new List<MailItem> { m }; var v = body;
            add(c.E.IsPinned(conv) ? "Unpin conversation (P)" : "Pin to the top of the inbox (P)", () => w.PinConv(conv));
            add(c.E.IsMuted(conv) ? "Unmute conversation (M)" : "Mute conversation (M)", () => w.MuteConv(conv));
            add(c.E.IsIgnored(conv) ? "Stop ignoring" : "Ignore conversation...", () => w.IgnoreConv(conv));   // 1.9
            var rm = new MenuItem { Header = c.E.IsMine(m.FromAddr) ? "Remind me if no reply" : "Remind me" }; FollowUpUi.FillRemind(rm, w, m, () => { if (item != null && item.Key == m.Key) Build(m, conversation, false); }); menu.Items.Add(rm);
            if (!c.E.IsMine(m.FromAddr) && !string.IsNullOrEmpty(m.FromAddr)) add("Clean up mail from " + CleanupDialog.Short(m) + "...", () => CleanupDialog.Open(w, m.FromAddr, m.FromName));
            if (!c.E.IsMine(m.FromAddr) && !string.IsNullOrEmpty(m.FromAddr))   // 1.9: Sweep, VIPs, Focused / Other
            {
                add("Sweep...", () => SweepDialog.Open(w, m));
                add(Vips.Is(c.P, m.FromAddr) ? "Remove " + m.FromAddr + " from VIPs" : "Make " + m.FromAddr + " a VIP", () => { var on = Vips.Toggle(c.P, m.FromAddr); w.Say(on ? m.FromAddr + " is a VIP." : m.FromAddr + " isn't a VIP any more."); w.BuildSide(); w.MailChanged(); if (item != null && item.Key == m.Key) Build(m, conversation, false); });
                var fm = FocusSort.Menu(w, m); if (fm != null) menu.Items.Add(fm);
            }
            menu.Items.Add(new Separator());
            add("Read aloud", () => StartReadAloud(m));   // 1.9
            add("Focus reading (F11)", () => FocusReader.Open(w, m, v));
            add("Save as .eml... (Ctrl+S)", () => SavePrint.SaveEml(w, m, v));
            add("Save as PDF...", () => SavePrint.SavePdf(w, m, v));
            add("Print... (Ctrl+P)", () => SavePrint.Print(w, m, v));
            // 1.6: tasks, Quick Steps, its own window
            menu.Items.Add(new Separator());
            var fl = new MenuItem { Header = "Flag as task" }; TaskUi.FillFlag(fl, w, m, () => { if (item != null && item.Key == m.Key) Build(m, conversation, false); w.MailChanged(); }); menu.Items.Add(fl);
            menu.Items.Add(QuickSteps.Menu(w, m, conv, () => v));
            if (!PoppedOut) add("Open in its own window (Shift+Enter)", () => WindowsUi.PopOut(w, m, conv));
            return menu;
        }
        string HeadersText(MailItem m)
        {
            if (body == null || body.Message == null) return "";
            return string.Join("\n", body.Message.Headers.Take(60).Select(h => h.Field + ": " + (h.Value.Length > 300 ? h.Value.Substring(0, 300) + "..." : h.Value)));
        }
        public void Dispose() { try { if (web != null) web.Dispose(); } catch { } web = null; }
    }
}
