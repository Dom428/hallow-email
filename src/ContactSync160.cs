// Hallow Email 1.6 - contacts sync and contact groups.
// Once you turn contacts on for an account (Settings > Accounts > Contacts...), its address book syncs both ways with the contacts
// Hallow Email learned from your mail:
//  - CardDAV (vCard 3 and 4: iCloud, Fastmail, Nextcloud...) with the account's app password
//  - Google People API (its own sign-in: .../auth/contacts)
//  - Microsoft Graph contacts (Contacts.ReadWrite)
// The same person is one card: a server contact joins the learned contact with the same address (never a duplicate). Learned
// contacts stay on this PC; contacts you make by hand go to the address book you pick (Settings > Accounts > Contacts... >
// "New contacts go to"). Edits wait while you're offline and go up on the next sync; a contact you delete goes from the server
// too. Photos only come down with Settings > Contacts > "Show contact photos" on.
// Contact groups ("Family", "Book club") live on this PC: type the group's name in To / Cc / Bcc, it shows as a chip and becomes
// its members' addresses when the mail is sent.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Xml;
using MimeKit;

namespace HallowEmail
{
    [DataContract] public class ContactLink { [DataMember] public string Account, Book, RemoteId, ETag; }
    [DataContract] public class ContactBook { [DataMember] public string Id, Account, Kind, Name, RemoteId, CTag; }
    [DataContract] public class ContactGroup { [DataMember] public string Id, Name; [DataMember] public List<string> Members = new List<string>(); }

    // ---------------- groups: a token in To / Cc / Bcc that becomes the members' addresses when sent
    public static class ContactGroups
    {
        public const string Domain = "group.invalid";   // never leaves this PC: replaced by the members before sending
        public static string Token(ContactGroup g) { return new MailboxAddress(g.Name + " (group)", "g" + g.Id + "@" + Domain).ToString(); }
        public static ContactGroup Find(Profile p, string address)
        {
            var a = (address ?? "").Trim().ToLowerInvariant(); if (!a.EndsWith("@" + Domain) || !a.StartsWith("g")) return null;
            var id = a.Substring(1, a.Length - Domain.Length - 2); lock (p) return p.Groups.FirstOrDefault(g => g.Id.ToLowerInvariant() == id);
        }
        public static ContactGroup Add(Profile p, string name, IEnumerable<string> members)
        {
            var g = new ContactGroup { Id = Guid.NewGuid().ToString("N").Substring(0, 8), Name = name.Trim(), Members = members.Select(m => m.Trim().ToLowerInvariant()).Where(Contacts.Valid).Distinct().ToList() };
            lock (p) p.Groups.Add(g); return g;
        }
        public static List<ContactPick> Suggest(Profile p, string typed)
        {
            var q = (typed ?? "").Trim().ToLowerInvariant(); if (q.Length == 0) return new List<ContactPick>();
            List<ContactGroup> l; lock (p) l = p.Groups.Where(g => (g.Name ?? "").ToLowerInvariant().StartsWith(q) || Regex.Split((g.Name ?? "").ToLowerInvariant(), @"\s+").Any(w => w.StartsWith(q))).ToList();
            return l.Select(g => new ContactPick { Group = g, Email = "g" + g.Id + "@" + Domain, Contact = new Contact { Name = g.Name + " (group, " + g.Members.Count + ")", Emails = new List<string> { g.Members.FirstOrDefault() ?? "" } } }).ToList();
        }
        // a To / Cc / Bcc line with its groups swapped for their members (nobody twice); an unknown group is an error
        public static string Expand(Profile p, string field, out string error)
        {
            error = null; if (string.IsNullOrWhiteSpace(field) || field.IndexOf(Domain, StringComparison.OrdinalIgnoreCase) < 0) return field;
            InternetAddressList l; if (!InternetAddressList.TryParse(field.Replace(';', ','), out l)) return field;
            var outList = new InternetAddressList(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mb in l.Mailboxes)
            {
                if (mb.Address.EndsWith("@" + Domain, StringComparison.OrdinalIgnoreCase))
                {
                    var g = Find(p, mb.Address); if (g == null) { error = "The group \"" + mb.Name + "\" doesn't exist any more."; return field; }
                    foreach (var m in g.Members) { if (!seen.Add(m)) continue; var ct = Contacts.Find(p, m); outList.Add(new MailboxAddress(ct == null ? "" : ct.Name ?? "", m)); }
                }
                else if (seen.Add(mb.Address)) outList.Add(mb);
            }
            return outList.ToString();
        }
        public static List<ContactGroup> In(Profile p, string field)
        {
            var r = new List<ContactGroup>(); InternetAddressList l;
            if (string.IsNullOrWhiteSpace(field) || !InternetAddressList.TryParse(field.Replace(';', ','), out l)) return r;
            foreach (var mb in l.Mailboxes) { var g = Find(p, mb.Address); if (g != null) r.Add(g); }
            return r;
        }
    }

    // ---------------- vCard 3.0 / 4.0 (RFC 2426 / 6350): name, addresses, phone, company, note, photo
    public class RemoteContact
    {
        public string RemoteId, ETag, Uid, Name, Phone, Company, Note, Photo, PhotoUrl, Birthday; public List<string> Emails = new List<string>();   // 1.8: Birthday
    }
    public static class VCard
    {
        static string Esc(string s) { return (s ?? "").Replace("\\", "\\\\").Replace(",", "\\,").Replace(";", "\\;").Replace("\r\n", "\\n").Replace("\n", "\\n"); }
        static string Unesc(string s) { var sb = new StringBuilder(); for (int i = 0; i < s.Length; i++) { if (s[i] == '\\' && i + 1 < s.Length) { var n = s[++i]; sb.Append(n == 'n' || n == 'N' ? '\n' : n); } else sb.Append(s[i]); } return sb.ToString(); }
        public static string Write(RemoteContact c, string version = "3.0")
        {
            var sb = new StringBuilder("BEGIN:VCARD\r\nVERSION:" + version + "\r\nPRODID:-//Hallow//Hallow Email " + Program.Version + "//EN\r\n");
            sb.Append("UID:").Append(c.Uid ?? Guid.NewGuid().ToString()).Append("\r\n");
            var name = string.IsNullOrWhiteSpace(c.Name) ? (c.Emails.FirstOrDefault() ?? "") : c.Name.Trim();
            sb.Append("FN:").Append(Esc(name)).Append("\r\n");
            var parts = name.Split(' '); sb.Append("N:").Append(Esc(parts.Length > 1 ? parts[parts.Length - 1] : "")).Append(";").Append(Esc(parts.Length > 1 ? string.Join(" ", parts.Take(parts.Length - 1)) : name)).Append(";;;\r\n");
            foreach (var e in c.Emails) sb.Append(version == "4.0" ? "EMAIL:" : "EMAIL;TYPE=INTERNET:").Append(e).Append("\r\n");
            if (!string.IsNullOrWhiteSpace(c.Phone)) sb.Append("TEL").Append(version == "4.0" ? ";VALUE=uri:tel:" : ";TYPE=CELL:").Append(c.Phone.Trim()).Append("\r\n");
            if (!string.IsNullOrWhiteSpace(c.Company)) sb.Append("ORG:").Append(Esc(c.Company)).Append("\r\n");
            if (!string.IsNullOrWhiteSpace(c.Birthday)) sb.Append("BDAY:").Append(c.Birthday).Append("\r\n");   // 1.8
            if (!string.IsNullOrWhiteSpace(c.Note)) sb.Append("NOTE:").Append(Esc(c.Note)).Append("\r\n");
            sb.Append("END:VCARD\r\n");
            return sb.ToString();
        }
        public static RemoteContact Parse(string text)
        {
            var lines = new List<string>();
            foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n')) { if ((raw.StartsWith(" ") || raw.StartsWith("\t")) && lines.Count > 0) lines[lines.Count - 1] += raw.Substring(1); else if (raw.Length > 0) lines.Add(raw); }
            RemoteContact c = null; string n = null;
            foreach (var l in lines)
            {
                var ci = l.IndexOf(':'); if (ci < 0) continue; var head = l.Substring(0, ci); var val = l.Substring(ci + 1);
                var name = head.Split(';')[0]; var dot = name.IndexOf('.'); if (dot >= 0) name = name.Substring(dot + 1);   // item1.EMAIL
                name = name.ToUpperInvariant();
                if (name == "BEGIN" && val.Trim().ToUpperInvariant() == "VCARD") { c = new RemoteContact(); continue; }
                if (c == null) continue;
                if (name == "END") break;
                switch (name)
                {
                    case "UID": c.Uid = val.Trim(); break;
                    case "FN": c.Name = Unesc(val).Trim(); break;
                    case "N": n = val; break;
                    case "EMAIL": { var e = val.Trim().ToLowerInvariant(); if (e.StartsWith("mailto:")) e = e.Substring(7); if (Contacts.Valid(e) && !c.Emails.Contains(e)) c.Emails.Add(e); break; }
                    case "TEL": if (c.Phone == null) { var t = val.Trim(); c.Phone = t.StartsWith("tel:") ? t.Substring(4) : t; } break;
                    case "ORG": c.Company = Unesc(val.Split(';')[0]).Trim(); break;
                    case "BDAY": c.Birthday = CalExtras.Birthday(val); break;   // 1.8
                    case "NOTE": c.Note = Unesc(val); break;
                    case "PHOTO":
                        {
                            var v = val.Trim(); var h = head.ToUpperInvariant();
                            if (v.StartsWith("data:")) { var comma = v.IndexOf(','); if (comma > 0 && v.Substring(0, comma).Contains("base64")) c.Photo = v.Substring(comma + 1); }
                            else if (h.Contains("ENCODING=B") || h.Contains("ENCODING=BASE64")) c.Photo = v;
                            else if (v.StartsWith("http")) c.PhotoUrl = v;
                            break;
                        }
                }
            }
            if (c != null && string.IsNullOrWhiteSpace(c.Name) && n != null) { var p = n.Split(';'); c.Name = (Unesc(p.Length > 1 ? p[1] : "") + " " + Unesc(p[0])).Trim(); }
            return c;
        }
    }

    // ---------------- the servers
    public class ContactPull { public List<RemoteContact> Items = new List<RemoteContact>(); public string Tag; public bool Unchanged; }
    public abstract class ContactProvider
    {
        public Account A; public abstract string Kind { get; } public abstract string Who { get; }
        public abstract List<ContactBook> Books();
        public abstract ContactPull Pull(ContactBook b, bool photos);
        public abstract PushResult Put(ContactBook b, RemoteContact c, string remoteId, string etag);
        public abstract PushResult Remove(ContactBook b, string remoteId, string etag);
        protected void Auth(CalResp r) { if (r.Status == 401) throw new CalAuthException(Who + " didn't accept the sign-in. Settings > Accounts > Contacts... to sign in again."); }
        // a photo as base64 (only with Settings > "Show contact photos"); null when it can't be had
        public static string Bytes64(string url, string auth)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url); req.Timeout = CalHttp.TimeoutMs; req.UserAgent = "HallowEmail"; if (auth != null) req.Headers[HttpRequestHeader.Authorization] = auth;
                using (var resp = (HttpWebResponse)req.GetResponse()) using (var s = resp.GetResponseStream()) using (var ms = new MemoryStream())
                { var buf = new byte[8192]; int n; while ((n = s.Read(buf, 0, buf.Length)) > 0) { ms.Write(buf, 0, n); if (ms.Length > 512 * 1024) return null; } return ms.Length == 0 ? null : Convert.ToBase64String(ms.ToArray()); }
            }
            catch { return null; }
        }
    }
    public static class ContactAuth
    {
        public static readonly FeatureAuth Auth = new FeatureAuth("pct", "your contacts", "Settings > Accounts > Contacts...")
        {
            Google = FeatureAuth.G("contacts-google", "https://www.googleapis.com/auth/contacts", "In the Google Cloud console project you made for mail: APIs & Services > Library > People API > Enable. Then OAuth consent screen > Data access (Scopes) > Add \".../auth/contacts\"."),
            Microsoft = FeatureAuth.M("contacts-microsoft", "https://graph.microsoft.com/Contacts.ReadWrite", "In the Microsoft Entra app registration you made for mail: API permissions > Add a permission > Microsoft Graph > Delegated > Contacts.ReadWrite.")
        };
        public static string Kind(Account a) { return a.Auth == OAuth.Google.Id ? "google" : a.Auth == OAuth.Microsoft.Id ? "graph" : "carddav"; }
        public static string UrlFor(Account a)
        {
            if (!string.IsNullOrWhiteSpace(a.CardDavUrl)) return a.CardDavUrl.Trim();
            var dom = (a.Email ?? "").Split('@').Last().ToLowerInvariant();
            if (a.Preset == "icloud" || dom == "icloud.com" || dom == "me.com" || dom == "mac.com") return "https://contacts.icloud.com/";
            if (a.Preset == "fastmail" || dom == "fastmail.com" || dom == "fastmail.fm") return "https://carddav.fastmail.com/";
            return "https://" + dom + "/.well-known/carddav";
        }
    }

    public class CardDavProvider : ContactProvider
    {
        public override string Kind { get { return "carddav"; } }
        public override string Who { get { return "The contacts server"; } }
        readonly string auth, start;
        public CardDavProvider(Account a, string url = null, string user = null, string password = null)
        {
            A = a; start = url ?? ContactAuth.UrlFor(a);
            auth = CalHttp.Basic(user ?? (string.IsNullOrWhiteSpace(a.CalUser) ? (a.UserName ?? a.Email) : a.CalUser), password ?? Secrets.Get("pw:" + a.Id));
        }
        const string Ns = "xmlns:d=\"DAV:\" xmlns:card=\"urn:ietf:params:xml:ns:carddav\" xmlns:cs=\"http://calendarserver.org/ns/\"";
        CalResp Dav(string method, string url, string body, string depth) { var r = CalHttp.Send(method, url, auth, body, "application/xml; charset=utf-8", "Depth", depth); Auth(r); return r; }
        static string Prop(string inner) { return "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind " + Ns + "><d:prop>" + inner + "</d:prop></d:propfind>"; }
        static string Text(CalDavProvider.DavResp d, string k) { XmlElement e; return d.Props.TryGetValue(k, out e) ? e.InnerText.Trim() : null; }
        static string Href(XmlElement e) { var h = e == null ? null : e.GetElementsByTagName("href", "DAV:").OfType<XmlElement>().FirstOrDefault(); return h == null ? null : h.InnerText.Trim(); }
        public override List<ContactBook> Books()
        {
            var r = Dav("PROPFIND", start, Prop("<d:current-user-principal/>"), "0");
            if (r.Status == 404 && start.EndsWith("/.well-known/carddav")) throw new Exception("No CardDAV server found at " + start + " - set the contacts address in Settings > Accounts > Contacts...");
            if (r.Status != 207) throw new Exception(CalHttp.Err(r, Who));
            var me = CalDavProvider.Multi(r.Body, start).FirstOrDefault(); var principal = start; XmlElement x;
            if (me != null && me.Props.TryGetValue("current-user-principal", out x) && Href(x) != null) principal = CalDavProvider.Abs(start, Href(x));
            var r2 = Dav("PROPFIND", principal, Prop("<card:addressbook-home-set/>"), "0"); var home = principal;
            var hs = CalDavProvider.Multi(r2.Body, principal).FirstOrDefault(); if (hs != null && hs.Props.TryGetValue("addressbook-home-set", out x) && Href(x) != null) home = CalDavProvider.Abs(principal, Href(x));
            var r3 = Dav("PROPFIND", home, Prop("<d:resourcetype/><d:displayname/><cs:getctag/>"), "1");
            if (r3.Status != 207) throw new Exception(CalHttp.Err(r3, Who));
            var l = new List<ContactBook>();
            foreach (var d in CalDavProvider.Multi(r3.Body, home))
            {
                XmlElement rt; if (!d.Props.TryGetValue("resourcetype", out rt) || !rt.ChildNodes.OfType<XmlElement>().Any(e => e.LocalName == "addressbook")) continue;
                l.Add(new ContactBook { Kind = Kind, RemoteId = d.Href, Name = Text(d, "displayname") ?? "Contacts" });
            }
            return l;
        }
        public override ContactPull Pull(ContactBook b, bool photos)
        {
            var r0 = Dav("PROPFIND", b.RemoteId, Prop("<cs:getctag/>"), "0");
            var me = CalDavProvider.Multi(r0.Body, b.RemoteId).FirstOrDefault(); var ctag = me == null ? null : Text(me, "getctag");
            if (ctag != null && ctag == b.CTag) return new ContactPull { Unchanged = true };
            var r = Dav("PROPFIND", b.RemoteId, Prop("<d:getetag/><d:resourcetype/>"), "1"); if (r.Status != 207) throw new Exception(CalHttp.Err(r, Who));
            var hrefs = CalDavProvider.Multi(r.Body, b.RemoteId).Where(d => d.Href.TrimEnd('/') != b.RemoteId.TrimEnd('/')).Select(d => d.Href).ToList();
            var res = new ContactPull { Tag = ctag };
            if (hrefs.Count == 0) return res;
            var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?><card:addressbook-multiget " + Ns + "><d:prop><d:getetag/><card:address-data/></d:prop>");
            foreach (var h in hrefs) sb.Append("<d:href>").Append(SecurityElement.Escape(new Uri(h).AbsolutePath)).Append("</d:href>");
            sb.Append("</card:addressbook-multiget>");
            var m = Dav("REPORT", b.RemoteId, sb.ToString(), "1"); if (m.Status != 207) throw new Exception(CalHttp.Err(m, Who));
            foreach (var d in CalDavProvider.Multi(m.Body, b.RemoteId))
            {
                var c = VCard.Parse(Text(d, "address-data")); if (c == null) continue;
                c.RemoteId = d.Href; c.ETag = Text(d, "getetag"); if (!photos) { c.Photo = null; } else if (c.Photo == null && c.PhotoUrl != null) c.Photo = Bytes64(c.PhotoUrl, null);
                res.Items.Add(c);
            }
            return res;
        }
        public override PushResult Put(ContactBook b, RemoteContact c, string remoteId, string etag)
        {
            if (c.Uid == null) c.Uid = Guid.NewGuid().ToString();
            var url = remoteId ?? b.RemoteId.TrimEnd('/') + "/" + Regex.Replace(c.Uid, @"[^A-Za-z0-9_.-]", "_") + ".vcf";
            var r = CalHttp.Send("PUT", url, auth, VCard.Write(c), "text/vcard; charset=utf-8", remoteId != null && etag != null ? "If-Match" : "If-None-Match", remoteId != null && etag != null ? etag : "*"); Auth(r);
            if (r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok) return new PushResult { Error = CalHttp.Err(r, Who) };
            return new PushResult { RemoteId = url, ETag = r.ETag };
        }
        public override PushResult Remove(ContactBook b, string remoteId, string etag)
        {
            var r = CalHttp.Send("DELETE", remoteId, auth, null, null, "If-Match", etag); Auth(r);
            if (r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok && r.Status != 404 && r.Status != 410) return new PushResult { Error = CalHttp.Err(r, Who) };
            return new PushResult();
        }
    }

    public class GooglePeopleProvider : ContactProvider
    {
        public static string ApiOverride;
        static string Api { get { return (ApiOverride ?? "https://people.googleapis.com/v1").TrimEnd('/'); } }
        public override string Kind { get { return "google"; } }
        public override string Who { get { return "Google Contacts"; } }
        readonly Func<string> token;
        public GooglePeopleProvider(Account a, Func<string> token = null) { A = a; this.token = token ?? (() => ContactAuth.Auth.Token(a)); }
        CalResp G(string method, string path, object body) { var r = CalHttp.Send(method, Api + path, "Bearer " + token(), body == null ? null : CalHttp.Json(body), "application/json", "Accept", "application/json"); Auth(r); return r; }
        const string Fields = "names,emailAddresses,phoneNumbers,organizations,biographies,photos,birthdays,metadata";   // 1.8: birthdays (read only)
        public override List<ContactBook> Books() { return new List<ContactBook> { new ContactBook { Kind = Kind, RemoteId = "people/me", Name = "Google Contacts" } }; }
        public override ContactPull Pull(ContactBook b, bool photos)
        {
            var res = new ContactPull(); string page = null;
            do
            {
                var r = G("GET", "/people/me/connections?personFields=" + Fields + "&pageSize=200" + (page != null ? "&pageToken=" + Uri.EscapeDataString(page) : ""), null);
                if (!r.Ok) throw new Exception(CalHttp.Err(r, Who));
                foreach (var x in CalHttp.A(r.Json, "connections")) { var c = From(x); if (photos && c.PhotoUrl != null) c.Photo = Bytes64(c.PhotoUrl, null); res.Items.Add(c); }
                page = CalHttp.S(r.Json, "nextPageToken");
            } while (page != null);
            return res;
        }
        public static RemoteContact From(object x)
        {
            var c = new RemoteContact { RemoteId = CalHttp.S(x, "resourceName"), ETag = CalHttp.S(x, "etag") };
            var n = CalHttp.A(x, "names").FirstOrDefault(); if (n != null) c.Name = CalHttp.S(n, "displayName");
            foreach (var e in CalHttp.A(x, "emailAddresses")) { var v = (CalHttp.S(e, "value") ?? "").Trim().ToLowerInvariant(); if (Contacts.Valid(v) && !c.Emails.Contains(v)) c.Emails.Add(v); }
            var ph = CalHttp.A(x, "phoneNumbers").FirstOrDefault(); if (ph != null) c.Phone = CalHttp.S(ph, "value");
            var org = CalHttp.A(x, "organizations").FirstOrDefault(); if (org != null) c.Company = CalHttp.S(org, "name");
            var bio = CalHttp.A(x, "biographies").FirstOrDefault(); if (bio != null) c.Note = CalHttp.S(bio, "value");
            var bd = CalHttp.A(x, "birthdays").Select(o => CalHttp.O(o, "date")).FirstOrDefault(o => o != null);
            if (bd != null) { int by = Convert.ToInt32(CalExtras.N(bd, "year")), bm = Convert.ToInt32(CalExtras.N(bd, "month")), bdd = Convert.ToInt32(CalExtras.N(bd, "day")); if (bm >= 1 && bm <= 12 && bdd >= 1 && bdd <= 31) c.Birthday = (by > 0 ? by.ToString("0000") : "-") + "-" + bm.ToString("00") + "-" + bdd.ToString("00"); }   // 1.8
            var photo = CalHttp.A(x, "photos").FirstOrDefault(o => !CalHttp.B(o, "default")); if (photo != null) c.PhotoUrl = CalHttp.S(photo, "url");
            return c;
        }
        static Dictionary<string, object> To(RemoteContact c, string etag)
        {
            var d = new Dictionary<string, object> {
                { "names", new[] { new Dictionary<string, object> { { "unstructuredName", c.Name ?? "" } } } },
                { "emailAddresses", c.Emails.Select(e => new Dictionary<string, object> { { "value", e } }).ToArray() },
                { "phoneNumbers", string.IsNullOrWhiteSpace(c.Phone) ? new object[0] : new object[] { new Dictionary<string, object> { { "value", c.Phone } } } },
                { "organizations", string.IsNullOrWhiteSpace(c.Company) ? new object[0] : new object[] { new Dictionary<string, object> { { "name", c.Company } } } },
                { "biographies", string.IsNullOrWhiteSpace(c.Note) ? new object[0] : new object[] { new Dictionary<string, object> { { "value", c.Note }, { "contentType", "TEXT_PLAIN" } } } } };
            if (etag != null) d["etag"] = etag;
            return d;
        }
        public override PushResult Put(ContactBook b, RemoteContact c, string remoteId, string etag)
        {
            var r = remoteId == null ? G("POST", "/people:createContact?personFields=" + Fields, To(c, null))
                                     : G("PATCH", "/" + remoteId + ":updateContact?updatePersonFields=names,emailAddresses,phoneNumbers,organizations,biographies&personFields=" + Fields, To(c, etag));
            if (r.Status == 400 && (r.Body ?? "").Contains("FAILED_PRECONDITION") || r.Status == 409 || r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok) return new PushResult { Error = CalHttp.Err(r, Who) };
            return new PushResult { RemoteId = CalHttp.S(r.Json, "resourceName") ?? remoteId, ETag = CalHttp.S(r.Json, "etag") };
        }
        public override PushResult Remove(ContactBook b, string remoteId, string etag)
        {
            var r = G("DELETE", "/" + remoteId + ":deleteContact", null);
            if (!r.Ok && r.Status != 404) return new PushResult { Error = CalHttp.Err(r, Who) };
            return new PushResult();
        }
    }

    public class GraphContactsProvider : ContactProvider
    {
        public static string ApiOverride;
        static string Api { get { return (ApiOverride ?? "https://graph.microsoft.com/v1.0").TrimEnd('/'); } }
        public override string Kind { get { return "graph"; } }
        public override string Who { get { return "Outlook contacts"; } }
        readonly Func<string> token;
        public GraphContactsProvider(Account a, Func<string> token = null) { A = a; this.token = token ?? (() => ContactAuth.Auth.Token(a)); }
        CalResp G(string method, string path, object body, string ifMatch = null) { var r = CalHttp.Send(method, path.StartsWith("http") ? path : Api + path, "Bearer " + token(), body == null ? null : CalHttp.Json(body), "application/json", "If-Match", ifMatch, "Accept", "application/json"); Auth(r); return r; }
        public override List<ContactBook> Books() { return new List<ContactBook> { new ContactBook { Kind = Kind, RemoteId = "contacts", Name = "Outlook contacts" } }; }
        public override ContactPull Pull(ContactBook b, bool photos)
        {
            var res = new ContactPull(); string next = "/me/contacts?$top=100&$select=id,displayName,emailAddresses,mobilePhone,businessPhones,homePhones,companyName,personalNotes,birthday";
            while (next != null)
            {
                var r = G("GET", next, null); if (!r.Ok) throw new Exception(CalHttp.Err(r, Who));
                foreach (var x in CalHttp.A(r.Json, "value")) { var c = From(x); if (photos) c.Photo = Bytes64(Api + "/me/contacts/" + Uri.EscapeDataString(c.RemoteId) + "/photo/$value", "Bearer " + token()); res.Items.Add(c); }
                next = CalHttp.S(r.Json, "@odata.nextLink");
            }
            return res;
        }
        public static RemoteContact From(object x)
        {
            var c = new RemoteContact { RemoteId = CalHttp.S(x, "id"), ETag = CalHttp.S(x, "@odata.etag"), Name = CalHttp.S(x, "displayName"), Company = CalHttp.S(x, "companyName"), Note = CalHttp.S(x, "personalNotes") };
            foreach (var e in CalHttp.A(x, "emailAddresses")) { var v = (CalHttp.S(e, "address") ?? "").Trim().ToLowerInvariant(); if (Contacts.Valid(v) && !c.Emails.Contains(v)) c.Emails.Add(v); }
            c.Phone = CalHttp.S(x, "mobilePhone") ?? CalHttp.A(x, "businessPhones").Select(o => Convert.ToString(o)).FirstOrDefault() ?? CalHttp.A(x, "homePhones").Select(o => Convert.ToString(o)).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(c.Note)) c.Note = null;
            c.Birthday = CalExtras.Birthday(CalHttp.S(x, "birthday"));   // 1.8
            return c;
        }
        static Dictionary<string, object> To(RemoteContact c)
        {
            return new Dictionary<string, object> { { "displayName", c.Name ?? "" }, { "emailAddresses", c.Emails.Select(e => new Dictionary<string, object> { { "address", e }, { "name", c.Name ?? e } }).ToArray() },
                { "mobilePhone", c.Phone }, { "companyName", c.Company }, { "personalNotes", c.Note ?? "" } };
        }
        public override PushResult Put(ContactBook b, RemoteContact c, string remoteId, string etag)
        {
            var r = remoteId == null ? G("POST", "/me/contacts", To(c)) : G("PATCH", "/me/contacts/" + Uri.EscapeDataString(remoteId), To(c), etag);
            if (r.Status == 412) return new PushResult { Conflict = true };
            if (!r.Ok) return new PushResult { Error = CalHttp.Err(r, Who) };
            return new PushResult { RemoteId = CalHttp.S(r.Json, "id") ?? remoteId, ETag = CalHttp.S(r.Json, "@odata.etag") };
        }
        public override PushResult Remove(ContactBook b, string remoteId, string etag)
        {
            var r = G("DELETE", "/me/contacts/" + Uri.EscapeDataString(remoteId), null);
            if (!r.Ok && r.Status != 404) return new PushResult { Error = CalHttp.Err(r, Who) };
            return new PushResult();
        }
    }

    // ---------------- the sync: server contacts join learned ones by address; edits and deletes go up; your edit wins a clash
    public class ContactSync
    {
        public static ContactSync Current;
        readonly Profile p; readonly MailSettings s; readonly Action<string> log;
        public Func<Account, ContactProvider> Factory = ProviderFor;
        public TimeSpan Every = TimeSpan.FromMinutes(10);
        readonly AutoResetEvent wake = new AutoResetEvent(false); volatile bool stop; DateTime next = DateTime.MinValue;
        public event Action Changed;
        public ContactSync(Profile p, MailSettings s, Action<string> log) { this.p = p; this.s = s; this.log = log ?? (x => { }); }
        public static ContactProvider ProviderFor(Account a) { var k = ContactAuth.Kind(a); return k == "google" ? (ContactProvider)new GooglePeopleProvider(a) : k == "graph" ? (ContactProvider)new GraphContactsProvider(a) : new CardDavProvider(a); }
        public void Start()
        {
            new Thread(() =>
            {
                while (!stop)
                {
                    if (DateTime.UtcNow < next) { wake.WaitOne(TimeSpan.FromSeconds(30)); continue; }
                    next = DateTime.UtcNow + Every;
                    try { RunOnce(); } catch (Exception e) { log("contact sync: " + e.GetType().Name); }
                }
            }) { IsBackground = true, Name = "contact sync" }.Start();
        }
        public void Stop() { stop = true; wake.Set(); }
        public void SyncNow() { next = DateTime.MinValue; wake.Set(); }
        public void RunOnce()
        {
            List<Account> list; lock (p) list = p.Accounts.ToList();
            var on = new HashSet<string>(list.Where(a => a.ContactsOn && !a.Off).Select(a => a.Id));
            lock (p) foreach (var b in p.Books.Where(b => !on.Contains(b.Account)).ToList()) Drop(p, b);
            foreach (var a in list.Where(a => a.ContactsOn && !a.Off))
            {
                string state;
                try { SyncAccount(p, a, Factory(a), s != null && s.ContactPhotos); state = "ok|" + Cal.Wall(DateTime.Now); }
                catch (CalAuthException e) { state = "signin|" + e.Message; }
                catch (WebException) { state = "offline|Couldn't reach the contacts server - changes wait and go when it's back."; }
                catch (Exception e) { state = "error|" + e.Message; }
                lock (p) p.ContactSyncState[a.Id] = state; log("contact sync " + state.Split('|')[0]);
            }
            p.Save(); var c = Changed; if (c != null) c();
        }
        // the account turned contacts off (or went): its links go, the cards stay as learned contacts
        public static void Drop(Profile p, ContactBook b)
        {
            lock (p)
            {
                foreach (var c in p.Contacts) c.Links.RemoveAll(l => l.Account == b.Account && l.Book == b.Id);
                p.ContactDeletes.RemoveAll(l => l.Account == b.Account && l.Book == b.Id); p.Books.Remove(b);
            }
        }
        static RemoteContact ToRemote(Contact c) { return new RemoteContact { Name = c.Name, Emails = c.Emails.ToList(), Phone = c.Phone, Company = c.Company, Note = c.Note, Uid = c.Id, Birthday = c.Birthday }; }
        public static void SyncAccount(Profile p, Account a, ContactProvider pr, bool photos)
        {
            var remote = pr.Books(); List<ContactBook> mine;
            lock (p)
            {
                foreach (var r in remote) { var b = p.Books.FirstOrDefault(x => x.Account == a.Id && x.RemoteId == r.RemoteId); if (b == null) { r.Id = Guid.NewGuid().ToString("N").Substring(0, 8); r.Account = a.Id; p.Books.Add(r); } else b.Name = r.Name; }
                if (remote.Count > 0) foreach (var b in p.Books.Where(x => x.Account == a.Id && !remote.Any(r => r.RemoteId == x.RemoteId)).ToList()) Drop(p, b);
                mine = p.Books.Where(x => x.Account == a.Id).ToList();
            }
            foreach (var b in mine)
            {
                // deletes first
                List<ContactLink> dels; lock (p) dels = p.ContactDeletes.Where(l => l.Account == a.Id && l.Book == b.Id).ToList();
                foreach (var l in dels) { var r = pr.Remove(b, l.RemoteId, l.ETag); if (r.Error != null) throw new Exception(r.Error); lock (p) p.ContactDeletes.Remove(l); b.CTag = null; }
                Pull(p, pr, b, photos);
                Push(p, a, pr, b);
            }
        }
        public static void Pull(Profile p, ContactProvider pr, ContactBook b, bool photos)
        {
            var res = pr.Pull(b, photos); if (res.Unchanged) return;
            lock (p)
            {
                var seen = new HashSet<string>();
                foreach (var rc in res.Items)
                {
                    seen.Add(rc.RemoteId);
                    var c = p.Contacts.FirstOrDefault(x => x.Links.Any(l => l.Account == b.Account && l.Book == b.Id && l.RemoteId == rc.RemoteId));
                    if (c == null && rc.Emails.Count > 0) c = p.Contacts.FirstOrDefault(x => rc.Emails.Any(x.Has));   // the same person, learned from mail
                    if (c == null && rc.Emails.Count == 0) continue;   // a phone-only card: nothing to mail
                    if (c == null) { c = new Contact { Id = Guid.NewGuid().ToString("N").Substring(0, 10), Added = DateTime.Now.ToString("s"), Emails = new List<string>(), Links = new List<ContactLink>() }; p.Contacts.Add(c); }
                    if (c.Links == null) c.Links = new List<ContactLink>();
                    var link = c.Links.FirstOrDefault(l => l.Account == b.Account && l.Book == b.Id);
                    if (link == null) { link = new ContactLink { Account = b.Account, Book = b.Id, RemoteId = rc.RemoteId }; c.Links.Add(link); }
                    bool changed = link.ETag != rc.ETag || link.RemoteId != rc.RemoteId; link.RemoteId = rc.RemoteId; link.ETag = rc.ETag;
                    foreach (var e in rc.Emails) { p.ContactsHidden.Remove(e); if (!c.Has(e)) c.Emails.Add(e); }
                    if (c.Dirty && !changed) continue;   // our edit waits to go up
                    if (!string.IsNullOrWhiteSpace(rc.Name)) c.Name = rc.Name.Trim();
                    c.Phone = rc.Phone; c.Company = rc.Company; if (rc.Birthday != null) c.Birthday = rc.Birthday; if (rc.Note != null) c.Note = rc.Note; if (photos) c.Photo = rc.Photo ?? c.Photo; else c.Photo = null;
                    c.Edited = true; if (changed && c.Dirty) c.Dirty = false;   // changed there too: theirs is the newer card
                }
                // gone from the server: the link goes; a card that only lived there goes too
                foreach (var c in p.Contacts.Where(x => x.Links.Any(l => l.Account == b.Account && l.Book == b.Id && !seen.Contains(l.RemoteId))).ToList())
                {
                    c.Links.RemoveAll(l => l.Account == b.Account && l.Book == b.Id && !seen.Contains(l.RemoteId));
                    if (c.Links.Count == 0 && c.Sent == 0 && c.Received == 0 && !c.Dirty) p.Contacts.Remove(c);
                }
                if (res.Tag != null) b.CTag = res.Tag;
            }
        }
        public static void Push(Profile p, Account a, ContactProvider pr, ContactBook b)
        {
            List<Contact> todo;
            lock (p)
            {
                var target = p.NewContactsAccount == a.Id ? (p.Books.FirstOrDefault(x => x.Account == a.Id && x.RemoteId == a.AddressBook) ?? p.Books.FirstOrDefault(x => x.Account == a.Id)) : null;
                todo = p.Contacts.Where(c => c.Dirty && (c.Links.Any(l => l.Account == a.Id && l.Book == b.Id) || (target == b && c.Links.Count == 0 && c.Sent == 0 && c.Received == 0))).ToList();
            }
            foreach (var c in todo)
            {
                RemoteContact rc; ContactLink link; string stamp; lock (p) { rc = ToRemote(c); link = c.Links.FirstOrDefault(l => l.Account == a.Id && l.Book == b.Id); stamp = c.Updated; }
                var r = pr.Put(b, rc, link == null ? null : link.RemoteId, link == null ? null : link.ETag);
                if (r.Conflict) { lock (p) { if (link != null) link.ETag = null; } b.CTag = null; continue; }   // theirs comes down next time
                if (r.Error != null) throw new Exception(r.Error);
                lock (p)
                {
                    if (link == null) { link = new ContactLink { Account = a.Id, Book = b.Id }; c.Links.Add(link); }
                    link.RemoteId = r.RemoteId; link.ETag = r.ETag; if (c.Updated == stamp) c.Dirty = false;
                }
                b.CTag = null;
            }
        }
        public static string State(Profile p, string accountId, out string kind)
        {
            string v; lock (p) p.ContactSyncState.TryGetValue(accountId, out v); kind = null; if (v == null) return null;
            var i = v.IndexOf('|'); kind = i < 0 ? v : v.Substring(0, i); var text = i < 0 ? "" : v.Substring(i + 1);
            if (kind == "ok") { var w = Cal.ParseWall(text); return "Synced " + (w.Date == DateTime.Now.Date ? w.ToString("HH:mm") : w.ToString("d MMM HH:mm")); }
            return text;
        }
        public static FeatureSpec Spec(Controller c)
        {
            return new FeatureSpec
            {
                Name = "Contacts", Button = "Contacts...", Thing = "your contacts", Auth = ContactAuth.Auth,
                GooglePerm = "See, edit, download and permanently delete your contacts", MicrosoftPerm = "Read and write your contacts (Contacts.ReadWrite)",
                PasswordText = "This account uses an app password, so its address book comes over CardDAV (iCloud, Fastmail and most mail hosts have it). Hallow Email uses the same app password you saved for mail.",
                DavLabel = "Contacts (CardDAV) address",
                IsOn = a => a.ContactsOn, SetOn = (a, on) => a.ContactsOn = on,
                DavUrl = a => ContactAuth.UrlFor(a), DavUser = a => string.IsNullOrWhiteSpace(a.CalUser) ? (a.UserName ?? a.Email) : a.CalUser,
                SetDav = (a, u, n) => { a.CardDavUrl = u == ContactAuth.UrlFor(new Account { Email = a.Email, Preset = a.Preset }) ? null : u; },
                Test = (a, u, n) => { var b = new CardDavProvider(a, u, n).Books(); return b.Count == 0 ? "The server answered, but has no address books for this user." : null; },
                State = a => { string k; return State(c.P, a.Id, out k); },
                SyncNow = () => { if (Current != null) Current.SyncNow(); },
                TurnOff = (cc, a) => { a.ContactsOn = false; if (cc.P.NewContactsAccount == a.Id) cc.P.NewContactsAccount = null; ContactAuth.Auth.Forget(a); List<ContactBook> l; lock (cc.P) l = cc.P.Books.Where(b => b.Account == a.Id).ToList(); foreach (var b in l) Drop(cc.P, b); cc.P.Save(); cc.Log("contacts turned off"); },
                Extra = (sp, cc, a) =>
                {
                    List<ContactBook> books; lock (cc.P) books = cc.P.Books.Where(b => b.Account == a.Id).ToList();
                    var sw = Ui.Switch("New contacts I make go to this account's address book", cc.P.NewContactsAccount == a.Id, on => { cc.P.NewContactsAccount = on ? a.Id : (cc.P.NewContactsAccount == a.Id ? null : cc.P.NewContactsAccount); cc.P.Save(); });
                    sw.Margin = new Thickness(0, 4, 0, 4); sp.Children.Add(sw);
                    if (books.Count > 1)
                    {
                        var box = new ComboBox { Style = Ui.S("Combo"), Margin = new Thickness(0, 4, 0, 6) };
                        foreach (var b in books) { var it = new ComboBoxItem { Content = "Address book: " + b.Name, Tag = b.RemoteId, Style = Ui.S("ComboItem") }; box.Items.Add(it); if (b.RemoteId == a.AddressBook) box.SelectedItem = it; }
                        if (box.SelectedItem == null) box.SelectedIndex = 0;
                        box.SelectionChanged += (o, e) => { a.AddressBook = (string)((ComboBoxItem)box.SelectedItem).Tag; cc.P.Save(); };
                        sp.Children.Add(box);
                    }
                    sp.Children.Add(Ui.Muted("Contacts learned from your mail stay on this PC.", 11.5, 4));
                }
            };
        }
    }

    // ---------------- the Contacts page's groups, and the photo on a card
    public static class ContactGroupsUi
    {
        public static void Manage(MainWindow w) { var win = ManageWindow(w.c, w); win.ShowDialog(); }
        public static Window ManageWindow(Controller c, Window owner)
        {
            var win = Dialogs.Make("Hallow Email", 520, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; win.Content = sp;
            sp.Children.Add(Ui.T("Contact groups", 16, true, null, 4));
            sp.Children.Add(Ui.Muted("Type a group's name in To, Cc or Bcc to write to everyone in it. Groups are kept on this PC.", 12, 10));
            var list = new StackPanel(); sp.Children.Add(new ScrollViewer { Content = list, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Action fill = null;
            fill = () =>
            {
                list.Children.Clear(); List<ContactGroup> gs; lock (c.P) gs = c.P.Groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                if (gs.Count == 0) list.Children.Add(Ui.Muted("No groups yet.", 12.5, 6));
                foreach (var g in gs)
                {
                    var gg = g; var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                    var b = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top }; DockPanel.SetDock(b, Dock.Right);
                    b.Children.Add(Ui.Ghost("Edit", () => { if (Edit(c, gg, win)) fill(); }));
                    b.Children.Add(Ui.Danger("Remove", () => { if (!Dialogs.Confirm(win, "Remove the group \"" + gg.Name + "\"?", "The people in it stay in your contacts.", "Remove", true)) return; lock (c.P) c.P.Groups.Remove(gg); c.P.Save(); fill(); }));
                    row.Children.Add(b);
                    var info = new StackPanel(); info.Children.Add(Ui.T(g.Name, 12.5, true));
                    var m = Ui.Muted(g.Members.Count + (g.Members.Count == 1 ? " person: " : " people: ") + string.Join(", ", g.Members.Take(4)) + (g.Members.Count > 4 ? "..." : ""), 11.5); m.TextTrimming = TextTrimming.CharacterEllipsis; info.Children.Add(m);
                    row.Children.Add(info); list.Children.Add(row);
                }
            };
            fill();
            var row2 = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            row2.Children.Add(Ui.Btn("New group", () => { var g = new ContactGroup { Name = "" }; if (Edit(c, g, win, true)) fill(); }));
            row2.Children.Add(Ui.Btn("Close", () => win.Close(), true));
            sp.Children.Add(row2);
            return win;
        }
        public static bool Edit(Controller c, ContactGroup g, Window owner, bool isNew = false) { bool ok = false; var w = EditWindow(c, g, isNew, r => ok = r, owner); w.ShowDialog(); return ok; }
        public static Window EditWindow(Controller c, ContactGroup g, bool isNew, Action<bool> done, Window owner)
        {
            var w = Dialogs.Make("Hallow Email", 480, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(Ui.T(isNew ? "New group" : "Edit " + g.Name, 16, true, null, 10));
            sp.Children.Add(Ui.Muted("Name", 11.5, 4)); var name = Ui.Field(g.Name ?? ""); sp.Children.Add(name);
            var ml = Ui.Muted("Members (addresses or contact names, separated with commas)", 11.5, 4); ml.Margin = new Thickness(0, 10, 0, 4); sp.Children.Add(ml);
            var members = Ui.Field(string.Join(", ", g.Members)); members.AcceptsReturn = true; members.TextWrapping = TextWrapping.Wrap; members.MinHeight = 60; TemplatesPage.Multi(members); sp.Children.Add(members);
            var layer = new Canvas(); var ac = new AutoComplete(members, layer, (typed, skip) => Contacts.Suggest(c.P, typed, 6, skip));
            var msg = Ui.Muted("", 12); msg.Foreground = Ui.R("Red"); msg.Margin = new Thickness(0, 6, 0, 0); sp.Children.Add(msg);
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right }; bool ok = false;
            row.Children.Add(Ui.Btn("Cancel", () => w.Close()));
            row.Children.Add(Ui.Btn("Save group", () =>
            {
                var n = name.Text.Trim(); if (n.Length == 0) { msg.Text = "Give the group a name."; return; }
                var addrs = new List<string>(); InternetAddressList l;
                foreach (var part in members.Text.Split(',', ';', '\n').Select(x => x.Trim()).Where(x => x.Length > 0))
                {
                    if (InternetAddressList.TryParse(part, out l) && l.Mailboxes.Any()) { foreach (var mb in l.Mailboxes) addrs.Add(mb.Address.ToLowerInvariant()); continue; }
                    var ct = Contacts.Suggest(c.P, part, 1).FirstOrDefault(); if (ct == null) { msg.Text = "\"" + part + "\" isn't an address or a contact."; return; }
                    addrs.Add(ct.Email);
                }
                if (addrs.Count == 0) { msg.Text = "Add at least one person."; return; }
                lock (c.P) { if (c.P.Groups.Any(x => x != g && string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase))) { msg.Text = "There's already a group called " + n + "."; return; } g.Name = n; g.Members = addrs.Distinct().ToList(); if (g.Id == null) g.Id = Guid.NewGuid().ToString("N").Substring(0, 8); if (!c.P.Groups.Contains(g)) c.P.Groups.Add(g); }
                c.P.Save(); ok = true; w.Close();
            }, true));
            sp.Children.Add(row);
            w.Content = new Grid { Children = { sp, layer } };
            w.Closed += (s, e) => { if (done != null) done(ok); };
            return w;
        }
        // the contact card's extra lines (phone, company, where it syncs) and its photo
        public static void CardExtras(StackPanel sp, Controller c, Contact x)
        {
            var bits = new List<string>(); if (!string.IsNullOrWhiteSpace(x.Phone)) bits.Add(x.Phone); if (!string.IsNullOrWhiteSpace(x.Company)) bits.Add(x.Company);
            List<string> books; lock (c.P) books = (x.Links ?? new List<ContactLink>()).Select(l => { var a = c.P.Find(l.Account); var b = c.P.Books.FirstOrDefault(y => y.Id == l.Book); return (b == null ? "Address book" : b.Name) + (a == null ? "" : " (" + a.Display + ")"); }).Distinct().ToList();
            if (books.Count > 0) bits.Add("Synced with " + string.Join(", ", books)); else if (x.Sent + x.Received > 0) bits.Add("Learned from your mail - on this PC only");
            if (bits.Count == 0) return;
            var t = Ui.Muted(string.Join("  |  ", bits), 12); t.Margin = new Thickness(72, 6, 0, 0); sp.Children.Add(t);
        }
        public static FrameworkElement Photo(Contact x, FrameworkElement fallback, double size)
        {
            if (string.IsNullOrEmpty(x.Photo)) return fallback;
            try
            {
                var bi = new System.Windows.Media.Imaging.BitmapImage(); bi.BeginInit(); bi.StreamSource = new MemoryStream(Convert.FromBase64String(x.Photo)); bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bi.DecodePixelWidth = (int)(size * 2); bi.EndInit(); bi.Freeze();
                return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = new System.Windows.Media.ImageBrush(bi) { Stretch = System.Windows.Media.Stretch.UniformToFill }, Margin = fallback.Margin };
            }
            catch { return fallback; }
        }
    }
}
