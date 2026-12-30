// Hallow Email 1.7 - S/MIME. Reading: signed mail (multipart/signed or opaque signed-data) is checked with SignedCms, encrypted mail
// (enveloped-data) is opened with EnvelopedCms and your own certificate; the reader shows a Security card (who signed it, whether it
// was changed, whether it was encrypted). Writing: Sign and Encrypt in the composer (defaults per account), using the certificate you
// pick in Settings > Accounts > Certificate... from your own Windows certificates (CurrentUser\My - read only, nothing is ever added
// there). Senders' certificates from signed mail are remembered in your encrypted profile so you can encrypt to them later. Uses only
// what .NET Framework 4.8 ships (System.Security.Cryptography.Pkcs); PGP isn't in this version.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MimeKit;
using MimeKit.IO;

namespace HallowEmail
{
    public class SmimeInfo
    {
        public bool Signed, Valid, Trusted, Encrypted, Decrypted;
        public string Signer, SignerEmail, Thumbprint, Issuer, Error;
        public DateTime NotAfter;
        public X509Certificate2 Cert;
    }

    // where your own certificates (with private keys) come from: Windows in the app, an in-memory list in the tests
    public interface ICertStore { List<X509Certificate2> Mine(); }
    public class WindowsCertStore : ICertStore
    {
        public List<X509Certificate2> Mine()
        {
            var r = new List<X509Certificate2>();
            try
            {
                using (var st = new X509Store(StoreName.My, StoreLocation.CurrentUser))
                {
                    st.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                    foreach (var c in st.Certificates) if (c.HasPrivateKey && c.NotAfter > DateTime.Now.AddYears(-1)) r.Add(c);
                }
            }
            catch { }
            return r;
        }
    }
    public class MemoryCertStore : ICertStore { public readonly List<X509Certificate2> Certs = new List<X509Certificate2>(); public List<X509Certificate2> Mine() { return Certs.ToList(); } }

    public static class Smime
    {
        public static ICertStore Store = new WindowsCertStore();
        public static Profile Book;          // remembers senders' certificates (set by the app)
        public static bool CheckChain = true; // tests: self-made certificates aren't trusted by Windows (the signature itself is still checked)
        static FormatOptions Dos() { var f = FormatOptions.Default.Clone(); f.NewLineFormat = NewLineFormat.Dos; return f; }
        static byte[] Bytes(MimeEntity e) { using (var ms = new MemoryStream()) { e.WriteTo(Dos(), ms); return ms.ToArray(); } }
        static byte[] Decoded(MimePart p) { using (var ms = new MemoryStream()) { p.Content.DecodeTo(ms); return ms.ToArray(); } }
        static bool Is(ContentType t, string sub) { return t.MediaType.Equals("application", StringComparison.OrdinalIgnoreCase) && (t.MediaSubtype.Equals(sub, StringComparison.OrdinalIgnoreCase) || t.MediaSubtype.Equals("x-" + sub, StringComparison.OrdinalIgnoreCase)); }
        public static string EmailOf(X509Certificate2 c)
        {
            if (c == null) return null;
            var e = c.GetNameInfo(X509NameType.EmailName, false); if (!string.IsNullOrEmpty(e)) return e.ToLowerInvariant();
            foreach (var x in c.Extensions) if (x.Oid != null && x.Oid.Value == "2.5.29.17") { var t = x.Format(false); var m = System.Text.RegularExpressions.Regex.Match(t, @"RFC822 Name=([^,\s]+)"); if (m.Success) return m.Groups[1].Value.ToLowerInvariant(); }
            return null;
        }
        public static string NameOf(X509Certificate2 c) { var n = c.GetNameInfo(X509NameType.SimpleName, false); return string.IsNullOrEmpty(n) ? c.Subject : n; }

        // ---- reading: unwraps encryption and signatures (up to three layers), leaving the readable part as the message body
        public static SmimeInfo Open(MimeMessage m)
        {
            SmimeInfo info = null;
            for (int depth = 0; depth < 3 && m.Body != null; depth++)
            {
                var b = m.Body;
                var part = b as MimePart;
                if (part != null && Is(part.ContentType, "pkcs7-mime"))
                {
                    if (info == null) info = new SmimeInfo();
                    var type = (part.ContentType.Parameters["smime-type"] ?? "").ToLowerInvariant(); var data = Decoded(part);
                    byte[] inner = null;
                    if (type == "signed-data" || (type == "" && LooksSigned(data)))
                    {
                        var cms = new SignedCms(); try { cms.Decode(data); } catch (Exception e) { info.Signed = true; info.Error = "The signature couldn't be read: " + e.Message; return info; }
                        Check(cms, info); inner = cms.ContentInfo.Content;
                    }
                    else
                    {
                        info.Encrypted = true;
                        var env = new EnvelopedCms();
                        try { env.Decode(data); env.Decrypt(new X509Certificate2Collection(Store.Mine().ToArray())); inner = env.ContentInfo.Content; info.Decrypted = true; }
                        catch (Exception e) { info.Error = "It's encrypted for a certificate that isn't on this PC, so it can't be opened here (" + e.Message.Trim().TrimEnd('.') + ")."; m.Body = new TextPart("plain") { Text = "This email is encrypted (S/MIME) for a certificate that isn't on this PC." }; return info; }
                    }
                    try { using (var ms = new MemoryStream(inner)) m.Body = MimeEntity.Load(ms); } catch { m.Body = new TextPart("plain") { Text = System.Text.Encoding.UTF8.GetString(inner) }; }
                    continue;
                }
                var mp = b as Multipart;
                if (mp != null && mp.ContentType.MediaSubtype.Equals("signed", StringComparison.OrdinalIgnoreCase) && mp.Count == 2 && mp[1] is MimePart && Is(mp[1].ContentType, "pkcs7-signature"))
                {
                    if (info == null) info = new SmimeInfo();
                    var content = mp[0]; var sig = Decoded((MimePart)mp[1]);
                    try { var cms = new SignedCms(new ContentInfo(Bytes(content)), true); cms.Decode(sig); Check(cms, info); }
                    catch (Exception e) { info.Signed = true; info.Error = "The signature couldn't be read: " + e.Message; }
                    m.Body = content;
                    continue;
                }
                break;
            }
            return info;
        }
        static bool LooksSigned(byte[] data) { try { var c = new SignedCms(); c.Decode(data); return true; } catch { return false; } }
        static void Check(SignedCms cms, SmimeInfo info)
        {
            info.Signed = true;
            var si = cms.SignerInfos.Count > 0 ? cms.SignerInfos[0] : null; var cert = si == null ? null : si.Certificate;
            if (cert != null) { info.Cert = cert; info.Signer = NameOf(cert); info.SignerEmail = EmailOf(cert); info.Thumbprint = cert.Thumbprint; info.Issuer = cert.GetNameInfo(X509NameType.SimpleName, true); info.NotAfter = cert.NotAfter; }
            try { cms.CheckSignature(true); info.Valid = true; } catch (CryptographicException e) { info.Valid = false; info.Error = "The signature doesn't match - the email was changed after it was signed, or the signature is broken (" + e.Message.Trim().TrimEnd('.') + ")."; return; }
            if (cert != null && CheckChain)
            {
                try { using (var ch = new X509Chain()) { ch.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; ch.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag; info.Trusted = ch.Build(cert); } }
                catch { info.Trusted = false; }
            }
            if (info.Valid && cert != null && Book != null && info.SignerEmail != null) Remember(Book, cert);
        }
        public static void Remember(Profile p, X509Certificate2 c)
        {
            var e = EmailOf(c); if (e == null) return; var b64 = Convert.ToBase64String(c.RawData);
            bool changed; lock (p) { string cur; changed = !p.SmimeCerts.TryGetValue(e, out cur) || cur != b64; if (changed) p.SmimeCerts[e] = b64; }
            if (changed) p.Save();
        }
        public static X509Certificate2 CertFor(Profile p, string email)
        {
            string b64; lock (p) if (!p.SmimeCerts.TryGetValue((email ?? "").Trim().ToLowerInvariant(), out b64)) return null;
            try { var c = new X509Certificate2(Convert.FromBase64String(b64)); return c.NotAfter > DateTime.Now ? c : null; } catch { return null; }
        }
        public static X509Certificate2 Own(Account a)
        {
            if (a == null || string.IsNullOrEmpty(a.SmimeCert)) return null;
            return Store.Mine().FirstOrDefault(c => string.Equals(c.Thumbprint, a.SmimeCert, StringComparison.OrdinalIgnoreCase));
        }
        // who you can't encrypt to yet (no certificate from a signed email of theirs)
        public static List<string> Missing(Profile p, MimeMessage msg)
        {
            return msg.To.Mailboxes.Concat(msg.Cc.Mailboxes).Concat(msg.Bcc.Mailboxes).Select(x => (x.Address ?? "").ToLowerInvariant()).Distinct().Where(x => CertFor(p, x) == null).ToList();
        }

        // ---- writing: sign (multipart/signed, SHA-256, detached) and / or encrypt (enveloped-data, AES-256) - for every recipient and you
        public static MimeEntity Protect(MimeEntity body, X509Certificate2 signer, List<X509Certificate2> recipients)
        {
            var e = body;
            if (signer != null)
            {
                e.Prepare(EncodingConstraint.SevenBit, 76);
                var bytes = Bytes(e); MimeEntity parsed; using (var ms = new MemoryStream(bytes)) parsed = MimeEntity.Load(ms);
                var cms = new SignedCms(new ContentInfo(bytes), true);
                var cs = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, signer) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"), IncludeOption = X509IncludeOption.EndCertOnly };
                cs.SignedAttributes.Add(new Pkcs9SigningTime(DateTime.UtcNow));
                cms.ComputeSignature(cs, true);
                var sig = new MimePart("application", "pkcs7-signature") { Content = new MimeContent(new MemoryStream(cms.Encode())), ContentTransferEncoding = ContentEncoding.Base64, ContentDisposition = new ContentDisposition(ContentDisposition.Attachment), FileName = "smime.p7s" };
                var mp = new Multipart("signed"); mp.ContentType.Parameters["protocol"] = "application/pkcs7-signature"; mp.ContentType.Parameters["micalg"] = "sha-256";
                mp.Add(parsed); mp.Add(sig); e = mp;
            }
            if (recipients != null && recipients.Count > 0)
            {
                var env = new EnvelopedCms(new ContentInfo(Bytes(e)), new AlgorithmIdentifier(new Oid("2.16.840.1.101.3.4.1.42")));
                var rs = new CmsRecipientCollection(); foreach (var r in recipients.GroupBy(x => x.Thumbprint).Select(g => g.First())) rs.Add(new CmsRecipient(SubjectIdentifierType.IssuerAndSerialNumber, r));
                env.Encrypt(rs);
                var part = new MimePart("application", "pkcs7-mime") { Content = new MimeContent(new MemoryStream(env.Encode())), ContentTransferEncoding = ContentEncoding.Base64, ContentDisposition = new ContentDisposition(ContentDisposition.Attachment), FileName = "smime.p7m" };
                part.ContentType.Parameters["smime-type"] = "enveloped-data"; part.ContentType.Name = "smime.p7m";
                e = part;
            }
            return e;
        }
        // what Send does with the composer's Sign / Encrypt: error text, or null when done (msg changed in place)
        public static string Apply(Profile p, Account a, MimeMessage msg, bool sign, bool encrypt)
        {
            if (!sign && !encrypt) return null;
            var mine = Own(a);
            if (mine == null) return "Pick your certificate first (Settings > Accounts > Certificate...).";
            List<X509Certificate2> to = null;
            if (encrypt)
            {
                var miss = Missing(p, msg);
                if (miss.Count > 0) return "Can't encrypt to " + string.Join(", ", miss.Take(3)) + (miss.Count > 3 ? " and " + (miss.Count - 3) + " more" : "") + " yet - Hallow Email needs a signed email from them first (or turn Encrypt off).";
                to = msg.To.Mailboxes.Concat(msg.Cc.Mailboxes).Concat(msg.Bcc.Mailboxes).Select(x => CertFor(p, x.Address)).ToList();
                to.Add(new X509Certificate2(mine.RawData));   // and you, so the Sent copy opens
            }
            try { msg.Body = Protect(msg.Body, sign ? mine : null, to); }
            catch (CryptographicException e) { return "S/MIME didn't work: " + e.Message.Trim(); }
            return null;
        }
    }

    // ---------------- the reader's Security card, the composer's Sign / Encrypt, Settings > Accounts > Certificate...
    public static class SmimeUi
    {
        public static FrameworkElement Card(MainWindow w, MailItem m, BodyView body)
        {
            var s = body == null ? null : body.Security; if (s == null) return null;
            bool bad = (s.Signed && !s.Valid) || (s.Encrypted && !s.Decrypted);
            bool mismatch = s.Signed && s.Valid && s.SignerEmail != null && !string.Equals(s.SignerEmail, m.FromAddr, StringComparison.OrdinalIgnoreCase);
            var fg = bad ? "Red" : mismatch || (s.Signed && !s.Trusted) ? "Amber" : "Green"; var bg = fg + "Bg";
            var sp = new StackPanel();
            var head = new DockPanel();
            var ic = Icons.Make(bad ? "triangle-exclamation" : s.Encrypted ? "lock" : "shield-halved", 13, Ui.R(fg)); ic.Margin = new Thickness(0, 1, 8, 0); ic.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(ic);
            var bits = new List<string>();
            if (s.Encrypted) bits.Add(s.Decrypted ? "Encrypted" : "Encrypted - can't be opened here");
            if (s.Signed) bits.Add(!s.Valid ? "Signature doesn't match" : mismatch ? "Signed by someone else" : s.Trusted ? "Signed" : "Signed (certificate not trusted by Windows)");
            var t = Ui.T(string.Join("  |  ", bits), 12, true, Ui.R("Text")); t.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(t);
            sp.Children.Add(head);
            var lines = new List<string>();
            if (s.Signed && s.Signer != null) lines.Add("Signed by " + s.Signer + (s.SignerEmail != null ? " <" + s.SignerEmail + ">" : "") + (s.Issuer != null ? ", certificate from " + s.Issuer : "") + (s.NotAfter != DateTime.MinValue ? ", valid until " + s.NotAfter.ToString("d MMM yyyy") : "") + ".");
            if (mismatch) lines.Add("The certificate belongs to " + s.SignerEmail + ", not " + m.FromAddr + " - be careful.");
            if (s.Signed && s.Valid && !mismatch) lines.Add("Not changed since it was signed." + (s.SignerEmail != null ? " Their certificate is remembered, so you can send them encrypted mail." : ""));
            if (s.Encrypted && s.Decrypted) lines.Add("Only people with the right certificate could read it on the way.");
            if (s.Error != null) lines.Add(s.Error);
            foreach (var l in lines) { var x = Ui.Muted(l, 11.5); x.Margin = new Thickness(21, 3, 0, 0); x.TextWrapping = TextWrapping.Wrap; sp.Children.Add(x); }
            return new Border { Child = sp, Background = Ui.R(bg), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 4, 0, 4) };
        }

        // Settings > Accounts > Certificate...: your own certificates (from Windows, read only) for this account, and the defaults
        public static void Open(MainWindow w, Account a) { var win = Window(w.c, a, w); win.ShowDialog(); if (w.IsVisible) w.BuildPage(); }
        public static Window Window(Controller c, Account a, Window owner)
        {
            var win = Dialogs.Make("Hallow Email", 560, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = sp;
            sp.Children.Add(Ui.T("S/MIME certificate for " + a.Email, 16, true, null, 4));
            sp.Children.Add(Ui.Muted("Pick your own email certificate to sign mail and open mail encrypted for you. Hallow Email only reads your Windows certificates (Current user > Personal) - it never adds, changes or exports any.", 12, 10));
            var all = Smime.Store.Mine(); var mine = all.Where(x => Smime.EmailOf(x) == (a.Email ?? "").ToLowerInvariant()).ToList(); var others = all.Except(mine).ToList();
            var list = new StackPanel(); var group = "smime" + a.Id; string pick = a.SmimeCert;
            Action<X509Certificate2> row = x =>
            {
                var rb = new SwitchRadio { GroupName = group, IsChecked = string.Equals(x.Thumbprint, a.SmimeCert, StringComparison.OrdinalIgnoreCase), Margin = new Thickness(0, 4, 0, 4), Foreground = Ui.R("Text") };
                var tp = new StackPanel(); tp.Children.Add(Ui.T(Smime.NameOf(x) + (Smime.EmailOf(x) != null ? "  <" + Smime.EmailOf(x) + ">" : ""), 12.5, true, Ui.R("Text")));
                tp.Children.Add(Ui.Muted("From " + x.GetNameInfo(X509NameType.SimpleName, true) + ", valid until " + x.NotAfter.ToString("d MMM yyyy") + (x.NotAfter < DateTime.Now ? " (expired)" : ""), 11.5));
                rb.Content = tp; var th = x.Thumbprint; rb.Checked += (o, e) => pick = th; list.Children.Add(rb);
            };
            foreach (var x in mine) row(x);
            if (others.Count > 0 && mine.Count > 0) { var cap = Ui.Muted("Other certificates", 11.5, 2); cap.Margin = new Thickness(0, 8, 0, 2); list.Children.Add(cap); }
            foreach (var x in others) row(x);
            if (all.Count == 0) list.Children.Add(Ui.Muted("No certificates with a private key on this PC. Get an email (S/MIME) certificate from your organisation or a certificate provider, install it for your Windows user, then come back here.", 12, 6));
            else { var none = new SwitchRadio { GroupName = group, IsChecked = string.IsNullOrEmpty(a.SmimeCert), Content = "Don't use S/MIME for this account", Margin = new Thickness(0, 6, 0, 4), Foreground = Ui.R("Text") }; none.Checked += (o, e) => pick = null; list.Children.Add(none); }
            sp.Children.Add(new ScrollViewer { Content = list, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var sign = Ui.Switch("Sign new mail by default", a.SmimeSign, null); sign.Margin = new Thickness(0, 12, 0, 4); sp.Children.Add(sign);
            var enc = Ui.Switch("Encrypt new mail by default when I have everyone's certificate", a.SmimeEncrypt, null); sp.Children.Add(enc);
            sp.Children.Add(Ui.Muted("Their certificate comes with a signed email from them; Hallow Email keeps it (encrypted) after checking the signature.", 11.5, 4));
            var row2 = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            row2.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            row2.Children.Add(Ui.Btn("Save", () => { a.SmimeCert = pick; a.SmimeSign = pick != null && sign.IsChecked == true; a.SmimeEncrypt = pick != null && enc.IsChecked == true; c.P.Save(); c.Log("s/mime certificate " + (pick == null ? "cleared" : "set")); win.Close(); }, true));
            sp.Children.Add(row2);
            return win;
        }
    }

    public partial class ComposeWindow
    {
        // the composer's Sign / Encrypt pills (only for an account with a certificate)
        void SmimePills(Panel tl)
        {
            var a = c.P.Find(st.Account); if (a == null || string.IsNullOrEmpty(a.SmimeCert)) return;
            if (!st.SmimeSet) { st.Sign = a.SmimeSign; st.Encrypt = a.SmimeEncrypt; st.SmimeSet = true; }
            var s = new SwitchToggle { Style = Ui.S("Pill"), Content = "Sign", IsChecked = st.Sign, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Sign it with your certificate (S/MIME) - they can see it's really from you and unchanged", VerticalAlignment = VerticalAlignment.Center };
            s.Click += (o, e) => { st.Sign = s.IsChecked == true; dirty = true; }; tl.Children.Add(s);
            var x = new SwitchToggle { Style = Ui.S("Pill"), Content = "Encrypt", IsChecked = st.Encrypt, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Encrypt it (S/MIME) - only the people it's to can read it. Needs a signed email from each of them first.", VerticalAlignment = VerticalAlignment.Center };
            x.Click += (o, e) => { st.Encrypt = x.IsChecked == true; dirty = true; }; tl.Children.Add(x);
        }
    }
}
