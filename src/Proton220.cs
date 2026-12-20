// Hallow Email 2.2 - Proton Mail through Proton Mail Bridge. Proton lets other mail apps in only through its own Bridge app (paid plans),
// which runs on this PC and offers IMAP on 127.0.0.1:1143 and SMTP on 127.0.0.1:1025 (STARTTLS), with a Bridge password it shows you.
// Bridge uses a self-signed certificate. Certificate checks are never turned off: only for a Bridge account whose server is this PC
// (127.0.0.1, ::1, localhost) does Hallow Email show the certificate's SHA-256 fingerprint and ask once whether to trust it, keep that
// fingerprint (Account.BridgeCert), and from then on accept only that exact certificate - a different one (Bridge makes a new one when
// it's reinstalled) asks again. Any other server keeps the normal Windows check, whatever the account.
// Proton encrypts your mail end to end; Bridge decrypts it on this PC and hands it to Hallow Email, which keeps it in its encrypted cache.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using MailKit;

namespace HallowEmail
{
    public static class ProtonBridge
    {
        public const string Id = "proton";
        public const string NotRunning = "Proton Mail Bridge isn't running. Open Bridge, sign in, then try again.";
        public const string Details = "Proton encrypts your mail end to end. Proton Mail Bridge, running on this PC, decrypts it and hands it to Hallow Email, which keeps it in its encrypted cache here - nothing goes anywhere else.";
        public static readonly Preset Preset = new Preset
        {
            Id = Id, Name = "Proton Mail (via Bridge)", Icon = "shield-halved", Imap = "127.0.0.1", ImapPort = 1143, ImapSec = "starttls", Smtp = "127.0.0.1", SmtpPort = 1025, SmtpSec = "starttls", SentByServer = true,
            Help = "Proton Mail works with other mail apps through Proton Mail Bridge (Proton's own app, on paid plans):\n1. Install Proton Mail Bridge from proton.me/mail/bridge and sign in to it with your Proton account.\n2. In Bridge, click your account, then \"IMAP/SMTP\" (or \"Mailbox configuration\") - it shows a user name and a Bridge password.\n3. Paste that Bridge password below - not your Proton password. Your Proton address is the user name.\nBridge must be running whenever Hallow Email gets your mail. The ports below are Bridge's defaults - change them if Bridge shows others.\n\n" + Details,
            HelpUrl = "https://proton.me/mail/bridge"
        };
        public static Profile Book;   // where a trusted fingerprint is saved (set by the app)
        // asks whether to trust Bridge's certificate: (account, SHA-256 fingerprint, it changed) -> yes / no. Tests swap in their own.
        public static Func<Account, string, bool, bool> Ask = AskOnScreen;
        static readonly HashSet<string> declined = new HashSet<string>();   // fingerprints you said no to in this run (asked once)

        public static bool Is(Account a) { return a != null && a.Preset == Id; }
        public static bool IsLocal(string host)
        {
            var h = (host ?? "").Trim().Trim('[', ']').ToLowerInvariant();
            return h == "127.0.0.1" || h == "::1" || h == "localhost";
        }
        public static string Sha256(X509Certificate cert)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(cert.GetRawCertData())).Replace("-", ":");
        }
        // what MailKit asks before a TLS connection is used
        public static bool Check(Account a, string host, X509Certificate cert, SslPolicyErrors errors)
        {
            if (!Is(a) || !IsLocal(host)) return errors == SslPolicyErrors.None;   // never pinned: the normal check
            if (cert == null) return false;
            var fp = Sha256(cert);
            if (!string.IsNullOrEmpty(a.BridgeCert) && string.Equals(a.BridgeCert, fp, StringComparison.OrdinalIgnoreCase)) return true;
            lock (declined) if (declined.Contains(a.Id + "|" + fp)) return false;
            bool yes; try { yes = Ask != null && Ask(a, fp, !string.IsNullOrEmpty(a.BridgeCert)); } catch { yes = false; }
            if (!yes) { lock (declined) declined.Add(a.Id + "|" + fp); return false; }
            a.BridgeCert = fp; var p = Book; if (p != null) p.Save();
            return true;
        }
        public static void ForgetDeclined() { lock (declined) declined.Clear(); }
        // hooks the check into an IMAP / SMTP client before it connects (only does anything for a Bridge account)
        public static void Secure(MailService client, Account a, string host)
        {
            if (client == null || !Is(a) || !IsLocal(host)) return;
            client.ServerCertificateValidationCallback = (s, cert, chain, errors) => Check(a, host, cert, errors);
            client.CheckCertificateRevocation = false;   // a self-signed certificate on this PC has nothing to check against
        }
        // plain words for what went wrong with a Bridge account, or null
        public static string Explain(Account a, Exception e)
        {
            if (!Is(a) || e == null) return null;
            for (var x = e; x != null; x = x.InnerException)
            {
                var se = x as SocketException;
                if (se != null && (se.SocketErrorCode == SocketError.ConnectionRefused || se.SocketErrorCode == SocketError.TimedOut || se.SocketErrorCode == SocketError.HostUnreachable)) return NotRunning;
                if (x is MailKit.Security.SslHandshakeException) return "Hallow Email didn't connect, because Proton Mail Bridge's certificate isn't the one you trusted on this PC (or you said no). Try again to see its fingerprint.";
            }
            if ((e.Message ?? "").IndexOf("actively refused", StringComparison.OrdinalIgnoreCase) >= 0) return NotRunning;
            return null;
        }
        static bool AskOnScreen(Account a, string fp, bool changed)
        {
            if (Snap.On || MailSettings.Headless) return false;
            var app = Application.Current; if (app == null) return false;
            bool r = false;
            try
            {
                app.Dispatcher.Invoke(new Action(() =>
                {
                    Window owner = null; foreach (Window w in app.Windows) if (w.IsActive) owner = w;
                    r = Dialogs.Confirm(owner, changed ? "Proton Mail Bridge's certificate changed. Trust the new one on this PC?" : "Trust Proton Mail Bridge's certificate on this PC?", Question(a, fp, changed), "Trust it", false);
                }));
            }
            catch { r = false; }
            return r;
        }
        public static string Question(Account a, string fp, bool changed)
        {
            return (changed ? "Bridge makes a new certificate when it's reinstalled. If you didn't reinstall or reset Bridge, say no.\n\n" : "Proton Mail Bridge on this PC uses its own certificate. Hallow Email keeps its fingerprint and from now on connects only to Bridge with exactly this certificate.\n\n")
                + "For " + (a == null ? "" : a.Email) + ", SHA-256 fingerprint:\n" + fp;
        }

        // ---- folders: Bridge shows Proton's folders as "Folders/..." and labels as "Labels/..."
        public static bool IsContainer(Account a, FolderInfo f) { return Is(a) && f != null && (f.Name == "Folders" || f.Name == "Labels"); }
        public static bool IsLabel(Account a, FolderInfo f) { return Is(a) && f != null && f.Name != null && f.Name.StartsWith("Labels/", StringComparison.Ordinal); }
        public static string Name(Account a, FolderInfo f)
        {
            if (!Is(a) || f == null || f.Name == null) return f == null ? "" : f.Short;
            if (f.Name.StartsWith("Folders/", StringComparison.Ordinal)) return f.Name.Substring(8).Replace("/", " / ");
            if (f.Name.StartsWith("Labels/", StringComparison.Ordinal)) return f.Name.Substring(7).Replace("/", " / ");
            return f.Short;
        }
    }
}
