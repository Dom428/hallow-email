// Hallow Email 2.0 - Settings > Diagnostics: a connection test per account in plain words (finding the server, the secure connection,
// signing in, instant new mail, sending), a diagnostic log that's scrubbed as it's written (no addresses, names or passwords),
// the cache size with Rebuild cache (undoable; mail kept On this PC is never touched) and Reset look (undoable).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace HallowEmail
{
    public class DiagStep { public string Name, Words; public bool Ok, Warn; }

    public static class Diag
    {
        static Controller c;
        static readonly object fileLock = new object();
        public static string LogPath { get { return Path.Combine(MailSettings.Dir, "diagnostics.log"); } }
        public const long LogCap = 2 * 1024 * 1024;
        public static long? SizeOverride;   // --snap
        public static void Attach(Controller ctl)
        {
            c = ctl; Line("start: Hallow Email " + Program.Version + (SafeStart.On ? " (Safe mode)" : ""));
            // what an earlier Rebuild cache moved aside is only kept for that session's Undo
            try { var d = ctl.Store.Dir; if (Directory.Exists(d)) foreach (var x in Directory.GetDirectories(d, AsidePrefix + "*")) try { Directory.Delete(x, true); } catch { } } catch { }
        }
        public static bool On { get { return c != null && c.S.DiagLog; } }
        // every engine note passes through here; written only when the log is switched on, scrubbed first
        public static void Line(string s)
        {
            if (!On || string.IsNullOrEmpty(s)) return;
            try
            {
                lock (fileLock)
                {
                    var p = LogPath; var fi = new FileInfo(p);
                    if (fi.Exists && fi.Length > LogCap) { var old = Path.Combine(MailSettings.Dir, "diagnostics.old.log"); if (File.Exists(old)) File.Delete(old); File.Move(p, old); }
                    File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + SafeStart.Scrub(s).Replace("\r", " ").Replace("\n", " ") + "\r\n");
                }
            }
            catch { }
        }
        public static string ReadLog() { try { lock (fileLock) return File.Exists(LogPath) ? File.ReadAllText(LogPath) : ""; } catch { return ""; } }

        // ---- the connection test
        public static int TimeoutMs = 15000;
        public static List<DiagStep> Test(Engine e, Account a, CancellationToken ct)
        {
            var l = new List<DiagStep>();
            if (GraphMail.Is(a))
            {
                l.Add(Dns("graph.microsoft.com", "Microsoft 365"));
                l.Add(new DiagStep { Name = "Signing in", Ok = true, Warn = true, Words = "Microsoft 365 work accounts sign in through Microsoft - if mail isn't arriving, try Sync now or sign in again from Accounts." });
                return l;
            }
            var d = Dns(a.ImapHost, "the mail server"); l.Add(d);
            if (d.Ok)
            {
                ImapClient ic = null;
                try
                {
                    ic = new ImapClient { Timeout = TimeoutMs }; ProtonBridge.Secure(ic, a, a.ImapHost);   // 2.2
                    try { ic.Connect(a.ImapHost, a.ImapPort, Engine.Sec(a.ImapSecurity, a.ImapHost), ct); l.Add(new DiagStep { Name = "Secure connection", Ok = true, Warn = !ic.IsSecure, Words = ic.IsSecure ? "Connected securely to " + a.ImapHost + "." : "Connected, but without encryption (only for test servers)." }); }
                    catch (Exception x) { l.Add(new DiagStep { Name = "Secure connection", Words = ProtonBridge.Explain(a, x) ?? Plain(x, a.ImapHost, a.ImapPort) }); ic = null; }
                    if (ic != null)
                    {
                        try { var mech = e.Mechanism(a); if (mech != null) ic.Authenticate(mech, ct); else ic.Authenticate(a.UserName ?? a.Email, Secrets.Get("pw:" + a.Id) ?? "", ct); l.Add(new DiagStep { Name = "Signing in", Ok = true, Words = "Signed in." }); }
                        catch (Exception x) { l.Add(new DiagStep { Name = "Signing in", Words = Plain(x, a.ImapHost, a.ImapPort) }); }
                        if (ic.IsAuthenticated)
                        {
                            bool idle = ic.Capabilities.Contains(ImapCapability.Idle);
                            l.Add(new DiagStep { Name = "Instant new mail", Ok = true, Warn = !idle, Words = idle ? "New mail arrives as soon as it's sent (the server supports IDLE)." : "The server doesn't push new mail - Hallow Email checks every few minutes instead." });
                        }
                        try { ic.Disconnect(true, ct); } catch { }
                    }
                }
                finally { if (ic != null) ic.Dispose(); }
            }
            if (!string.IsNullOrEmpty(a.SmtpHost))
            {
                var sd = a.SmtpHost == a.ImapHost ? d : Dns(a.SmtpHost, "the sending server"); if (sd != d) l.Add(sd);
                if (sd.Ok)
                    using (var sc = new SmtpClient { Timeout = TimeoutMs })
                    {
                        try
                        {
                            ProtonBridge.Secure(sc, a, a.SmtpHost);   // 2.2
                            sc.Connect(a.SmtpHost, a.SmtpPort, Engine.Sec(a.SmtpSecurity, a.SmtpHost), ct);
                            var mech = e.Mechanism(a); if (mech != null) sc.Authenticate(mech, ct); else sc.Authenticate(a.UserName ?? a.Email, Secrets.Get("pw:" + a.Id) ?? "", ct);
                            l.Add(new DiagStep { Name = "Sending", Ok = true, Words = "Ready to send through " + a.SmtpHost + "." });
                            try { sc.Disconnect(true, ct); } catch { }
                        }
                        catch (Exception x) { l.Add(new DiagStep { Name = "Sending", Words = Plain(x, a.SmtpHost, a.SmtpPort) }); }
                    }
            }
            return l;
        }
        static DiagStep Dns(string host, string what)
        {
            if (string.IsNullOrWhiteSpace(host)) return new DiagStep { Name = "Finding the server", Words = "No server name is set for " + what + " - check the account's settings." };
            try { var ips = System.Net.Dns.GetHostAddresses(host); return new DiagStep { Name = "Finding the server", Ok = ips.Length > 0, Words = ips.Length > 0 ? "Found " + host + "." : "Couldn't find " + host + "." }; }
            catch { return new DiagStep { Name = "Finding the server", Words = "Couldn't find " + host + " - check the server name, or that this PC is online." }; }
        }
        // what went wrong, in plain words
        public static string Plain(Exception x, string host, int port)
        {
            if (x is AuthenticationException) return "The server didn't accept the user name or password. Check them (Accounts > Edit) - for Gmail, Yahoo and iCloud use an app password.";
            if (x is SslHandshakeException) return "The secure connection to " + host + " failed - the server's certificate wasn't trusted, or the security setting (SSL / STARTTLS) doesn't match port " + port + ".";
            if (x is OperationCanceledException) return "Stopped.";
            if (x is TimeoutException || x is IOException && x.Message.IndexOf("time", StringComparison.OrdinalIgnoreCase) >= 0) return host + " didn't answer in time - it may be busy, or a firewall is in the way.";
            var se = x as SocketException ?? x.InnerException as SocketException;
            if (se != null) return se.SocketErrorCode == SocketError.ConnectionRefused ? host + " refused the connection on port " + port + " - check the port number." : "Couldn't reach " + host + " on port " + port + " - check that this PC is online, and the port.";
            if (x is ServiceNotAuthenticatedException || x is ServiceNotConnectedException) return "The server closed the connection.";
            return "Something went wrong: " + SafeStart.Scrub(x.Message);
        }

        // ---- the cache
        public const string AsidePrefix = "_rebuild-";
        public static long CacheBytes(MailStore s, out long pcBytes)
        {
            pcBytes = 0; if (SizeOverride.HasValue) { pcBytes = SizeOverride.Value / 30; return SizeOverride.Value; }
            long all = 0; if (s.Memory || !Directory.Exists(s.Dir)) return 0;
            var pc = s.AccountDir(LocalFolders.Id);
            try
            {
                foreach (var f in Directory.EnumerateFiles(s.Dir, "*", SearchOption.AllDirectories))
                {
                    long n; try { n = new FileInfo(f).Length; } catch { continue; }
                    if (f.StartsWith(pc + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) pcBytes += n;
                    else if (f.IndexOf(Path.DirectorySeparatorChar + AsidePrefix, StringComparison.OrdinalIgnoreCase) < 0) all += n;
                }
            }
            catch { }
            return all + pcBytes;
        }
        public static string Size(long b) { return b >= 1L << 30 ? (b / (double)(1L << 30)).ToString("0.0") + " GB" : b >= 1L << 20 ? (b / (double)(1L << 20)).ToString("0") + " MB" : b >= 1024 ? (b / 1024) + " KB" : b + " bytes"; }

        public class Rebuilt { public string Aside; public List<string> Accounts = new List<string>(); }
        // move every account's cache aside (not On this PC) and download again; Undo puts it back
        public static Rebuilt RebuildCache(Controller ctl)
        {
            var s = ctl.Store; var r = new Rebuilt { Aside = Path.Combine(s.Dir, AsidePrefix + DateTime.Now.ToString("yyyyMMdd-HHmmss")) };
            foreach (var a in ctl.P.Accounts.ToList())
            {
                if (a.Id == LocalFolders.Id) continue;
                ctl.E.StopAccount(a.Id); s.Unload(a.Id);
                var dir = s.AccountDir(a.Id);
                if (!s.Memory && Directory.Exists(dir)) { Directory.CreateDirectory(r.Aside); Directory.Move(dir, Path.Combine(r.Aside, Path.GetFileName(dir))); }
                r.Accounts.Add(a.Id);
                s.Index(a.Id);
                if (!a.Off) ctl.E.StartAccount(a);
            }
            ctl.E.Fire();
            return r;
        }
        public static void UndoRebuild(Controller ctl, Rebuilt r)
        {
            var s = ctl.Store;
            foreach (var id in r.Accounts)
            {
                var a = ctl.P.Accounts.FirstOrDefault(x => x.Id == id); ctl.E.StopAccount(id); s.Unload(id);
                var dir = s.AccountDir(id); var from = Path.Combine(r.Aside, Path.GetFileName(dir));
                if (!s.Memory && Directory.Exists(from))
                {
                    if (Directory.Exists(dir)) try { Directory.Delete(dir, true); } catch { }
                    Directory.Move(from, dir);
                }
                s.Index(id);
                if (a != null && !a.Off) ctl.E.StartAccount(a);
            }
            try { if (Directory.Exists(r.Aside) && !Directory.EnumerateFileSystemEntries(r.Aside).Any()) Directory.Delete(r.Aside); } catch { }
            ctl.E.Fire();
        }

        // ---- reset look
        public class LookWas { public string Look, ReadingPane, Density; public bool Accent, Conversations; public int TextSize; }
        public static LookWas ResetLook(Controller ctl)
        {
            var S = ctl.S; var was = new LookWas { Look = S.Look, ReadingPane = S.ReadingPane, Density = S.Density, Accent = S.UseHallowAccent, Conversations = S.Conversations, TextSize = S.TextSize };
            S.Look = "hallow"; S.ReadingPane = "right"; S.Density = "comfortable"; S.UseHallowAccent = true; S.Conversations = true; S.TextSize = 100; S.Save();
            return was;
        }
        public static void UndoLook(Controller ctl, LookWas w)
        {
            var S = ctl.S; S.Look = w.Look; S.ReadingPane = w.ReadingPane; S.Density = w.Density; S.UseHallowAccent = w.Accent; S.Conversations = w.Conversations; S.TextSize = w.TextSize; S.Save();
        }
        static void Relook(MainWindow w) { w.c.ApplyLook(); w.Rebuild(); w.Show("settings"); }

        // ---- Settings > Diagnostics
        public static UIElement[] Items(MainWindow w)
        {
            var ctl = w.c; var l = new List<UIElement>();
            var row = new WrapPanel { Margin = new Thickness(-10, 0, 0, 6) };
            row.Children.Add(Ui.Ghost("Test connection", () => TestWindow(w).ShowDialog(), "Check every account: finding the server, the secure connection, signing in, sending"));
            l.Add(row);
            l.Add(Ui.Switch("Keep a diagnostic log (scrubbed: no addresses, names or passwords)", ctl.S.DiagLog, on => { ctl.S.DiagLog = on; ctl.S.Save(); if (on) Line("diagnostic log on: Hallow Email " + Program.Version); }));
            if (ctl.S.DiagLog) { var lr = new WrapPanel { Margin = new Thickness(-10, 0, 0, 6) }; lr.Children.Add(Ui.Ghost("Show the log", () => LogWindow(w).ShowDialog())); l.Add(lr); }
            long pc; var all = CacheBytes(ctl.Store, out pc);
            l.Add(Ui.Muted("Mail cache: " + Size(all - pc) + (pc > 0 ? " (plus " + Size(pc) + " in folders On this PC, which Rebuild never touches)" : "") + ".", 12, 4));
            var cr = new WrapPanel { Margin = new Thickness(-10, 0, 0, 0) };
            cr.Children.Add(Ui.Ghost("Rebuild cache...", () =>
            {
                if (!Dialogs.Confirm(w, "Rebuild the mail cache?", "Hallow Email downloads your mail list again from the servers. Use it if messages look wrong or are missing. Your mail on the servers, your settings and folders On this PC aren't touched. You can undo it straight away.", "Rebuild", false)) return;
                try { var r = RebuildCache(ctl); w.Undoable("The cache is being rebuilt.", () => { UndoRebuild(ctl, r); w.Show(w.Page); }); w.BuildSide(); w.Show("settings"); }
                catch (Exception x) { w.Say("Couldn't rebuild the cache: " + x.Message); }
            }, "Download the mail list again (mail On this PC stays)"));
            cr.Children.Add(Ui.Ghost("Reset look...", () =>
            {
                var was = ResetLook(ctl); Relook(w); w.Undoable("The look is back to how it started.", () => { UndoLook(ctl, was); Relook(w); });
            }, "Light / dark, accent, reading pane, density, text size back to how they started"));
            l.Add(cr);
            if (SafeStart.On) l.Add(Ui.Muted("Hallow Email is in Safe mode: sync, rules, sweeps and smart cards are off until the next normal start.", 11.5, 0));
            return l.ToArray();
        }
        public static Window TestWindow(MainWindow w)
        {
            var ctl = w.c; var win = Dialogs.Make("Hallow Email", 560, w);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            win.Content = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 640 };
            sp.Children.Add(Ui.T("Connection test", 15, true, null, 4));
            sp.Children.Add(Ui.Muted("Each account, step by step. Nothing is sent and nothing changes.", 12, 12));
            var accs = ctl.P.Accounts.Where(a => a.Id != LocalFolders.Id).ToList();
            if (accs.Count == 0) sp.Children.Add(Ui.Muted("No accounts yet.", 12, 0));
            var cts = new CancellationTokenSource();
            foreach (var a in accs)
            {
                var acc = a; var box = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
                box.Children.Add(Ui.T(a.Display, 13, true, null, 4));
                var steps = new StackPanel(); box.Children.Add(steps);
                steps.Children.Add(Ui.Muted(Snap.On ? "" : "Testing...", 12, 0));
                sp.Children.Add(box);
                if (Snap.On && SnapSteps != null) { Fill(steps, SnapSteps(acc)); continue; }
                new Thread(() =>
                {
                    List<DiagStep> r; try { r = Test(ctl.E, acc, cts.Token); } catch (Exception x) { r = new List<DiagStep> { new DiagStep { Name = "Test", Words = Plain(x, acc.ImapHost, acc.ImapPort) } }; }
                    Line("connection test " + acc.Id + ": " + string.Join(", ", r.Select(s => s.Name + "=" + (s.Ok ? (s.Warn ? "warn" : "ok") : "failed"))));
                    try { win.Dispatcher.BeginInvoke(new Action(() => { Fill(steps, r); A11y.Live(steps, acc.Display + ": " + (r.All(s => s.Ok) ? "all good" : "something needs a look")); })); } catch { }
                }) { IsBackground = true, Name = "connection test" }.Start();
            }
            var bar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            var ok = Ui.Btn("Close", () => win.Close(), true); ok.Margin = new Thickness(0); bar.Children.Add(ok); sp.Children.Add(bar);
            win.Closed += (s, e) => cts.Cancel();
            return win;
        }
        public static Func<Account, List<DiagStep>> SnapSteps;
        public static void Fill(StackPanel steps, List<DiagStep> r)
        {
            steps.Children.Clear();
            foreach (var s in r)
            {
                var d = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var ic = Icons.Make(s.Ok ? (s.Warn ? "circle-info" : "check") : "triangle-exclamation", 12, Ui.R(s.Ok ? (s.Warn ? "Muted" : "Green") : "Red")); ic.Margin = new Thickness(0, 2, 8, 0); ic.VerticalAlignment = VerticalAlignment.Top; d.Children.Add(ic);
                var t = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
                t.Inlines.Add(new System.Windows.Documents.Run(s.Name + ": ") { FontWeight = FontWeights.SemiBold }); t.Inlines.Add(new System.Windows.Documents.Run(s.Words));
                AutomationProperties.SetName(d, s.Name + ", " + (s.Ok ? "OK" : "problem") + ": " + s.Words);
                d.Children.Add(t); steps.Children.Add(d);
            }
        }
        public static Window LogWindow(MainWindow w)
        {
            var win = Dialogs.Make("Hallow Email", 640, w); var sp = new DockPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = sp;
            var head = new StackPanel(); DockPanel.SetDock(head, Dock.Top); sp.Children.Add(head);
            head.Children.Add(Ui.T("Diagnostic log", 15, true, null, 4));
            head.Children.Add(Ui.Muted("Addresses, names, your Windows user name and passwords are replaced as it's written. Kept on this PC only.", 12, 10));
            var bar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) }; DockPanel.SetDock(bar, Dock.Bottom); sp.Children.Add(bar);
            var text = ReadLog(); var lines = text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries); if (lines.Length > 400) text = string.Join("\r\n", lines.Skip(lines.Length - 400));
            bar.Children.Add(Ui.Ghost("Copy", () => Clip.Set(text), "Copy the log"));
            var ok = Ui.Btn("Close", () => win.Close(), true); ok.Margin = new Thickness(0); bar.Children.Add(ok);
            var box = new TextBox { Text = text.Length == 0 ? "(nothing yet)" : text, IsReadOnly = true, FontFamily = Ui.Mono, FontSize = 11.5, Height = 320, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Style = Ui.S("Field") };
            AutomationProperties.SetName(box, "Diagnostic log"); sp.Children.Add(box);
            return win;
        }
    }
}
