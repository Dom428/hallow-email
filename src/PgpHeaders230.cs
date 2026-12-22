// Hallow Email 2.3 - protected headers for PGP mail (the "Memory Hole" / protected-headers="v1" way Thunderbird, Proton, K-9 and
// Enigmail write it, which RFC 9788 "Header Protection for Cryptographically Protected Email" grew out of):
//   - sending: the root of what gets signed / encrypted carries a copy of the real From, To, Cc, Reply-To, Subject, Date, Message-ID,
//     In-Reply-To and References (never Bcc - everyone who can decrypt would see it), and its Content-Type says protected-headers="v1".
//     Encrypted mail then goes out with "..." as its outer subject (a setting, on by default); signed-only mail keeps its subject.
//   - reading: when the decrypted (or validly signed) part carries protected headers - protected-headers="v1", or RFC 9788's hp="cipher" /
//     hp="clear" - its Subject is the one shown in the list, the reader, search and replies. The "legacy display" part that Thunderbird and
//     Enigmail add for older apps (a text part with just "Subject: ...") and RFC 9788's hp-legacy-display block are hidden.
// From / To / Date are still the outer ones (the mail servers need them); only the subject is hidden from them.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using MimeKit;

namespace HallowEmail
{
    // what an email's protected (inner) headers say
    public class InnerHeaders
    {
        public string Subject, From, To, Cc, ReplyTo, Date, MessageId, Kind, OuterSubject;   // Kind: "v1", "cipher" or "clear"
        public bool Encrypted;   // found inside the encrypted part (not just under a signature)
    }

    public static class ProtectedHeaders
    {
        public const string Placeholder = "...";
        // the header fields copied inside, in this order (Bcc never)
        public static readonly string[] Copied = { "From", "To", "Cc", "Reply-To", "Subject", "Date", "Message-ID", "In-Reply-To", "References" };
        static readonly ConditionalWeakTable<MimeMessage, string> real = new ConditionalWeakTable<MimeMessage, string>();

        // "...", "[...]", "Encrypted Message", "Re: ..." - what apps put outside when the real subject is encrypted
        public static bool IsPlaceholder(string subject)
        {
            if (subject == null) return false;
            var n = Threads.Norm(subject);
            return n == "..." || n == "\u2026" || n == "[...]" || n == "encrypted message" || n == "encrypted subject" || n == "(encrypted)";
        }

        // ---- sending
        public static void Add(MimeEntity root, MimeMessage msg)
        {
            foreach (var f in Copied) root.Headers.RemoveAll(f);
            int at = 0;
            foreach (var f in Copied)
                foreach (var h in msg.Headers.Where(x => x.Field.Equals(f, StringComparison.OrdinalIgnoreCase)).ToList())
                    root.Headers.Insert(at++, h.Clone());
            root.ContentType.Parameters["protected-headers"] = "v1";
        }
        // the outer subject becomes "..."; the real one is remembered for this message object (the outbox, follow-ups, the undo bar)
        public static void Hide(MimeMessage msg)
        {
            var s = msg.Subject ?? "";
            lock (real) { real.Remove(msg); real.Add(msg, s); }
            msg.Subject = Placeholder;
        }
        public static string SubjectOf(MimeMessage msg)
        {
            if (msg == null) return null; string s;
            lock (real) if (real.TryGetValue(msg, out s)) return s;
            return msg.Subject;
        }

        // ---- reading
        public static InnerHeaders Read(MimeEntity root, string outerSubject)
        {
            if (root == null) return null;
            var ct = root.ContentType; var v1 = ct.Parameters["protected-headers"]; var hp = ct.Parameters["hp"];
            string kind = !string.IsNullOrEmpty(hp) && (hp.Trim().ToLowerInvariant() == "cipher" || hp.Trim().ToLowerInvariant() == "clear") ? hp.Trim().ToLowerInvariant() : !string.IsNullOrEmpty(v1) ? "v1" : null;
            if (kind == null) return null;
            Func<string, string> H = n => { var x = root.Headers.FirstOrDefault(h => h.Field.Equals(n, StringComparison.OrdinalIgnoreCase)); return x == null ? null : (x.Value ?? "").Trim(); };
            return new InnerHeaders { Kind = kind, Subject = H("Subject"), From = H("From"), To = H("To"), Cc = H("Cc"), ReplyTo = H("Reply-To"), Date = H("Date"), MessageId = H("Message-ID"), OuterSubject = outerSubject };
        }
        // the subject to show: from inside an encrypted part, or under a signature that checks out (null = use the outer one)
        public static string TrustedSubject(PgpInfo s)
        {
            if (s == null || s.Protected == null || s.Protected.Subject == null) return null;
            if (s.Protected.Encrypted ? !s.Decrypted : !(s.Signed && s.Known && s.Valid)) return null;
            return s.Protected.Subject;
        }
        // a real subject outside that isn't the protected one: changed on the way (the reader says so, in amber)
        public static bool SubjectChanged(PgpInfo s)
        {
            var inner = TrustedSubject(s); if (inner == null || s.Protected.OuterSubject == null || IsPlaceholder(s.Protected.OuterSubject)) return false;
            return Threads.Norm(s.Protected.OuterSubject) != Threads.Norm(inner);
        }
        // the cached message takes the inner subject (true = it changed)
        public static bool Adopt(MailItem it, BodyView v)
        {
            var s = v == null ? null : TrustedSubject(v.Pgp); if (it == null || s == null || it.Subject == s) return false;
            if (it.OuterSubject == null) it.OuterSubject = it.Subject;
            it.Subject = s; return true;
        }

        // legacy display parts for apps that don't know protected headers: Thunderbird / Enigmail's own part ("Subject: ..." in a text
        // part marked protected-headers), and RFC 9788's hp-legacy-display lines at the top of a text part (or its HTML div)
        public static void StripLegacy(MimeEntity root)
        {
            var mp = root as Multipart; if (mp == null) { Lines(root); return; }
            foreach (var child in mp.ToList())
            {
                var tp = child as TextPart;
                if (tp != null && !string.IsNullOrEmpty(tp.ContentType.Parameters["protected-headers"]) && (tp.ContentType.MediaSubtype.Equals("rfc822-headers", StringComparison.OrdinalIgnoreCase) || (tp.IsPlain && OnlyHeaders(tp))))
                { mp.Remove(child); continue; }
                if (child is Multipart) StripLegacy(child); else Lines(child);
            }
        }
        static bool OnlyHeaders(TextPart tp)
        {
            string t; try { t = tp.Text ?? ""; } catch { return false; }
            var lines = t.Replace("\r\n", "\n").Split('\n').Where(x => x.Trim().Length > 0).ToList();
            return lines.Count > 0 && lines.Count <= 12 && lines.All(x => Regex.IsMatch(x, @"^[A-Za-z][A-Za-z0-9-]*:\s") || x.StartsWith(" ") || x.StartsWith("\t"));
        }
        static void Lines(MimeEntity e)
        {
            var tp = e as TextPart; if (tp == null || tp.ContentType.Parameters["hp-legacy-display"] != "1") return;
            string t; try { t = tp.Text ?? ""; } catch { return; }
            if (tp.IsHtml) tp.Text = Regex.Replace(t, @"<div[^>]*class=""header-protection-legacy-display""[^>]*>.*?</div>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            else if (tp.IsPlain)
            {
                var n = t.Replace("\r\n", "\n"); var blank = n.IndexOf("\n\n", StringComparison.Ordinal);
                if (blank > 0 && n.Substring(0, blank).Split('\n').All(x => Regex.IsMatch(x, @"^[A-Za-z][A-Za-z0-9-]*:\s"))) tp.Text = n.Substring(blank + 2);
            }
        }
    }
}
