// Hallow Email - the local mail cache (encrypted, Vault.cs) and the message model.
// cache\<account id>\index.bin : folders + message summaries (headers we need, flags, a text preview, the first ~4 KB of body text for search)
// cache\<account id>\m\<hash>.bin : whole messages (RFC 822) that were opened or pre-fetched
// The cache is a copy: the server keeps the mail. "Forget this account" deletes its cache folder.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace HallowEmail
{
    [DataContract]
    public class FolderInfo
    {
        [DataMember] public string Name;        // full name on the server ("INBOX", "[Gmail]/Sent Mail")
        [DataMember] public string Role;        // inbox, sent, drafts, junk, trash, archive, all, or null
        [DataMember] public uint UidValidity; [DataMember] public uint UidNext;
        [DataMember] public string RemoteId, Delta;   // 1.7: Microsoft Graph accounts - the folder's id and its delta link
        [DataMember] public int Unread; [DataMember] public int Count;
        public string Short { get { var i = Name.LastIndexOfAny(new[] { '/', '.' }); return Name.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? "Inbox" : i >= 0 && i < Name.Length - 1 ? Name.Substring(i + 1) : Name; } }
    }

    [DataContract]
    public class MailItem
    {
        [DataMember] public string Account; [DataMember] public string Folder; [DataMember] public uint UidValidity; [DataMember] public uint Uid;
        [DataMember] public string MessageId; [DataMember] public string InReplyTo; [DataMember] public List<string> References;
        [DataMember] public string Subject; [DataMember] public string FromName; [DataMember] public string FromAddr;
        [DataMember] public string ReplyTo; [DataMember] public string To; [DataMember] public string Cc;
        [DataMember] public string Date;         // ISO 8601 (local)
        [DataMember] public bool Seen; [DataMember] public bool Flagged; [DataMember] public bool Answered; [DataMember] public bool Draft;
        [DataMember] public long Size; [DataMember] public bool HasAttachments;
        [DataMember] public string Preview; [DataMember] public string Text;   // Text = first ~4 KB of body text, for search / the spam filter
        [DataMember] public string ListUnsubscribe; [DataMember] public string ListUnsubscribePost; [DataMember] public string ListId; [DataMember] public string Precedence;
        [DataMember] public string AuthResults; [DataMember] public string SpamHeaders; [DataMember] public string AutoSubmitted;
        [DataMember] public string Category;     // people, newsletters, receipts, notifications
        [DataMember] public double Spam; [DataMember] public string SpamWhy; [DataMember] public bool NotSpam;
        [DataMember] public bool Screened;       // waiting in the Screener
        [DataMember] public string Thread;
        [DataMember] public bool BodyCached;
        [DataMember] public bool Classified;
        [DataMember] public string Back;          // 1.3: when snoozed mail came back (it sorts by then)
        [DataMember] public bool HasInvite;       // 1.3: a calendar invite (text/calendar) inside
        [DataMember] public List<AttMeta> Parts;  // 1.5: its attachments (name, type, size) - from the cached body, or the server's BODYSTRUCTURE
        [DataMember] public bool PartsFromBody;   // 1.5: Parts came from the whole message (false = from BODYSTRUCTURE only)
        [DataMember] public string RemoteId;      // 1.7: the Microsoft Graph message id (Graph accounts)
        [DataMember] public ulong GmId; [DataMember] public List<string> GmLabels;   // 1.7: Gmail's X-GM-MSGID and X-GM-LABELS (the same message in several label folders)
        [DataMember] public string Dnt;           // 1.6: the sender asked for a read receipt (Disposition-Notification-To), to this address
        [DataMember] public string OuterSubject;  // 2.3: the subject on the outside ("...") when Subject is the real one from inside a PGP email (PgpHeaders230.cs)
        public DateTime Sort { get { var s = Back; if (s == null) return When; if (!ReferenceEquals(s, backOf)) { DateTime d; backVal = DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d) ? d : DateTime.MinValue; backOf = s; } return backVal > When ? backVal : When; } }
        string backOf; DateTime backVal;   // 2.0: Back read once too (not saved)
        public string Key { get { return Account + "|" + Folder + "|" + UidValidity + "|" + Uid; } }
        public DateTime When { get { var s = Date; if (!ReferenceEquals(s, whenOf)) { DateTime d; whenVal = DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d) ? d : DateTime.MinValue; whenOf = s; } return whenVal; } }
        string whenOf; DateTime whenVal;   // 2.0: Date read once, not on every comparison while 100k messages sort (not saved)
        public string Sender { get { return string.IsNullOrEmpty(FromName) ? FromAddr : FromName; } }
        public string Domain { get { var a = FromAddr ?? ""; var i = a.LastIndexOf('@'); return i < 0 ? "" : a.Substring(i + 1).ToLowerInvariant(); } }
    }

    [DataContract] public class AttMeta { [DataMember] public string Name; [DataMember] public string Type; [DataMember] public long Size; }   // 1.5

    [DataContract]
    public class MailIndex
    {
        [DataMember] public List<FolderInfo> Folders = new List<FolderInfo>();
        [DataMember] public List<MailItem> Items = new List<MailItem>();
        [DataMember] public string Synced;
    }

    public class MailStore
    {
        public readonly string Dir; readonly Dictionary<string, MailIndex> idx = new Dictionary<string, MailIndex>();
        public readonly object Lock = new object();
        public bool Memory;   // --snap: nothing touches the disk
        readonly Dictionary<string, MailItem> byKey = new Dictionary<string, MailItem>();   // 2.0: finding a message by its key without walking the whole cache
        public SearchIndex Words;   // 2.0: the incremental search index (Speed200.cs), when this store has one
        public MailStore(string dir) { Dir = dir; }
        string AccDir(string acc) { return Path.Combine(Dir, Safe(acc)); }
        static string Safe(string s) { return Regex.Replace(s ?? "x", "[^A-Za-z0-9_-]", "_"); }
        static string Hash(string s) { using (var h = SHA1.Create()) return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "").ToLowerInvariant(); }

        public MailIndex Index(string acc)
        {
            lock (Lock)
            {
                MailIndex m; if (idx.TryGetValue(acc, out m)) return m;
                try { if (!Memory) m = Json.Read<MailIndex>(Vault.ReadFile(Path.Combine(AccDir(acc), "index.bin"))); } catch { m = null; }   // damaged = start again (the server has the mail)
                if (m == null) m = new MailIndex();
                if (m.Folders == null) m.Folders = new List<FolderInfo>(); if (m.Items == null) m.Items = new List<MailItem>();
                m.Items.RemoveAll(i => i == null);
                idx[acc] = m; foreach (var it in m.Items) byKey[it.Key] = it;
                if (Words != null) Words.AddAll(m.Items);
                return m;
            }
        }
        public void Save(string acc)
        {
            if (Memory) return;
            byte[] b; lock (Lock) b = Json.Bytes(Index(acc));
            Vault.WriteFile(Path.Combine(AccDir(acc), "index.bin"), b);
        }
        public List<MailItem> All() { lock (Lock) return idx.Values.SelectMany(m => m.Items).ToList(); }
        public List<MailItem> Items(string acc) { lock (Lock) return Index(acc).Items.ToList(); }
        public MailItem Find(string key)
        {
            if (key == null) return null;
            lock (Lock)
            {
                MailItem hit; MailIndex m;
                if (byKey.TryGetValue(key, out hit) && hit.Key == key && idx.TryGetValue(hit.Account ?? "", out m) && m.Items.Contains(hit)) return hit;   // 2.0: by key (still in its list)
                hit = idx.Values.SelectMany(x => x.Items).FirstOrDefault(i => i.Key == key);   // something changed the lists directly: walk them, as 1.x did
                if (hit != null) byKey[key] = hit;
                return hit;
            }
        }
        // 2.0: a dictionary of keys instead of comparing every message's key - adding mail to a 100k-message cache stays quick
        public void Put(MailItem it)
        {
            lock (Lock)
            {
                var m = Index(it.Account); var k = it.Key; MailItem old;
                int at = byKey.TryGetValue(k, out old) && old.Key == k ? m.Items.IndexOf(old) : -1;
                if (at < 0) at = m.Items.IndexOf(it);   // the same message, changed in place (moved, new uid)
                if (at >= 0) m.Items[at] = it; else m.Items.Add(it);
                byKey[k] = it;
                if (Words != null) Words.Update(it);
            }
        }
        public void Remove(string acc, Func<MailItem, bool> which)
        {
            lock (Lock)
            {
                var l = Index(acc).Items; var gone = l.Where(x => which(x)).ToList(); if (gone.Count == 0) return;
                var set = new HashSet<MailItem>(gone); l.RemoveAll(set.Contains);
                foreach (var g in gone) { MailItem h; var k = g.Key; if (byKey.TryGetValue(k, out h) && ReferenceEquals(h, g)) byKey.Remove(k); if (Words != null) Words.Drop(k); }
            }
        }
        // 2.0: let go of an account's index in memory (the cache folder stays) - Rebuild cache moves the folder aside first (Diag200.cs)
        public void Unload(string acc)
        {
            lock (Lock) { MailIndex m; if (!idx.TryGetValue(acc, out m)) return; foreach (var i in m.Items) { byKey.Remove(i.Key); if (Words != null) Words.Drop(i.Key); } idx.Remove(acc); }
        }
        public string AccountDir(string acc) { return AccDir(acc); }
        public void Forget(string acc)
        {
            Unload(acc);
            lock (Lock) idx.Remove(acc);
            if (!Memory) try { if (Directory.Exists(AccDir(acc))) Directory.Delete(AccDir(acc), true); } catch { }
        }

        // ---- whole messages
        string BodyPath(MailItem it) { return Path.Combine(AccDir(it.Account), "m", Hash(it.Key) + ".bin"); }
        readonly Dictionary<string, byte[]> mem = new Dictionary<string, byte[]>();
        public void PutBody(MailItem it, byte[] raw)
        {
            if (Memory) { lock (mem) mem[it.Key] = raw; return; }
            Vault.WriteFile(BodyPath(it), raw);
        }
        public byte[] Body(MailItem it)
        {
            if (Memory) { lock (mem) { byte[] b; return mem.TryGetValue(it.Key, out b) ? b : null; } }
            try { return Vault.ReadFile(BodyPath(it)); } catch { return null; }
        }
        public void DropBody(MailItem it) { if (Memory) { lock (mem) mem.Remove(it.Key); return; } try { File.Delete(BodyPath(it)); } catch { } }

        // ---- search across the cache: every word must appear in subject, sender, recipients or the cached text.
        // "from:x", "to:x", "subject:x", "has:attachment", "is:unread", "is:starred", "label:x" narrow it down.
        public static List<MailItem> Search(IEnumerable<MailItem> items, string query, Profile p)
        {
            var words = Tokens(query ?? ""); var r = new List<MailItem>();
            var narrow = SearchIndex.Current == null ? null : SearchIndex.Current.Candidates(words);   // 2.0: the search index answers "which messages could match" first
            foreach (var it in items)
            {
                if (narrow != null && !narrow.Contains(it.Key)) continue;
                bool ok = true;
                foreach (var w in words)
                {
                    var lw = w.ToLowerInvariant();
                    if (lw.StartsWith("from:")) ok = Has(it.FromName, lw.Substring(5)) || Has(it.FromAddr, lw.Substring(5));
                    else if (lw.StartsWith("to:")) ok = Has(it.To, lw.Substring(3)) || Has(it.Cc, lw.Substring(3));
                    else if (lw.StartsWith("subject:")) ok = Has(it.Subject, lw.Substring(8));
                    else if (lw.StartsWith("with:")) ok = Has(it.FromAddr, lw.Substring(5)) || Has(it.To, lw.Substring(5)) || Has(it.Cc, lw.Substring(5));   // 1.3: mail from or to someone (the contact card)
                    else if (lw == "has:invite") ok = it.HasInvite;
                    else if (lw == "has:attachment") ok = it.HasAttachments;
                    else if (lw == "is:unread") ok = !it.Seen;
                    else if (lw == "is:starred") ok = it.Flagged;
                    else if (lw.StartsWith("label:")) { List<string> l; ok = p != null && p.Labels.TryGetValue(it.Key, out l) && l.Any(x => x.Equals(lw.Substring(6), StringComparison.OrdinalIgnoreCase)); }
                    else if (SearchOps.Handles(lw)) ok = SearchOps.Match(lw, it, p);   // 1.8: before: after: older_than: newer_than: larger: smaller: in: filename: category: (Search180.cs)
                    else ok = Has(it.Subject, lw) || Has(it.FromName, lw) || Has(it.FromAddr, lw) || Has(it.To, lw) || Has(it.Cc, lw) || Has(it.Text, lw) || Has(it.Preview, lw);
                    if (!ok) break;
                }
                if (ok) r.Add(it);
            }
            return r.OrderByDescending(x => x.When).ToList();
        }
        static bool Has(string s, string w) { return s != null && s.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0; }
        static List<string> Tokens(string q)
        {
            var r = new List<string>();
            foreach (Match m in Regex.Matches(q, "(\\w+:)?\"[^\"]*\"|\\S+")) { var v = m.Value.Replace("\"", ""); if (v.Length > 0) r.Add(v); }
            return r;
        }
    }

    // ---- conversations: by Message-ID / In-Reply-To / References, then by the same subject (without Re: / Fwd:) within 30 days
    public static class Threads
    {
        public static string Norm(string subject)
        {
            var s = (subject ?? "").Trim();
            for (int i = 0; i < 6; i++) { var n = Regex.Replace(s, @"^\s*((re|fw|fwd|aw|sv|wg)(\[\d+\])?\s*:\s*)", "", RegexOptions.IgnoreCase); if (n == s) break; s = n; }
            return Regex.Replace(s.ToLowerInvariant(), @"\s+", " ").Trim();
        }
        public static void Assign(List<MailItem> items)
        {
            // 1. Message-ID / In-Reply-To / References, in any order (union-find)
            var parent = new Dictionary<MailItem, MailItem>();
            Func<MailItem, MailItem> root = null; root = x => { var p = parent[x]; if (p == x) return x; var r = root(p); parent[x] = r; return r; };
            foreach (var it in items) parent[it] = it;
            var byId = new Dictionary<string, MailItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in items) if (!string.IsNullOrEmpty(it.MessageId) && !byId.ContainsKey(it.MessageId)) byId[it.MessageId] = it;
            foreach (var it in items)
            {
                var refs = new List<string>(); if (it.References != null) refs.AddRange(it.References); if (!string.IsNullOrEmpty(it.InReplyTo)) refs.Add(it.InReplyTo);
                foreach (var r in refs) { MailItem o; if (r != null && byId.TryGetValue(r, out o)) { var a = root(it); var b = root(o); if (a != b) parent[a] = b; } }
            }
            // 2. a reply ("Re:", or with references we don't have) with the same subject within 30 days joins that conversation
            var bySubject = new Dictionary<string, KeyValuePair<MailItem, DateTime>>();
            foreach (var it in items.OrderBy(x => x.When))
            {
                var ns = Norm(it.Subject); if (ns.Length == 0 || ProtectedHeaders.IsPlaceholder(it.Subject)) continue;   // 2.3: "..." (an encrypted subject) joins nothing
                bool reply = !string.IsNullOrEmpty(it.InReplyTo) || (it.References != null && it.References.Count > 0) || !string.Equals(ns, Regex.Replace((it.Subject ?? "").Trim().ToLowerInvariant(), @"\s+", " "), StringComparison.Ordinal);
                KeyValuePair<MailItem, DateTime> s;
                if (reply && bySubject.TryGetValue(ns, out s) && (it.When - s.Value).TotalDays <= 30) { var a = root(it); var b = root(s.Key); if (a != b) parent[a] = b; }
                bySubject[ns] = new KeyValuePair<MailItem, DateTime>(it, it.When);
            }
            // the conversation's id = its oldest message's
            foreach (var g in items.GroupBy(x => root(x)))
            {
                var first = g.OrderBy(x => x.When).First(); var id = "t:" + (first.MessageId ?? first.Key);
                foreach (var x in g) x.Thread = id;
            }
        }
    }
}
