// Hallow Email 2.0 - safe start. <data folder>\startup.json remembers whether the last start got going: it says "pending" from the
// moment Hallow Email starts until it has run for 45 seconds (or quits normally). If the last two starts never got that far (a crash,
// or it was killed while starting) the next one opens in Safe mode: no Hallow Email Sync, no calendar / tasks / contacts sync, no rules
// or sweeps, no smart cards, and a calm banner with Show what went wrong / Try normal start / Copy report. "--safe" asks for it too.
// Crash reports shown or copied from here are scrubbed: no addresses, user names, PC names, user folders or stored secrets.
using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace HallowEmail
{
    [DataContract]
    public class StartMark
    {
        [DataMember] public bool Pending;      // set when a start begins, cleared once it has run a while or quit cleanly
        [DataMember] public int Crashed;       // how many starts in a row didn't get going
        [DataMember] public string Started;    // when the last start began (ISO, local)
        [DataMember] public string Version;    // the version that started
        [DataMember] public bool Forced;       // the last start was asked for with --safe
    }

    public static class SafeStart
    {
        public static bool On;             // this run is in Safe mode
        public static string Why;          // "crashes" | "asked"
        public static int CrashedStarts;   // what startup.json said when this run began
        public static readonly TimeSpan HealthyAfter = TimeSpan.FromSeconds(45);
        public static string FilePath { get { return Path.Combine(MailSettings.Dir, "startup.json"); } }

        public static StartMark Read()
        {
            try { if (File.Exists(FilePath)) { var m = Json.Read<StartMark>(File.ReadAllBytes(FilePath)); if (m != null) return m; } } catch { }
            return new StartMark();
        }
        static void Write(StartMark m) { if (MailSettings.Frozen) return; try { Files.WriteAtomic(FilePath, Json.Bytes(m)); } catch { } }

        // a start begins: was the one before it unfinished? Two unfinished starts in a row (or --safe) = Safe mode
        public static bool Begin(bool asked)
        {
            var m = Read();
            m.Crashed = m.Pending ? m.Crashed + 1 : 0;
            CrashedStarts = m.Crashed;
            On = asked || m.Crashed >= 2; Why = asked ? "asked" : On ? "crashes" : null;
            m.Pending = true; m.Started = DateTime.Now.ToString("s"); m.Version = Program.Version; m.Forced = asked;
            Write(m);
            return On;
        }
        // it got going (45 seconds up) or quit normally: the next start is a normal one
        public static void Healthy()
        {
            var m = Read(); if (!m.Pending && m.Crashed == 0) return;
            m.Pending = false; m.Crashed = 0; Write(m);
        }
        // "Try normal start": forget the unfinished starts
        public static void Reset() { var m = Read(); m.Pending = false; m.Crashed = 0; m.Forced = false; Write(m); }

        // ---- the crash report, scrubbed (shown, copied)
        public static string Scrub(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var t = text;
            foreach (var sec in Crash.Secrets ?? new string[0]) if (!string.IsNullOrEmpty(sec) && sec.Length >= 4) t = t.Replace(sec, "<secret>");
            t = Regex.Replace(t, @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", "<address>");
            t = Regex.Replace(t, @"(?i)([A-Z]:\\Users\\)[^\\\r\n""<>|]+", "$1<you>");
            t = Regex.Replace(t, @"(?i)(/Users/|/home/)[^/\r\n""]+", "$1<you>");
            var user = Environment.UserName; if (!string.IsNullOrEmpty(user) && user.Length >= 3) t = Regex.Replace(t, Regex.Escape(user), "<you>", RegexOptions.IgnoreCase);
            var pc = Environment.MachineName; if (!string.IsNullOrEmpty(pc) && pc.Length >= 3) t = Regex.Replace(t, Regex.Escape(pc), "<pc>", RegexOptions.IgnoreCase);
            return t;
        }
        public static string Report()
        {
            var f = Crash.Last(); if (f == null) return null;
            try { return Scrub(File.ReadAllText(f)); } catch { return null; }
        }

        // ---- the banner at the top of the main window
        public static FrameworkElement Banner(MainWindow w)
        {
            if (!On) return null;
            var sp = new StackPanel();
            var head = Icons.WithText("shield-halved", "Hallow Email started in Safe mode", 14, Ui.R("Text")); sp.Children.Add(head);
            var why = Why == "asked" ? "You asked for it (--safe)." : "It closed unexpectedly during the last " + Math.Max(2, CrashedStarts) + " starts, so it's being careful.";
            var t = Ui.Muted(why + " Your mail is here and new mail still arrives; Hallow Email Sync, calendar, tasks and contacts sync, rules, sweeps and smart cards are paused until the next normal start.", 12, 0);
            t.Margin = new Thickness(22, 4, 0, 8); sp.Children.Add(t);
            var row = new WrapPanel { Margin = new Thickness(14, 0, 0, 0) };
            row.Children.Add(Ui.Ghost("Show what went wrong", () => ShowReport(w), "The last crash report, with addresses, names and folders taken out"));
            var normal = Ui.Btn("Try normal start", () => TryNormal(w), true, "Restart Hallow Email normally"); normal.Margin = new Thickness(4, 0, 4, 0); row.Children.Add(normal);
            row.Children.Add(Ui.Ghost("Copy report", () => CopyReport(w), "Copy the scrubbed crash report, to paste into a message"));
            sp.Children.Add(row);
            return new Border { Background = Ui.R("Panel"), CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 12, 16, 12), Child = sp };
        }
        public static Window ReportWindow(string report, Window owner)
        {
            return Dialogs.InfoWindow("What went wrong", report ?? "There's no crash report on this PC - it may have been stopped from outside (for example by Task Manager) while starting.", null, owner);
        }
        public static void ShowReport(MainWindow w) { if (Dialogs.AutoAnswer != null) return; ReportWindow(Report(), w).ShowDialog(); }
        public static void CopyReport(MainWindow w)
        {
            var r = Report() ?? "Hallow Email " + Program.Version + ": no crash report on this PC.";
            Clip.Set(r); w.Say("Copied the crash report (scrubbed: no addresses, names or folders).");
        }
        public static void TryNormal(MainWindow w)
        {
            if (!Dialogs.Confirm(w, "Restart Hallow Email normally?", "It closes and opens again with sync, rules, sweeps and smart cards back on. If it closes unexpectedly twice more, it comes back in Safe mode.", "Restart", false)) return;
            Reset(); w.c.Restart();
        }
    }

    // the clipboard, so tests and --snap never touch the real one
    public static class Clip
    {
        public static Action<string> Override;
        public static string Last;
        public static void Set(string text)
        {
            Last = text;
            if (Override != null) { Override(text); return; }
            if (Snap.On || MailSettings.TestDir != null) return;
            try { Clipboard.SetText(text ?? ""); } catch { }
        }
    }
}
