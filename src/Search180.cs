// Hallow Email 1.8 - better search: before: / after: (2026-11-01), older_than: / newer_than: (7d, 3m, 1y), larger: / smaller: (KB / MB),
// in:folder, filename:, category:. A search builder (the sliders button in the search box) writes them for you, with dates from a
// calendar; recent searches are remembered (encrypted with the rest of your profile, newest 10, clear them any time). "Search the
// server" looks past what's on this PC: IMAP SEARCH (Gmail: X-GM-RAW, Gmail's own search), or Microsoft Graph $search. What comes
// back is added to the folders it's in, like mail that synced; words the server can't search for are checked here afterwards.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MailKit;
using MailKit.Search;

namespace HallowEmail
{
    public static class SearchOps
    {
        static readonly string[] Prefixes = { "before:", "after:", "older_than:", "newer_than:", "larger:", "smaller:", "in:", "filename:", "category:" };
        public static bool Handles(string lw) { return Prefixes.Any(p => lw.StartsWith(p) && lw.Length > p.Length); }
        public static bool Match(string lw, MailItem it, Profile p)
        {
            var i = lw.IndexOf(':'); var op = lw.Substring(0, i); var v = lw.Substring(i + 1);
            switch (op)
            {
                case "before": { DateTime d; return Day(v, out d) ? it.When < d : false; }
                case "after": { DateTime d; return Day(v, out d) ? it.When >= d : false; }
                case "older_than": { TimeSpan? s = Span(v); return s.HasValue && it.When < Cal.Now - s.Value; }
                case "newer_than": { TimeSpan? s = Span(v); return s.HasValue && it.When >= Cal.Now - s.Value; }
                case "larger": { long n; return Size(v, out n) && it.Size > n; }
                case "smaller": { long n; return Size(v, out n) && it.Size > 0 && it.Size < n; }
                case "in": return InFolder(it, v);
                case "filename": return (it.Parts ?? new List<AttMeta>()).Any(a => a.Name != null && a.Name.IndexOf(v, StringComparison.OrdinalIgnoreCase) >= 0);
                case "category": { List<string> l; lock (p) return p != null && p.Labels.TryGetValue(it.Key, out l) && l.Any(x => x.Equals(v, StringComparison.OrdinalIgnoreCase)); }
            }
            return false;
        }
        public static bool InFolder(MailItem it, string v)
        {
            var f = it.Folder ?? "";
            if (v == "pc" || v == "this-pc" || v == "local") return it.Account == LocalFolders.Id;
            if (f.Equals(v, StringComparison.OrdinalIgnoreCase) || f.EndsWith("/" + v, StringComparison.OrdinalIgnoreCase)) return true;
            if (v == "inbox") return f.Equals("INBOX", StringComparison.OrdinalIgnoreCase);
            if (v == "sent") return Regex.IsMatch(f, @"(^|/)Sent( Items| Mail)?$", RegexOptions.IgnoreCase);
            if (v == "trash") return Regex.IsMatch(f, @"(^|/)(Trash|Deleted Items|Bin)$", RegexOptions.IgnoreCase);
            if (v == "spam" || v == "junk") return Regex.IsMatch(f, @"(^|/)(Spam|Junk|Junk E-mail|Junk Email)$", RegexOptions.IgnoreCase);
            if (v == "drafts") return Regex.IsMatch(f, @"(^|/)Drafts?$", RegexOptions.IgnoreCase);
            if (v == "archive") return Regex.IsMatch(f, @"(^|/)(Archive|All Mail)$", RegexOptions.IgnoreCase);
            return false;
        }
        public static bool Day(string v, out DateTime d)
        {
            return DateTime.TryParseExact(v.Trim(), new[] { "yyyy-MM-dd", "yyyy/MM/dd", "yyyy-M-d", "yyyy/M/d" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
        }
        // 7d, 2w, 3m, 1y (and 12h)
        public static TimeSpan? Span(string v)
        {
            var m = Regex.Match(v.Trim(), @"^(\d{1,4})([hdwmy])$", RegexOptions.IgnoreCase); if (!m.Success) return null;
            var n = int.Parse(m.Groups[1].Value); var now = Cal.Now;
            switch (char.ToLowerInvariant(m.Groups[2].Value[0])) { case 'h': return TimeSpan.FromHours(n); case 'd': return TimeSpan.FromDays(n); case 'w': return TimeSpan.FromDays(7 * n); case 'm': return now - now.AddMonths(-n); default: return now - now.AddYears(-n); }
        }
        // 500k, 500kb, 2m, 2mb, 1.5mb, 1000 (bytes)
        public static bool Size(string v, out long n)
        {
            n = 0; var m = Regex.Match(v.Trim(), @"^(\d+(?:\.\d+)?)\s*(b|k|kb|m|mb|g|gb)?$", RegexOptions.IgnoreCase); if (!m.Success) return false;
            var x = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); var u = m.Groups[2].Value.ToLowerInvariant();
            n = (long)(x * (u.StartsWith("k") ? 1024 : u.StartsWith("m") ? 1024 * 1024 : u.StartsWith("g") ? 1024L * 1024 * 1024 : 1)); return true;
        }
        public static List<string> Tokens(string q)
        {
            var r = new List<string>();
            foreach (Match m in Regex.Matches(q ?? "", "(\\w+:)?\"[^\"]*\"|\\S+")) { var v = m.Value.Replace("\"", ""); if (v.Length > 0) r.Add(v); }
            return r;
        }
        static string Quote(string v) { return v.Contains(" ") ? "\"" + v + "\"" : v; }

        // ---- recent searches (newest first, 10)
        public static void Remember(Profile p, string q)
        {
            q = (q ?? "").Trim(); if (q.Length < 2) return;
            lock (p) { p.RecentSearches.RemoveAll(x => string.Equals(x, q, StringComparison.OrdinalIgnoreCase)); p.RecentSearches.Insert(0, q); if (p.RecentSearches.Count > 10) p.RecentSearches.RemoveRange(10, p.RecentSearches.Count - 10); }
            p.Save();
        }
        public static List<string> Recent(Profile p) { lock (p) return p.RecentSearches.ToList(); }
        public static void ClearRecent(Profile p) { lock (p) p.RecentSearches.Clear(); p.Save(); }

        // ---- the builder's fields -> a query
        public class Fields { public string From, To, Subject, Words, Folder, Category, FileName; public DateTime? After, Before; public string Within; public double LargerMb; public bool Attachment, Unread, Starred; }
        public static string Build(Fields f)
        {
            var l = new List<string>();
            Action<string, string> add = (op, v) => { if (!string.IsNullOrWhiteSpace(v)) l.Add(op + Quote(v.Trim())); };
            add("from:", f.From); add("to:", f.To); add("subject:", f.Subject);
            if (f.After.HasValue) l.Add("after:" + f.After.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            if (f.Before.HasValue) l.Add("before:" + f.Before.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(f.Within)) l.Add("newer_than:" + f.Within);
            if (f.LargerMb > 0) l.Add("larger:" + f.LargerMb.ToString("0.#", CultureInfo.InvariantCulture) + "mb");
            add("in:", f.Folder); add("category:", f.Category); add("filename:", f.FileName);
            if (f.Attachment) l.Add("has:attachment"); if (f.Unread) l.Add("is:unread"); if (f.Starred) l.Add("is:starred");
            if (!string.IsNullOrWhiteSpace(f.Words)) l.Add(f.Words.Trim());
            return string.Join(" ", l);
        }
        public static Fields Read(string q)
        {
            var f = new Fields(); var words = new List<string>();
            foreach (var w in Tokens(q))
            {
                var lw = w.ToLowerInvariant(); int i = w.IndexOf(':'); var v = i > 0 ? w.Substring(i + 1) : w; DateTime d; long n;
                if (lw.StartsWith("from:")) f.From = v; else if (lw.StartsWith("to:")) f.To = v; else if (lw.StartsWith("subject:")) f.Subject = v;
                else if (lw.StartsWith("after:") && Day(v, out d)) f.After = d; else if (lw.StartsWith("before:") && Day(v, out d)) f.Before = d;
                else if (lw.StartsWith("newer_than:")) f.Within = v; else if (lw.StartsWith("larger:") && Size(v, out n)) f.LargerMb = Math.Round(n / 1048576.0, 1);
                else if (lw.StartsWith("in:")) f.Folder = v; else if (lw.StartsWith("category:") || lw.StartsWith("label:")) f.Category = v; else if (lw.StartsWith("filename:")) f.FileName = v;
                else if (lw == "has:attachment") f.Attachment = true; else if (lw == "is:unread") f.Unread = true; else if (lw == "is:starred") f.Starred = true;
                else words.Add(w.Contains(" ") ? "\"" + w + "\"" : w);
            }
            f.Words = words.Count == 0 ? null : string.Join(" ", words); return f;
        }

        // ---- the server's own search
        // IMAP SEARCH (null = the server can't do any of it); left = what's checked here afterwards
        public static SearchQuery ToImap(string q, out List<string> left, out string folder)
        {
            SearchQuery r = null; left = new List<string>(); folder = null;
            Action<SearchQuery> and = x => { r = r == null ? x : r.And(x); };
            foreach (var w in Tokens(q))
            {
                var lw = w.ToLowerInvariant(); int i = w.IndexOf(':'); var v = i > 0 ? w.Substring(i + 1) : w; DateTime d; long n; TimeSpan? s;
                if (lw.StartsWith("from:") && v.Length > 0) and(SearchQuery.FromContains(v));
                else if (lw.StartsWith("to:") && v.Length > 0) and(SearchQuery.ToContains(v).Or(SearchQuery.CcContains(v)));
                else if (lw.StartsWith("subject:") && v.Length > 0) and(SearchQuery.SubjectContains(v));
                else if (lw.StartsWith("before:") && Day(v, out d)) and(SearchQuery.DeliveredBefore(d));
                else if (lw.StartsWith("after:") && Day(v, out d)) and(SearchQuery.DeliveredAfter(d));
                else if (lw.StartsWith("older_than:") && (s = Span(v)).HasValue) and(SearchQuery.DeliveredBefore((Cal.Now - s.Value).Date));
                else if (lw.StartsWith("newer_than:") && (s = Span(v)).HasValue) and(SearchQuery.DeliveredAfter((Cal.Now - s.Value).Date));
                else if (lw.StartsWith("larger:") && Size(v, out n)) and(SearchQuery.LargerThan((int)Math.Min(int.MaxValue, n)));
                else if (lw.StartsWith("smaller:") && Size(v, out n)) and(SearchQuery.SmallerThan((int)Math.Min(int.MaxValue, n)));
                else if (lw == "is:unread") and(SearchQuery.NotSeen);
                else if (lw == "is:starred") and(SearchQuery.Flagged);
                else if (lw.StartsWith("category:") || lw.StartsWith("label:")) and(SearchQuery.HasKeyword(CategoryList.Keyword(v)));
                else if (lw.StartsWith("in:")) folder = v;
                else if (lw.Contains(":") && Regex.IsMatch(lw, @"^\w+:")) left.Add(w);   // has:attachment, filename:, with: ... checked here
                else and(SearchQuery.MessageContains(w));
            }
            return r;
        }
        // Gmail's own search syntax (X-GM-RAW): mostly the same words; dates as yyyy/MM/dd, category: is a label
        public static string ToGmail(string q)
        {
            var l = new List<string>();
            foreach (var w in Tokens(q))
            {
                var lw = w.ToLowerInvariant(); int i = w.IndexOf(':'); var v = i > 0 ? w.Substring(i + 1) : w; DateTime d;
                if ((lw.StartsWith("before:") || lw.StartsWith("after:")) && Day(v, out d)) l.Add(lw.Substring(0, i + 1) + d.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture));
                else if (lw.StartsWith("category:")) l.Add("label:" + Quote(v));
                else if (lw.StartsWith("with:")) l.Add("(from:" + Quote(v) + " OR to:" + Quote(v) + ")");
                else if (lw == "has:invite") l.Add("filename:ics");
                else l.Add(i > 0 ? w.Substring(0, i + 1) + Quote(v) : Quote(w));
            }
            return string.Join(" ", l);
        }
        // Microsoft Graph $search (KQL) - one query string; unread / starred / folder are checked here
        public static string ToGraph(string q, out List<string> left)
        {
            var l = new List<string>(); left = new List<string>();
            foreach (var w in Tokens(q))
            {
                var lw = w.ToLowerInvariant(); int i = w.IndexOf(':'); var v = i > 0 ? w.Substring(i + 1) : w; DateTime d; long n; TimeSpan? s;
                Func<string, string> qv = x => x.Contains(" ") ? "'" + x.Replace("'", "") + "'" : x.Replace("\"", "");
                if (lw.StartsWith("from:") || lw.StartsWith("to:") || lw.StartsWith("subject:")) l.Add(lw.Substring(0, i + 1) + qv(v));
                else if (lw.StartsWith("before:") && Day(v, out d)) l.Add("received<" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                else if (lw.StartsWith("after:") && Day(v, out d)) l.Add("received>=" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                else if (lw.StartsWith("older_than:") && (s = Span(v)).HasValue) l.Add("received<" + (Cal.Now - s.Value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                else if (lw.StartsWith("newer_than:") && (s = Span(v)).HasValue) l.Add("received>=" + (Cal.Now - s.Value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                else if (lw.StartsWith("larger:") && Size(v, out n)) l.Add("size>" + n);
                else if (lw.StartsWith("smaller:") && Size(v, out n)) l.Add("size<" + n);
                else if (lw == "has:attachment") l.Add("hasattachments:true");
                else if (lw.StartsWith("filename:")) l.Add("attachment:" + qv(v));
                else if (lw.StartsWith("category:") || lw.StartsWith("label:")) l.Add("category:" + qv(v));
                else if (Regex.IsMatch(lw, @"^\w+:")) left.Add(w);
                else l.Add(qv(w));
            }
            return string.Join(" ", l);
        }
    }

    // "Search the server": what's found is added to the cache in the folders it's in
    public static class ServerSearch
    {
        public const int Max = 200;
        public static string Run(Controller c, string query, out int found)
        {
            found = 0; var errs = new List<string>(); int total = 0;
            foreach (var a in c.P.Accounts.Where(x => !x.Off).ToList())
            {
                var aa = a; var w = c.E.W(a.Id); if (w == null) continue;
                int n = 0; string err;
                if (w is GraphWorker) { try { n = Graph(c, (GraphWorker)w, query); err = null; } catch (Exception e) { err = e.Message; } }
                else { w.Run(cl => { n = Imap(c, aa, cl, query); return null; }, 60000, out err); }
                if (err != null) errs.Add(a.Display + ": " + err); total += n;
            }
            found = total; c.E.Fire();
            return errs.Count == 0 ? null : string.Join("\n", errs);
        }
        public static int Imap(Controller c, Account a, MailKit.Net.Imap.ImapClient cl, string query)
        {
            if (cl == null) throw new InvalidOperationException("The account isn't connected right now.");
            var idx = c.Store.Index(a.Id); List<FolderInfo> folders; lock (c.Store.Lock) folders = idx.Folders.ToList();
            List<string> left; string fname; var sq = SearchOps.ToImap(query, out left, out fname);
            var gmail = cl.Capabilities.Contains(MailKit.Net.Imap.ImapCapability.GMailExt1);
            List<FolderInfo> where;
            if (gmail) { where = folders.Where(f => f.Name.EndsWith("/All Mail", StringComparison.OrdinalIgnoreCase) || f.Role == "archive").Take(1).ToList(); if (where.Count == 0) where = folders.Where(f => f.Role == "inbox").ToList(); }
            else if (fname != null) where = folders.Where(f => SearchOps.InFolder(new MailItem { Folder = f.Name }, fname.ToLowerInvariant()) || (fname.ToLowerInvariant() == f.Role)).ToList();
            else where = folders.Where(f => f.Role != "trash" && f.Role != "junk" && f.Role != "drafts").Take(12).ToList();
            if (gmail) sq = SearchQuery.GMailRawSearch(SearchOps.ToGmail(query));
            if (sq == null) return 0;
            int added = 0;
            foreach (var fi in where)
            {
                var f = cl.GetFolder(fi.Name); if (!f.IsOpen) f.Open(FolderAccess.ReadOnly);
                var uids = f.Search(sq).OrderByDescending(u => u.Id).Take(Max).ToList(); if (uids.Count == 0) continue;
                HashSet<uint> have; lock (c.Store.Lock) have = new HashSet<uint>(idx.Items.Where(i => i.Folder == fi.Name && i.UidValidity == f.UidValidity).Select(i => i.Uid));
                var missing = uids.Where(u => !have.Contains(u.Id)).ToList(); if (missing.Count == 0) continue;
                if (fi.UidValidity == 0) fi.UidValidity = f.UidValidity;
                foreach (var s in f.Fetch(missing, MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate | MessageSummaryItems.Size | MessageSummaryItems.Headers | MessageSummaryItems.BodyStructure))
                {
                    var it = Parse.Item(a.Id, fi, s.UniqueId, s.Flags, s.Headers, s.Size ?? 0, s.InternalDate);
                    try { var parts = Parse.PartsOf(s); if (parts != null) { it.Parts = parts; if (parts.Count > 0) it.HasAttachments = true; } } catch { }
                    it.Category = Sorter.Categorize(it, c.P); it.Classified = true; it.Screened = false;
                    c.Store.Put(it); added++;
                }
            }
            if (added > 0) { lock (c.Store.Lock) Threads.Assign(idx.Items); c.Store.Save(a.Id); }
            return added;
        }
        public static int Graph(Controller c, GraphWorker w, string query)
        {
            List<string> left; var kql = SearchOps.ToGraph(query, out left); if (kql.Length == 0) return 0;
            var idx = c.Store.Index(w.A.Id); List<FolderInfo> folders; lock (c.Store.Lock) folders = idx.Folders.ToList();
            var r = w.G.Call("GET", "/me/messages?$top=" + Math.Min(Max, 100) + "&$select=" + GraphMailClient.Fields + ",parentFolderId&$search=" + Uri.EscapeDataString("\"" + kql.Replace("\"", "") + "\""), null, null, "ConsistencyLevel", "eventual");
            if (!r.Ok) throw new InvalidOperationException(r.Error("Microsoft 365"));
            int added = 0;
            foreach (var x in CalHttp.A(r.Json, "value").OfType<Dictionary<string, object>>())
            {
                var id = CalHttp.S(x, "id"); var fi = folders.FirstOrDefault(f => f.RemoteId != null && f.RemoteId == CalHttp.S(x, "parentFolderId")); if (fi == null || id == null) continue;
                bool have; lock (c.Store.Lock) have = idx.Items.Any(i => i.RemoteId == id); if (have) continue;
                uint uid; lock (c.Store.Lock) { uid = fi.UidNext == 0 ? 1 : fi.UidNext; fi.UidNext = uid + 1; }
                var it = GraphMailClient.Item(w.A.Id, fi, x, uid); it.Category = Sorter.Categorize(it, c.P); it.Classified = true; it.Screened = false;
                foreach (var cat in GraphMailClient.Categories(x)) c.E.AddLabel(it, cat);
                c.Store.Put(it); added++;
            }
            if (added > 0) { lock (c.Store.Lock) Threads.Assign(idx.Items); c.Store.Save(w.A.Id); }
            return added;
        }
    }

    // the search box's builder (the sliders button) and recent searches
    public static class SearchBuilder
    {
        public static Button Button(MainWindow w, TextBox search)
        {
            var b = Ui.IconBtn("Search options", null, "Search options: from, dates, size, folder, category... and recent searches");
            b.HorizontalAlignment = HorizontalAlignment.Right; b.VerticalAlignment = VerticalAlignment.Center; b.Margin = new Thickness(0, 12, 4, 8); b.Padding = new Thickness(7, 5, 7, 5);
            b.Click += (s, e) => { var pop = Panel(w, search); pop.PlacementTarget = search; pop.IsOpen = true; };
            return b;
        }
        public static Popup Last;   // the snapshots
        // a typed date (yyyy-MM-dd, like the event editor), or null
        public static DateTime? Day(string t)
        {
            DateTime d; return DateTime.TryParseExact((t ?? "").Trim(), new[] { "yyyy-MM-dd", "yyyy-M-d" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : (DateTime?)null;
        }
        public static Popup Panel(MainWindow w, TextBox search)
        {
            var c = w.c; var f = SearchOps.Read(search.Text);
            var pop = new Popup { Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4 }; Last = pop;
            var sp = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
            pop.Child = new Border { Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Child = sp, Width = 380 };
            sp.Children.Add(Ui.T("Search options", 14, true, null, 8));
            var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) }); g.ColumnDefinitions.Add(new ColumnDefinition()); int row = 0;
            Action<string, FrameworkElement> line = (l, el) => { g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); var t = Ui.Muted(l, 12); t.VerticalAlignment = VerticalAlignment.Center; Grid.SetRow(t, row); g.Children.Add(t); el.Margin = new Thickness(0, 0, 0, 6); Grid.SetRow(el, row); Grid.SetColumn(el, 1); g.Children.Add(el); row++; };
            var from = Ui.Field(f.From ?? ""); line("From", from);
            var to = Ui.Field(f.To ?? ""); line("To", to);
            var subj = Ui.Field(f.Subject ?? ""); line("Subject", subj);
            var words = Ui.Field(f.Words ?? ""); line("Has the words", words);
            var after = Ui.Field(f.After == null ? "" : f.After.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); after.ToolTip = "A date like 2026-11-01"; line("After", after);
            var before = Ui.Field(f.Before == null ? "" : f.Before.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); before.ToolTip = "A date like 2026-12-31"; line("Before", before);
            var within = new ComboBox { Style = Ui.S("Combo") };
            foreach (var o in new[] { new[] { "", "Any time" }, new[] { "1d", "The last day" }, new[] { "7d", "The last week" }, new[] { "1m", "The last month" }, new[] { "3m", "The last 3 months" }, new[] { "1y", "The last year" } })
            { var it = new ComboBoxItem { Content = o[1], Tag = o[0], Style = Ui.S("ComboItem") }; within.Items.Add(it); if ((f.Within ?? "") == o[0]) within.SelectedItem = it; }
            if (within.SelectedItem == null) within.SelectedIndex = 0; line("Date within", within);
            var size = Ui.Field(f.LargerMb > 0 ? f.LargerMb.ToString("0.#", CultureInfo.InvariantCulture) : ""); size.ToolTip = "In MB, e.g. 5"; line("Larger than (MB)", size);
            var folder = new ComboBox { Style = Ui.S("Combo") };
            folder.Items.Add(new ComboBoxItem { Content = "Every folder", Tag = null, Style = Ui.S("ComboItem") });
            foreach (var o in new[] { "inbox", "sent", "archive", "drafts", "trash", "pc" }) { var it = new ComboBoxItem { Content = o == "pc" ? "On this PC" : char.ToUpperInvariant(o[0]) + o.Substring(1), Tag = o, Style = Ui.S("ComboItem") }; folder.Items.Add(it); if (string.Equals(f.Folder, o, StringComparison.OrdinalIgnoreCase)) folder.SelectedItem = it; }
            if (folder.SelectedItem == null) folder.SelectedIndex = 0; line("In", folder);
            var cat = new ComboBox { Style = Ui.S("Combo") }; cat.Items.Add(new ComboBoxItem { Content = "Any category", Tag = null, Style = Ui.S("ComboItem") });
            List<CategoryDef> cats; lock (c.P) cats = c.P.Categories.ToList();
            foreach (var d in cats) { var it = new ComboBoxItem { Content = d.Name, Tag = d.Name, Style = Ui.S("ComboItem") }; cat.Items.Add(it); if (string.Equals(f.Category, d.Name, StringComparison.OrdinalIgnoreCase)) cat.SelectedItem = it; }
            if (cat.SelectedItem == null) cat.SelectedIndex = 0; line("Category", cat);
            var fn = Ui.Field(f.FileName ?? ""); fn.ToolTip = "Part of an attachment's name, e.g. invoice or .pdf"; line("Attachment name", fn);
            sp.Children.Add(g);
            var checks = new WrapPanel { Margin = new Thickness(0, 2, 0, 6) };
            var att = new SwitchBox { Content = "Has an attachment", IsChecked = f.Attachment, Margin = new Thickness(0, 0, 12, 4) }; var un = new SwitchBox { Content = "Unread", IsChecked = f.Unread, Margin = new Thickness(0, 0, 12, 4) }; var st = new SwitchBox { Content = "Starred", IsChecked = f.Starred, Margin = new Thickness(0, 0, 12, 4) };
            checks.Children.Add(att); checks.Children.Add(un); checks.Children.Add(st); sp.Children.Add(checks);
            var btns = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            var go = Ui.Btn("Search", () =>
            {
                double mb; double.TryParse(size.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out mb);
                DateTime? da = Day(after.Text), db = Day(before.Text);
                if ((da == null && after.Text.Trim().Length > 0) || (db == null && before.Text.Trim().Length > 0)) { Dialogs.Info(w, "Check the dates", "Write dates like 2026-11-01."); return; }
                var q = SearchOps.Build(new SearchOps.Fields { From = from.Text, To = to.Text, Subject = subj.Text, Words = words.Text, After = da, Before = db, Within = (string)((ComboBoxItem)within.SelectedItem).Tag, LargerMb = mb,
                    Folder = (string)((ComboBoxItem)folder.SelectedItem).Tag, Category = (string)((ComboBoxItem)cat.SelectedItem).Tag, FileName = fn.Text, Attachment = att.IsChecked == true, Unread = un.IsChecked == true, Starred = st.IsChecked == true });
                pop.IsOpen = false; search.Text = q; SearchOps.Remember(c.P, q); search.Focus(); search.CaretIndex = search.Text.Length;
            }, true);
            go.Margin = new Thickness(0); DockPanel.SetDock(go, Dock.Right); btns.Children.Add(go);
            var clear = Ui.Ghost("Clear", () => { pop.IsOpen = false; search.Text = ""; }); clear.HorizontalAlignment = HorizontalAlignment.Left; btns.Children.Add(clear);
            sp.Children.Add(btns);
            // recent
            var recent = SearchOps.Recent(c.P);
            if (recent.Count > 0)
            {
                sp.Children.Add(new Border { Height = 1, Background = Ui.R("LineDim"), Margin = new Thickness(0, 12, 0, 8) });
                var head = new DockPanel(); var cl = Ui.Ghost("Clear recent", () => { SearchOps.ClearRecent(c.P); pop.IsOpen = false; }); cl.Padding = new Thickness(6, 2, 6, 2); cl.FontSize = 11.5; DockPanel.SetDock(cl, Dock.Right); head.Children.Add(cl);
                var ht = Ui.Caps("Recent searches", 10.5); ht.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(ht); sp.Children.Add(head);
                foreach (var q in recent.Take(6))
                {
                    var qq = q; var b = Ui.Ghost(q, () => { pop.IsOpen = false; search.Text = qq; SearchOps.Remember(c.P, qq); }); b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Left; b.Padding = new Thickness(6, 3, 6, 3);
                    b.Content = new TextBlock { Text = q, TextTrimming = TextTrimming.CharacterEllipsis }; sp.Children.Add(b);
                }
            }
            return pop;
        }
    }
}
