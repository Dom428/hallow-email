// Hallow Email 1.8 - shared and delegate mailboxes, shown under the account they come with.
//  - Microsoft 365: a mailbox you've been given access to (users/{address}/mailFolders), with Mail.ReadWrite.Shared to read it and
//    Mail.Send.Shared to send from it - both asked for only when you add your first shared mailbox. Its folders sync every few minutes
//    (newest 100 per folder); open, read / unread and star work there.
//  - IMAP: the "Other Users" and "Shared" namespaces the server lists (NAMESPACE) - pick the ones you want and they sync like your own folders.
//  - Sending: "Send as" (the mail is from the shared address) or "Send on behalf" (from the shared address, with you as the Sender), only
//    where you say you have the right; if the server says no, the error says so plainly instead of a server code.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using MailKit;
using MailKit.Net.Imap;
using MimeKit;

namespace HallowEmail
{
    [DataContract]
    public class SharedBox
    {
        [DataMember] public string Account;   // the account it comes with
        [DataMember] public string Kind;      // graph, imap
        [DataMember] public string Address;   // Microsoft 365: its address; IMAP: an address if you know one (for sending)
        [DataMember] public string Prefix;    // the folder names it has here: "Shared/<address>" (Graph) or the IMAP namespace path ("Other Users/sam")
        [DataMember] public string Name;      // what the folder list shows
        [DataMember] public string Send;      // null = read only, "as" = send as, "behalf" = send on behalf
    }

    public static class SharedBoxes
    {
        public const string GraphRoot = "Shared/";
        public static readonly FeatureAuth Auth = new FeatureAuth("xrt", "shared mailboxes", "Settings > Accounts > Shared mailboxes...")
        {
            Microsoft = FeatureAuth.M("shared-microsoft", "https://graph.microsoft.com/Mail.ReadWrite.Shared https://graph.microsoft.com/Mail.Send.Shared", "In the Microsoft Entra app registration you made for mail: API permissions > Add a permission > Microsoft Graph > Delegated > Mail.ReadWrite.Shared and Mail.Send.Shared.")
        };
        public static readonly FeatureSpec Spec = new FeatureSpec { Name = "Shared mailboxes", Button = "Shared mailboxes...", Thing = "mailboxes shared with you", MicrosoftPerm = "read and send mail in mailboxes shared with you", Auth = Auth,
            IsOn = a => Auth.Granted(a), SetOn = (a, on) => { }, TurnOff = (c, a) => Auth.Forget(a), State = a => null };
        public static List<SharedBox> Of(Profile p, string account) { lock (p) return p.SharedBoxes.Where(b => b.Account == account).ToList(); }
        public static bool IsSharedName(string folder) { return folder != null && folder.StartsWith(GraphRoot, StringComparison.Ordinal) && folder.IndexOf('@') > 0; }
        public static SharedBox BoxOf(Profile p, string account, string folder)
        {
            if (folder == null || p == null) return null;
            lock (p) return p.SharedBoxes.FirstOrDefault(b => b.Account == account && b.Prefix != null && (folder == b.Prefix || folder.StartsWith(b.Prefix + "/", StringComparison.Ordinal) || folder.StartsWith(b.Prefix + ".", StringComparison.Ordinal)));
        }
        public static bool IsShared(Profile p, string account, string folder) { return BoxOf(p, account, folder) != null; }
        public static string Add(Profile p, SharedBox b)
        {
            lock (p)
            {
                if (p.SharedBoxes.Any(x => x.Account == b.Account && string.Equals(x.Prefix, b.Prefix, StringComparison.OrdinalIgnoreCase))) return (b.Name ?? b.Prefix) + " is already shown.";
                p.SharedBoxes.Add(b);
            }
            p.Save(); return null;
        }
        // taking one away: its folders and their mail leave this PC's cache (the mailbox itself isn't touched)
        public static void Remove(Controller c, SharedBox b)
        {
            lock (c.P) c.P.SharedBoxes.Remove(b); c.P.Save();
            var idx = c.Store.Index(b.Account);
            lock (c.Store.Lock) { idx.Folders.RemoveAll(f => f.Name == b.Prefix || f.Name.StartsWith(b.Prefix + "/") || f.Name.StartsWith(b.Prefix + ".")); var names = new HashSet<string>(idx.Folders.Select(f => f.Name)); idx.Items.RemoveAll(i => !names.Contains(i.Folder)); }
            c.Store.Save(b.Account); c.E.Fire();
        }

        // ---- IMAP: what NAMESPACE offers (Other Users: one entry per person; Shared: one per mailbox)
        public static List<SharedBox> Discover(ImapClient c, Account a)
        {
            var r = new List<SharedBox>();
            foreach (var pair in new[] { Tuple.Create(c.OtherNamespaces, "other"), Tuple.Create(c.SharedNamespaces, "shared") })
                foreach (var ns in pair.Item1)
                {
                    var root = ns.Path.TrimEnd(ns.DirectorySeparator);
                    IList<IMailFolder> fs; try { fs = c.GetFolders(ns, false); } catch { continue; }
                    foreach (var f in fs)
                    {
                        var rest = f.FullName.Length > root.Length + 1 ? f.FullName.Substring(root.Length + 1) : null; if (string.IsNullOrEmpty(rest)) continue;
                        var top = rest.Split(ns.DirectorySeparator)[0]; var prefix = root + ns.DirectorySeparator + top;
                        if (r.Any(x => x.Prefix == prefix)) continue;
                        r.Add(new SharedBox { Account = a.Id, Kind = "imap", Prefix = prefix, Name = (pair.Item2 == "other" ? top + "'s mailbox" : top), Address = top.Contains("@") ? top : null });
                    }
                }
            return r;
        }
        // the worker's folder list: the folders of the shared mailboxes you picked
        public static List<IMailFolder> ImapFolders(Profile p, Account a, ImapClient c, CancellationToken ct)
        {
            var r = new List<IMailFolder>(); var boxes = Of(p, a.Id).Where(b => b.Kind == "imap").ToList(); if (boxes.Count == 0) return r;
            foreach (var b in boxes)
            {
                var ns = c.OtherNamespaces.Concat(c.SharedNamespaces).FirstOrDefault(n => b.Prefix.StartsWith(n.Path.TrimEnd(n.DirectorySeparator), StringComparison.Ordinal));
                var sep = ns == null ? '/' : ns.DirectorySeparator;
                try { foreach (var f in c.GetFolders(new FolderNamespace(sep, b.Prefix), false, ct)) if (f.CanOpen && !r.Any(x => x.FullName == f.FullName)) r.Add(f); } catch { }
                try { var top = c.GetFolder(b.Prefix, ct); if (top != null && top.CanOpen && !r.Any(x => x.FullName == top.FullName)) r.Add(top); } catch { }
            }
            return r;
        }

        // ---- sending from a shared mailbox
        public static List<SharedBox> Senders(Profile p) { lock (p) return p.SharedBoxes.Where(b => b.Send != null && !string.IsNullOrEmpty(b.Address)).ToList(); }
        public static SharedBox SenderFor(Profile p, string account, string from)
        {
            if (p == null || string.IsNullOrEmpty(from)) return null;
            lock (p) return p.SharedBoxes.FirstOrDefault(b => b.Account == account && b.Send != null && string.Equals(b.Address, from, StringComparison.OrdinalIgnoreCase));
        }
        public static string NameFor(Profile p, string account, string from) { var b = SenderFor(p, account, from); return b == null ? null : b.Name; }
        public static Func<Account, string> TokenOverride;   // tests
        static string Token(Account a) { return TokenOverride != null ? TokenOverride(a) : Auth.Token(a); }
        // null = not from a shared mailbox (send as usual)
        public static string Send(Engine e, Account a, MimeMessage msg, Func<Account, MimeMessage, string> plain)
        {
            var from = msg.From.Mailboxes.FirstOrDefault(); var b = from == null ? null : SenderFor(e.P, a.Id, from.Address);
            if (b == null) return plain(a, msg);
            try
            {
                if (b.Send == "behalf") { msg.Sender = new MailboxAddress(a.Name ?? "", a.Email); return Map(plain(a, msg), b); }
                if (GraphMail.Is(a))
                {
                    byte[] mime; using (var ms = new MemoryStream()) { msg.WriteTo(ms); mime = ms.ToArray(); }
                    var r = GraphMailClient.Raw("POST", GraphMail.Api + "/users/" + Uri.EscapeDataString(b.Address) + "/sendMail", "Bearer " + Token(a), Encoding.ASCII.GetBytes(Convert.ToBase64String(mime)), "text/plain");
                    return r.Ok ? null : Map(r.Text + " " + r.Error("Microsoft 365"), b);
                }
                return Map(plain(a, msg), b);
            }
            catch (MailKit.Net.Smtp.SmtpCommandException x) { return Map(x.Message + " " + x.StatusCode, b); }
            catch (Exception x) { return Map(x.Message, b); }
        }
        // the servers' "no" in plain words
        public static string Map(string err, SharedBox b)
        {
            if (err == null) return null;
            if (Regex.IsMatch(err, @"SendAsDenied|SendOnBehalf|5\.7\.60|ErrorSendAsDenied|not allowed to send as|AccessDenied|ErrorAccessDenied|5\.7\.1\b|Forbidden|\b403\b", RegexOptions.IgnoreCase))
                return "You don't have permission to send " + (b.Send == "behalf" ? "on behalf of " : "as ") + b.Address + ". Ask whoever looks after that mailbox to give you \"" + (b.Send == "behalf" ? "Send on behalf" : "Send as") + "\" - or pick your own address in From.";
            return err;
        }

        // ---- the dialog: Settings > Accounts > Shared mailboxes...
        public static Window Window(Controller c, Account a, Window owner)
        {
            var win = Dialogs.Make("Hallow Email", 560, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            win.Content = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 760 };
            Action build = null;
            build = () =>
            {
                sp.Children.Clear();
                sp.Children.Add(Ui.T("Shared mailboxes for " + a.Display, 16, true, null, 4));
                sp.Children.Add(Ui.Muted(GraphMail.Is(a) ? "Mailboxes in your organisation you've been given access to (a team inbox, or someone you're a delegate for). They show under this account in the folder list." : "Mailboxes your server shares with you (its \"Other Users\" and \"Shared\" folders). Pick the ones to show under this account.", 12, 12));
                var mine = Of(c.P, a.Id);
                foreach (var b in mine)
                {
                    var bb = b; var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                    var right = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(right, Dock.Right);
                    var send = new ComboBox { Style = Ui.S("Combo"), Width = 150, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Can you send from it? Only pick what you've been given." };
                    foreach (var o in new[] { new[] { "", "Read only" }, new[] { "as", "Send as" }, new[] { "behalf", "Send on behalf" } }) { var it = new ComboBoxItem { Content = o[1], Tag = o[0], Style = Ui.S("ComboItem") }; send.Items.Add(it); if ((bb.Send ?? "") == o[0]) send.SelectedItem = it; }
                    send.IsEnabled = !string.IsNullOrEmpty(bb.Address);
                    send.SelectionChanged += (s, e) => { var t = (string)((ComboBoxItem)send.SelectedItem).Tag; bb.Send = t.Length == 0 ? null : t; c.P.Save(); };
                    right.Children.Add(send);
                    right.Children.Add(Ui.Ghost("Remove", () => { if (!Dialogs.Confirm(win, "Stop showing " + bb.Name + "?", "Its folders leave this PC's list. Nothing changes in the mailbox itself.", "Remove", false)) return; Remove(c, bb); build(); }));
                    row.Children.Add(right);
                    var info = new StackPanel(); info.Children.Add(Ui.T(bb.Name ?? bb.Prefix, 13, true)); var ad = Ui.Muted(bb.Address ?? bb.Prefix, 11.5); ad.TextWrapping = TextWrapping.NoWrap; ad.TextTrimming = TextTrimming.CharacterEllipsis; ad.ToolTip = bb.Address ?? bb.Prefix; info.Children.Add(ad); row.Children.Add(info);
                    sp.Children.Add(Ui.Card(row, 10)); ((Border)sp.Children[sp.Children.Count - 1]).Margin = new Thickness(0, 0, 0, 8);
                }
                if (mine.Count == 0) sp.Children.Add(Ui.Muted("None yet.", 12.5, 8));
                var msg = Ui.Muted("", 12); msg.TextWrapping = TextWrapping.Wrap;
                if (GraphMail.Is(a))
                {
                    var addRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
                    var box = Ui.Field(""); box.ToolTip = "The shared mailbox's address, e.g. support@contoso.com";
                    var add = Ui.Btn("Add", () =>
                    {
                        var addr = box.Text.Trim(); if (!Contacts.Valid(addr)) { msg.Text = "Write the mailbox's address, like support@contoso.com."; return; }
                        if (!Auth.Granted(a) && TokenOverride == null) { FeatureWindow.Make(win, c, a, Spec).ShowDialog(); if (!Auth.Granted(a)) { msg.Text = "Shared mailboxes need the permission first."; return; } }
                        string err; var ok = SharedGraph.Check(a, addr, out err);
                        if (!ok) { msg.Text = err; return; }
                        var e2 = Add(c.P, new SharedBox { Account = a.Id, Kind = "graph", Address = addr.ToLowerInvariant(), Prefix = GraphRoot + addr.ToLowerInvariant(), Name = addr.Split('@')[0] });
                        if (e2 != null) { msg.Text = e2; return; }
                        c.E.SyncNow(); build();
                    }, true);
                    add.Margin = new Thickness(8, 0, 0, 0); DockPanel.SetDock(add, Dock.Right); addRow.Children.Add(add); addRow.Children.Add(box); sp.Children.Add(addRow);
                    sp.Children.Add(Ui.Muted("The first one asks Microsoft for Mail.ReadWrite.Shared and Mail.Send.Shared.", 11.5, 4));
                }
                else
                {
                    var look = Ui.Btn("Look for shared mailboxes", () =>
                    {
                        msg.Text = "Asking the server...";
                        var w = c.E.W(a.Id); if (w == null) { msg.Text = "The account isn't connected."; return; }
                        string err; var found = w.Run(cl => (object)Discover(cl, a), 30000, out err) as List<SharedBox>;
                        if (err != null) { msg.Text = err; return; }
                        var fresh = (found ?? new List<SharedBox>()).Where(f => !mine.Any(m => m.Prefix == f.Prefix)).ToList();
                        if (fresh.Count == 0) { msg.Text = "The server doesn't share any other mailboxes with this account."; return; }
                        PickWindow(win, c, fresh, build);
                    });
                    look.HorizontalAlignment = HorizontalAlignment.Left; look.Margin = new Thickness(0, 8, 0, 0); sp.Children.Add(look);
                }
                sp.Children.Add(msg);
                var done = Ui.Btn("Done", () => win.Close(), true); done.HorizontalAlignment = HorizontalAlignment.Right; done.Margin = new Thickness(0, 14, 0, 0); sp.Children.Add(done);
            };
            build(); return win;
        }
        public static void PickWindow(Window owner, Controller c, List<SharedBox> found, Action changed)
        {
            var win = Dialogs.Make("Hallow Email", 460, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = sp;
            sp.Children.Add(Ui.T("Show which mailboxes?", 15, true, null, 8));
            var boxes = new List<Tuple<CheckBox, SharedBox>>();
            foreach (var f in found) { var cb = new SwitchBox { Content = f.Name + "   (" + f.Prefix + ")", IsChecked = true, Margin = new Thickness(0, 0, 0, 6) }; boxes.Add(Tuple.Create((CheckBox)cb, f)); sp.Children.Add(cb); }
            var row = new WrapPanel { Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            row.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            row.Children.Add(Ui.Btn("Show them", () => { foreach (var t in boxes.Where(x => x.Item1.IsChecked == true)) Add(c.P, t.Item2); c.E.SyncNow(); win.Close(); if (changed != null) changed(); }, true));
            sp.Children.Add(row); win.ShowDialog();
        }
    }

    // ---- Microsoft 365 shared mailboxes over Graph (users/{address}/...)
    public static class SharedGraph
    {
        public static int PerFolder = 100;
        static string E(string s) { return Uri.EscapeDataString(s ?? ""); }
        static string Base(SharedBox b) { return GraphMail.Api + "/users/" + E(b.Address); }
        static GraphResp Call(Account a, string method, string url, byte[] body = null, string type = null) { return GraphMailClient.Raw(method, url, "Bearer " + TokenFor(a), body, type); }
        public static Func<Account, string> TokenFor = a => SharedBoxes.TokenOverride != null ? SharedBoxes.TokenOverride(a) : SharedBoxes.Auth.Token(a);
        public static bool Check(Account a, string address, out string err)
        {
            err = null;
            try
            {
                var r = Call(a, "GET", GraphMail.Api + "/users/" + E(address) + "/mailFolders/inbox?$select=id");
                if (r.Ok) return true;
                err = r.Status == 403 || r.Status == 401 ? "You don't have access to " + address + " - ask its owner or your admin to share it with you." : r.Status == 404 ? "There's no mailbox called " + address + " (or it isn't shared with you)." : r.Error("Microsoft 365");
                return false;
            }
            catch (Exception x) { err = x.Message; return false; }
        }
        // its folders (top level + one level down) into the account's folder list as "Shared/<address>/<name>"
        public static void LoadFolders(GraphWorker w)
        {
            var e = w.Engine; foreach (var b in SharedBoxes.Of(e.P, w.A.Id).Where(x => x.Kind == "graph"))
            {
                var r = Call(w.A, "GET", Base(b) + "/mailFolders?$top=50&$select=id,displayName,childFolderCount,totalItemCount,unreadItemCount");
                if (!r.Ok) { e.Note(w.A.Id + ": shared " + b.Address + ": " + r.Error("Microsoft 365")); continue; }
                var idx = e.Store.Index(w.A.Id); var names = new List<string>();
                lock (e.Store.Lock)
                    foreach (var x in CalHttp.A(r.Json, "value"))
                    {
                        var name = b.Prefix + "/" + (CalHttp.S(x, "displayName") ?? "Folder").Replace("/", "-"); var id = CalHttp.S(x, "id"); names.Add(name);
                        var f = idx.Folders.FirstOrDefault(y => y.Name == name);
                        if (f == null) idx.Folders.Add(new FolderInfo { Name = name, RemoteId = id, UidValidity = 1, UidNext = 1 }); else f.RemoteId = id;
                    }
                lock (e.Store.Lock) { idx.Folders.RemoveAll(f => f.Name.StartsWith(b.Prefix + "/") && !names.Contains(f.Name)); var all = new HashSet<string>(idx.Folders.Select(f => f.Name)); idx.Items.RemoveAll(i => !all.Contains(i.Folder)); }
            }
        }
        public static void SyncFolder(GraphWorker w, FolderInfo info)
        {
            var e = w.Engine; var b = SharedBoxes.BoxOf(e.P, w.A.Id, info.Name); if (b == null || info.RemoteId == null) return;
            var r = Call(w.A, "GET", Base(b) + "/mailFolders/" + E(info.RemoteId) + "/messages?$top=" + PerFolder + "&$orderby=receivedDateTime desc&$select=" + GraphMailClient.Fields);
            if (!r.Ok) throw new InvalidOperationException(r.Error("Microsoft 365"));
            var idx = e.Store.Index(w.A.Id); Dictionary<string, MailItem> have; lock (e.Store.Lock) have = idx.Items.Where(i => i.Folder == info.Name && i.RemoteId != null).GroupBy(i => i.RemoteId).ToDictionary(g => g.Key, g => g.First());
            var seen = new HashSet<string>();
            foreach (var x in CalHttp.A(r.Json, "value").OfType<Dictionary<string, object>>())
            {
                var id = CalHttp.S(x, "id"); if (id == null) continue; seen.Add(id); MailItem cur;
                if (have.TryGetValue(id, out cur)) { cur.Seen = CalHttp.B(x, "isRead"); cur.Flagged = CalHttp.S(CalHttp.O(x, "flag"), "flagStatus") == "flagged"; e.Store.Put(cur); continue; }
                uint uid; lock (e.Store.Lock) { uid = info.UidNext == 0 ? 1 : info.UidNext; info.UidNext = uid + 1; }
                var it = GraphMailClient.Item(w.A.Id, info, x, uid); it.Category = Sorter.Categorize(it, e.P); it.Classified = true; it.Screened = false; e.Store.Put(it);
            }
            var gone = have.Keys.Where(k => !seen.Contains(k)).ToList(); if (gone.Count > 0 && have.Count <= PerFolder) { var g = new HashSet<string>(gone); e.Store.Remove(w.A.Id, i => i.Folder == info.Name && i.RemoteId != null && g.Contains(i.RemoteId)); }
            lock (e.Store.Lock) { var items = idx.Items.Where(i => i.Folder == info.Name).ToList(); info.Count = items.Count; info.Unread = items.Count(i => !i.Seen); }
        }
        public static byte[] Mime(GraphWorker w, MailItem it)
        {
            var b = SharedBoxes.BoxOf(w.Engine.P, w.A.Id, it.Folder); if (b == null) throw new InvalidOperationException("That shared mailbox isn't shown any more.");
            var r = Call(w.A, "GET", Base(b) + "/messages/" + E(it.RemoteId) + "/$value"); if (!r.Ok) throw new InvalidOperationException(r.Error("Microsoft 365")); return r.Bytes;
        }
        public static void Patch(GraphWorker w, MailItem it, Dictionary<string, object> body)
        {
            var b = SharedBoxes.BoxOf(w.Engine.P, w.A.Id, it.Folder); if (b == null) return;
            var r = Call(w.A, "PATCH", Base(b) + "/messages/" + E(it.RemoteId), Encoding.UTF8.GetBytes(CalHttp.Json(body)), "application/json"); if (!r.Ok) throw new InvalidOperationException(r.Error("Microsoft 365"));
        }
    }
}
