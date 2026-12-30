// Hallow Email 1.6 - read receipts.
//  - Writing: "Ask for a read receipt" adds Disposition-Notification-To (RFC 8098) with your From address.
//  - Reading: when someone asks, Settings > Reading > Read receipts decides - Ask (the default: a bar above the mail with Send / Don't
//    send), Always, or Never. Even with Always, newsletters, automatic mail, Junk and people you've never written to are only asked
//    about, never answered by themselves. A receipt is sent once per message and only after the message was shown.
//  - The receipt is a proper RFC 8098 message disposition notification (multipart/report).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using MimeKit;

namespace HallowEmail
{
    public static class Receipts
    {
        static string Key(MailItem m) { return m.Account + "|" + (m.MessageId ?? m.Key); }
        public static string Answer(Profile p, MailItem m) { string v; lock (p) return p.Receipts.TryGetValue(Key(m), out v) ? v : null; }
        static void Mark(Profile p, MailItem m, string v) { lock (p) { p.Receipts[Key(m)] = v; if (p.Receipts.Count > 3000) foreach (var k in p.Receipts.Keys.Take(500).ToList()) p.Receipts.Remove(k); } p.Save(); }
        // may this one be answered without asking? (only with "Always", and only for real people you know)
        public static bool Known(Controller c, MailItem m)
        {
            if (m == null || string.IsNullOrEmpty(m.Dnt)) return false;
            if (!string.IsNullOrEmpty(m.ListUnsubscribe) || !string.IsNullOrEmpty(m.ListId) || (m.Category ?? "people") != "people" || !string.IsNullOrEmpty(m.SpamWhy) || m.Screened) return false;
            if (!string.IsNullOrEmpty(m.Precedence) && "bulk list junk".Contains(m.Precedence.ToLowerInvariant())) return false;
            if (!string.IsNullOrEmpty(m.AutoSubmitted) && !m.AutoSubmitted.StartsWith("no", StringComparison.OrdinalIgnoreCase)) return false;
            var ct = Contacts.Find(c.P, m.FromAddr); if (ct == null || ct.Sent == 0) return false;   // somebody you've written to
            return string.Equals(m.Dnt, m.FromAddr, StringComparison.OrdinalIgnoreCase);              // and the receipt goes back to them, not elsewhere
        }
        // what the reader shows: "ask" (the bar), "auto" (send it now), or null (nothing)
        public static string Plan(Controller c, MailItem m)
        {
            if (m == null || string.IsNullOrEmpty(m.Dnt) || Answer(c.P, m) != null || c.E.IsMine(m.FromAddr)) return null;
            var s = c.S.ReadReceipts ?? "ask"; if (s == "never") return null;
            if (s == "always" && Known(c, m)) return "auto";
            return "ask";
        }
        // the receipt itself (RFC 8098)
        public static MimeMessage Build(Account a, MailItem m, bool manual)
        {
            var msg = new MimeMessage(); msg.From.Add(new MailboxAddress(a.Name ?? "", a.Email)); msg.To.Add(MailboxAddress.Parse(m.Dnt));
            msg.Subject = "Read: " + (m.Subject ?? ""); if (!string.IsNullOrEmpty(m.MessageId)) { msg.InReplyTo = m.MessageId; msg.References.Add(m.MessageId); }
            msg.Headers.Add("Auto-Submitted", manual ? "auto-replied" : "auto-replied");
            var text = new TextPart("plain") { Text = "This is a read receipt for the message you sent to " + a.Email + (m.When != DateTime.MinValue ? " on " + m.When.ToString("ddd d MMM yyyy HH:mm") : "") + "\r\nSubject: " + (m.Subject ?? "") + "\r\n\r\nIt was shown on the recipient's screen. That doesn't always mean it was read or understood.\r\n" };
            var report = new StringBuilder();
            report.Append("Reporting-UA: Hallow Email; Hallow Email ").Append(Program.Version).Append("\r\n");
            report.Append("Final-Recipient: rfc822;").Append(a.Email).Append("\r\n");
            if (!string.IsNullOrEmpty(m.MessageId)) report.Append("Original-Message-ID: <").Append(m.MessageId.Trim('<', '>')).Append(">\r\n");
            report.Append("Disposition: ").Append(manual ? "manual-action/MDN-sent-manually" : "automatic-action/MDN-sent-automatically").Append("; displayed\r\n");
            var mdn = new MimePart("message", "disposition-notification") { Content = new MimeContent(new MemoryStream(Encoding.ASCII.GetBytes(report.ToString()))), ContentTransferEncoding = ContentEncoding.SevenBit };
            var mp = new Multipart("report") { text, mdn }; mp.ContentType.Parameters.Add("report-type", "disposition-notification");
            msg.Body = mp; msg.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId();
            return msg;
        }
        public static string Send(Controller c, MailItem m, bool manual)
        {
            var a = c.P.Find(m.Account); if (a == null) return "That account isn't here any more.";
            if (string.IsNullOrEmpty(m.Dnt) || !Contacts.Valid(m.Dnt)) return "The read receipt address isn't valid.";
            var msg = Build(a, m, manual); c.E.Queue(a, msg, DateTime.Now, false); Mark(c.P, m, "sent"); c.Log("read receipt " + (manual ? "sent" : "sent automatically")); return null;
        }
        public static void Decline(Controller c, MailItem m) { Mark(c.P, m, "declined"); c.Log("read receipt declined"); }
        // the reader's bar
        public static FrameworkElement Bar(MainWindow w, MailItem m, Action rebuild)
        {
            var plan = Plan(w.c, m); if (plan == null) return null;
            if (plan == "auto") { var err = Send(w.c, m, false); if (err == null) w.Say("Read receipt sent to " + m.Dnt + " (Settings > Reading)."); return null; }
            var wp = new DockPanel();
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(btns, Dock.Right);
            var send = Ui.Btn("Send receipt", () => { var err = Send(w.c, m, true); w.Say(err ?? "Read receipt sent."); rebuild(); }); send.Margin = new Thickness(8, -4, 0, -4); send.Padding = new Thickness(10, 3, 10, 3); btns.Children.Add(send);
            var no = Ui.Ghost("Don't send", () => { Decline(w.c, m); rebuild(); }); no.Margin = new Thickness(4, -5, 0, -5); btns.Children.Add(no);
            wp.Children.Add(btns);
            var ic = Icons.Make("envelope-open", 13, Ui.R("Muted")); ic.Margin = new Thickness(0, 1, 8, 0); ic.VerticalAlignment = VerticalAlignment.Center; wp.Children.Add(ic);
            var who = string.IsNullOrEmpty(m.FromName) ? m.FromAddr : m.FromName;
            var t = Ui.T(who + " asked for a read receipt" + (string.Equals(m.Dnt, m.FromAddr, StringComparison.OrdinalIgnoreCase) ? "." : " (to " + m.Dnt + ")."), 12, false, Ui.R("Text")); t.VerticalAlignment = VerticalAlignment.Center; wp.Children.Add(t);
            return new Border { Child = wp, Background = Ui.R("Bg"), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 4, 0, 4) };
        }
    }
}
