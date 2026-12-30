// Hallow Email 2.2 - PGP on screen: Settings > Encryption (your keys, other people's keys, WKD / Autocrypt / remember switches), making
// and importing keys, the passphrase prompt, the reader's PGP card (like S/MIME's Security card: "Encrypted with PGP", "Signed by",
// a red "Signature doesn't match", "Unlock your key to read this", "Add key"), and the composer's Encrypt (PGP) / Sign (PGP) pills.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Org.BouncyCastle.Bcpg.OpenPgp;

namespace HallowEmail
{
    public static class PgpUi
    {
        public static Func<MyPgpKey, string, string> AutoPass;   // tests: answers the passphrase prompt
        public static Func<string, string> AutoSaveTo;            // tests: where an export goes (null = cancelled)

        // ---------------- Settings > Encryption
        public static UIElement[] Items(MainWindow w)
        {
            var c = w.c; var S = c.S; var l = new List<UIElement>();
            l.Add(Ui.Muted("Two kinds of email encryption: S/MIME uses a certificate from your organisation (Accounts > Certificate...). PGP (OpenPGP) uses keys you make yourself and works with Proton Mail, GnuPG, Thunderbird and other PGP apps.", 12, 10));
            l.Add(Sub("Your PGP keys"));
            var mine = PgpStore.All();
            foreach (var k in mine) l.Add(MyRow(w, k));
            if (mine.Count == 0) l.Add(Ui.Muted("No PGP keys yet. Make one for an account's address, or import one you already have (an .asc file from Proton, GnuPG or Thunderbird).", 12, 6));
            var acts = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
            var mk = Ui.Btn("Create a key...", () => { CreateWindow(c, w, null).ShowDialog(); w.Show("settings"); }, true, "Make a new PGP key for one of your addresses");
            acts.Children.Add(mk);
            var im = Ui.Ghost("Import a key...", () => Import(w), "Your own secret key, or someone's public key (.asc)"); im.Margin = new Thickness(6, 0, 0, 0); acts.Children.Add(im);
            l.Add(acts);
            l.Add(Ui.Muted("Your secret keys stay only on this PC: encrypted for your Windows user, and still locked by your passphrase. They never go through Hallow Email Sync.", 11.5, 10));
            // remember an unlocked key
            var rem = new WrapPanel();
            foreach (var n in new[] { 0, 5, 15, 60 })
            {
                var nn = n; var t = new SwitchToggle { Style = Ui.S("Chip"), Content = n == 0 ? "Don't" : n + " min", IsChecked = S.PgpRememberMinutes == n, Margin = new Thickness(0, 0, 6, 0) };
                System.Windows.Automation.AutomationProperties.SetName(t, n == 0 ? "Don't remember the passphrase" : "Remember an unlocked key for " + n + " minutes");
                t.Click += (s, e) => { S.PgpRememberMinutes = nn; S.Save(); Pgp.Forget(); w.Show("settings"); }; rem.Children.Add(t);
            }
            var remRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) }; var rt = Ui.Muted("Keep a key unlocked", 12.5); rt.Width = 150; rt.VerticalAlignment = VerticalAlignment.Center; remRow.Children.Add(rt); remRow.Children.Add(rem);
            l.Add(remRow);
            l.Add(Ui.Muted("Only while Hallow Email is open, in memory - the passphrase is never saved. Locking Hallow Email locks your keys too.", 11.5, 8));
            l.Add(Ui.Switch("Look up recipients' keys (WKD) when I turn on Encrypt (PGP)", S.PgpWkd, on => { S.PgpWkd = on; S.Save(); }));
            l.Add(Ui.Muted("Asks the recipient's own mail domain (for example proton.me) for their published key - the way Proton shares keys. That domain learns that someone looked up that address's key, nothing more. No keyservers.", 11.5, 6));
            l.Add(Ui.Switch("Put my public key in mail I send (Autocrypt), so other PGP apps can write back encrypted", S.PgpAutocrypt, on => { S.PgpAutocrypt = on; S.Save(); }));
            l.Add(Ui.Switch("Hide the subject of encrypted mail (it shows as \"...\" outside; PGP apps show the real one)", S.PgpHideSubject, on => { S.PgpHideSubject = on; S.Save(); }));   // 2.3
            l.Add(Ui.Muted("PGP protects what an email says, its attachments and - since 2.3 - its subject (protected headers, the way Thunderbird and Proton do it). Not who it's from and to, or when it was sent.", 11.5, 10));
            // other people's keys
            l.Add(Sub("Other people's keys"));
            List<PgpPeer> peers; lock (c.P) peers = c.P.PgpPeers.OrderBy(x => x.Email).ToList();
            foreach (var x in peers) l.Add(PeerRow(w, x));
            if (peers.Count == 0) l.Add(Ui.Muted("None yet. They come from mail people send you (Add key), from a key file you import, or from their mail domain (WKD) when you encrypt to them.", 12, 4));
            l.Add(SyncLine(w, peers));   // 2.3
            return l.ToArray();
        }
        // 2.3: which of these came from Sync, and what goes there (public keys only)
        public static string SyncText(Controller c, List<PgpPeer> peers)
        {
            var on = c != null && c.Sync != null && c.Sync.On;
            int from = peers.Count(x => PgpKeySync.FromSync(x) || x.NewSource == "sync"), idle = PgpKeySync.NotUsedHere(c.P);
            var s = from == 0 ? "" : from == 1 ? "1 of these came from your other PC through Hallow Email Sync (marked \"from your other PC\"). " : from + " of these came from your other PCs through Hallow Email Sync (marked \"from your other PC\"). ";
            if (idle > 0) s += (idle == 1 ? "1 more key from your other PCs isn't used here" : idle + " more keys from your other PCs aren't used here") + " - you kept the key you had for that address. ";
            s += on ? "Other people's public keys go to your other PCs and stay in step - never your own secret keys or passphrases. Removing one here removes it there too."
                    : "With Hallow Email Sync on (Settings > Sync), other people's public keys go to your other PCs too - never your own secret keys or passphrases.";
            return s;
        }
        static FrameworkElement SyncLine(MainWindow w, List<PgpPeer> peers)
        {
            var d = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            var ic = Icons.Make("arrows-rotate", 11, Ui.R("Muted")); ic.Margin = new Thickness(0, 2, 8, 0); ic.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(ic, Dock.Left); d.Children.Add(ic);
            var t = Ui.Muted(SyncText(w.c, peers), 11.5); t.TextWrapping = TextWrapping.Wrap; d.Children.Add(t);
            return d;
        }
        static TextBlock Sub(string s) { var t = Ui.T(s, 13, true, Ui.R("Text"), 6); t.Margin = new Thickness(0, 6, 0, 6); return t; }
        static FrameworkElement MyRow(MainWindow w, MyPgpKey k)
        {
            var c = w.c; var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            sp.Children.Add(Icons.WithText("key", (string.IsNullOrEmpty(k.Name) ? "" : k.Name + "  ") + "<" + k.Email + ">", 13, Ui.R("Text")));
            DateTime made; var when = DateTime.TryParse(k.Created, out made) ? made.ToString("d MMM yyyy") : "";
            var info = Ui.Muted(k.Algo + "  |  made " + when + "  |  " + (Pgp.IsUnlocked(k) ? "unlocked for now" : "locked"), 11.5); info.Margin = new Thickness(21, 2, 0, 0); sp.Children.Add(info);
            var fp = Ui.Num("Fingerprint " + Pgp.Pretty(k.Fp), 11.5, Ui.R("Muted")); fp.Margin = new Thickness(21, 2, 0, 0); fp.TextWrapping = TextWrapping.Wrap; sp.Children.Add(fp);
            var b = new WrapPanel { Margin = new Thickness(11, 4, 0, 0) };
            b.Children.Add(Ui.Ghost("Export public key...", () => { var r = ExportPublic(w, k); if (r != null) w.Say(r); }, "Save your public key (.asc) to give to people"));
            b.Children.Add(Ui.Ghost("Export secret key...", () => { var r = ExportSecret(w, k); if (r != null) w.Say(r); }, "A backup of your secret key - keep it safe"));
            if (Pgp.IsUnlocked(k)) b.Children.Add(Ui.Ghost("Lock", () => { Pgp.Lock(k); w.Show("settings"); }, "Forget the unlocked key now"));
            else b.Children.Add(Ui.Ghost("Unlock...", () => { if (UnlockFlow(w, k, "to use it")) w.Show("settings"); }, "Type the passphrase to use the key"));
            b.Children.Add(Ui.Danger("Delete", () =>
            {
                if (!Dialogs.Confirm(w, "Delete your PGP key for " + k.Email + "?", "Mail encrypted to this key can't be opened on this PC any more, unless you import the key again from a backup (Export secret key). Fingerprint " + Pgp.Pretty(k.Fp) + ".", "Delete", true)) return;
                PgpStore.Remove(k.Fp); c.Log("pgp key deleted"); w.Show("settings");
            }));
            sp.Children.Add(b); return sp;
        }
        static string SourceText(string s) { return s == "autocrypt" ? "from their email (Autocrypt)" : s == "attached" ? "attached to their email" : s == "wkd" ? "from their mail domain (WKD)" : s == "sync" ? "from your other PC (Hallow Email Sync)" : "imported"; }
        static FrameworkElement PeerRow(MainWindow w, PgpPeer x)
        {
            var c = w.c; var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            sp.Children.Add(Icons.WithText("key", x.Email, 12.5, Ui.R("Text")));
            var fp = Ui.Num(Pgp.Pretty(x.Fp), 11.5, Ui.R("Muted")); fp.Margin = new Thickness(21, 2, 0, 0); fp.TextWrapping = TextWrapping.Wrap; sp.Children.Add(fp);
            var src = Ui.Muted(SourceText(x.Source), 11.5); src.Margin = new Thickness(21, 1, 0, 0); sp.Children.Add(src);
            var b = new WrapPanel { Margin = new Thickness(11, 2, 0, 0) };
            if (x.NewKey != null)
            {
                var warn = new StackPanel();
                var wt = Ui.T("A different key arrived for " + x.Email + " (" + SourceText(x.NewSource) + ").", 12, true, Ui.R("Text")); wt.TextWrapping = TextWrapping.Wrap; warn.Children.Add(wt);
                var wf = Ui.Num("New fingerprint " + Pgp.Pretty(x.NewFp), 11.5, Ui.R("Muted")); wf.TextWrapping = TextWrapping.Wrap; warn.Children.Add(wf);
                var wm = Ui.Muted(x.NewSource == "sync" ? "Your other PC uses this key for them, and this PC uses the one above. Hallow Email keeps using the one above until you choose - check with them which key is theirs." : "Hallow Email keeps using the old key until you choose. If they didn't tell you they made a new key, keep the old one - someone may be pretending to be them.", 11.5); wm.TextWrapping = TextWrapping.Wrap; warn.Children.Add(wm);
                var wb = new WrapPanel { Margin = new Thickness(-10, 4, 0, 0) };
                wb.Children.Add(Ui.Ghost("Use the new key", () => { PgpPeers.UseNew(c.P, x.Email); w.Show("settings"); }));
                wb.Children.Add(Ui.Ghost("Keep the old one", () => { PgpPeers.KeepOld(c.P, x.Email); w.Show("settings"); }));
                warn.Children.Add(wb);
                sp.Children.Add(new Border { Child = warn, Background = Ui.R("AmberBg"), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(21, 6, 0, 4) });
            }
            b.Children.Add(Ui.Ghost("Remove", () => { if (!Dialogs.Confirm(w, "Remove the PGP key for " + x.Email + "?", "You won't be able to send them encrypted mail until you add a key again." + (c.Sync != null && c.Sync.On ? " It's removed on your other PCs too (Hallow Email Sync)." : ""), "Remove", true)) return; PgpPeers.Remove(c.P, x.Email); w.Show("settings"); }, "Forget this key"));
            sp.Children.Add(b); return sp;
        }

        // ---------------- making a key
        public static Window CreateWindow(Controller c, Window owner, string email)
        {
            var win = Dialogs.Make("Hallow Email", 560, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = sp;
            sp.Children.Add(Ui.T("Create a PGP key", 16, true, null, 4));
            sp.Children.Add(Ui.Muted("Your key has two halves: a public key you give to people (Hallow Email adds it to mail you send), and a secret key that stays on this PC. Pick a passphrase you'll remember - nobody can get it back for you.", 12, 12));
            var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) }); g.ColumnDefinitions.Add(new ColumnDefinition()); int r = 0;
            Action<string, FrameworkElement> line = (lb, el) => { g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); var t = Ui.Muted(lb, 12.5); t.VerticalAlignment = VerticalAlignment.Center; Grid.SetRow(t, r); g.Children.Add(t); el.Margin = new Thickness(0, 0, 0, 8); Grid.SetRow(el, r); Grid.SetColumn(el, 1); g.Children.Add(el); r++; };
            var addr = new ComboBox { Style = Ui.S("Combo") };
            foreach (var a in c.P.Accounts) foreach (var e in new[] { a.Email }.Concat(a.SendAs ?? new List<string>()).Distinct())
            { var it = new ComboBoxItem { Content = e, Tag = a, Style = Ui.S("ComboItem") }; addr.Items.Add(it); if (string.Equals(e, email, StringComparison.OrdinalIgnoreCase)) addr.SelectedItem = it; }
            if (addr.SelectedItem == null && addr.Items.Count > 0) addr.SelectedIndex = 0;
            System.Windows.Automation.AutomationProperties.SetName(addr, "Address"); line("Address", addr);
            var first = addr.SelectedItem as ComboBoxItem; var name = Ui.Field(first == null ? "" : ((Account)first.Tag).Name ?? ""); System.Windows.Automation.AutomationProperties.SetName(name, "Your name"); line("Your name", name);
            bool rsa = false; var kind = new WrapPanel();
            var k1 = new SwitchToggle { Style = Ui.S("Chip"), Content = "Curve25519 (recommended)", IsChecked = true, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Ed25519 for signing and X25519 for encryption - small, fast, what Proton and GnuPG make" };
            var k2 = new SwitchToggle { Style = Ui.S("Chip"), Content = "RSA 4096", IsChecked = false, ToolTip = "For older PGP apps that don't know Curve25519. Takes a while to make." };
            k1.Click += (s, e) => { rsa = false; k1.IsChecked = true; k2.IsChecked = false; }; k2.Click += (s, e) => { rsa = true; k1.IsChecked = false; k2.IsChecked = true; };
            kind.Children.Add(k1); kind.Children.Add(k2); line("Kind", kind);
            var p1 = new PasswordBox { Style = Ui.S("Pass") }; System.Windows.Automation.AutomationProperties.SetName(p1, "Passphrase"); line("Passphrase", p1);
            var p2 = new PasswordBox { Style = Ui.S("Pass") }; System.Windows.Automation.AutomationProperties.SetName(p2, "Passphrase again"); line("Again", p2);
            sp.Children.Add(g);
            var msg = Ui.Muted("", 12.5); msg.TextWrapping = TextWrapping.Wrap; sp.Children.Add(msg);
            var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            row.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            bool busy = false;
            Button ok = null; ok = Ui.Btn("Create", () =>
            {
                if (busy) return; var it = addr.SelectedItem as ComboBoxItem;
                if (it == null) { msg.Text = "Add an account first."; msg.Foreground = Ui.R("Red"); return; }
                if (p1.Password.Length < 8) { msg.Text = "Use a passphrase of at least 8 characters - a few words is good."; msg.Foreground = Ui.R("Red"); return; }
                if (p1.Password != p2.Password) { msg.Text = "The two passphrases aren't the same."; msg.Foreground = Ui.R("Red"); return; }
                var em = (string)it.Content; var nm = name.Text; var pw = p1.Password; var useRsa = rsa;
                busy = true; msg.Text = useRsa ? "Making an RSA 4096 key - this can take a minute..." : "Making your key..."; msg.Foreground = Ui.R("Muted");
                Task.Factory.StartNew(() => PgpStore.Add(Pgp.Generate(nm, em, pw, useRsa))).ContinueWith(t =>
                {
                    busy = false;
                    if (t.Exception != null) { msg.Text = "The key couldn't be made: " + t.Exception.InnerException.Message; msg.Foreground = Ui.R("Red"); return; }
                    Pgp.Unlock(t.Result, pw); c.Log("pgp key made (" + t.Result.Algo + ")");
                    if (c.Main != null) c.Main.Say("Your PGP key for " + em + " is ready. Fingerprint " + Pgp.Short(t.Result.Fp) + ".");
                    win.Close();
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }, true);
            ok.Margin = new Thickness(0); row.Children.Add(ok); sp.Children.Add(row);
            return win;
        }

        // ---------------- import / export
        static void Import(MainWindow w)
        {
            if (Snap.On) return;
            var d = new Microsoft.Win32.OpenFileDialog { Filter = "PGP keys|*.asc;*.pub;*.key;*.gpg;*.pgp|All files|*.*", Title = "Import a PGP key" };
            if (d.ShowDialog(w) != true) return;
            byte[] data; try { data = File.ReadAllBytes(d.FileName); } catch (Exception e) { w.Say("Couldn't read the file: " + e.Message); return; }
            w.Say(ImportBytes(w.c, w, data)); w.Show("settings");
        }
        // what an imported file holds: your secret keys (kept here, still locked by their passphrase) and other people's public keys - asks first
        public static string ImportBytes(Controller c, Window owner, byte[] data)
        {
            var secrets = new List<PgpSecretKeyRing>(); var publics = new List<PgpPublicKeyRing>();
            try { Pgp.ReadKeys(data, secrets, publics); } catch { }
            if (secrets.Count == 0 && publics.Count == 0) return "That file has no PGP keys in it.";
            var said = new List<string>();
            foreach (var s in secrets)
            {
                var pub = s.GetPublicKey(); var who = (Pgp.NameOf(pub) ?? "") + " <" + string.Join(", ", Pgp.Emails(pub)) + ">";
                if (!Dialogs.Confirm(owner, "Import your secret key for " + who.Trim() + "?", "It's kept only on this PC, encrypted, and still locked by its own passphrase. Fingerprint " + Pgp.Pretty(Pgp.Fp(pub)) + ".", "Import", false)) continue;
                var k = PgpStore.Add(s); said.Add("your key for " + k.Email);
            }
            var mineFps = new HashSet<string>(PgpStore.All().Select(x => x.Fp));
            foreach (var r in publics)
            {
                var pub = r.GetPublicKey(); var fp = Pgp.Fp(pub); if (mineFps.Contains(fp)) continue;
                var emails = Pgp.Emails(pub); if (emails.Count == 0) { said.Add("a key without an email address (skipped)"); continue; }
                if (!Dialogs.Confirm(owner, "Add the PGP key for " + string.Join(", ", emails) + "?", "Check the fingerprint with them if you can (in person, or on a call):\n" + Pgp.Pretty(fp), "Add key", false)) continue;
                foreach (var e in emails) { var res = PgpPeers.Offer(c.P, e, Pgp.Armor(r.GetEncoded()), "import"); said.Add(res == "changed" ? e + " (a different key from the one you had - choose in Settings > Encryption)" : res == "added" || res == "same" ? e : e + ": " + res); }
            }
            return said.Count == 0 ? "Nothing was imported." : "Imported " + string.Join(", ", said) + ".";
        }
        static string SaveTo(Window owner, string name, string title)
        {
            if (AutoSaveTo != null) return AutoSaveTo(name);
            if (Snap.On) return null;
            var d = new Microsoft.Win32.SaveFileDialog { FileName = name, Filter = "PGP key|*.asc", Title = title };
            return d.ShowDialog(owner) == true ? d.FileName : null;
        }
        public static string ExportPublic(Window owner, MyPgpKey k)
        {
            var path = SaveTo(owner, "OpenPGP_0x" + k.Fp.Substring(k.Fp.Length - 16) + ".asc", "Export your public key"); if (path == null) return null;
            File.WriteAllText(path, Pgp.PublicArmor(k), Encoding.ASCII); return "Saved your public key to " + Path.GetFileName(path) + ". Give it to anyone who wants to write to you encrypted.";
        }
        public static string ExportSecret(Window owner, MyPgpKey k)
        {
            if (!Dialogs.Confirm(owner, "Export your secret key?", "Anyone with this file and your passphrase can read your encrypted mail and sign as you. Keep it somewhere safe (a USB stick in a drawer, a password manager) - never email it or put it in a shared folder.", "Export", true)) return null;
            var path = SaveTo(owner, "OpenPGP_0x" + k.Fp.Substring(k.Fp.Length - 16) + "_SECRET.asc", "Export your secret key"); if (path == null) return null;
            File.WriteAllText(path, k.Secret, Encoding.ASCII); return "Saved your secret key (still locked by your passphrase) to " + Path.GetFileName(path) + ".";
        }

        // ---------------- the passphrase prompt
        public static Window PassWindow(MyPgpKey k, string why, string error, Action<string> done, Window owner)
        {
            var win = Dialogs.Make("Hallow Email", 460, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = sp;
            sp.Children.Add(Icons.WithText("key", "Unlock your PGP key", 15, Ui.R("Text")));
            var t = Ui.Muted("Type the passphrase for " + (string.IsNullOrEmpty(k.Name) ? "" : k.Name + " ") + "<" + k.Email + "> " + why + ".", 12.5); t.Margin = new Thickness(0, 8, 0, 4); t.TextWrapping = TextWrapping.Wrap; sp.Children.Add(t);
            var fp = Ui.Num("Key " + Pgp.Short(k.Fp), 11.5, Ui.R("Muted")); fp.Margin = new Thickness(0, 0, 0, 10); sp.Children.Add(fp);
            var pb = new PasswordBox { Style = Ui.S("Pass") }; System.Windows.Automation.AutomationProperties.SetName(pb, "Passphrase"); sp.Children.Add(pb);
            if (error != null) { var er = Ui.T(error, 12, false, Ui.R("Red")); er.Margin = new Thickness(0, 6, 0, 0); sp.Children.Add(er); }
            var mins = Pgp.RememberMinutes; sp.Children.Add(Ui.Muted(mins == 0 ? "It stays unlocked only for this." : "It stays unlocked for " + mins + " minutes while Hallow Email is open (Settings > Encryption).", 11.5, 0));
            string answer = null;
            var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            row.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            var ok = Ui.Btn("Unlock", () => { answer = pb.Password; win.Close(); }, true); ok.Margin = new Thickness(0); ok.IsDefault = true; row.Children.Add(ok); sp.Children.Add(row);
            win.Loaded += (s, e) => pb.Focus();
            win.Closed += (s, e) => { if (done != null) done(answer); };
            return win;
        }
        public static string AskPass(Window owner, MyPgpKey k, string why, string error = null)
        {
            if (AutoPass != null) return AutoPass(k, why);
            if (Snap.On) return null;
            string r = null; PassWindow(k, why, error, a => r = a, owner).ShowDialog(); return r;
        }
        // asks until the passphrase is right (or you cancel)
        public static bool UnlockFlow(Window owner, MyPgpKey k, string why)
        {
            string err = null;
            for (int i = 0; i < 5; i++)
            {
                var p = AskPass(owner, k, why, err); if (p == null) return false;
                if (Pgp.Unlock(k, p)) return true;
                err = "That passphrase isn't right."; if (AutoPass != null) return false;
            }
            return false;
        }

        // ---------------- the reader's PGP card
        public static string Tone(PgpInfo s, string from)
        {
            if (s == null) return null;
            if (s.Damaged || (s.Signed && s.Known && !s.Valid)) return "Red";
            if (s.Locked || s.NoKey || (s.Signed && !s.Known) || Mismatch(s, from) || ProtectedHeaders.SubjectChanged(s)) return "Amber";   // 2.3: and a subject changed on the way
            return "Green";
        }
        static bool Mismatch(PgpInfo s, string from) { return s.Signed && s.Valid && s.SignerEmail != null && from != null && !string.Equals(s.SignerEmail, from, StringComparison.OrdinalIgnoreCase); }
        public static string Headline(PgpInfo s, string from)
        {
            var bits = new List<string>();
            if (s.Encrypted) bits.Add(s.Decrypted ? "Encrypted with PGP" : s.Locked ? "Encrypted with PGP - unlock your key to read it" : "Encrypted with PGP - can't be opened here");
            if (s.Signed) bits.Add(!s.Known ? "Signed with a key you don't have" : !s.Valid ? "Signature doesn't match" : Mismatch(s, from) ? "Signed by someone else" : "Signed by " + Who(s));
            if (bits.Count == 0 && s.Damaged) bits.Add("PGP - couldn't be read");
            return string.Join("  |  ", bits);
        }
        static string Who(PgpInfo s) { return (s.SignerName != null ? s.SignerName + " " : "") + (s.SignerEmail != null ? "<" + s.SignerEmail + ">" : ""); }
        public static List<string> Lines(PgpInfo s, string from)
        {
            var l = new List<string>();
            if (s.Signed && s.Known && s.Valid) l.Add("Signed by " + Who(s).Trim() + " - key " + Pgp.Short(s.SignerFp) + ". Not changed since it was signed.");
            if (s.Signed && s.Known && !s.Valid) l.Add("Signature doesn't match - the email was changed after it was signed. Don't trust what it says.");
            if (s.Signed && !s.Known) l.Add("Signed with a key you don't have" + (s.SignerKeyId != 0 ? " (key id " + Pgp.Short(Pgp.KeyIdHex(s.SignerKeyId)) + ")" : "") + ", so Hallow Email can't check it yet.");
            if (Mismatch(s, from)) l.Add("The key belongs to " + s.SignerEmail + ", not " + from + " - be careful.");
            var inner = ProtectedHeaders.TrustedSubject(s);   // 2.3: protected headers
            if (s.Encrypted && s.Decrypted) l.Add("Only the people it was encrypted for could read it on the way" + (s.Inline ? " (inline PGP)" : "") + "." + (inner != null && s.Protected.Encrypted && ProtectedHeaders.IsPlaceholder(s.Protected.OuterSubject) ? " The subject was encrypted too - only who it's from and to, and when, showed on the way." : " Its subject wasn't hidden on the way, nor who it's to."));
            if (ProtectedHeaders.SubjectChanged(s))
                l.Add("The subject outside said \"" + s.Protected.OuterSubject + "\" - the one shown is the " + (s.Protected.Encrypted ? "encrypted" : "signed") + " one from inside.");
            if (s.Error != null && !(s.Signed && !s.Known)) l.Add(s.Error);
            return l;
        }
        public static FrameworkElement Card(MainWindow w, MailItem m, BodyView body, Action rebuild)
        {
            if (body == null) return null; var c = w.c; var s = body.Pgp; var offers = body.PgpOffers ?? new List<PgpOffer>();
            if (s == null && offers.Count == 0) return null;
            var sp = new StackPanel(); var fg = s != null ? Tone(s, m.FromAddr) : offers.Any(o => o.Changed) ? "Amber" : "Lilac";
            if (s != null)
            {
                var head = new DockPanel();
                var ic = Icons.Make(fg == "Red" ? "triangle-exclamation" : s.Encrypted ? "lock" : "shield-halved", 13, Ui.R(fg)); ic.Margin = new Thickness(0, 1, 8, 0); ic.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(ic);
                var t = Ui.T(Headline(s, m.FromAddr), 12, true, Ui.R("Text")); t.VerticalAlignment = VerticalAlignment.Center; t.TextWrapping = TextWrapping.Wrap; head.Children.Add(t);
                sp.Children.Add(head);
                foreach (var ln in Lines(s, m.FromAddr)) { var x = Ui.Muted(ln, 11.5); x.Margin = new Thickness(21, 3, 0, 0); x.TextWrapping = TextWrapping.Wrap; sp.Children.Add(x); }
                var acts = new WrapPanel { Margin = new Thickness(11, 4, 0, 0) };
                if (s.Locked)
                {
                    var k = PgpStore.ByFp(s.LockedFp);
                    if (k != null) acts.Children.Add(Ui.Btn("Unlock your key to read this", () =>
                    {
                        if (!UnlockFlow(w, k, "to read this email")) return;
                        Recache(c, m); rebuild();
                    }, true));
                }
                if (s.Signed && !s.Known && !string.IsNullOrEmpty(m.FromAddr))
                {
                    if (c.S.PgpWkd) acts.Children.Add(Ui.Ghost("Look up their key", () => LookUp(c, w, new List<string> { m.FromAddr }, rebuild), "Ask " + Domain(m.FromAddr) + " for " + m.FromAddr + "'s published key (WKD)"));
                }
                if (acts.Children.Count > 0) sp.Children.Add(acts);
            }
            foreach (var o in offers)
            {
                var oo = o;
                var ot = Ui.Muted(o.Changed ? "This email has a different PGP key for " + o.Email + " than the one you have (fingerprint " + Pgp.Short(o.Fp) + ")." : (o.Name ?? o.Email) + " sent their PGP public key" + (o.Source == "autocrypt" ? " with this email" : " (attached)") + ", fingerprint " + Pgp.Short(o.Fp) + ".", 11.5);
                ot.Margin = new Thickness(21, s == null && sp.Children.Count == 0 ? 0 : 6, 0, 0); ot.TextWrapping = TextWrapping.Wrap; sp.Children.Add(ot);
                var ob = new WrapPanel { Margin = new Thickness(11, 2, 0, 0) };
                ob.Children.Add(Ui.Ghost(o.Changed ? "Review the new key..." : "Add key", () =>
                {
                    if (!Dialogs.Confirm(w, (oo.Changed ? "Keep this new key for " : "Add the PGP key for ") + oo.Email + "?", "Fingerprint " + Pgp.Pretty(oo.Fp) + "\n\nIf you can, check it with them another way (in person, or on a call)." + (oo.Changed ? " Hallow Email keeps using the old key until you choose in Settings > Encryption." : ""), oo.Changed ? "Keep it to review" : "Add key", false)) return;
                    var r = PgpPeers.Offer(c.P, oo.Email, oo.Armored, oo.Source);
                    w.Say(r == "added" || r == "same" ? "Added " + oo.Email + "'s PGP key - you can send them encrypted mail." : r == "changed" ? "Kept the new key for " + oo.Email + " - choose which one to use in Settings > Encryption." : r);
                    rebuild();
                }));
                sp.Children.Add(ob);
            }
            if (s == null) { var cap = Ui.T("PGP key", 12, true, Ui.R("Text")); var ic2 = Icons.Make("key", 13, Ui.R(fg)); ic2.Margin = new Thickness(0, 1, 8, 0); var hd = new StackPanel { Orientation = Orientation.Horizontal }; hd.Children.Add(ic2); hd.Children.Add(cap); sp.Children.Insert(0, hd); }
            return new Border { Child = sp, Background = Ui.R(fg + "Bg"), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 4, 0, 4) };
        }
        static string Domain(string a) { var i = (a ?? "").LastIndexOf('@'); return i < 0 ? a : a.Substring(i + 1); }
        // after an unlock: the text kept for search (in the encrypted cache) is the readable one, like S/MIME mail
        public static void Recache(Controller c, MailItem m)
        {
            try { var raw = c.Store.Body(m); if (raw == null) return; var v = Parse.Body(raw); if (v.Pgp != null && v.Pgp.Decrypted) { m.Text = Parse.Clip(v.Text ?? "", 4000); m.Preview = Parse.Preview(v.Text ?? ""); ProtectedHeaders.Adopt(m, v); c.Store.Put(m); } } catch { }   // 2.3: and the real subject
        }
        // WKD lookups in the background, then asks before adding what was found
        public static void LookUp(Controller c, Window owner, List<string> who, Action after)
        {
            if (c == null || who.Count == 0) return;
            var say = owner as MainWindow;
            Task.Factory.StartNew(() => who.Select(x => Tuple.Create(x, Wkd.Lookup(x))).ToList()).ContinueWith(t =>
            {
                var found = t.Exception == null ? t.Result.Where(x => x.Item2 != null).ToList() : new List<Tuple<string, PgpPublicKeyRing>>();
                var none = who.Where(x => !found.Any(f => f.Item1 == x)).ToList();
                foreach (var f in found)
                {
                    var fp = Pgp.Fp(f.Item2.GetPublicKey());
                    if (!Dialogs.Confirm(owner, "Use this PGP key for " + f.Item1 + "?", Domain(f.Item1) + " publishes this key for " + f.Item1 + " (WKD).\nFingerprint " + Pgp.Pretty(fp), "Use it", false)) continue;
                    PgpPeers.Offer(c.P, f.Item1, Pgp.Armor(f.Item2.GetEncoded()), "wkd");
                }
                var text = none.Count == 0 ? "Found the PGP key" + (found.Count == 1 ? "" : "s") + "." : (found.Count > 0 ? "Found some keys. " : "") + "No published PGP key for " + string.Join(", ", none) + " - ask them to send you their public key.";
                var cw = owner as ComposeWindow; if (cw != null) cw.SayPgp(text); else if (say != null) say.Say(text);
                if (after != null) after();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    public partial class ComposeWindow
    {
        public void SayPgp(string s) { Say(s); }
        // the composer's Encrypt (PGP) / Sign (PGP) / Attach my key pills - only when you have a PGP key for the From address
        void PgpPills(Panel tl)
        {
            var a = c.P.Find(st.Account); if (a == null) return;
            var from = string.IsNullOrEmpty(st.From) ? a.Email : st.From; if (PgpStore.For(from) == null) return;
            var x = new SwitchToggle { Style = Ui.S("Pill"), Content = "Encrypt (PGP)", IsChecked = st.PgpEncrypt, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Encrypt it with PGP - only the people it's to (and you) can read it. Needs each person's PGP key. The subject is hidden too (\"...\" outside) unless you turned that off in Settings > Encryption.", VerticalAlignment = VerticalAlignment.Center };
            var s = new SwitchToggle { Style = Ui.S("Pill"), Content = "Sign (PGP)", IsChecked = st.PgpSign, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Sign it with your PGP key - they can see it's really from you and unchanged", VerticalAlignment = VerticalAlignment.Center };
            var k = new SwitchToggle { Style = Ui.S("Pill"), Content = "Attach my key", IsChecked = st.PgpAttach, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Attach your PGP public key, so they can write back encrypted", VerticalAlignment = VerticalAlignment.Center };
            Action noSmime = () =>
            {
                if (!st.Sign && !st.Encrypt) return; st.Sign = false; st.Encrypt = false;
                foreach (var tb in tl.Children.OfType<ToggleButton>()) if ((tb.Content as string) == "Sign" || (tb.Content as string) == "Encrypt") tb.IsChecked = false;
                Say("S/MIME is off for this email - one email uses S/MIME or PGP, not both.");
            };
            x.Click += (o, e) =>
            {
                st.PgpEncrypt = x.IsChecked == true; dirty = true; if (!st.PgpEncrypt) return;
                noSmime(); Collect();
                var who = Recipients(); var miss = Pgp.Missing(c.P, who);
                if (miss.Count == 0) { Say(who.Count == 0 ? "Add who it's to - Hallow Email checks it has their PGP keys." : "Hallow Email has everyone's PGP key."); return; }
                if (c.S.PgpWkd && !Snap.On) { Say("Looking for the PGP key of " + string.Join(", ", miss.Take(3)) + " on their mail domain..."); PgpUi.LookUp(c, this, miss, null); }
                else Say("No PGP key yet for " + string.Join(", ", miss.Take(3)) + (miss.Count > 3 ? " and " + (miss.Count - 3) + " more" : "") + " - add it in Settings > Encryption, or from an email of theirs.");
            };
            s.Click += (o, e) => { st.PgpSign = s.IsChecked == true; dirty = true; if (st.PgpSign) noSmime(); };
            k.Click += (o, e) => { st.PgpAttach = k.IsChecked == true; dirty = true; };
            tl.Children.Add(x); tl.Children.Add(s); tl.Children.Add(k);
        }
        List<string> Recipients()
        {
            var l = new List<string>();
            foreach (var f in new[] { st.To, st.Cc, st.Bcc })
            {
                if (string.IsNullOrWhiteSpace(f)) continue; MimeKit.InternetAddressList al;
                if (MimeKit.InternetAddressList.TryParse(f, out al)) l.AddRange(al.Mailboxes.Select(mb => (mb.Address ?? "").ToLowerInvariant()));
            }
            return l.Where(x => x.Contains("@")).Distinct().ToList();
        }
    }
}
