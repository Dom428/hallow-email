// Hallow Email 2.1 - the reader's Security / phishing notes with the app's own DKIM / DMARC check (Dkim210.cs): the notes show at once
// (with your provider's verdict), and the check on this PC runs off the UI thread - DNS lookups can take a moment - then the notes are
// drawn again with its result in plain words, a "Details" button for each signature, and your provider's verdict as a second opinion.
// It never runs in --snap (made-up results are put in the cache instead) and tests use a fake resolver.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace HallowEmail
{
    public partial class Reader
    {
        StackPanel hintsHost;
        public static bool CheckInline;   // tests: run the check on the calling thread
        void Hints210(StackPanel top, MailItem m, bool firstTime)
        {
            var host = new StackPanel(); hintsHost = host; top.Children.Add(host);
            var own = Auth210.Cached(m);
            FillHints(host, m, firstTime, own, own == null && !Snap.On);
            if (own != null || Snap.On) return;
            var raw = c.Store.Body(m); if (raw == null) { FillHints(host, m, firstTime, null, false); return; }
            var key = m.Key;
            if (CheckInline) { AuthVerdict v = null; try { v = Auth210.For(m, raw); } catch { } FillHints(host, m, firstTime, v, false); return; }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                AuthVerdict v = null; try { v = Auth210.For(m, raw); } catch { }
                try { Root.Dispatcher.BeginInvoke(new Action(() => { if (item == null || item.Key != key || hintsHost != host) return; FillHints(host, m, firstTime, v, false); })); } catch { }
            });
        }
        void FillHints(StackPanel host, MailItem m, bool firstTime, AuthVerdict own, bool checking)
        {
            host.Children.Clear();
            foreach (var h in Phish.Check(m, firstTime, own))
            {
                var key = h.Level == "red" ? "Red" : h.Level == "amber" ? "Amber" : h.Level == "green" ? "Green" : "Lilac";
                var icon = h.Level == "red" || h.Level == "amber" ? "triangle-exclamation" : h.Level == "green" ? "circle-check" : "circle-info";
                var dp = new DockPanel(); var ic = Icons.Make(icon, 13, Ui.R(key)); ic.Margin = new Thickness(0, 1, 8, 0); ic.VerticalAlignment = VerticalAlignment.Top; dp.Children.Add(ic);
                if (own != null && h.Text == Auth210.Headline(own))
                {
                    var o = own; var det = Ui.Ghost("Details", () => Dialogs.Info(w, "Sender check on this PC", string.Join("\n", Auth210.Lines(o)) + "\n\nThese checks use the sender's published keys and policy (DNS). Your provider's verdict: " + (o.Provider ?? "none in the headers") + "."), "What was checked: each signature (DKIM), the sender's policy (DMARC) and SPF");
                    det.Margin = new Thickness(8, -5, -6, -5); det.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(det, Dock.Right); dp.Children.Add(det);
                }
                dp.Children.Add(Ui.T(h.Text, 12, false, Ui.R("Text")));
                host.Children.Add(Bar(dp, key, key + "Bg"));
            }
            if (checking)
            {
                var t = Ui.Muted("Checking the sender's signature on this PC...", 11.5); t.Margin = new Thickness(12, 2, 0, 2);
                System.Windows.Automation.AutomationProperties.SetName(t, "Checking the sender's signature"); host.Children.Add(t);
            }
        }
    }
}
