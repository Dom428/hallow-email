// Hallow Email tests - local stand-ins only (127.0.0.1, random ports). Never a real mail server, never real mail.
//  FakeImap : a tiny IMAP4rev1 server - enough of the protocol for what MailKit sends: CAPABILITY, LOGIN, AUTHENTICATE PLAIN / XOAUTH2,
//             LIST, SELECT / EXAMINE, UID SEARCH, UID FETCH (FLAGS, INTERNALDATE, RFC822.SIZE, BODY.PEEK[HEADER], BODY.PEEK[], BODYSTRUCTURE),
//             UID STORE (flags + keywords), UID MOVE, UID EXPUNGE / EXPUNGE, APPEND (literals), CREATE, IDLE (pushes EXISTS), NOOP, LOGOUT
//  FakeSmtp : EHLO, AUTH PLAIN / LOGIN, MAIL, RCPT, DATA - every message is captured, nothing goes anywhere
//  FakeHttp : HttpListener on 127.0.0.1 for the unsubscribe / Cloudflare / OAuth token stand-ins (records each request)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace HallowEmail.Tests
{
    // 1.5: BODYSTRUCTURE from the message itself (MimeKit), so the Attachments view can list parts without the bodies
    public static class FakeBodyStructure
    {
        static string Q(string s) { return s == null ? "NIL" : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""; }
        static string Params(MimeKit.ContentType ct, bool withName) { var l = ct.Parameters.Select(p => Q(p.Name.ToUpperInvariant()) + " " + Q(p.Value)).ToList(); return l.Count == 0 ? "NIL" : "(" + string.Join(" ", l) + ")"; }
        public static string Of(byte[] raw) { using (var ms = new MemoryStream(raw)) return Part(MimeKit.MimeMessage.Load(ms).Body); }
        static string Part(MimeKit.MimeEntity e)
        {
            var mp = e as MimeKit.Multipart;
            if (mp != null) return "(" + string.Concat(mp.Select(Part)) + " " + Q(mp.ContentType.MediaSubtype.ToUpperInvariant()) + " " + Params(mp.ContentType, false) + " NIL NIL NIL)";
            var p = e as MimeKit.MimePart; var ct = e.ContentType; bool text = ct.MediaType.Equals("text", StringComparison.OrdinalIgnoreCase);
            var type = ct.MediaType.Equals("message", StringComparison.OrdinalIgnoreCase) ? "APPLICATION" : ct.MediaType.ToUpperInvariant(); var sub = type == "APPLICATION" && !ct.MediaType.Equals("application", StringComparison.OrdinalIgnoreCase) ? "OCTET-STREAM" : ct.MediaSubtype.ToUpperInvariant();
            byte[] body = new byte[0]; if (p != null && p.Content != null) using (var b = new MemoryStream()) { p.Content.WriteTo(b); body = b.ToArray(); }
            var enc = p == null ? "7BIT" : p.ContentTransferEncoding == MimeKit.ContentEncoding.Base64 ? "BASE64" : p.ContentTransferEncoding == MimeKit.ContentEncoding.QuotedPrintable ? "QUOTED-PRINTABLE" : p.ContentTransferEncoding == MimeKit.ContentEncoding.EightBit ? "8BIT" : "7BIT";
            var disp = e.ContentDisposition == null ? "NIL" : "(" + Q(e.ContentDisposition.Disposition.ToUpperInvariant()) + " " + (e.ContentDisposition.Parameters.Count == 0 ? "NIL" : "(" + string.Join(" ", e.ContentDisposition.Parameters.Select(x => Q(x.Name.ToUpperInvariant()) + " " + Q(x.Value))) + ")") + ")";
            return "(" + Q(type) + " " + Q(sub) + " " + Params(ct, true) + " " + Q(e.ContentId == null ? null : "<" + e.ContentId + ">") + " NIL " + Q(enc) + " " + body.Length + (text ? " " + body.Count(x => x == (byte)'\n') : "") + " NIL " + disp + " NIL NIL)";
        }
    }
    public class FakeMsg { public uint Uid; public HashSet<string> Flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase); public byte[] Raw; public DateTime Date = DateTime.Now; public ulong GmId; public List<string> Labels = new List<string>(); }   // 1.7: Gmail's message id and labels
    public class FakeFolder { public string Name; public string Attr; public uint Validity = 7; public uint Next = 1; public List<FakeMsg> Msgs = new List<FakeMsg>(); }

    public class FakeImap
    {
        public readonly int Port; readonly TcpListener l; public readonly object Lock = new object();
        public readonly Dictionary<string, FakeFolder> Folders = new Dictionary<string, FakeFolder>(StringComparer.OrdinalIgnoreCase);
        public string User = "alex@example.test", Pass = "app-pass-1234", Token;   // Token: the OAuth access token XOAUTH2 accepts
        public readonly List<string> Log = new List<string>(); public int Logins, Idles;
        public volatile string LoginReply;   // e.g. "NO [ALERT] Application-specific password required": every LOGIN gets this answer
        // 1.7: Gmail mode - X-GM-EXT-1, "[Gmail]/All Mail" (\All), one message in every label's folder, X-GM-LABELS / X-GM-MSGID, STORE X-GM-LABELS
        public bool Gmail; ulong nextGm = 0x17a0000001;
        public const string AllMail = "[Gmail]/All Mail";
        string Caps { get { return "IMAP4rev1 IDLE UIDPLUS MOVE SPECIAL-USE AUTH=PLAIN AUTH=XOAUTH2" + (Gmail ? " X-GM-EXT-1" : "") + (Namespace != null ? " NAMESPACE" : ""); } }
        // 1.8: shared folders (NAMESPACE with Other Users / Shared), and SEARCH that really filters (off unless a test turns it on)
        public string Namespace;   // e.g. (("" "/")) (("Other Users/" "/")) (("Shared/" "/"))
        public bool FilterSearch; public readonly List<string> Searches = new List<string>();
        public static bool Matches(FakeMsg m, List<string> a)
        {
            var text = Encoding.UTF8.GetString(m.Raw); Func<string, string> head = h => Regex.Match(text, "^" + h + ": (.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase).Groups[1].Value;
            Func<string, bool> has = (s) => text.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0;
            for (int i = 0; i < a.Count; i++)
            {
                var k = a[i].ToUpperInvariant(); var v = i + 1 < a.Count ? a[i + 1] : "";
                switch (k)
                {
                    case "CHARSET": i++; break;
                    case "SUBJECT": if (head("Subject").IndexOf(v, StringComparison.OrdinalIgnoreCase) < 0) return false; i++; break;
                    case "FROM": if (head("From").IndexOf(v, StringComparison.OrdinalIgnoreCase) < 0) return false; i++; break;
                    case "TEXT": case "BODY": if (!has(v)) return false; i++; break;
                    case "LARGER": if (m.Raw.Length <= long.Parse(v)) return false; i++; break;
                    case "SMALLER": if (m.Raw.Length >= long.Parse(v)) return false; i++; break;
                    case "SINCE": if (m.Date.Date < DateTime.ParseExact(v, "d-MMM-yyyy", System.Globalization.CultureInfo.InvariantCulture)) return false; i++; break;
                    case "BEFORE": if (m.Date.Date >= DateTime.ParseExact(v, "d-MMM-yyyy", System.Globalization.CultureInfo.InvariantCulture)) return false; i++; break;
                    case "UNSEEN": if (m.Flags.Contains(@"\Seen")) return false; break;
                    case "FLAGGED": if (!m.Flags.Contains(@"\Flagged")) return false; break;
                    case "KEYWORD": if (!m.Flags.Contains(v)) return false; i++; break;
                    case "X-GM-RAW": foreach (var w in v.Split(' ').Where(x => x.Length > 0)) { var ww = w.Contains(":") ? w.Substring(w.IndexOf(':') + 1) : w; if (w.StartsWith("larger:") || w.StartsWith("older_than:") || w.StartsWith("newer_than:") || w.StartsWith("before:") || w.StartsWith("after:")) continue; if (!has(ww.Trim('"'))) return false; } i++; break;
                }
            }
            return true;
        }
        public void UseGmail() { Gmail = true; lock (Lock) { Folders.Remove("Archive"); Folders[AllMail] = new FakeFolder { Name = AllMail, Attr = "\\All" }; } }
        // a Gmail message: in INBOX (if it has that label), in each user label's folder and in All Mail - one X-GM-MSGID
        public ulong AddGmail(byte[] raw, params string[] labels)
        {
            ulong id; lock (Lock) id = nextGm++;
            var all = labels.ToList();
            foreach (var f in new[] { AllMail }.Concat(all.Where(l => l == "\\Inbox").Select(l => "INBOX")).Concat(all.Where(l => !l.StartsWith("\\"))))
            {
                lock (Lock) { if (!Folders.ContainsKey(f)) Folders[f] = new FakeFolder { Name = f, Attr = "" }; }
                var m = Add(f, raw); lock (Lock) { m.GmId = id; m.Labels = all.ToList(); }
            }
            return id;
        }
        public List<FakeMsg> Copies(ulong gm) { lock (Lock) return Folders.Values.SelectMany(f => f.Msgs).Where(m => m.GmId == gm).ToList(); }
        public List<string> FoldersOf(ulong gm) { lock (Lock) return Folders.Values.Where(f => f.Msgs.Any(m => m.GmId == gm)).Select(f => f.Name).ToList(); }
        // labels changed on one copy: every copy gets them, label folders gain / lose their copy (like Gmail)
        void Relabel(FakeMsg m, List<string> now)
        {
            List<string> touched = new List<string>();
            lock (Lock)
            {
                var copies = Folders.Values.SelectMany(f => f.Msgs).Where(x => x.GmId == m.GmId).ToList();
                foreach (var c in copies) c.Labels = now.ToList();
                var want = new HashSet<string>(now.Where(l => !l.StartsWith("\\")).Concat(now.Contains("\\Inbox") ? new[] { "INBOX" } : new string[0]).Concat(new[] { AllMail }), StringComparer.OrdinalIgnoreCase);
                foreach (var f in Folders.Values.ToList())
                {
                    var has = f.Msgs.FirstOrDefault(x => x.GmId == m.GmId);
                    if (has != null && !want.Contains(f.Name) && f.Name != AllMail) { f.Msgs.Remove(has); touched.Add(f.Name); }
                    if (has == null && want.Contains(f.Name)) { var n = new FakeMsg { Uid = f.Next++, Raw = m.Raw, Date = m.Date, GmId = m.GmId, Labels = now.ToList() }; foreach (var x in m.Flags) n.Flags.Add(x); f.Msgs.Add(n); touched.Add(f.Name); }
                }
                foreach (var l in want.Where(l => !Folders.ContainsKey(l))) { var f = new FakeFolder { Name = l, Attr = "" }; var n = new FakeMsg { Uid = f.Next++, Raw = m.Raw, Date = m.Date, GmId = m.GmId, Labels = now.ToList() }; f.Msgs.Add(n); Folders[l] = f; touched.Add(l); }
            }
            foreach (var t in touched) Notify(t);
        }
        readonly List<Session> sessions = new List<Session>();
        public FakeImap()
        {
            foreach (var f in new[] { new[] { "INBOX", "" }, new[] { "Sent", "\\Sent" }, new[] { "Drafts", "\\Drafts" }, new[] { "Junk", "\\Junk" }, new[] { "Trash", "\\Trash" }, new[] { "Archive", "\\Archive" }, new[] { "Receipts", "" } })
                Folders[f[0]] = new FakeFolder { Name = f[0], Attr = f[1] };
            l = new TcpListener(IPAddress.Loopback, 0); l.Start(); Port = ((IPEndPoint)l.LocalEndpoint).Port;
            new Thread(() => { while (true) { TcpClient c; try { c = l.AcceptTcpClient(); } catch { return; } var s = new Session(this, c); lock (Lock) sessions.Add(s); new Thread(s.Run) { IsBackground = true }.Start(); } }) { IsBackground = true }.Start();
        }
        public void Stop() { try { l.Stop(); } catch { } lock (Lock) foreach (var s in sessions) s.Close(); }
        public FakeMsg Add(string folder, byte[] raw, params string[] flags)
        {
            FakeMsg m;
            lock (Lock) { var f = Folders[folder]; m = new FakeMsg { Uid = f.Next++, Raw = raw }; foreach (var x in flags) m.Flags.Add(x); f.Msgs.Add(m); }
            Notify(folder); return m;
        }
        public void Notify(string folder) { List<Session> l2; lock (Lock) l2 = sessions.ToList(); foreach (var s in l2) s.Changed(folder); }
        public int Count(string folder) { lock (Lock) return Folders[folder].Msgs.Count; }
        public List<string> Subjects(string folder) { lock (Lock) return Folders[folder].Msgs.Select(m => Regex.Match(Encoding.UTF8.GetString(m.Raw), @"^Subject: (.*)$", RegexOptions.Multiline).Groups[1].Value.Trim()).ToList(); }
        public FakeMsg Find(string folder, string subject) { lock (Lock) return Folders[folder].Msgs.FirstOrDefault(m => Encoding.UTF8.GetString(m.Raw).Contains("Subject: " + subject)); }
        void L(string s) { lock (Log) { Log.Add(s); if (Log.Count > 3000) Log.RemoveAt(0); } }

        class Session
        {
            readonly FakeImap S; readonly TcpClient c; readonly Stream st; FakeFolder sel; bool readOnly; volatile bool idling; int known;
            readonly object w = new object(); string idleTag; readonly HashSet<string> pending = new HashSet<string>();
            public Session(FakeImap s, TcpClient c) { S = s; this.c = c; st = c.GetStream(); }
            public void Close() { try { c.Close(); } catch { } }
            void Send(string line) { var b = Encoding.UTF8.GetBytes(line + "\r\n"); lock (w) st.Write(b, 0, b.Length); }
            void SendRaw(byte[] b) { lock (w) st.Write(b, 0, b.Length); }
            public void Changed(string folder)
            {
                if (sel == null || !sel.Name.Equals(folder, StringComparison.OrdinalIgnoreCase)) return;
                if (idling) { try { Flush(); } catch { } } else lock (pending) pending.Add(folder);
            }
            void Flush()
            {
                int n; lock (S.Lock) n = sel == null ? 0 : sel.Msgs.Count;
                if (sel != null && n != known) { known = n; Send("* " + n + " EXISTS"); }
            }
            string ReadLine()
            {
                var buf = new List<byte>(); int b;
                while ((b = st.ReadByte()) >= 0) { if (b == '\n') break; buf.Add((byte)b); }
                if (b < 0 && buf.Count == 0) return null;
                return Encoding.UTF8.GetString(buf.ToArray()).TrimEnd('\r');
            }
            byte[] ReadN(int n) { var r = new byte[n]; int o = 0; while (o < n) { int k = st.Read(r, o, n - o); if (k <= 0) throw new IOException("eof"); o += k; } return r; }
            public void Run()
            {
                try
                {
                    Send("* OK [CAPABILITY " + S.Caps + "] Hallow test IMAP ready");
                    while (true)
                    {
                        var line = ReadLine(); if (line == null) return;
                        // a literal at the end: {n} (we answer "+") or {n+} (LITERAL+ - not offered, but harmless)
                        var lit = Regex.Match(line, @"\{(\d+)(\+?)\}$"); byte[] data = null;
                        if (lit.Success)
                        {
                            if (lit.Groups[2].Value != "+") Send("+ Ready for literal data");
                            data = ReadN(int.Parse(lit.Groups[1].Value)); var rest = ReadLine() ?? "";
                            line = line.Substring(0, lit.Index) + "{LIT}" + rest;
                        }
                        S.L("C: " + (line.StartsWith("A") && line.Contains(" LOGIN ") ? line.Split(' ')[0] + " LOGIN ****" : line));
                        var sp = line.IndexOf(' '); if (sp < 0) { Send("* BAD no command"); continue; }
                        var tag = line.Substring(0, sp); var rest2 = line.Substring(sp + 1); var cmdEnd = rest2.IndexOf(' ');
                        var cmd = (cmdEnd < 0 ? rest2 : rest2.Substring(0, cmdEnd)).ToUpperInvariant(); var args = cmdEnd < 0 ? "" : rest2.Substring(cmdEnd + 1);
                        if (cmd == "UID") { var e2 = args.IndexOf(' '); cmd = "UID " + args.Substring(0, e2).ToUpperInvariant(); args = args.Substring(e2 + 1); }
                        if (!Handle(tag, cmd, args, data)) return;
                    }
                }
                catch { }
                finally { Close(); }
            }
            static List<string> Atoms(string s)
            {
                var r = new List<string>(); int i = 0;
                while (i < s.Length)
                {
                    if (s[i] == ' ') { i++; continue; }
                    if (s[i] == '"') { var sb = new StringBuilder(); i++; while (i < s.Length && s[i] != '"') { if (s[i] == '\\' && i + 1 < s.Length) i++; sb.Append(s[i]); i++; } i++; r.Add(sb.ToString()); continue; }
                    if (s[i] == '(') { int d = 0, j = i; do { if (s[j] == '(') d++; if (s[j] == ')') d--; j++; } while (j < s.Length && d > 0); r.Add(s.Substring(i, j - i)); i = j; continue; }
                    int k = s.IndexOf(' ', i); if (k < 0) k = s.Length;
                    // keep BODY.PEEK[HEADER.FIELDS (A B)] in one piece
                    var tok = s.Substring(i, k - i); while (tok.Count(ch => ch == '[') > tok.Count(ch => ch == ']') && k < s.Length) { k = s.IndexOf(']', k); k = k < 0 ? s.Length : k + 1; tok = s.Substring(i, k - i); }
                    r.Add(tok); i = k;
                }
                return r;
            }
            static string Q(string s) { return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""; }
            FakeFolder Folder(string name) { FakeFolder f; lock (S.Lock) return S.Folders.TryGetValue(name, out f) ? f : null; }
            List<FakeMsg> Set(string set, bool uid)
            {
                var r = new List<FakeMsg>();
                lock (S.Lock)
                {
                    var msgs = sel.Msgs; uint max = msgs.Count == 0 ? 0 : uid ? msgs.Max(m => m.Uid) : (uint)msgs.Count;
                    foreach (var part in set.Split(','))
                    {
                        var ab = part.Split(':'); Func<string, uint> v = x => x == "*" ? max : uint.Parse(x);
                        uint a = v(ab[0]), b = ab.Length > 1 ? v(ab[1]) : a; if (a > b) { var t = a; a = b; b = t; }
                        for (int i = 0; i < msgs.Count; i++) { var key = uid ? msgs[i].Uid : (uint)(i + 1); if (key >= a && key <= b && !r.Contains(msgs[i])) r.Add(msgs[i]); }
                    }
                }
                return r;
            }
            string Flags(FakeMsg m) { return "(" + string.Join(" ", m.Flags) + ")"; }
            void Expunged(List<FakeMsg> gone)
            {
                lock (S.Lock)
                {
                    var idx = gone.Select(m => sel.Msgs.IndexOf(m) + 1).Where(i => i > 0).OrderByDescending(i => i).ToList();
                    foreach (var m in gone) sel.Msgs.Remove(m);
                    foreach (var i in idx) Send("* " + i + " EXPUNGE");
                    known = sel.Msgs.Count;
                }
            }
            // 1.7: relabel, and tell this session if its selected folder lost the copy
            void RelabelHere(FakeMsg m, List<string> now)
            {
                int i0; lock (S.Lock) i0 = sel.Msgs.IndexOf(m) + 1;
                S.Relabel(m, now);
                lock (S.Lock) if (i0 > 0 && !sel.Msgs.Contains(m)) { Send("* " + i0 + " EXPUNGE"); known = sel.Msgs.Count; }
            }
            bool Handle(string tag, string cmd, string args, byte[] data)
            {
                var a = Atoms(args);
                switch (cmd)
                {
                    case "CAPABILITY": Send("* CAPABILITY " + S.Caps); Send(tag + " OK CAPABILITY completed"); return true;
                    case "NOOP": case "CHECK": Flush(); Send(tag + " OK done"); return true;
                    case "LOGOUT": Send("* BYE bye"); Send(tag + " OK LOGOUT completed"); return false;
                    case "ID": Send("* ID NIL"); Send(tag + " OK ID completed"); return true;
                    case "LOGIN":
                        if (S.LoginReply != null) Send(tag + " " + S.LoginReply); else if (a.Count >= 2 && a[0] == S.User && a[1] == S.Pass) { S.Logins++; Send(tag + " OK LOGIN completed"); } else Send(tag + " NO [AUTHENTICATIONFAILED] Invalid credentials");
                        return true;
                    case "AUTHENTICATE":
                        {
                            string b64 = a.Count > 1 ? a[1] : null;
                            if (b64 == null) { Send("+ "); b64 = ReadLine(); }
                            string dec = ""; try { dec = Encoding.UTF8.GetString(Convert.FromBase64String(b64 ?? "")); } catch { }
                            bool ok = false;
                            if (a[0].Equals("PLAIN", StringComparison.OrdinalIgnoreCase)) { var p = dec.Split('\0'); ok = p.Length == 3 && p[1] == S.User && p[2] == S.Pass; }
                            else if (a[0].Equals("XOAUTH2", StringComparison.OrdinalIgnoreCase)) ok = S.Token != null && dec == "user=" + S.User + "\u0001auth=Bearer " + S.Token + "\u0001\u0001";
                            if (S.LoginReply != null) Send(tag + " " + S.LoginReply);
                            else if (ok) { S.Logins++; Send(tag + " OK AUTHENTICATE completed"); }
                            else { if (a[0].Equals("XOAUTH2", StringComparison.OrdinalIgnoreCase)) { Send("+ eyJzdGF0dXMiOiI0MDEifQ=="); ReadLine(); } Send(tag + " NO [AUTHENTICATIONFAILED] Invalid credentials"); }
                            return true;
                        }
                    case "ENABLE": Send(tag + " OK ENABLE completed"); return true;
                    case "NAMESPACE": Send("* NAMESPACE " + (S.Namespace ?? "((\"\" \"/\")) NIL NIL")); Send(tag + " OK NAMESPACE completed"); return true;
                    case "LIST": case "LSUB":
                        {
                            var pattern = a.Count > 1 ? a[1] : "";
                            if (pattern == "") { Send("* " + cmd + " (\\Noselect) \"/\" \"\""); Send(tag + " OK " + cmd + " completed"); return true; }
                            var rx = new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("%", "[^/]*") + "$", RegexOptions.IgnoreCase);
                            List<FakeFolder> fs; lock (S.Lock) fs = S.Folders.Values.ToList();
                            foreach (var f in fs.Where(f => rx.IsMatch(f.Name))) Send("* " + cmd + " (\\HasNoChildren" + (f.Attr.Length > 0 ? " " + f.Attr : "") + ") \"/\" " + Q(f.Name));
                            Send(tag + " OK " + cmd + " completed"); return true;
                        }
                    case "STATUS":
                        {
                            var f = Folder(a[0]); if (f == null) { Send(tag + " NO no such mailbox"); return true; }
                            lock (S.Lock) Send("* STATUS " + Q(f.Name) + " (MESSAGES " + f.Msgs.Count + " UIDNEXT " + f.Next + " UIDVALIDITY " + f.Validity + " UNSEEN " + f.Msgs.Count(m => !m.Flags.Contains("\\Seen")) + ")");
                            Send(tag + " OK STATUS completed"); return true;
                        }
                    case "SELECT": case "EXAMINE":
                        {
                            var f = Folder(a[0]); if (f == null) { Send(tag + " NO no such mailbox"); return true; }
                            sel = f; readOnly = cmd == "EXAMINE";
                            lock (S.Lock)
                            {
                                known = f.Msgs.Count;
                                Send("* FLAGS (\\Answered \\Flagged \\Deleted \\Seen \\Draft)");
                                Send("* OK [PERMANENTFLAGS (\\Answered \\Flagged \\Deleted \\Seen \\Draft \\*)] Limited");
                                Send("* " + f.Msgs.Count + " EXISTS"); Send("* 0 RECENT");
                                Send("* OK [UIDVALIDITY " + f.Validity + "] UIDs valid"); Send("* OK [UIDNEXT " + f.Next + "] Predicted next UID");
                            }
                            Send(tag + " OK [" + (readOnly ? "READ-ONLY" : "READ-WRITE") + "] " + cmd + " completed"); return true;
                        }
                    case "CLOSE": case "UNSELECT": sel = null; Send(tag + " OK done"); return true;
                    case "CREATE":
                        lock (S.Lock) if (!S.Folders.ContainsKey(a[0])) S.Folders[a[0]] = new FakeFolder { Name = a[0], Attr = "" };
                        Send(tag + " OK CREATE completed"); return true;
                    case "SUBSCRIBE": Send(tag + " OK done"); return true;
                    case "IDLE":
                        {
                            S.Idles++; idleTag = tag; Send("+ idling"); idling = true;
                            lock (pending) pending.Clear();
                            Flush();
                            var done = ReadLine(); idling = false;
                            Send(tag + " OK IDLE terminated"); return done != null;
                        }
                    case "UID SEARCH": case "SEARCH":
                        {
                            if (sel == null) { Send(tag + " BAD no mailbox selected"); return true; }
                            List<uint> ids; lock (S.Lock) ids = cmd == "UID SEARCH" ? sel.Msgs.Select(m => m.Uid).ToList() : Enumerable.Range(1, sel.Msgs.Count).Select(i => (uint)i).ToList();
                            if (S.FilterSearch) lock (S.Lock) { S.Searches.Add(sel.Name + ": " + args); ids = sel.Msgs.Select((m, i) => new { m, n = (uint)(i + 1) }).Where(x => Matches(x.m, a)).Select(x => cmd == "UID SEARCH" ? x.m.Uid : x.n).ToList(); }   // 1.8
                            Send("* SEARCH" + string.Concat(ids.Select(x => " " + x))); Send(tag + " OK SEARCH completed"); return true;
                        }
                    case "UID FETCH": case "FETCH":
                        {
                            if (sel == null) { Send(tag + " BAD no mailbox selected"); return true; }
                            bool uid = cmd == "UID FETCH"; var items = a.Count > 1 ? a[1].Trim('(', ')').ToUpperInvariant() : "";
                            foreach (var m in Set(a[0], uid))
                            {
                                int seq; lock (S.Lock) seq = sel.Msgs.IndexOf(m) + 1; if (seq <= 0) continue;
                                var parts = new List<string> { "UID " + m.Uid };
                                if (items.Contains("FLAGS")) parts.Add("FLAGS " + Flags(m));
                                if (items.Contains("INTERNALDATE")) parts.Add("INTERNALDATE \"" + m.Date.ToString("dd-MMM-yyyy HH:mm:ss +0000", CultureInfo.InvariantCulture) + "\"");
                                if (items.Contains("RFC822.SIZE")) parts.Add("RFC822.SIZE " + m.Raw.Length);
                                if (items.Contains("BODYSTRUCTURE")) parts.Add("BODYSTRUCTURE " + FakeBodyStructure.Of(m.Raw));   // 1.5
                                if (S.Gmail && items.Contains("X-GM-MSGID")) parts.Add("X-GM-MSGID " + m.GmId);   // 1.7
                                if (S.Gmail && items.Contains("X-GM-LABELS")) lock (S.Lock) parts.Add("X-GM-LABELS (" + string.Join(" ", m.Labels.Select(l => l.StartsWith("\\") ? l : Q(l))) + ")");
                                byte[] lit = null; string litName = null;
                                if (items.Contains("BODY.PEEK[HEADER]") || items.Contains("BODY[HEADER]")) { var t = Encoding.UTF8.GetString(m.Raw); var e = t.IndexOf("\r\n\r\n"); lit = Encoding.UTF8.GetBytes(e < 0 ? t : t.Substring(0, e + 4)); litName = "BODY[HEADER]"; }
                                else if (items.Contains("BODY.PEEK[]") || items.Contains("BODY[]") || items.Contains("RFC822")) { lit = m.Raw; litName = "BODY[]"; if (items.Contains("BODY[]") && !items.Contains("PEEK") && !readOnly) m.Flags.Add("\\Seen"); }
                                if (lit == null) { Send("* " + seq + " FETCH (" + string.Join(" ", parts) + ")"); continue; }
                                lock (w)
                                {
                                    SendRaw(Encoding.UTF8.GetBytes("* " + seq + " FETCH (" + string.Join(" ", parts) + " " + litName + " {" + lit.Length + "}\r\n"));
                                    SendRaw(lit); SendRaw(Encoding.UTF8.GetBytes(")\r\n"));
                                }
                            }
                            Send(tag + " OK FETCH completed"); return true;
                        }
                    case "UID STORE": case "STORE":
                        {
                            if (sel == null || readOnly) { Send(tag + " NO read-only"); return true; }
                            var op = a[1].ToUpperInvariant(); var fl = a[2].Trim('(', ')').Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                            if (S.Gmail && op.Contains("X-GM-LABELS"))   // 1.7: labels on the message (all its copies)
                            {
                                var ls = Atoms(a[2].Substring(1, a[2].Length - 2));
                                foreach (var m in Set(a[0], cmd == "UID STORE"))
                                {
                                    List<string> now; lock (S.Lock) now = m.Labels.ToList();
                                    if (op.StartsWith("+")) foreach (var l in ls) { if (!now.Contains(l)) now.Add(l); } else if (op.StartsWith("-")) now.RemoveAll(ls.Contains); else now = ls.ToList();
                                    RelabelHere(m, now);
                                    if (!op.EndsWith(".SILENT")) Send("* " + (sel.Msgs.IndexOf(m) + 1) + " FETCH (UID " + m.Uid + " X-GM-LABELS (" + string.Join(" ", now.Select(Q)) + "))");
                                }
                                S.Log.Add("labels " + op + " " + string.Join(",", ls)); Send(tag + " OK STORE completed"); return true;
                            }
                            foreach (var m in Set(a[0], cmd == "UID STORE"))
                            {
                                lock (S.Lock)
                                {
                                    if (op.StartsWith("+")) foreach (var f in fl) m.Flags.Add(f);
                                    else if (op.StartsWith("-")) foreach (var f in fl) m.Flags.Remove(f);
                                    else { m.Flags.Clear(); foreach (var f in fl) m.Flags.Add(f); }
                                }
                                if (!op.EndsWith(".SILENT")) Send("* " + (sel.Msgs.IndexOf(m) + 1) + " FETCH (UID " + m.Uid + " FLAGS " + Flags(m) + ")");
                            }
                            Send(tag + " OK STORE completed"); return true;
                        }
                    case "UID MOVE": case "UID COPY":
                        {
                            var dest = Folder(a[1]); if (dest == null) { Send(tag + " NO [TRYCREATE] no such mailbox"); return true; }
                            var ms = Set(a[0], true); var src = new List<uint>(); var dst = new List<uint>();
                            if (S.Gmail && cmd == "UID MOVE" && ms.All(m => m.GmId != 0))   // 1.7: Gmail - a move takes this folder's label away and adds the other's
                            {
                                foreach (var m in ms)
                                {
                                    List<string> now; lock (S.Lock) now = m.Labels.ToList();
                                    now.Remove(sel.Name == "INBOX" ? "\\Inbox" : sel.Name);
                                    if (dest.Name == "INBOX") { if (!now.Contains("\\Inbox")) now.Add("\\Inbox"); } else if (dest.Name != AllMail && !now.Contains(dest.Name)) now.Add(dest.Name);
                                    RelabelHere(m, now);
                                    FakeMsg there; lock (S.Lock) there = dest.Msgs.FirstOrDefault(x => x.GmId == m.GmId);
                                    if (there != null) { src.Add(m.Uid); dst.Add(there.Uid); }
                                }
                                if (src.Count > 0) Send("* OK [COPYUID " + dest.Validity + " " + string.Join(",", src) + " " + string.Join(",", dst) + "] moved");
                                lock (S.Lock) { known = sel.Msgs.Count; }
                                Send(tag + " OK MOVE completed"); return true;
                            }
                            lock (S.Lock) foreach (var m in ms) { var n = new FakeMsg { Uid = dest.Next++, Raw = m.Raw, Date = m.Date }; foreach (var f in m.Flags) n.Flags.Add(f); n.Flags.Remove("\\Deleted"); dest.Msgs.Add(n); src.Add(m.Uid); dst.Add(n.Uid); }
                            if (ms.Count > 0) Send("* OK [COPYUID " + dest.Validity + " " + string.Join(",", src) + " " + string.Join(",", dst) + "] moved");
                            if (cmd == "UID MOVE") Expunged(ms);
                            S.Notify(dest.Name);
                            Send(tag + " OK " + cmd.Substring(4) + " completed"); return true;
                        }
                    case "EXPUNGE": case "UID EXPUNGE":
                        {
                            List<FakeMsg> gone; lock (S.Lock) gone = (cmd == "UID EXPUNGE" ? Set(a[0], true) : sel.Msgs.ToList()).Where(m => m.Flags.Contains("\\Deleted")).ToList();
                            Expunged(gone); Send(tag + " OK EXPUNGE completed"); return true;
                        }
                    case "APPEND":
                        {
                            var f = Folder(a[0]); if (f == null || data == null) { Send(tag + " NO [TRYCREATE] no such mailbox"); return true; }
                            var m = new FakeMsg { Raw = data };
                            foreach (var x in a.Skip(1).Where(x => x.StartsWith("("))) foreach (var fl in x.Trim('(', ')').Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) m.Flags.Add(fl);
                            lock (S.Lock) { m.Uid = f.Next++; f.Msgs.Add(m); }
                            S.Notify(f.Name);
                            Send(tag + " OK [APPENDUID " + f.Validity + " " + m.Uid + "] APPEND completed"); return true;
                        }
                }
                Send(tag + " BAD unknown command " + cmd); return true;
            }
        }
    }

    public class FakeSmtp
    {
        public readonly int Port; readonly TcpListener l; public string User = "alex@example.test", Pass = "app-pass-1234", Token;
        public readonly List<string[]> Mail = new List<string[]>();   // from, to (comma), data
        public int Auths;
        public FakeSmtp()
        {
            l = new TcpListener(IPAddress.Loopback, 0); l.Start(); Port = ((IPEndPoint)l.LocalEndpoint).Port;
            new Thread(() => { while (true) { TcpClient c; try { c = l.AcceptTcpClient(); } catch { return; } new Thread(() => Run(c)) { IsBackground = true }.Start(); } }) { IsBackground = true }.Start();
        }
        public void Stop() { try { l.Stop(); } catch { } }
        public int Count { get { lock (Mail) return Mail.Count; } }
        void Run(TcpClient c)
        {
            try
            {
                using (c) using (var s = c.GetStream())
                {
                    var r = new StreamReader(s, Encoding.ASCII); var w = new StreamWriter(s, Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };
                    w.WriteLine("220 hallow-test SMTP ready"); string from = null; var to = new List<string>(); bool authed = false;
                    while (true)
                    {
                        var line = r.ReadLine(); if (line == null) return; var up = line.ToUpperInvariant();
                        if (up.StartsWith("EHLO") || up.StartsWith("HELO")) { w.WriteLine("250-hallow-test"); w.WriteLine("250-AUTH PLAIN LOGIN XOAUTH2"); w.WriteLine("250 8BITMIME"); }
                        else if (up.StartsWith("AUTH PLAIN"))
                        {
                            var b = line.Length > 11 ? line.Substring(11).Trim() : null; if (string.IsNullOrEmpty(b)) { w.WriteLine("334 "); b = r.ReadLine(); }
                            var p = Encoding.UTF8.GetString(Convert.FromBase64String(b)).Split('\0');
                            if (p.Length == 3 && p[1] == User && p[2] == Pass) { authed = true; Auths++; w.WriteLine("235 2.7.0 ok"); } else w.WriteLine("535 5.7.8 bad credentials");
                        }
                        else if (up.StartsWith("AUTH LOGIN"))
                        {
                            w.WriteLine("334 VXNlcm5hbWU6"); var u = Encoding.UTF8.GetString(Convert.FromBase64String(r.ReadLine()));
                            w.WriteLine("334 UGFzc3dvcmQ6"); var pw = Encoding.UTF8.GetString(Convert.FromBase64String(r.ReadLine()));
                            if (u == User && pw == Pass) { authed = true; Auths++; w.WriteLine("235 2.7.0 ok"); } else w.WriteLine("535 5.7.8 bad credentials");
                        }
                        else if (up.StartsWith("AUTH XOAUTH2"))
                        {
                            var b = line.Length > 13 ? line.Substring(13).Trim() : null; if (string.IsNullOrEmpty(b)) { w.WriteLine("334 "); b = r.ReadLine(); }
                            var d = Encoding.UTF8.GetString(Convert.FromBase64String(b));
                            if (Token != null && d == "user=" + User + "\u0001auth=Bearer " + Token + "\u0001\u0001") { authed = true; Auths++; w.WriteLine("235 2.7.0 ok"); } else w.WriteLine("535 5.7.8 bad token");
                        }
                        else if (up.StartsWith("MAIL FROM:")) { if (!authed) { w.WriteLine("530 5.7.0 auth first"); continue; } from = Regex.Match(line, "<([^>]*)>").Groups[1].Value; to.Clear(); w.WriteLine("250 ok"); }
                        else if (up.StartsWith("RCPT TO:")) { to.Add(Regex.Match(line, "<([^>]*)>").Groups[1].Value); w.WriteLine("250 ok"); }
                        else if (up == "DATA")
                        {
                            w.WriteLine("354 go ahead"); var sb = new StringBuilder();
                            while (true) { var d = r.ReadLine(); if (d == null || d == ".") break; sb.Append(d.StartsWith("..") ? d.Substring(1) : d).Append("\r\n"); }
                            lock (Mail) Mail.Add(new[] { from, string.Join(",", to), sb.ToString() }); w.WriteLine("250 2.0.0 queued");
                        }
                        else if (up == "RSET" || up == "NOOP") w.WriteLine("250 ok");
                        else if (up == "QUIT") { w.WriteLine("221 bye"); return; }
                        else w.WriteLine("502 not implemented");
                    }
                }
            }
            catch { }
        }
    }

    public class FakeHttp
    {
        public readonly string Url; readonly HttpListener h = new HttpListener();
        public readonly List<string[]> Requests = new List<string[]>();   // method, path+query, auth header, body
        public Func<string, string, string, string, Tuple<int, string>> Answer;   // method, path, auth, body -> status, json
        public FakeHttp()
        {
            int port; var t = new TcpListener(IPAddress.Loopback, 0); t.Start(); port = ((IPEndPoint)t.LocalEndpoint).Port; t.Stop();
            Url = "http://127.0.0.1:" + port + "/"; h.Prefixes.Add(Url); h.Start();
            new Thread(() =>
            {
                while (h.IsListening)
                {
                    HttpListenerContext ctx; try { ctx = h.GetContext(); } catch { return; }
                    try
                    {
                        string body; using (var r = new StreamReader(ctx.Request.InputStream)) body = r.ReadToEnd();
                        var req = new[] { ctx.Request.HttpMethod, ctx.Request.Url.PathAndQuery, ctx.Request.Headers["Authorization"], body };
                        lock (Requests) Requests.Add(req);
                        var a = Answer == null ? Tuple.Create(200, "{}") : Answer(req[0], req[1], req[2], req[3]);
                        var b = Encoding.UTF8.GetBytes(a.Item2); ctx.Response.StatusCode = a.Item1; ctx.Response.ContentType = "application/json"; ctx.Response.OutputStream.Write(b, 0, b.Length); ctx.Response.Close();
                    }
                    catch { try { ctx.Response.Abort(); } catch { } }
                }
            }) { IsBackground = true }.Start();
        }
        public void Stop() { try { h.Stop(); } catch { } }
    }
}
