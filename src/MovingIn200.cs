// Hallow Email 2.0 - Settings > Moving in: contacts from Outlook / Google CSV files and vCards, mail from a Thunderbird profile
// (Mail and ImapMail mbox files) and from folders of .eml files (Windows Live Mail, others), and Outlook's Signatures folder.
// Only files and folders you pick; always a preview with counts, then a confirmation; contacts and signatures can be undone.
// Mail goes into folders On this PC (one for each folder found) or into a folder on the server, skipping what's already there
// (Backup.PlanImport / Import and LocalFolders, as 1.5 / 1.8's import do).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace HallowEmail
{
    public class PersonIn { public string Name, Phone, Company, Birthday, Note; public List<string> Emails = new List<string>(); }
    public class MailSource { public string Name, Path; public int Count; public bool On = true; }
    public class SigIn { public string Name, Html, Text, Error; public int Pictures, Dropped; public bool There; }

    public static class MovingIn
    {
        // ---------------- contacts: CSV (Outlook, Google) and vCard
        public static List<List<string>> Csv(string text)
        {
            var rows = new List<List<string>>(); var row = new List<string>(); var cell = new StringBuilder(); bool q = false;
            if (text.Length > 0 && text[0] == '﻿') text = text.Substring(1);
            char sep = ','; var firstLine = text.Split('\n')[0]; if (firstLine.Count(ch => ch == ';') > firstLine.Count(ch => ch == ',')) sep = ';';
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (q) { if (ch == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; } else q = false; } else cell.Append(ch); continue; }
                if (ch == '"') q = true;
                else if (ch == sep) { row.Add(cell.ToString()); cell.Clear(); }
                else if (ch == '\r') { }
                else if (ch == '\n') { row.Add(cell.ToString()); cell.Clear(); if (row.Any(x => x.Length > 0)) rows.Add(row); row = new List<string>(); }
                else cell.Append(ch);
            }
            row.Add(cell.ToString()); if (row.Any(x => x.Length > 0)) rows.Add(row);
            return rows;
        }
        public static List<PersonIn> FromCsv(string text)
        {
            var rows = Csv(text); var l = new List<PersonIn>(); if (rows.Count < 2) return l;
            var h = rows[0].Select(x => x.Trim().ToLowerInvariant()).ToList();
            Func<List<string>, Func<string, bool>, List<string>> all = (r, want) => { var v = new List<string>(); for (int i = 0; i < h.Count && i < r.Count; i++) if (want(h[i]) && !string.IsNullOrWhiteSpace(r[i])) v.Add(r[i].Trim()); return v; };
            Func<List<string>, string[], string> one = (r, names) => { foreach (var n in names) { int i = h.IndexOf(n); if (i >= 0 && i < r.Count && !string.IsNullOrWhiteSpace(r[i])) return r[i].Trim(); } return null; };
            foreach (var r in rows.Skip(1))
            {
                var p = new PersonIn();
                var emails = all(r, x => Regex.IsMatch(x, @"^e-?mail( ?\d+)?( address)?$") || Regex.IsMatch(x, @"^e-?mail \d+ - value$") || x == "email address" || x == "primary email");
                foreach (var e in emails) foreach (var part in e.Split(new[] { ":::", ";", "," }, StringSplitOptions.RemoveEmptyEntries)) { var a = part.Trim().Trim('<', '>').ToLowerInvariant(); if (Contacts.Valid(a) && !p.Emails.Contains(a)) p.Emails.Add(a); }
                p.Name = one(r, new[] { "name", "display name", "full name" });
                if (p.Name == null) { var parts = new[] { one(r, new[] { "first name", "given name" }), one(r, new[] { "middle name", "additional name" }), one(r, new[] { "last name", "family name" }) }.Where(x => x != null); var n = string.Join(" ", parts); p.Name = n.Length == 0 ? null : n; }
                p.Phone = one(r, new[] { "mobile phone", "primary phone", "business phone", "home phone", "phone 1 - value", "phone", "mobile" }); if (p.Phone != null) p.Phone = p.Phone.Split(new[] { ":::" }, StringSplitOptions.None)[0].Trim();
                p.Company = one(r, new[] { "company", "organization 1 - name", "organization name", "organization" });
                p.Birthday = Day(one(r, new[] { "birthday" }));
                p.Note = one(r, new[] { "notes", "note" });
                if (p.Emails.Count > 0 || p.Name != null) l.Add(p);
            }
            return l;
        }
        // "1/15/1990", "1990-01-15", "19900115", "--01-15", "0/0/00" (Outlook's none)
        public static string Day(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null; s = s.Trim();
            var m = Regex.Match(s, @"^--(\d{2})-?(\d{2})$"); if (m.Success) return "--" + m.Groups[1].Value + "-" + m.Groups[2].Value;
            DateTime d;
            if (DateTime.TryParseExact(s, new[] { "yyyy-MM-dd", "yyyyMMdd", "M/d/yyyy", "M/d/yy", "yyyy-MM-ddTHH:mm:ssZ", "yyyy-MM-ddTHH:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) && d.Year > 1900) return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return null;
        }
        public static List<PersonIn> FromVcf(string text)
        {
            var l = new List<PersonIn>(); PersonIn p = null; string family = null, given = null;
            text = Regex.Replace(text.Replace("\r\n", "\n"), @"\n[ \t]", "");   // unfold
            text = Regex.Replace(text, @"=\n", "");                          // quoted-printable soft breaks (vCard 2.1)
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.TrimEnd('\r'); int colon = line.IndexOf(':'); if (colon < 0) continue;
                var head = line.Substring(0, colon); var val = line.Substring(colon + 1);
                var parts = head.Split(';'); var name = parts[0].ToUpperInvariant(); int dot = name.IndexOf('.'); if (dot >= 0) name = name.Substring(dot + 1);
                if (parts.Skip(1).Any(x => x.ToUpperInvariant().Contains("QUOTED-PRINTABLE"))) val = Qp(val);
                if (name == "BEGIN" && val.Trim().ToUpperInvariant() == "VCARD") { p = new PersonIn(); family = given = null; continue; }
                if (p == null) continue;
                switch (name)
                {
                    case "END": if (p.Name == null && (given != null || family != null)) p.Name = string.Join(" ", new[] { given, family }.Where(x => !string.IsNullOrEmpty(x))); if (p.Emails.Count > 0 || p.Name != null) l.Add(p); p = null; break;
                    case "FN": p.Name = Un(val).Trim(); if (p.Name.Length == 0) p.Name = null; break;
                    case "N": { var n = val.Split(';'); family = n.Length > 0 ? Un(n[0]).Trim() : null; given = n.Length > 1 ? Un(n[1]).Trim() : null; break; }
                    case "EMAIL": { var a = Un(val).Trim().ToLowerInvariant(); if (a.StartsWith("mailto:")) a = a.Substring(7); if (Contacts.Valid(a) && !p.Emails.Contains(a)) p.Emails.Add(a); break; }
                    case "TEL": if (p.Phone == null) { var t = Un(val).Trim(); if (t.StartsWith("tel:")) t = t.Substring(4); p.Phone = t; } break;
                    case "ORG": p.Company = Un(val.Split(';')[0]).Trim(); if (p.Company.Length == 0) p.Company = null; break;
                    case "BDAY": p.Birthday = Day(val); break;
                    case "NOTE": p.Note = Un(val); break;
                }
            }
            return l;
        }
        static string Un(string s) { return Regex.Replace(s ?? "", @"\\([nN,;\\])", m => m.Groups[1].Value == "n" || m.Groups[1].Value == "N" ? "\n" : m.Groups[1].Value); }
        static string Qp(string s)
        {
            var bytes = new List<byte>();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '=' && i + 2 < s.Length && Uri.IsHexDigit(s[i + 1]) && Uri.IsHexDigit(s[i + 2])) { bytes.Add(Convert.ToByte(s.Substring(i + 1, 2), 16)); i += 2; }
                else bytes.AddRange(Encoding.UTF8.GetBytes(s[i].ToString()));
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }
        public static List<PersonIn> ReadPeople(string path)
        {
            var text = File.ReadAllText(path);
            return path.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".vcard", StringComparison.OrdinalIgnoreCase) || text.TrimStart('﻿', ' ', '\r', '\n').StartsWith("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase) ? FromVcf(text) : FromCsv(text);
        }

        public class PeoplePlan { public List<PersonIn> New = new List<PersonIn>(); public List<Tuple<Contact, PersonIn>> Update = new List<Tuple<Contact, PersonIn>>(); public int NoEmail, Same; }
        // what an import would do: new people, people it adds details to, and the ones it skips
        public static PeoplePlan Plan(Profile pr, List<PersonIn> people)
        {
            var plan = new PeoplePlan(); var byAddr = new Dictionary<string, PersonIn>();
            foreach (var p in people)
            {
                if (p.Emails.Count == 0) { plan.NoEmail++; continue; }
                var twin = p.Emails.Select(e => { PersonIn x; return byAddr.TryGetValue(e, out x) ? x : null; }).FirstOrDefault(x => x != null);
                if (twin != null) { foreach (var e in p.Emails) if (!twin.Emails.Contains(e)) { twin.Emails.Add(e); byAddr[e] = twin; } twin.Phone = twin.Phone ?? p.Phone; twin.Company = twin.Company ?? p.Company; twin.Birthday = twin.Birthday ?? p.Birthday; continue; }
                foreach (var e in p.Emails) byAddr[e] = p;
                Contact c = null; foreach (var e in p.Emails) { c = Contacts.Find(pr, e); if (c != null) break; }
                if (c == null) { plan.New.Add(p); continue; }
                if (Adds(pr, c, p)) plan.Update.Add(Tuple.Create(c, p)); else plan.Same++;
            }
            return plan;
        }
        static bool Adds(Profile pr, Contact c, PersonIn p)
        {
            return p.Emails.Any(e => !c.Has(e) && Contacts.Find(pr, e) == null) || c.Phone == null && p.Phone != null || c.Company == null && p.Company != null || c.Birthday == null && p.Birthday != null || string.IsNullOrWhiteSpace(c.Name) && p.Name != null;
        }
        public class PeopleUndo { public List<string> Added = new List<string>(); public List<Contact> Before = new List<Contact>(); }
        public static PeopleUndo Apply(Profile pr, PeoplePlan plan)
        {
            var u = new PeopleUndo(); var now = DateTime.Now.ToString("s");
            lock (pr)
            {
                foreach (var p in plan.New)
                {
                    var emails = p.Emails.Where(e => !pr.Contacts.Any(x => x.Has(e))).ToList(); if (emails.Count == 0) continue;
                    var c = new Contact { Id = Guid.NewGuid().ToString("N").Substring(0, 10), Name = p.Name, Emails = emails, Phone = p.Phone, Company = p.Company, Birthday = p.Birthday, Note = p.Note, Added = now, Edited = p.Name != null };
                    pr.Contacts.Add(c); foreach (var e in emails) pr.ContactsHidden.Remove(e); u.Added.Add(c.Id);
                }
                foreach (var t in plan.Update)
                {
                    var c = t.Item1; var p = t.Item2; u.Before.Add(Json.Read<Contact>(Json.Bytes(c)));
                    foreach (var e in p.Emails) if (!c.Has(e) && !pr.Contacts.Any(x => x.Has(e))) c.Emails.Add(e);
                    if (c.Phone == null) c.Phone = p.Phone; if (c.Company == null) c.Company = p.Company; if (c.Birthday == null) c.Birthday = p.Birthday;
                    if (string.IsNullOrWhiteSpace(c.Name) && p.Name != null) c.Name = p.Name;
                }
            }
            return u;
        }
        public static void Undo(Profile pr, PeopleUndo u)
        {
            lock (pr)
            {
                pr.Contacts.RemoveAll(c => u.Added.Contains(c.Id));
                foreach (var b in u.Before) { int i = pr.Contacts.FindIndex(c => c.Id == b.Id); if (i >= 0) pr.Contacts[i] = b; }
            }
        }

        // ---------------- mail: a Thunderbird profile, folders of .eml files
        static readonly string[] NotMbox = { ".msf", ".dat", ".json", ".sqlite", ".sqlite-wal", ".sqlite-shm", ".html", ".htm", ".js", ".txt", ".log", ".ini", ".xml", ".rdf", ".lz4", ".mozlz4", ".bak", ".db" };
        public static bool LooksLikeMbox(string f)
        {
            var ext = Path.GetExtension(f).ToLowerInvariant(); if (ext.Length > 0 && ext != ".mbox" && ext != ".mbx") return false;
            if (NotMbox.Contains(ext)) return false;
            try { using (var s = File.OpenRead(f)) { var b = new byte[5]; return s.Read(b, 0, 5) == 5 && Encoding.ASCII.GetString(b) == "From "; } } catch { return false; }
        }
        public static List<MailSource> Thunderbird(string profile, CancellationToken ct = default(CancellationToken))
        {
            var roots = new[] { "Mail", "ImapMail" }.Select(x => Path.Combine(profile, x)).Where(Directory.Exists).ToList();
            if (roots.Count == 0) roots.Add(profile);
            var l = new List<MailSource>();
            foreach (var root in roots)
                foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!LooksLikeMbox(f)) continue;
                    var rel = f.Substring(root.Length).TrimStart('\\', '/');
                    var name = string.Join(" - ", rel.Split('\\', '/').Select(x => x.EndsWith(".sbd", StringComparison.OrdinalIgnoreCase) ? x.Substring(0, x.Length - 4) : x));
                    if (name.EndsWith(".mbox", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 5);
                    l.Add(new MailSource { Name = name, Path = f, Count = Count(f, ct) });
                }
            return l;
        }
        public static List<MailSource> EmlFolders(string root, CancellationToken ct = default(CancellationToken))
        {
            var l = new List<MailSource>();
            var dirs = new List<string> { root }; try { dirs.AddRange(Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)); } catch { }
            foreach (var d in dirs)
            {
                ct.ThrowIfCancellationRequested();
                int n; try { n = Directory.GetFiles(d, "*.eml").Length; } catch { continue; }
                if (n == 0) continue;
                var rel = d.Length > root.Length ? d.Substring(root.Length).TrimStart('\\', '/') : Path.GetFileName(root.TrimEnd('\\', '/'));
                l.Add(new MailSource { Name = string.Join(" - ", rel.Split('\\', '/')), Path = d, Count = n });
            }
            return l;
        }
        static int Count(string mbox, CancellationToken ct) { int n = 0; try { foreach (var m in Mbox.Read(mbox, ct)) n++; } catch (OperationCanceledException) { throw; } catch { } return n; }
        // a folder name On this PC: no / \ . | or :, under 60 letters
        public static string FolderName(string prefix, string name)
        {
            var n = Regex.Replace((prefix == null ? "" : prefix + " - ") + name, @"[/\\.|:]+", "-").Trim(' ', '-');
            if (n.Length > 60) n = n.Substring(0, 60).TrimEnd(' ', '-');
            return n.Length == 0 ? "Imported" : n;
        }

        // ---------------- Outlook signatures (%APPDATA%\Microsoft\Signatures: <name>.htm with pictures in <name>_files)
        public static List<SigIn> OutlookSignatures(string dir, Profile pr)
        {
            var l = new List<SigIn>(); if (!Directory.Exists(dir)) return l;
            var names = Directory.GetFiles(dir).Where(f => Regex.IsMatch(f, @"\.(htm|html|txt)$", RegexOptions.IgnoreCase)).GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase);
            foreach (var g in names.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            {
                var s = new SigIn { Name = g.Key };
                var htm = g.FirstOrDefault(f => !f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)); var txt = g.FirstOrDefault(f => f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
                try
                {
                    if (htm != null) { int pics; s.Html = Inline(ReadHtml(htm), Path.GetDirectoryName(htm), out pics); s.Pictures = pics; }
                    if (txt != null) s.Text = ReadText(txt);
                }
                catch (Exception x) { s.Error = x.Message; }
                lock (pr) s.There = pr.Signatures.Any(d => string.Equals(d.Name, s.Name, StringComparison.OrdinalIgnoreCase));
                l.Add(s);
            }
            return l;
        }
        static string ReadText(string f)
        {
            var b = File.ReadAllBytes(f);
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
            return Encoding.UTF8.GetString(b);
        }
        public static string ReadHtml(string f)
        {
            var b = File.ReadAllBytes(f);
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
            var head = Encoding.ASCII.GetString(b, 0, Math.Min(b.Length, 2048));
            var cs = Regex.Match(head, @"charset\s*=\s*[""']?([A-Za-z0-9_\-]+)", RegexOptions.IgnoreCase);
            try { if (cs.Success) return Encoding.GetEncoding(cs.Groups[1].Value).GetString(b); } catch { }
            return Encoding.UTF8.GetString(b);
        }
        // local pictures (<name>_files\image001.png) become data: URIs, so the sanitiser keeps them; anything else is dropped there
        public static string Inline(string html, string dir, out int pictures)
        {
            int n = 0; var full = Path.GetFullPath(dir);
            html = Regex.Replace(html, @"(<img\b[^>]*?\bsrc\s*=\s*)(""([^""]*)""|'([^']*)')", m =>
            {
                var src = m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value;
                if (Regex.IsMatch(src, @"^(data|https?|cid):", RegexOptions.IgnoreCase)) return m.Value;
                try
                {
                    var rel = Uri.UnescapeDataString(src).Replace('/', '\\'); if (rel.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return m.Groups[1].Value + "\"\"";
                    var p = Path.GetFullPath(Path.Combine(dir, rel));
                    if (!p.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase) || !File.Exists(p)) return m.Groups[1].Value + "\"\"";   // only pictures next to the signature
                    var ext = Path.GetExtension(p).ToLowerInvariant(); var kind = ext == ".png" ? "png" : ext == ".gif" ? "gif" : ext == ".jpg" || ext == ".jpeg" ? "jpeg" : null;
                    if (kind == null) return m.Groups[1].Value + "\"\"";
                    n++; return m.Groups[1].Value + "\"data:image/" + kind + ";base64," + Convert.ToBase64String(File.ReadAllBytes(p)) + "\"";
                }
                catch { return m.Groups[1].Value + "\"\""; }
            }, RegexOptions.IgnoreCase);
            pictures = n; return html;
        }
        // adds the chosen signatures (cleaned like incoming mail); returns the new ids (Undo removes them)
        public static List<string> AddSignatures(Profile pr, List<SigIn> sigs, out int dropped, out string firstError)
        {
            var ids = new List<string>(); dropped = 0; firstError = null;
            foreach (var s in sigs.Where(x => !x.There && x.Error == null))
            {
                var d = new SigDef { Id = Signatures190.NewId(), Name = s.Name };
                if (!string.IsNullOrWhiteSpace(s.Html)) { int dr; var e = Signatures190.Import(d, s.Html, out dr); dropped += dr; s.Dropped = dr; if (e != null && firstError == null) firstError = e; }
                if (string.IsNullOrWhiteSpace(d.Html) && string.IsNullOrWhiteSpace(d.Text)) d.Text = (s.Text ?? "").Trim();
                if (string.IsNullOrWhiteSpace(d.Html) && string.IsNullOrWhiteSpace(d.Text)) continue;
                if (d.Text == null && s.Text != null) d.Text = s.Text.Trim();
                lock (pr) pr.Signatures.Add(d); ids.Add(d.Id);
            }
            return ids;
        }

        // ---------------- Settings > Moving in, and its windows
        public static Func<string, string> PickFileOverride;    // tests / --snap: (title) => path
        public static Func<string, string> PickFolderOverride;  // tests / --snap: (title) => path
        static string PickFile(Window owner, string title, string filter)
        {
            if (PickFileOverride != null) return PickFileOverride(title);
            var d = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter }; return d.ShowDialog(owner) == true ? d.FileName : null;
        }
        static string PickFolder(string title, string start)
        {
            if (PickFolderOverride != null) return PickFolderOverride(title);
            using (var d = new System.Windows.Forms.FolderBrowserDialog { Description = title, ShowNewFolderButton = false })
            { if (start != null && Directory.Exists(start)) d.SelectedPath = start; return d.ShowDialog() == System.Windows.Forms.DialogResult.OK ? d.SelectedPath : null; }
        }
        public static UIElement[] Items(MainWindow w)
        {
            var row = new WrapPanel { Margin = new Thickness(-10, 0, 0, 0) };
            row.Children.Add(Ui.Ghost("Import contacts...", () => ImportContacts(w), "From a CSV file (Outlook, Google) or a vCard (.vcf)"));
            row.Children.Add(Ui.Ghost("Import a Thunderbird profile...", () => ImportMail(w, true), "The mail in a Thunderbird profile folder (Mail and ImapMail)"));
            row.Children.Add(Ui.Ghost("Import .eml folders...", () => ImportMail(w, false), "Windows Live Mail's storage folder, or any folders of .eml files"));
            row.Children.Add(Ui.Ghost("Import Outlook signatures...", () => ImportSignatures(w), "Outlook's Signatures folder (with their pictures)"));
            return new UIElement[] { Ui.Muted("Coming from another mail app? Bring your contacts, mail and signatures. You pick the files; you see what's in them before anything is added.", 12, 6), row };
        }
        public static void ImportContacts(MainWindow w)
        {
            var path = PickFile(w, "Import contacts", "Contacts (*.csv;*.vcf)|*.csv;*.vcf;*.vcard|All files (*.*)|*.*"); if (path == null) return;
            List<PersonIn> people; try { people = ReadPeople(path); } catch (Exception x) { w.Say("Couldn't read it: " + x.Message); return; }
            var plan = Plan(w.c.P, people);
            var win = ContactsPreview(w, Path.GetFileName(path), plan, () =>
            {
                var u = Apply(w.c.P, plan); w.c.P.Save();
                w.Undoable("Added " + u.Added.Count + " contact" + (u.Added.Count == 1 ? "" : "s") + (u.Before.Count > 0 ? ", updated " + u.Before.Count : "") + ".", () => { Undo(w.c.P, u); w.c.P.Save(); if (w.Page == "contacts") w.Show("contacts"); });
                if (w.Page == "contacts") w.Show("contacts");
            });
            if (Dialogs.AutoAnswer != null) { if (Dialogs.AutoAnswer("import contacts")) ((Action)win.Tag)(); return; }
            win.ShowDialog();
        }
        static Window Preview(Window owner, string title, string sub, out StackPanel list, out WrapPanel bar, out StackPanel extra)
        {
            var win = Dialogs.Make("Hallow Email", 580, owner);
            var dp = new DockPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = dp;
            var head = new StackPanel(); DockPanel.SetDock(head, Dock.Top); dp.Children.Add(head);
            head.Children.Add(Ui.T(title, 15, true, null, 4)); head.Children.Add(Ui.Muted(sub, 12, 10));
            bar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) }; DockPanel.SetDock(bar, Dock.Bottom); dp.Children.Add(bar);
            extra = new StackPanel(); DockPanel.SetDock(extra, Dock.Bottom); dp.Children.Add(extra);
            list = new StackPanel(); var sv = new ScrollViewer { Content = list, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; AutomationProperties.SetName(sv, "What's in it"); dp.Children.Add(sv);
            return win;
        }
        static FrameworkElement Line(string left, string right, bool muted = false)
        {
            var d = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var r = Ui.Muted(right ?? "", 12, 0); DockPanel.SetDock(r, Dock.Right); r.Margin = new Thickness(10, 0, 0, 0); d.Children.Add(r);
            var t = Ui.T(left, 12.5, false, muted ? Ui.R("Muted") : Ui.R("Text")); t.TextTrimming = TextTrimming.CharacterEllipsis; d.Children.Add(t);
            AutomationProperties.SetName(d, left + (string.IsNullOrEmpty(right) ? "" : ", " + right)); return d;
        }
        public static Window ContactsPreview(Window owner, string file, PeoplePlan plan, Action ok)
        {
            StackPanel list, extra; WrapPanel bar;
            int add = plan.New.Count, upd = plan.Update.Count;
            var win = Preview(owner, "Import contacts from " + file, add + " new, " + upd + " to add details to" + (plan.Same > 0 ? ", " + plan.Same + " already here" : "") + (plan.NoEmail > 0 ? ", " + plan.NoEmail + " without an email address (skipped)" : "") + ".", out list, out bar, out extra);
            foreach (var p in plan.New.Take(200)) list.Children.Add(Line(p.Name ?? p.Emails[0], p.Name == null ? "new" : p.Emails[0]));
            foreach (var t in plan.Update.Take(100)) list.Children.Add(Line(t.Item1.Shown, "adds details", true));
            if (add + upd > 300) list.Children.Add(Ui.Muted("...and " + (add + upd - 300) + " more", 12, 0));
            if (add + upd == 0) list.Children.Add(Ui.Muted("Nothing new to add.", 12, 0));
            extra.Children.Add(Ui.Muted("Contacts you already have keep their names; only missing details (phone, company, birthday, more addresses) are added. You can undo it straight away.", 11.5, 0));
            bar.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            Action go = () => { win.Close(); ok(); }; win.Tag = go;
            var b = Ui.Btn(add + upd == 0 ? "Close" : "Add " + add + " and update " + upd, add + upd == 0 ? (Action)(() => win.Close()) : go, true); b.Margin = new Thickness(0); bar.Children.Add(b);
            return win;
        }
        public static void ImportMail(MainWindow w, bool thunderbird)
        {
            var c = w.c; var j0 = Backup.Current; if (j0 != null && !j0.Finished) { w.Say("An import or backup is already running - wait for it or press Stop."); return; }
            var start = thunderbird ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Thunderbird", "Profiles") : null;
            var root = PickFolder(thunderbird ? "The Thunderbird profile folder (it has Mail or ImapMail in it)" : "The folder with the .eml files (Windows Live Mail: its Storage Folder)", start); if (root == null) return;
            w.Say("Looking for mail...");
            var ui = w.Dispatcher;
            new Thread(() =>
            {
                List<MailSource> found; string err = null;
                try { found = thunderbird ? Thunderbird(root) : EmlFolders(root); } catch (Exception x) { found = new List<MailSource>(); err = x.Message; }
                ui.BeginInvoke(new Action(() =>
                {
                    if (err != null) { w.Say("Couldn't read it: " + err); return; }
                    found = found.Where(f => f.Count > 0).ToList();
                    if (found.Count == 0) { Dialogs.Info(w, "No mail found", thunderbird ? "That folder doesn't look like a Thunderbird profile - pick the profile folder itself (Thunderbird > Help > Troubleshooting Information > Profile Folder)." : "There are no .eml files in that folder or the folders inside it."); return; }
                    var win = MailPreview(w, thunderbird ? "Thunderbird" : Path.GetFileName(root.TrimEnd('\\')), found, (dest, folder) => RunMail(w, thunderbird ? "Thunderbird" : Path.GetFileName(root.TrimEnd('\\')), found.Where(f => f.On).ToList(), dest, folder));
                    if (Dialogs.AutoAnswer != null) { if (Dialogs.AutoAnswer("import mail")) ((Action)win.Tag)(); return; }
                    win.ShowDialog();
                }));
            }) { IsBackground = true, Name = "moving in" }.Start();
        }
        // where to: On this PC (a folder for each), or one folder on the server
        public static Window MailPreview(MainWindow w, string what, List<MailSource> found, Action<Account, string> ok)
        {
            StackPanel list, extra; WrapPanel bar; int total = found.Sum(f => f.Count);
            var win = Preview(w, "Import mail from " + what, found.Count + " folder" + (found.Count == 1 ? "" : "s") + ", " + total.ToString("N0") + " message" + (total == 1 ? "" : "s") + ". Untick what you don't want.", out list, out bar, out extra);
            Button go = null;
            Action recount = () => { var n = found.Where(f => f.On).Sum(f => f.Count); if (go != null) { go.Content = "Import " + n.ToString("N0") + " message" + (n == 1 ? "" : "s"); go.IsEnabled = n > 0; } };
            foreach (var f in found)
            {
                var ff = f; var cb = new SwitchBox { IsChecked = f.On, Margin = new Thickness(0, 0, 0, 4), Content = Line(f.Name, f.Count.ToString("N0")) };
                AutomationProperties.SetName(cb, f.Name + ", " + f.Count + " messages");
                cb.Checked += (s, e) => { ff.On = true; recount(); }; cb.Unchecked += (s, e) => { ff.On = false; recount(); };
                list.Children.Add(cb);
            }
            extra.Children.Add(Ui.Muted("Put it", 12, 4));
            var dest = new ComboBox { Style = Ui.S("Combo"), Margin = new Thickness(0, 0, 0, 6) }; AutomationProperties.SetName(dest, "Where to put the mail");
            dest.Items.Add(new ComboBoxItem { Content = "On this PC - a folder for each (\"" + FolderName(what, found[0].Name) + "\"...)", Tag = null });
            foreach (var a in w.c.P.Accounts.Where(a => a.Id != LocalFolders.Id))
            {
                List<FolderInfo> folders; var idx = w.c.Store.Index(a.Id); lock (w.c.Store.Lock) folders = idx.Folders.OrderBy(x => x.Role == "inbox" ? 0 : x.Role == "archive" ? 1 : 2).ThenBy(x => x.Name).ToList();
                foreach (var fo in folders.Where(x => x.Role != "trash" && x.Role != "junk" && x.Role != "all"))
                    dest.Items.Add(new ComboBoxItem { Content = a.Display + " - " + fo.Short + " (on the server, all in one folder)", Tag = Tuple.Create(a, fo.Name) });
            }
            dest.SelectedIndex = 0; extra.Children.Add(dest);
            extra.Children.Add(Ui.Muted("Added as read, with their own dates. Messages already there are skipped. You can stop part way.", 11.5, 0));
            bar.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            Action run = () =>
            {
                var tag = ((ComboBoxItem)dest.SelectedItem).Tag as Tuple<Account, string>; var n = found.Where(f => f.On).Sum(f => f.Count); if (n == 0) return;
                var where = tag == null ? "On this PC" : tag.Item1.Display + " - " + new FolderInfo { Name = tag.Item2 }.Short;
                win.Close();
                if (!Dialogs.Confirm(w, "Add " + n.ToString("N0") + " message" + (n == 1 ? "" : "s") + " to " + where + "?", "From " + found.Count(f => f.On) + " folder" + (found.Count(f => f.On) == 1 ? "" : "s") + ". Messages already there are skipped.", "Import", false)) return;
                ok(tag == null ? null : tag.Item1, tag == null ? null : tag.Item2);
            };
            win.Tag = run;
            go = Ui.Btn("Import", run, true); go.Margin = new Thickness(0); bar.Children.Add(go); recount();
            return win;
        }
        // one job (Settings > Backup shows its progress, with Stop): each folder planned (what's already there) and added
        public static BackupJob RunMail(MainWindow w, string prefix, List<MailSource> sources, Account dest, string serverFolder, bool wait = false)
        {
            var c = w.c; var pc = new Account { Id = LocalFolders.Id };
            var j = new BackupJob { Kind = "import", What = "Moving in from " + prefix }; j.Total = sources.Sum(s => s.Count);
            BackupUi.Run(w, j, ch =>
            {
                int doneBefore = 0, skippedBefore = 0;
                foreach (var s in sources)
                {
                    if (j.Stopped) return "stopped";
                    var a = dest ?? pc; var folder = dest == null ? FolderName(prefix, s.Name) : serverFolder;
                    var plan = Backup.PlanImport(c.E, a, folder, s.Path, j.Cts.Token); if (plan.Error != null) return plan.Error;
                    var sub = new BackupJob { Kind = "import", What = j.What }; j.Cts.Token.Register(() => sub.Cts.Cancel());
                    var r = Backup.Import(c.E, a, folder, s.Path, plan, sub, () => { j.Done = doneBefore + sub.Done; j.Skipped = skippedBefore + sub.Skipped; });
                    doneBefore += sub.Done; skippedBefore += sub.Skipped; j.Done = doneBefore; j.Skipped = skippedBefore;
                    if (r != null) return r;
                }
                if (dest != null) c.E.SyncNow();
                return null;
            }, () => { w.BuildSide(); return "Moved in " + (j.Done - j.Skipped).ToString("N0") + " message" + (j.Done - j.Skipped == 1 ? "" : "s") + " from " + prefix + (j.Skipped > 0 ? " (" + j.Skipped + " already there)" : "") + "."; }, wait);
            return j;
        }
        public static void ImportSignatures(MainWindow w)
        {
            var start = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Signatures");
            var dir = PickFolder("Outlook's Signatures folder (usually AppData\\Roaming\\Microsoft\\Signatures)", start); if (dir == null) return;
            List<SigIn> sigs; try { sigs = OutlookSignatures(dir, w.c.P); } catch (Exception x) { w.Say("Couldn't read it: " + x.Message); return; }
            if (sigs.Count == 0) { Dialogs.Info(w, "No signatures found", "There are no .htm or .txt signatures in that folder."); return; }
            var win = SignaturesPreview(w, sigs, () =>
            {
                int dropped; string err; var ids = AddSignatures(w.c.P, sigs, out dropped, out err); w.c.P.Save();
                w.Undoable("Added " + ids.Count + " signature" + (ids.Count == 1 ? "" : "s") + (dropped > 0 ? " (" + dropped + " web picture" + (dropped == 1 ? "" : "s") + " left out)" : "") + ".", () => { lock (w.c.P) w.c.P.Signatures.RemoveAll(d => ids.Contains(d.Id)); w.c.P.Save(); });
            });
            if (Dialogs.AutoAnswer != null) { if (Dialogs.AutoAnswer("import signatures")) ((Action)win.Tag)(); return; }
            win.ShowDialog();
        }
        public static Window SignaturesPreview(Window owner, List<SigIn> sigs, Action ok)
        {
            StackPanel list, extra; WrapPanel bar; var add = sigs.Count(s => !s.There && s.Error == null);
            var win = Preview(owner, "Import Outlook signatures", sigs.Count + " found" + (sigs.Count - add > 0 ? ", " + (sigs.Count - add) + " already here or unreadable" : "") + ".", out list, out bar, out extra);
            foreach (var s in sigs) list.Children.Add(Line(s.Name, s.Error != null ? "can't be read" : s.There ? "already here" : s.Pictures > 0 ? s.Pictures + " picture" + (s.Pictures == 1 ? "" : "s") : s.Html != null ? "formatted" : "plain text", s.There || s.Error != null));
            extra.Children.Add(Ui.Muted("They're cleaned like incoming mail: pictures next to the signature are kept (up to 3, 100 KB each), web pictures and scripts are left out. Choose which account uses which in Settings > Writing > Signatures.", 11.5, 0));
            bar.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            Action go = () => { win.Close(); ok(); }; win.Tag = go;
            var b = Ui.Btn(add == 0 ? "Close" : "Add " + add + " signature" + (add == 1 ? "" : "s"), add == 0 ? (Action)(() => win.Close()) : go, true); b.Margin = new Thickness(0); bar.Children.Add(b);
            return win;
        }
    }
}
