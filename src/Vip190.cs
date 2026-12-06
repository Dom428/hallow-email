// Hallow Email 1.9 - VIPs and Focused. A VIP star (a crown) on the contact card and in the reader; a VIPs view; VIP mail highlighted in
// the list; optionally only VIPs notify you. Focused / Other inside People: worked out on this PC from what you do - who you reply to,
// what you open and star, your VIPs and favourites - and always explained ("Focused because you often reply to Sam"). Moving a sender
// to Focused or Other teaches it. On by default; Settings > Inbox has the switch.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace HallowEmail
{
    public static class Vips
    {
        static string Norm(string a) { return (a ?? "").Trim().ToLowerInvariant(); }
        public static bool Is(Profile p, string addr) { var a = Norm(addr); if (a.Length == 0) return false; lock (p) return p.Vips.Contains(a); }
        // returns true when they're a VIP now
        public static bool Toggle(Profile p, string addr)
        {
            var a = Norm(addr); if (a.Length == 0) return false; bool on;
            lock (p) { on = !p.Vips.Contains(a); if (on) p.Vips.Add(a); else p.Vips.Remove(a); }
            p.Save(); return on;
        }
        public static int Count(Profile p) { lock (p) return p.Vips.Count; }
        public static string Name(Profile p, string addr, string fallback)
        {
            var c = Contacts.Find(p, addr); var n = c != null && !string.IsNullOrWhiteSpace(c.Name) ? c.Name : fallback;
            return string.IsNullOrWhiteSpace(n) ? addr : n.Trim();
        }
        // the reader / contact card button
        public static Button Star(MainWindow w, string addr, string name, Action changed)
        {
            bool on = Is(w.c.P, addr);
            var b = Ui.IconBtn(on ? "Remove from VIPs" : "Make VIP", () =>
            {
                var now = Toggle(w.c.P, addr); w.Say(now ? Name(w.c.P, addr, name) + " is a VIP - their mail stands out, sits in Focused and is in the VIPs view." : Name(w.c.P, addr, name) + " isn't a VIP any more.");
                w.BuildSide(); w.MailChanged(); if (changed != null) changed();
            });
            if (on) b.Foreground = Ui.R("Amber");
            b.ToolTip = on ? "VIP - click to remove" : "Make VIP";
            System.Windows.Automation.AutomationProperties.SetName(b, on ? "Remove from VIPs" : "Make VIP");
            return b;
        }
        // VIPs only: the notes for new mail keep just the VIPs' messages (null = nothing to say)
        public static List<MailItem> NoteFilter(Controller c, List<MailItem> l)
        {
            if (!c.S.NotifyVipOnly) return l;
            var v = l.Where(m => Is(c.P, m.FromAddr)).ToList();
            if (v.Count < l.Count) c.Log("notes: only VIPs (" + v.Count + " of " + l.Count + ")");
            return v;
        }
        public static FrameworkElement PageHint(MainWindow w)
        {
            int n = Count(w.c.P);
            return Ui.Muted(n == 0 ? "No VIPs yet. Click the crown next to someone's name in an email, or on their contact card." : "Mail from your " + n + " VIP" + (n == 1 ? "" : "s") + ". Click the crown next to a name to add or remove someone." + (w.c.S.NotifyVipOnly ? " Only VIPs notify you (Settings > Inbox)." : ""), 11.5, 4);
        }
    }

    public static class FocusSort
    {
        public class Verdict { public bool Focused; public string Why; }
        static string Norm(string a) { return (a ?? "").Trim().ToLowerInvariant(); }
        static string First(Profile p, MailItem m)
        {
            var n = Vips.Name(p, m.FromAddr, m.FromName); if (n.Contains("@")) return n;
            var ct = Contacts.Find(p, m.FromAddr); if (ct == null || string.IsNullOrWhiteSpace(ct.Name)) return n;   // a shop or a stranger: the whole name ("Trail Outfitters"), people you know: their first name
            var f = n.Split(' ')[0].Trim('"', '\''); return f.Length == 0 ? n : f;
        }
        public static Verdict Judge(Profile p, MailItem m, IDictionary<string, int> stars = null)
        {
            var a = Norm(m.FromAddr); var who = First(p, m);
            if (a.Length == 0) return new Verdict { Focused = true, Why = "Focused" };
            string mv; lock (p) p.FocusMoves.TryGetValue(a, out mv);
            if (mv == "focused") return new Verdict { Focused = true, Why = "Focused because you moved " + who + " to Focused" };
            if (mv == "other") return new Verdict { Focused = false, Why = "In Other because you moved " + who + " to Other" };
            if (Vips.Is(p, a)) return new Verdict { Focused = true, Why = "Focused because " + who + " is a VIP" };
            var c = Contacts.Find(p, a);
            if (c != null && c.Sent >= 3) return new Verdict { Focused = true, Why = "Focused because you often reply to " + who };
            if (c != null && c.Sent >= 1) return new Verdict { Focused = true, Why = "Focused because you've written to " + who };
            int st; if (stars != null && stars.TryGetValue(a, out st) && st > 0) return new Verdict { Focused = true, Why = "Focused because you star mail from " + who };
            int op; lock (p) p.FocusOpens.TryGetValue(a, out op);
            int got = c == null ? 0 : c.Received;
            if (op >= 3 && op * 2 >= got) return new Verdict { Focused = true, Why = "Focused because you open most mail from " + who };
            if (c != null && c.Favourite) return new Verdict { Focused = true, Why = "Focused because " + who + " is a favourite contact" };
            return new Verdict { Focused = false, Why = "In Other because you haven't replied to, starred or opened much from " + who + " yet" };
        }
        public static Dictionary<string, int> Stars(IEnumerable<MailItem> all)
        {
            var d = new Dictionary<string, int>();
            foreach (var i in all) if (i.Flagged && !string.IsNullOrEmpty(i.FromAddr)) { var a = Norm(i.FromAddr); int n; d.TryGetValue(a, out n); d[a] = n + 1; }
            return d;
        }
        public static void Teach(Profile p, string addr, bool focused)
        {
            var a = Norm(addr); if (a.Length == 0) return;
            lock (p) p.FocusMoves[a] = focused ? "focused" : "other";
            p.Save();
        }
        // opening unread mail counts (Engine.Open)
        public static void NoteOpen(Profile p, MailItem m)
        {
            var a = Norm(m.FromAddr); if (a.Length == 0) return;
            lock (p) { int n; p.FocusOpens.TryGetValue(a, out n); p.FocusOpens[a] = n + 1; if (p.FocusOpens.Count > 5000) p.FocusOpens.Remove(p.FocusOpens.Keys.First()); }
        }
        // the inbox's People tab: is this one on the side being shown?
        public static bool Applies(MainWindow w) { return w.c.S.Focused && w.Page == "inbox" && w.Tab == "people" && string.IsNullOrWhiteSpace(w.Query); }
        public static List<MailItem> Filter(MainWindow w, List<MailItem> items)
        {
            if (!Applies(w)) return items;
            var stars = Stars(w.c.Store.All()); bool f = w.FocusTab != "other";
            return items.Where(i => w.c.E.IsMine(i.FromAddr) || Judge(w.c.P, i, stars).Focused == f).ToList();
        }
        // the Focused | Other switch under the tabs
        public static FrameworkElement Switch(MainWindow w)
        {
            if (!Applies(w)) return null;
            var people = w.View("inbox", "people"); var stars = Stars(w.c.Store.All());
            int fu = 0, ou = 0; foreach (var i in people) { if (i.Seen) continue; if (w.c.E.IsMine(i.FromAddr) || Judge(w.c.P, i, stars).Focused) fu++; else ou++; }
            var wp = new WrapPanel { Margin = new Thickness(-2, 0, 0, 4) };
            foreach (var t in new[] { new[] { "focused", "Focused" }, new[] { "other", "Other" } })
            {
                var id = t[0]; int n = id == "focused" ? fu : ou;
                var b = new ToggleButton { Style = Ui.S("Chip"), Content = t[1] + (n > 0 ? "  " + n : ""), IsChecked = (w.FocusTab ?? "focused") == id, Margin = new Thickness(0, 0, 6, 2), Padding = new Thickness(10, 3, 10, 3), FontSize = 11.5,
                    ToolTip = id == "focused" ? "People you reply to, open, star, your VIPs and favourites" : "Everyone else in People - move someone to Focused to teach it" };
                b.Click += (s, e) => { w.FocusTab = id; w.Selected.Clear(); w.BuildPage(); };
                wp.Children.Add(b);
            }
            return wp;
        }
        // the reader's line: why, and the move
        public static FrameworkElement Line(MainWindow w, MailItem m)
        {
            if (!w.c.S.Focused || m == null || string.IsNullOrEmpty(m.FromAddr) || w.c.E.IsMine(m.FromAddr) || (m.Category ?? "people") != "people" || w.Page != "inbox") return null;
            var v = Judge(w.c.P, m, Stars(w.c.Store.All()));
            var dp = new DockPanel { Margin = new Thickness(0, 2, 0, 4) };
            var b = Ui.Ghost(v.Focused ? "Move to Other" : "Move to Focused", () => Move(w, m, !v.Focused), "Teaches Focused / Other: mail from " + m.FromAddr + " goes there from now on");
            b.Padding = new Thickness(6, 2, 6, 2); b.FontSize = 11.5; DockPanel.SetDock(b, Dock.Right); dp.Children.Add(b);
            var t = Ui.Muted(v.Why + ".", 11.5, 0); t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; t.TextWrapping = TextWrapping.NoWrap; t.ToolTip = v.Why; dp.Children.Add(t);
            return dp;
        }
        public static void Move(MainWindow w, MailItem m, bool focused)
        {
            Teach(w.c.P, m.FromAddr, focused);
            w.Say("Mail from " + Vips.Name(w.c.P, m.FromAddr, m.FromName) + " goes to " + (focused ? "Focused" : "Other") + " from now on.");
            w.Current = null; w.MailChanged(); w.BuildPage();
        }
        public static MenuItem Menu(MainWindow w, MailItem m)
        {
            if (!w.c.S.Focused || string.IsNullOrEmpty(m.FromAddr) || w.c.E.IsMine(m.FromAddr)) return null;
            var v = Judge(w.c.P, m, null);
            var mi = new MenuItem { Header = v.Focused ? "Move " + m.FromAddr + " to Other" : "Move " + m.FromAddr + " to Focused" };
            mi.Click += (s, e) => Move(w, m, !v.Focused); return mi;
        }
        // Settings > Inbox
        public static UIElement[] Items(MainWindow w)
        {
            var S = w.c.S; int moves; lock (w.c.P) moves = w.c.P.FocusMoves.Count;
            var reset = new WrapPanel { Margin = new Thickness(-10, 2, 0, 0) };
            if (moves > 0) reset.Children.Add(Ui.Ghost("Forget what I taught it", () => { if (!Dialogs.Confirm(w, "Forget your Focused / Other moves?", "Hallow Email forgets the " + moves + " sender" + (moves == 1 ? "" : "s") + " you moved; it goes back to working it out from your replies, opens and stars.", "Forget", false)) return; lock (w.c.P) w.c.P.FocusMoves.Clear(); w.c.P.Save(); w.Show("settings"); }));
            return new UIElement[] {
                Ui.Switch("Focused / Other inside People", S.Focused, on => { S.Focused = on; S.Save(); }),
                Ui.Muted("Worked out on this PC from who you reply to, what you open and star, your VIPs and favourites. Every message says why; \"Move to Focused / Other\" teaches it." + (moves > 0 ? " You've moved " + moves + " sender" + (moves == 1 ? "" : "s") + "." : ""), 11.5, 6),
                reset,
                Ui.Switch("Only notify me for VIPs", S.NotifyVipOnly, on => { S.NotifyVipOnly = on; S.Save(); }),
                Ui.Muted("VIPs: " + Vips.Count(w.c.P) + ". Click the crown next to a name in the reader or on a contact card.", 11.5, 0) };
        }
    }

    public partial class MainWindow
    {
        public string FocusTab = "focused";   // 1.9: Focused | Other inside People
    }
}
