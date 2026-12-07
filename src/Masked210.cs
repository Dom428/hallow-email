// Hallow Email 2.1 - masked addresses with Hallow Keys (the Email side), and a better Masked addresses page.
//  - The family pipe takes "masked-new <site>". Hallow Email shows its OWN confirmation ("Make a masked address for <site>?"); only
//    after Yes does it make the address through Cloudflare Email Routing and answer ok {"address":...,"site":...}. No, a timeout,
//    the lock screen or "not set up" answer a plain error code. It never creates an address without that confirmation.
//  - The page lists each address with the site it's for, how many emails came to it, Turn off / Turn on (the Cloudflare rule is
//    disabled / enabled, so it can come back), Delete (asks first: the rule is deleted for good) and Copy.
//  - Mail that came to a masked address shows a "via <site>" chip, and Reply answers from that masked address.
// The pipe contract for Hallow Keys is in README.md ("Masked addresses for Hallow Keys"). Keys itself isn't changed here.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace HallowEmail
{
    // the clipboard, behind an interface (tests never touch the real one)
    public interface IClipboard { void SetText(string text); }
    public class WinClipboard : IClipboard { public void SetText(string text) { try { Clipboard.SetText(text ?? ""); } catch { } } }
    public static class AppClipboard { public static IClipboard Current = new WinClipboard(); }

    public static partial class Cloudflare
    {
        // 2.1: turn a rule off / on again without losing it (PUT the whole rule back with enabled false / true)
        public static string UpdateRule(string token, string zoneId, string ruleId, string alias, string forwardTo, string note, bool enabled)
        {
            int st;
            try
            {
                var body = new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                    { "name", "Hallow Email masked: " + (note ?? alias) }, { "enabled", enabled },
                    { "matchers", new[] { new Dictionary<string, object> { { "type", "literal" }, { "field", "to" }, { "value", alias } } } },
                    { "actions", new[] { new Dictionary<string, object> { { "type", "forward" }, { "value", new[] { forwardTo } } } } } });
                var d = Http.Call("PUT", Api + "/zones/" + zoneId + "/email/routing/rules/" + ruleId, token, body, "application/json", out st);
                return Ok(d, st) ? null : Err(d, st);
            }
            catch (Exception e) { return "Couldn't reach your domain's mail forwarding. Details: Cloudflare: " + e.Message; }
        }
    }

    public static class Masks
    {
        public static bool SetUp(Profile p) { return Secrets.Has("cf") && !string.IsNullOrEmpty(p.CfZoneId) && !string.IsNullOrEmpty(p.CfZone) && !string.IsNullOrWhiteSpace(p.CfForwardTo); }
        public static string SiteOf(Masked m) { return !string.IsNullOrWhiteSpace(m.Site) ? m.Site : !string.IsNullOrWhiteSpace(m.Note) ? m.Note : "(no site)"; }
        // which masked address (if any) a message was sent to: its To / Cc
        public static Masked To(Profile p, MailItem m)
        {
            if (m == null || p.MaskedAddresses.Count == 0) return null;
            var to = ((m.To ?? "") + "," + (m.Cc ?? "")).ToLowerInvariant(); if (to.Length < 4) return null;
            lock (p) foreach (var k in p.MaskedAddresses) if (!string.IsNullOrEmpty(k.Address) && to.Contains(k.Address.ToLowerInvariant()) && Regex.IsMatch(to, @"(^|[\s<,;""])" + Regex.Escape(k.Address.ToLowerInvariant()) + @"($|[\s>,;""])")) return k;
            return null;
        }
        public static string AskText(Profile p, string site) { return "Hallow Keys asked for a new address on " + p.CfZone + " to sign up to " + site + " with. Mail to it is forwarded to " + p.CfForwardTo + ", and you can turn it off later (Your addresses).\n\nNothing is made unless you say yes."; }
        public static string Via(Profile p, MailItem m) { var k = To(p, m); return k == null ? null : SiteOf(k); }
        public static Masked Find(Profile p, string address) { if (string.IsNullOrWhiteSpace(address)) return null; lock (p) return p.MaskedAddresses.FirstOrDefault(k => string.Equals(k.Address, address.Trim(), StringComparison.OrdinalIgnoreCase)); }
        public static int Count(MailStore s, Masked k) { var a = (k.Address ?? "").ToLowerInvariant(); if (a.Length == 0) return 0; return s.All().Count(i => ((i.To ?? "") + "," + (i.Cc ?? "")).ToLowerInvariant().Contains(a)); }

        // "Shop & Co!" / "https://www.shop.example/signup" -> a short, clean site name; null if there's nothing usable
        public static string CleanSite(string site)
        {
            var s = (site ?? "").Trim(); if (s.Length == 0 || s.Length > 200) return null;
            var u = Regex.Match(s, @"^[a-z][a-z0-9+.-]*://([^/:?#\s]+)", RegexOptions.IgnoreCase); if (u.Success) s = u.Groups[1].Value;
            s = Regex.Replace(s, @"^www\.", "", RegexOptions.IgnoreCase);
            s = new string(s.Where(ch => !char.IsControl(ch)).ToArray()).Trim(); if (s.Length > 60) s = s.Substring(0, 60);
            return Regex.IsMatch(s, @"[A-Za-z0-9]") ? s : null;
        }
        // the word in the address: "shop.example" -> "shop"
        public static string Hint(string site) { var s = CleanSite(site) ?? ""; var first = s.Split('.')[0]; return first.Length >= 2 ? first : s; }

        // ---- the pipe: "masked-new <site>"; ask on the UI thread, wait here (the pipe's own thread) for Yes / No / time out
        public static int TimeoutMs = 90000;
        static int asking;
        public static Func<Profile, string, string, string> Create = CreateFor;   // tests can replace the Cloudflare step
        // can the question window be shown? Not in headless test mode. Tests set it explicitly, so the result never depends on the
        // environment the test exe happens to run in (HALLOW_EMAIL_HEADLESS)
        public static Func<bool> CanShowWindow = () => !MailSettings.Headless;
        public static string Request(Controller c, Dispatcher ui, string site, Func<string, bool> askOverride = null)
        {
            var clean = CleanSite(site);
            if (clean == null) return "error bad-site";
            if (!SetUp(c.P)) return "error not-set-up";
            if (AppLock.Locked) return "error locked";
            if (askOverride == null && Dialogs.AutoAnswer == null && (ui == null || !CanShowWindow())) return "error no-window";
            if (Interlocked.CompareExchange(ref asking, 1, 0) != 0) return "error busy";
            try
            {
                c.Log("masked address asked for over the pipe");
                var title = "Make a masked address for " + clean + "?";
                var text = AskText(c.P, clean);
                bool? answer = null;
                if (askOverride != null) answer = askOverride(title);
                else if (Dialogs.AutoAnswer != null) answer = Dialogs.AutoAnswer(title);
                else
                {
                    // open / expire under one lock: either the window opened before the deadline (then it's closed again) or it never opens,
                    // and an answer that arrives after the deadline is ignored (nothing is made after "error timeout")
                    var done = new ManualResetEvent(false); Window win = null; bool expired = false, failed = false; var gate = new object(); bool? picked = null;
                    ui.BeginInvoke(new Action(() =>
                    {
                        lock (gate)
                        {
                            if (expired) return;   // it timed out before the window could open: never show it late
                            if (AppLock.Locked) { picked = false; done.Set(); return; }
                            try
                            {
                                win = Dialogs.ConfirmWindow(title, text, "Make address", false, a => { lock (gate) { if (expired) return; picked = a; } done.Set(); }, c.Main);
                                win.Topmost = c.Main == null || !c.Main.IsVisible; win.Show(); win.Activate();
                            }
                            catch (Exception ex) { failed = true; win = null; c.Log("masked address question couldn't open: " + ex.Message); done.Set(); }
                        }
                    }));
                    bool inTime = done.WaitOne(TimeoutMs);
                    lock (gate) { if (!inTime) expired = true; answer = picked; if (failed) return "error no-window"; }
                    if (!inTime) { ui.BeginInvoke(new Action(() => { Window open; lock (gate) open = win; if (open != null) { try { open.Close(); } catch { } } })); return "error timeout"; }
                }
                if (answer == null) return "error timeout";
                if (answer == false) return "error declined";
                var err = Create(c.P, clean, "keys");
                if (err != null) return "error cloudflare " + Family.OneLine(err);
                Masked made; lock (c.P) made = c.P.MaskedAddresses.LastOrDefault();
                ui.BeginInvoke(new Action(() => { if (c.Main != null) { c.Main.Say("Made " + made.Address + " for " + clean + "."); if (c.Main.Page == "masked") c.Main.Show("masked"); } }));
                c.WriteStatus();
                return "ok " + Family.Json(new Dictionary<string, object> { { "address", made.Address }, { "site", clean } });
            }
            finally { Interlocked.Exchange(ref asking, 0); }
        }
        // make one (the page's button and the pipe); null = done
        public static string CreateFor(Profile p, string site, string source)
        {
            var token = Secrets.Get("cf");
            if (token == null || string.IsNullOrEmpty(p.CfZoneId) || string.IsNullOrEmpty(p.CfZone)) return "Connect your domain first (Your addresses: domain + token).";
            if (string.IsNullOrWhiteSpace(p.CfForwardTo)) return "Say where masked mail should go.";
            var clean = CleanSite(site); var alias = Cloudflare.NewAlias(p.CfZone, clean == null ? null : Hint(clean)); string err;
            var id = Cloudflare.CreateRule(token, p.CfZoneId, alias, p.CfForwardTo, clean, out err);
            if (id == null) return err;
            lock (p) p.MaskedAddresses.Add(new Masked { Address = alias, RuleId = id, Note = clean, Site = clean, Source = source, Created = DateTime.Now.ToString("s") });
            p.Save(); return null;
        }
        // Turn off keeps the rule (disabled) so Turn on can bring it back; a 2.0 address that was turned off had its rule deleted - Turn on makes a new one
        // 2.1.1: an address learned from another PC (no rule id here) is found on the domain by address - only on this PC's own domain
        public static string SetOn(Profile p, Masked m, bool on)
        {
            var token = Secrets.Get("cf"); if (token == null || string.IsNullOrEmpty(p.CfZoneId)) return "Connect your domain first (Your addresses: domain + token).";
            string err;
            if (string.IsNullOrEmpty(m.RuleId) && (m.FromSync || !m.Off))   // (a 2.0 address made here and turned off had its rule deleted: Turn on makes a new one)
            {
                if (!MaskedSync.OnZone(p, m)) return OtherZone(p, m);
                var found = Cloudflare.FindRule(token, p.CfZoneId, m.Address, out err); if (err != null) return err;
                m.RuleId = found; if (found == null) m.Kept = false;   // no rule on the domain: mail to it is refused already
                if (found == null && !on) { m.Off = true; p.Save(); return null; }
            }
            if (on && m.Off && !m.Kept)
            {
                var id = Cloudflare.CreateRule(token, p.CfZoneId, m.Address, MaskedSync.Dest(p, m), SiteOf(m), out err); if (id == null) return err;
                m.RuleId = id;
            }
            else { err = Cloudflare.UpdateRule(token, p.CfZoneId, m.RuleId, m.Address, MaskedSync.Dest(p, m), SiteOf(m), on); if (err != null) return err; }
            m.Off = !on; m.Kept = !on; p.Save(); return null;
        }
        public static string OtherZone(Profile p, Masked m) { return m.Address + " is on " + (MaskedSync.Domain(m.Address) ?? "another domain") + ", but this PC is connected to " + p.CfZone + " - change it on the PC that made it."; }
        public static string Delete(Profile p, Masked m)
        {
            if (!m.Off || m.Kept)
            {
                var token = Secrets.Get("cf"); if (token == null || string.IsNullOrEmpty(p.CfZoneId)) return "Connect your domain first (Your addresses: domain + token).";
                string err;
                if (string.IsNullOrEmpty(m.RuleId))   // 2.1.1: learned from another PC - its rule is found by address, on this PC's own domain only
                {
                    if (!MaskedSync.OnZone(p, m)) return OtherZone(p, m);
                    m.RuleId = Cloudflare.FindRule(token, p.CfZoneId, m.Address, out err); if (err != null) return err;
                }
                err = m.RuleId == null ? null : Cloudflare.DeleteRule(token, p.CfZoneId, m.RuleId); if (err != null && !err.Contains("404")) return err;
            }
            lock (p) p.MaskedAddresses.Remove(m); p.Save(); return null;
        }

        // ---- the page's list (PageBuilder.Masked calls this)
        public static FrameworkElement List(MainWindow w)
        {
            var c = w.c; var P = c.P; var list = new StackPanel();
            var note = Ui.Field(""); note.ToolTip = "The site it's for, e.g. shop.example - it becomes part of the address"; System.Windows.Automation.AutomationProperties.SetName(note, "Site for the new address");
            var create = Ui.Btn("Create masked address", () => { var err = CreateFor(P, note.Text, "app"); if (err != null) w.Say(err); else { Masked m; lock (P) m = P.MaskedAddresses.Last(); w.Say("New masked address: " + m.Address + " (forwards to " + P.CfForwardTo + ")."); } w.Show("masked"); });
            create.IsEnabled = SetUp(P) || Snap.On;
            var top = new DockPanel(); DockPanel.SetDock(create, Dock.Right); create.Margin = new Thickness(8, 0, 0, 0); top.Children.Add(create); top.Children.Add(note); list.Children.Add(top);
            List<Masked> all; lock (P) all = P.MaskedAddresses.OrderBy(x => x.Off).ThenByDescending(x => x.Created).ToList();
            if (all.Count == 0) { var e = Ui.Muted("No masked addresses yet. Make one for each site you sign up to - when one starts getting spam, turn it off.", 12); e.Margin = new Thickness(0, 10, 0, 0); list.Children.Add(e); }
            foreach (var m in all)
            {
                var mm = m; var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
                var b = new WrapPanel { VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(b, Dock.Right);
                b.Children.Add(Ui.Ghost("Copy", () => { if (!Snap.On) AppClipboard.Current.SetText(mm.Address); w.Say("Copied " + mm.Address); }, "Copy " + m.Address));
                b.Children.Add(Ui.Ghost(m.Off ? "Turn on" : "Turn off", () => Toggle(w, mm), m.Off ? "Mail to it is forwarded again" : "Mail to it is refused until you turn it on again"));
                b.Children.Add(Ui.Ghost("Delete", () => DeleteAsk(w, mm), "Delete this address for good (asks first)"));
                row.Children.Add(b);
                var info = new StackPanel();
                var name = new WrapPanel();
                name.Children.Add(Ui.T(SiteOf(m), 13, true, Ui.R(m.Off ? "Muted" : "Text")));
                if (m.Off) { var off = Ui.Pill("Off", "Muted", "PanelHi"); off.Margin = new Thickness(8, 0, 0, 0); off.VerticalAlignment = VerticalAlignment.Center; name.Children.Add(off); }
                if (m.Source == "keys") { var k = Ui.Pill("from Hallow Keys", "Lilac", "LilacBg"); k.Margin = new Thickness(6, 0, 0, 0); k.VerticalAlignment = VerticalAlignment.Center; name.Children.Add(k); }
                if (m.FromSync) { var o = Ui.Pill("from your other PC", "Muted", "PanelHi"); o.Margin = new Thickness(6, 0, 0, 0); o.VerticalAlignment = VerticalAlignment.Center; o.ToolTip = "Learned through Hallow Email Sync - it was made on another PC"; name.Children.Add(o); }
                info.Children.Add(name);
                var n = Count(c.Store, m); DateTime made; var when = DateTime.TryParse(m.Created, out made) ? made.ToString("d MMM yyyy") : "";
                var sub = Ui.Muted(m.Address + "  |  " + (n == 1 ? "1 email" : n + " emails") + (when.Length > 0 ? "  |  made " + when : ""), 11.5); sub.TextTrimming = TextTrimming.CharacterEllipsis; info.Children.Add(sub);
                var want = MaskedSync.NormWant(m.Want);   // 2.1.1: the phone asked for a change that waits for a PC with the domain
                if (want != null) { var wt = Ui.Muted("Your phone asked to " + MaskedSync.WantWords(want) + (MaskedSync.Refuse(P, m) == null ? " - it happens at the next sync." : " - the PC with your domain connected does it at its next sync."), 11.5); wt.TextWrapping = TextWrapping.Wrap; info.Children.Add(wt); }
                row.Children.Add(info);
                System.Windows.Automation.AutomationProperties.SetName(row, SiteOf(m) + ", " + m.Address + ", " + n + " emails" + (m.Off ? ", off" : "") + (m.FromSync ? ", from your other PC" : ""));
                list.Children.Add(row);
            }
            return list;
        }
        static void Toggle(MainWindow w, Masked m)
        {
            var c = w.c; bool on = m.Off; if (Elsewhere(w, m)) return;
            if (!on && !Dialogs.Confirm(w, "Turn off " + m.Address + "?", "Mail sent to it is refused from now on. You can turn it on again here later. Mail you already got stays.", "Turn off", false)) return;
            var err = SetOn(c.P, m, on); if (err != null) { w.Say(err); return; }
            w.Say(m.Address + (on ? " is on again." : " is off.")); c.WriteStatus(); w.Show("masked");
        }
        static void DeleteAsk(MainWindow w, Masked m)
        {
            var c = w.c; if (Elsewhere(w, m)) return;
            if (!Dialogs.Confirm(w, "Delete " + m.Address + " for good?", "Its forwarding rule is deleted from your domain and it can't be turned on again - mail to it is refused. Mail you already got stays in your inbox.", "Delete", true)) return;
            var err = Delete(c.P, m); if (err != null) { w.Say(err); return; }
            w.Say("Deleted " + m.Address + "."); c.WriteStatus(); w.Show("masked");
        }
        // 2.1.1: an address from your other PC can only be changed here with this PC's own Cloudflare setup for its domain - otherwise say where
        public static string ElsewhereText(Profile p, Masked m)
        {
            if (!m.FromSync) return null;
            if (!SetUp(p)) return m.Address + " was made on your other PC. To turn it off or on or delete it here, connect your domain on this PC first (Your addresses, above: domain, where mail goes and the API token) - or do it on the PC that made it.";
            if (!MaskedSync.OnZone(p, m)) return OtherZone(p, m);
            return null;
        }
        static bool Elsewhere(MainWindow w, Masked m) { var t = ElsewhereText(w.c.P, m); if (t == null) return false; w.Say(t); return true; }
        // what the page says about Hallow Keys
        public static FrameworkElement KeysNote()
        {
            return Ui.Muted("Hallow Keys can ask for a masked address while you sign up to a site. Hallow Email always asks you first (\"Make a masked address for <site>?\") and only then makes it - Keys never sees your Cloudflare token, and Hallow Email never reads Keys' data.", 12);
        }
        // status.json: how many (on, off)
        public static Dictionary<string, object> Status(Profile p) { lock (p) return new Dictionary<string, object> { { "on", p.MaskedAddresses.Count(x => !x.Off) }, { "off", p.MaskedAddresses.Count(x => x.Off) }, { "setUp", SetUp(p) } }; }
    }
}
