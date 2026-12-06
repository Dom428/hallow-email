// Hallow Email 1.9 tests: smart cards (schema.org JSON-LD / microdata, tracking numbers with their check digits, calendar / task,
// Deliveries & trips), online meetings (join links, Teams / Meet made by Microsoft 365 / Google against tests\FakeOnline190.cs),
// VIPs and Focused / Other, Sweep and Ignore (against the local IMAP stand-in), repeating email, read aloud (synthesised to a WAV
// stream in memory - never the speakers), signatures, the lock screen (a fake verifier - the real Windows Hello / password prompt is
// never shown), the mail merge wording, the DataContract audit (the 1.8.1 crash) and a start-up regression test that runs the real
// exe (headless, in a test folder) on profile.bin / settings.json written the way 1.0 - 1.7 wrote them. Made-up data only.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Windows.Controls;
using MimeKit;

namespace HallowEmail.Tests
{
    public static partial class Run
    {
        public static void Tests190()
        {
            var keepClock = Cal.Clock; var keepCur = Cal.Current; var keepAsk = Repeats.AskOverdue; var keepOut = ReadSession.Output;
            var keepVer = AppLock.Verifier; var keepIdle = AppLock.IdleOverride; var keepSnap = Snap.On;
            try
            {
                foreach (var t in new Action[] { SettingsTests190, AuditTests190, CardTests190, OnlineTests190, OnlineSyncTests190, VipTests190, RepeatTests190, ReadAloudTests190, SignatureTests190, LockTests190, MergeTests190, ImapTests190, StartupTests190 })
                {
                    try { t(); } catch (Exception e) { Ok(false, "1.9 " + t.Method.Name + " threw " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace); }
                    finally { Cal.Clock = keepClock; }
                }
            }
            finally
            {
                Cal.Clock = keepClock; Cal.Current = keepCur; Repeats.AskOverdue = keepAsk; ReadSession.Output = keepOut;
                AppLock.Locked = false; AppLock.Verifier = keepVer; AppLock.IdleOverride = keepIdle; AppLock.ResetHelloCache(); Snap.On = keepSnap;
                GoogleCalProvider.ApiOverride = null; GraphCalProvider.ApiOverride = null;
            }
        }
        static Profile P190() { var p = new Profile(); p.Fix(); return p; }
        static string Cmd190(Controller c, string line) { return (string)typeof(Controller).GetMethod("Command", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(c, new object[] { line }); }

        // ---------------- new settings: safe defaults, older files load
        static void SettingsTests190()
        {
            var p = P190(); var S = new MailSettings();
            Ok(p.Vips.Count == 0 && p.Sweeps.Count == 0 && p.SweepRuns.Count == 0 && p.Ignored.Count == 0 && p.Repeats.Count == 0 && p.Signatures.Count == 0 && p.Cards.Count == 0, "1.9 settings: a new profile has no VIPs, sweeps, ignored conversations, repeating mail, signatures or cards");
            Ok(S.Focused && !S.NotifyVipOnly && S.LockOn && S.LockMinutes == 15 && S.LockWithWindows && !S.LockOnMinimise && !S.LockExplained && S.ReadRate == 0, "1.9 settings: Focused on, the lock on (15 min, with Windows), VIP-only notes off");
            var old = Json.Read<MailSettings>(Encoding.UTF8.GetBytes("{\"UndoSeconds\":10,\"MergeSeconds\":5}"));
            Ok(old.Focused && old.LockOn && old.LockMinutes == 15 && old.LockWithWindows && !old.LockExplained, "1.9 settings: a 1.8 settings file loads with the new defaults (the lock on, explained once)");
            var bad = Json.Read<MailSettings>(Encoding.UTF8.GetBytes("{\"LockMinutes\":7,\"ReadRate\":99}"));
            var sfix = typeof(MailSettings).GetMethod("Fix", BindingFlags.NonPublic | BindingFlags.Instance); sfix.Invoke(bad, null);
            Ok(bad.LockMinutes == 15 && bad.ReadRate == 10, "1.9 settings: odd lock minutes / speech rate are put right");
            var op = Json.Read<Profile>(Encoding.UTF8.GetBytes("{\"Accounts\":[{\"Id\":\"a1\",\"Email\":\"alex@example.test\",\"Signature\":\"Alex\\r\\nExample Ltd\"}],\"SweepRuns\":[{\"Id\":\"r\",\"When\":\"2026-12-01T09:00:00\"}],\"Repeats\":[{\"Id\":\"x\",\"Freq\":\"days\"}],\"Signatures\":[{\"Id\":\"s0\",\"Account\":\"zz\",\"Text\":\"t\"}]}"));
            op.Fix();
            Ok(op.SweepRuns[0].Lines != null && op.SweepRuns[0].Moves != null && op.Repeats[0].Every == 1 && op.Signatures[0].Images != null && op.Vips != null && op.FocusMoves != null && op.FocusOpens != null && op.Cards != null, "1.9 settings: half-written 1.9 entries load with nothing null (run lines, repeat interval, pictures)");
            var a1 = op.Accounts[0]; var sig = Signatures190.ForNew(op, a1);
            Ok(sig != null && sig.Text == "Alex\nExample Ltd" && a1.SigReply == sig.Id && op.SignaturesMoved, "1.9 signatures: the old signature becomes the first named one (new mail and replies)");
            var again = op.Signatures.Count; op.Fix(); Eq(again, op.Signatures.Count, "1.9 signatures: moved once only");
            var c = Snap160(p, new MailStore(Path.Combine(Out, "status190")) { Memory = true });
            var sd = c.StatusData(true);
            Ok(sd.ContainsKey("locked") && sd.ContainsKey("lockOn") && sd.ContainsKey("vips") && sd.ContainsKey("focused") && sd.ContainsKey("sweeps") && sd.ContainsKey("repeating") && sd.ContainsKey("scheduled"), "1.9 status: locked, lockOn, vips, focused, sweeps, repeating, scheduled");
            Ok(sd.ContainsKey("mailMergePending") && sd.ContainsKey("outbox") && sd.ContainsKey("accounts"), "1.9 status: the older fields are still there");
            Ok(new Version(Program.Version) >= new Version("1.9"), "1.9 version (1.9 or later)");
            var fv = FileVersionInfo.GetVersionInfo(typeof(Program).Assembly.Location).FileVersion;
            Ok(new Version(Program.Version) >= new Version("1.9") && (fv == null || fv.StartsWith(Program.Version + ".") || fv == "0.0.0.0"), "1.9 version: the file version matches (" + fv + ")");
        }

        // ---------------- the 1.8.1 crash: DataContract loading skips field initialisers - nothing loaded may rely on one
        static void AuditTests190()
        {
            var bad = new List<string>(); int n = 0;
            foreach (var t in typeof(Profile).Assembly.GetTypes())
            {
                if (t.GetCustomAttributes(typeof(DataContractAttribute), false).Length == 0) continue;
                var ctor = t.GetConstructor(Type.EmptyTypes); if (ctor == null) continue; object o; try { o = ctor.Invoke(null); } catch { continue; }
                n++;
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (f.GetCustomAttributes(typeof(DataMemberAttribute), false).Length > 0 || f.FieldType.IsValueType) continue;
                    if (f.Name.EndsWith("k__BackingField")) { var pn = f.Name.Trim('<').Split('>')[0]; var pr = t.GetProperty(pn, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic); if (pr != null && pr.GetCustomAttributes(typeof(DataMemberAttribute), false).Length > 0) continue; }
                    if (f.GetValue(o) != null) bad.Add(t.Name + "." + f.Name);
                }
            }
            Ok(n > 40 && bad.Count == 0, "1.9 audit: no [DataContract] class (" + n + " checked) has a non-[DataMember] field that needs its initialiser" + (bad.Count == 0 ? "" : ": " + string.Join(", ", bad)));
            var loaded = (Profile)FormatterServices.GetUninitializedObject(typeof(Profile));
            var saveDir = Path.Combine(Out, "audit190"); Directory.CreateDirectory(saveDir);
            var keepDir = MailSettings.OverrideDir; MailSettings.OverrideDir = saveDir; Vault.ResetKeyForTests();
            try { loaded.Fix(); loaded.Save(); Ok(File.Exists(Path.Combine(saveDir, "profile.bin")), "1.9 audit: a profile made without its constructor (as loading does) saves"); }
            finally { MailSettings.OverrideDir = keepDir; Vault.ResetKeyForTests(); }
        }

        // ---------------- smart cards
        static MailItem Item190(string acc, uint uid, string from, string subject, DateTime when, string id = null)
        {
            return new MailItem { Account = acc, Folder = "INBOX", UidValidity = 1, Uid = uid, FromAddr = from, FromName = from.Split('@')[0], Subject = subject, Date = when.ToString("s"), MessageId = id ?? ("m" + uid + "@example.test"), Category = "people", Classified = true };
        }
        static void CardTests190()
        {
            var html = "<html><head><script type=\"application/ld+json\">[{\"@context\":\"http://schema.org\",\"@type\":\"FlightReservation\",\"reservationNumber\":\"RXJ34P\",\"reservationFor\":{\"@type\":\"Flight\",\"flightNumber\":\"117\",\"airline\":{\"@type\":\"Airline\",\"name\":\"Example Air\",\"iataCode\":\"EX\"},"
                + "\"departureAirport\":{\"@type\":\"Airport\",\"name\":\"London Heathrow\",\"iataCode\":\"LHR\"},\"departureTime\":\"2027-01-10T08:15:00+00:00\",\"arrivalAirport\":{\"@type\":\"Airport\",\"name\":\"New York JFK\",\"iataCode\":\"JFK\"},\"arrivalTime\":\"2027-01-10T11:20:00-05:00\"}},"
                + "{\"@context\":\"http://schema.org\",\"@type\":\"LodgingReservation\",\"reservationNumber\":\"H-99\",\"reservationFor\":{\"@type\":\"LodgingBusiness\",\"name\":\"Harbour Hotel\",\"address\":{\"@type\":\"PostalAddress\",\"streetAddress\":\"1 Quay St\",\"addressLocality\":\"Portsmouth\"}},\"checkinDate\":\"2027-01-12\",\"checkoutDate\":\"2027-01-14\"}]</script></head>"
                + "<body><p>Your trip</p></body></html>";
            var cards = SmartCards.Find(new BodyView { Html = html }, Item190("a", 1, "trips@air.example", "Your booking", new DateTime(2026, 12, 6)));
            var fl = cards.FirstOrDefault(x => x.Kind == "flight"); var ho = cards.FirstOrDefault(x => x.Kind == "hotel");
            Ok(fl != null && fl.Title == "Flight EX 117" && fl.Name == "Example Air" && fl.From == "London Heathrow (LHR)" && fl.To == "New York JFK (JFK)" && fl.Number == "RXJ34P" && fl.Source == "schema.org", "1.9 cards: a JSON-LD flight (number, airline, airports, booking reference)");
            Ok(ho != null && ho.Name == "Harbour Hotel" && ho.Where == "1 Quay St, Portsmouth" && ho.Start == "2027-01-12" && ho.End == "2027-01-14", "1.9 cards: a JSON-LD hotel stay");
            var ev = SmartCards.ToEvent(fl);
            Ok(ev != null && ev.Summary == "Flight EX 117 to New York JFK" && ev.Location == "London Heathrow (LHR)" && ev.Reminders.SequenceEqual(new[] { 180 }) && ev.Description.Contains("Booking reference: RXJ34P") && !ev.Description.Contains("didn't say which time zone"), "1.9 cards: the flight as an event (your time, 3 h reminder)");
            var hev = SmartCards.ToEvent(ho); Ok(hev.AllDay && hev.StartWall == new DateTime(2027, 1, 12) && hev.EndWall == new DateTime(2027, 1, 14) && hev.Summary == "Stay: Harbour Hotel", "1.9 cards: the stay as all-day days (check-in to check-out)");
            var s = new CalStore(null); Ok(SmartCards.AddToCalendar(s, ho, null) == null && SmartCards.AddToCalendar(s, ho, null) == "It's already on your calendar.", "1.9 cards: Add to calendar, and not twice");
            Ok(SmartCards.AddToCalendar(null, ho, null).StartsWith("Turn the calendar on"), "1.9 cards: no calendar - it says so");
            // microdata: an event booking and an invoice
            var md = "<div itemscope itemtype=\"http://schema.org/EventReservation\"><meta itemprop=\"reservationNumber\" content=\"T-77\"><div itemprop=\"reservationFor\" itemscope itemtype=\"http://schema.org/Event\"><span itemprop=\"name\">Jazz Night</span><meta itemprop=\"startDate\" content=\"2027-02-03T19:30:00\">"
                + "<div itemprop=\"location\" itemscope itemtype=\"http://schema.org/Place\"><span itemprop=\"name\">The Blue Room</span></div></div></div>"
                + "<div itemscope itemtype=\"http://schema.org/Invoice\"><span itemprop=\"provider\" itemscope itemtype=\"http://schema.org/Organization\"><span itemprop=\"name\">Example Power</span></span><meta itemprop=\"paymentDueDate\" content=\"2027-01-20\"><span itemprop=\"totalPaymentDue\" itemscope itemtype=\"http://schema.org/PriceSpecification\"><meta itemprop=\"price\" content=\"84.50\"><meta itemprop=\"priceCurrency\" content=\"GBP\"></span><link itemprop=\"paymentStatus\" href=\"http://schema.org/PaymentDue\"></div>";
            var mc = SmartCards.Find(new BodyView { Html = md }, Item190("a", 2, "tickets@club.example", "Tickets", new DateTime(2026, 12, 6)));
            var je = mc.FirstOrDefault(x => x.Kind == "event"); var inv = mc.FirstOrDefault(x => x.Kind == "invoice");
            Ok(je != null && je.Title == "Jazz Night" && je.Where == "The Blue Room" && je.Number == "T-77" && je.Start == "2027-02-03T19:30:00", "1.9 cards: a microdata event booking");
            var jev = SmartCards.ToEvent(je); Ok(jev.Description.Contains("didn't say which time zone") && jev.StartWall == new DateTime(2027, 2, 3, 19, 30, 0), "1.9 cards: no offset - the time as written, and it says so");
            Ok(inv != null && inv.Name == "Example Power" && inv.Due == "2027-01-20" && SmartCards.Money(inv) == "£84.50" && inv.Status == "Payment due" && !SmartCards.CanCalendar(inv) && SmartCards.CanTask(inv), "1.9 cards: a microdata bill (amount, due date, status) - a task, not an event");
            var task = SmartCards.ToTask(inv); Ok(task.Title == "Pay Example Power - £84.50" && task.Due == "2027-01-20", "1.9 cards: the bill as a task with its due date");
            // tracking numbers: the carrier must be named in the mail and the check digit must add up
            var good = new[] { new[] { "UPS", "Your UPS parcel 1Z999AA10123456784 is on its way." }, new[] { "FedEx", "FedEx tracking number: 123456789012" }, new[] { "DHL", "DHL Express waybill 1234567891" },
                new[] { "USPS", "USPS tracking 9400111899223853123452" }, new[] { "Royal Mail", "Royal Mail tracking RR123456785GB" }, new[] { "USPS", "USPS international EA876543216US" } };
            foreach (var g in good) { var tr = SmartCards.Tracking(g[1]); Ok(tr.Count == 1 && tr[0].Carrier == g[0] && tr[0].TrackUrl.StartsWith("https://"), "1.9 cards: a " + g[0] + " number with a good check digit (" + g[1].Split(' ').Last().TrimEnd('.') + ")"); }
            var badNums = new[] { "Your UPS parcel 1Z999AA10123456785 is on its way.", "FedEx tracking number: 123456789013", "DHL Express waybill 1234567892", "USPS tracking 9400111899223853123453", "Royal Mail tracking RR123456784GB" };
            foreach (var b in badNums) Ok(SmartCards.Tracking(b).Count == 0, "1.9 cards: a wrong check digit isn't a tracking number (" + b.Split(' ').Last().TrimEnd('.') + ")");
            Ok(SmartCards.Tracking("Order 123456789012 and reference 1234567891").Count == 0, "1.9 cards: numbers without a carrier named are left alone (nothing invented)");
            Ok(SmartCards.Tracking("Amazon: TBA123456789012").Count == 1 && SmartCards.Tracking("ref TBA123456789012").Count == 0, "1.9 cards: Amazon TBA numbers only when Amazon is named");
            var pm = SmartCards.Find(new BodyView { Text = "Good news - your order has been dispatched with Royal Mail. Tracking: RR123456785GB" }, Item190("a", 3, "shop@store.example", "Dispatched", new DateTime(2026, 12, 5)));
            Ok(pm.Count == 1 && pm[0].Status == "Shipped" && pm[0].Name == "shop" && pm[0].MailKey != null, "1.9 cards: the status from the mail's own words, who it's from");
            Ok(SmartCards.Find(new BodyView { Text = "Hi Sam, lunch on Friday? Call me on 1234567891." }, null).Count == 0, "1.9 cards: an ordinary email has no cards");
            Ok(SmartCards.StatusWords("http://schema.org/OrderDelivered") == "Delivered" && SmartCards.StatusWords("Banana") == null, "1.9 cards: schema.org statuses in plain words, nothing for unknown ones");
            // Deliveries & trips: upcoming only, from the cached cards
            var now = new DateTime(2026, 12, 6, 10, 0, 0); var p = P190(); var store = new MailStore(Path.Combine(Out, "cards190")) { Memory = true };
            var c = Snap160(p, store);
            var m1 = Item190("a", 11, "trips@air.example", "Your booking", now.AddDays(-2)); store.Put(m1); lock (p) p.Cards[m1.Key] = new List<SmartCard> { fl, ho };
            var m2 = Item190("a", 12, "shop@store.example", "Delivered", now.AddDays(-1)); store.Put(m2); lock (p) p.Cards[m2.Key] = new List<SmartCard> { new SmartCard { Kind = "parcel", Carrier = "UPS", Tracking = "1Z1", Status = "Delivered", MailWhen = now.AddDays(-1).ToString("s") } };
            var m3 = Item190("a", 13, "shop@store.example", "Shipped", now.AddDays(-1)); store.Put(m3); lock (p) p.Cards[m3.Key] = new List<SmartCard> { new SmartCard { Kind = "parcel", Carrier = "DHL", Tracking = "1234567891", Status = "Shipped", MailWhen = now.AddDays(-1).ToString("s") } };
            var m4 = Item190("a", 14, "old@air.example", "Old trip", now.AddDays(-30)); store.Put(m4); lock (p) p.Cards[m4.Key] = new List<SmartCard> { new SmartCard { Kind = "flight", Title = "Flight EX 1", Start = "2026-11-06T08:00:00" } };
            var up = SmartCards.Upcoming(c, now);
            Ok(up.Count == 3 && up[0].Kind == "parcel" && up[0].Carrier == "DHL" && up[1].Kind == "flight" && up[2].Kind == "hotel", "1.9 cards: Deliveries & trips lists what's still to come (not delivered parcels or past trips), parcels on the way first, then soonest first: " + string.Join(", ", up.Select(x => x.Kind + " " + (x.Carrier ?? x.Title ?? x.Name))));
        }

        // ---------------- online meetings: links
        static void OnlineTests190()
        {
            var links = new[] {
                new[] { "Teams", "Join: https://teams.microsoft.com/l/meetup-join/19%3ameeting_abc%40thread.v2/0?context=%7b%7d." },
                new[] { "Zoom", "Zoom: https://example.zoom.us/j/1234567890?pwd=abc" },
                new[] { "Google Meet", "Video call: https://meet.google.com/abc-defg-hij" },
                new[] { "Webex", "https://example.webex.com/meet/alex" },
                new[] { "Jitsi", "https://meet.jit.si/HallowStandup" } };
            foreach (var l in links) { var f = OnlineMeetings.Find(l[1]); Ok(f != null && f.Provider == l[0] && !f.Url.EndsWith("."), "1.9 online: a " + l[0] + " link is found"); }
            Ok(OnlineMeetings.Find("See https://example.com/agenda and https://meet.jit.si/") == null, "1.9 online: ordinary links (and a bare Jitsi address) aren't meetings");
            Eq("Join Zoom", OnlineMeetings.Label(OnlineMeetings.Find(links[1][1])), "1.9 online: the button says which");
            var ev = new CalEvent { Summary = "Stand-up", Location = "Room 2", Description = "Dial in: https://example.zoom.us/j/999" };
            Ok(OnlineMeetings.Of(ev).Provider == "Zoom", "1.9 online: an event's link from its notes");
            ev.OnlineUrl = "https://teams.microsoft.com/l/meetup-join/19%3ax"; ev.OnlineProvider = "Teams";
            Ok(OnlineMeetings.Of(ev).Provider == "Teams", "1.9 online: the server's own join link comes first");
            ev.OnlineUrl = "http://insecure.example/j"; Ok(OnlineMeetings.Of(ev).Provider == "Zoom", "1.9 online: only https join links");
            // the editor's pasted link (a CalDAV / On this PC calendar)
            var form = new EventEditor.Form { Online = new CheckBox { IsChecked = true }, OnlineLink = new TextBox { Text = "  https://example.zoom.us/j/555  " } };
            var e2 = new CalEvent { Description = "Agenda" };
            Ok(OnlineMeetings.Read(form, e2, null, "local") == null && e2.OnlineUrl == "https://example.zoom.us/j/555" && e2.OnlineProvider == "Zoom" && e2.Description == "Agenda\n\nJoin online: https://example.zoom.us/j/555", "1.9 online: a pasted link goes into the notes so every calendar app shows it");
            form.OnlineLink.Text = "not a link"; Ok(OnlineMeetings.Read(form, new CalEvent(), null, "local") != null, "1.9 online: no link - it asks for one");
            form.OnlineLink.Text = "https://video.example.org/room/7"; var e3 = new CalEvent(); OnlineMeetings.Read(form, e3, null, "local"); Ok(e3.OnlineProvider == "online" && OnlineMeetings.Label(OnlineMeetings.Of(e3)) == "Join", "1.9 online: any https link can be pasted");
            form.Online.IsChecked = false; var e4 = new CalEvent(); Ok(OnlineMeetings.Read(form, e4, null, "local") == null && e4.OnlineUrl == null && e4.OnlineRequest == null, "1.9 online: switched off - nothing added");
            Ok(OnlineMeetings.Kind(new CalCalendar { Kind = "graph" }) == "teams" && OnlineMeetings.Kind(new CalCalendar { Kind = "google", OnlineProviders = new List<string> { "hangoutsMeet" } }) == "meet"
                && OnlineMeetings.Kind(new CalCalendar { Kind = "google", OnlineProviders = new List<string> { "addOn" } }) == "link" && OnlineMeetings.Kind(new CalCalendar { Kind = "caldav" }) == "link", "1.9 online: Teams on Microsoft 365, Meet on Google (when allowed), otherwise a pasted link");
            var launched = new List<string>(); var keep = OnlineMeetings.Launch; OnlineMeetings.Launch = u => launched.Add(u);
            try { OnlineMeetings.Join(null, new OnlineMeetings.Link { Url = "http://x.example/", Provider = "online" }); Ok(launched.Count == 0, "1.9 online: Join never opens a non-https address"); }
            finally { OnlineMeetings.Launch = keep; }
        }

        // ---------------- online meetings: made by Google / Microsoft 365 (stand-ins)
        static void OnlineSyncTests190()
        {
            var now = new DateTime(2026, 12, 7, 9, 0, 0); Cal.Clock = () => now;
            var g = new FakeGoogleCal();
            try
            {
                GoogleCalProvider.ApiOverride = g.Url.TrimEnd('/');
                var s = new CalStore(null); var a = new Account { Id = "g19", Email = "alex@example.test", Auth = "oauth-google", CalendarOn = true }; var p = new GoogleCalProvider(a, () => g.Token);
                CalSync.SyncAccount(s, a, p);
                var cal = s.Calendars().FirstOrDefault(x => x.Account == "g19" && !x.ReadOnly);
                Ok(cal != null && cal.OnlineProviders != null && cal.OnlineProviders.Contains("hangoutsMeet") && OnlineMeetings.Kind(cal) == "meet", "1.9 online google: the calendar allows Meet (conferenceProperties)");
                var ev = s.Add(new CalEvent { Summary = "Design review", CalendarId = cal.Id, StartWall = now.AddDays(1), EndWall = now.AddDays(1).AddHours(1), OnlineRequest = "meet" });
                g.W.Clear(); CalSync.SyncAccount(s, a, p); CalSync.SyncAccount(s, a, p);
                var post = g.W.Log.FirstOrDefault(r => r.Method == "POST" && r.Path.Contains("/events"));
                Ok(post != null && post.Q("conferenceDataVersion") == "1" && post.Body.Contains("createRequest") && post.Body.Contains("hangoutsMeet"), "1.9 online google: a Meet is asked for (createRequest, conferenceDataVersion=1)");
                var mine = s.Data.Events.FirstOrDefault(x => x.Summary == "Design review" && !x.PendingDelete);
                Ok(mine != null && mine.OnlineUrl != null && mine.OnlineUrl.StartsWith("https://meet.google.com/") && mine.OnlineProvider == "Google Meet", "1.9 online google: the Meet link Google made comes back to the event");
                var other = s.Add(new CalEvent { Summary = "Lunch", CalendarId = cal.Id, StartWall = now.AddDays(2), EndWall = now.AddDays(2).AddHours(1) });
                g.W.Clear(); CalSync.SyncAccount(s, a, p);
                var p2 = g.W.Log.FirstOrDefault(r => r.Method == "POST" && r.Body.Contains("Lunch"));
                Ok(p2 != null && !p2.Body.Contains("conferenceData"), "1.9 online google: other events ask for nothing");
            }
            finally { GoogleCalProvider.ApiOverride = null; g.W.Stop(); }
            var m = new FakeGraphCal();
            try
            {
                GraphCalProvider.ApiOverride = m.Url.TrimEnd('/');
                var s = new CalStore(null); var a = new Account { Id = "m19", Email = "alex@contoso.example", Auth = "oauth-microsoft", CalendarOn = true }; var p = new GraphCalProvider(a, () => m.Token);
                CalSync.SyncAccount(s, a, p);
                var cal = s.Calendars().FirstOrDefault(x => x.Account == "m19" && x.Name == "Calendar");
                Ok(cal != null && cal.OnlineProviders != null && cal.OnlineProviders.Contains("teamsForBusiness") && OnlineMeetings.Kind(cal) == "teams", "1.9 online graph: the calendar allows Teams (allowedOnlineMeetingProviders)");
                s.Add(new CalEvent { Summary = "Budget call", CalendarId = cal.Id, StartWall = now.AddDays(1), EndWall = now.AddDays(1).AddHours(1), OnlineRequest = "teams" });
                m.W.Clear(); CalSync.SyncAccount(s, a, p); CalSync.SyncAccount(s, a, p);
                var post = m.W.Log.FirstOrDefault(r => r.Method == "POST" && r.Body.Contains("Budget call"));
                Ok(post != null && post.Body.Contains("\"isOnlineMeeting\":true") && post.Body.Contains("teamsForBusiness"), "1.9 online graph: a Teams meeting is asked for (isOnlineMeeting, teamsForBusiness)");
                var mine = s.Data.Events.FirstOrDefault(x => x.Summary == "Budget call" && !x.PendingDelete);
                Ok(mine != null && mine.OnlineUrl != null && mine.OnlineUrl.StartsWith("https://teams.microsoft.com/l/meetup-join/") && mine.OnlineProvider == "Teams", "1.9 online graph: the Teams join link comes back to the event");
                Ok(OnlineMeetings.Of(mine).Provider == "Teams" && OnlineMeetings.Label(OnlineMeetings.Of(mine)) == "Join Teams", "1.9 online graph: Join Teams");
            }
            finally { GraphCalProvider.ApiOverride = null; m.W.Stop(); }
        }

        // ---------------- VIPs and Focused / Other
        static void VipTests190()
        {
            var p = P190();
            p.Contacts.Add(new Contact { Id = "c1", Name = "Sam Lee", Emails = new List<string> { "sam@example.org" }, Sent = 4, Received = 6 });
            p.Contacts.Add(new Contact { Id = "c2", Name = "Dana Fox", Emails = new List<string> { "dana@example.org" }, Sent = 1, Received = 2 });
            p.Contacts.Add(new Contact { Id = "c3", Name = "Riley", Emails = new List<string> { "riley@example.org" }, Received = 5, Favourite = true });
            p.Contacts.Add(new Contact { Id = "c4", Name = "Deals", Emails = new List<string> { "deals@shop.example" }, Received = 20 });
            Func<string, MailItem> M = a => new MailItem { Account = "a", Folder = "INBOX", Uid = 1, FromAddr = a, FromName = a.Split('@')[0] };
            Ok(Vips.Toggle(p, " Sam@Example.org ") && Vips.Is(p, "sam@example.org") && Vips.Count(p) == 1, "1.9 vip: made a VIP (address tidied)");
            var v = FocusSort.Judge(p, M("sam@example.org")); Ok(v.Focused && v.Why == "Focused because Sam is a VIP", "1.9 focus: a VIP is Focused, and it says why: " + v.Why);
            Ok(!Vips.Toggle(p, "sam@example.org") && !Vips.Is(p, "sam@example.org"), "1.9 vip: and removed again");
            v = FocusSort.Judge(p, M("sam@example.org")); Ok(v.Focused && v.Why == "Focused because you often reply to Sam", "1.9 focus: someone you often reply to: " + v.Why);
            v = FocusSort.Judge(p, M("dana@example.org")); Ok(v.Focused && v.Why.Contains("written to Dana"), "1.9 focus: someone you've written to: " + v.Why);
            v = FocusSort.Judge(p, M("riley@example.org")); Ok(v.Focused && v.Why.Contains("favourite"), "1.9 focus: a favourite contact: " + v.Why);
            v = FocusSort.Judge(p, M("deals@shop.example")); Ok(!v.Focused && v.Why.StartsWith("In Other because"), "1.9 focus: everyone else is in Other: " + v.Why);
            var stars = FocusSort.Stars(new[] { new MailItem { FromAddr = "deals@shop.example", Flagged = true } });
            Ok(FocusSort.Judge(p, M("deals@shop.example"), stars).Focused, "1.9 focus: starring their mail moves them to Focused");
            for (int i = 0; i < 3; i++) FocusSort.NoteOpen(p, M("news@paper.example"));
            v = FocusSort.Judge(p, M("news@paper.example")); Ok(v.Focused && v.Why.Contains("open most mail"), "1.9 focus: opening most of their mail: " + v.Why);
            FocusSort.Teach(p, "sam@example.org", false); v = FocusSort.Judge(p, M("sam@example.org")); Ok(!v.Focused && v.Why.Contains("you moved Sam to Other"), "1.9 focus: Move to Other wins over everything: " + v.Why);
            FocusSort.Teach(p, "deals@shop.example", true); Ok(FocusSort.Judge(p, M("deals@shop.example")).Focused, "1.9 focus: Move to Focused teaches it");
            // VIP-only notes
            var c = Snap160(P190(), new MailStore(Path.Combine(Out, "vip190")) { Memory = true }); Vips.Toggle(c.P, "sam@example.org");
            var l = new List<MailItem> { M("sam@example.org"), M("deals@shop.example") };
            var keep = c.S.NotifyVipOnly;
            try
            {
                c.S.NotifyVipOnly = false; Eq(2, Vips.NoteFilter(c, l).Count, "1.9 vip: notes for everyone by default");
                c.S.NotifyVipOnly = true; var f = Vips.NoteFilter(c, l); Ok(f.Count == 1 && f[0].FromAddr == "sam@example.org", "1.9 vip: Only notify me for VIPs keeps just theirs");
            }
            finally { c.S.NotifyVipOnly = keep; }
        }

        // ---------------- repeating email
        static void RepeatTests190()
        {
            var p = P190(); var acc = new Account { Id = "r19", Email = "alex@example.test", Name = "Alex", Preset = "custom" }; p.Accounts.Add(acc);
            var E = new Engine(p, new MailSettings(), new MailStore(Path.Combine(Out, "repeat190")) { Memory = true });
            var msg = new MimeMessage(); msg.From.Add(new MailboxAddress("Alex", "alex@example.test")); msg.To.Add(new MailboxAddress("Team", "team@example.org")); msg.Subject = "Weekly update"; msg.Body = new TextPart("plain") { Text = "Status: fine." }; msg.MessageId = "orig@example.test";
            var start = new DateTime(2026, 12, 7, 9, 0, 0);   // a Monday
            var r = Repeats.Make(acc, msg, "week", 1, start, null, 3); lock (p) p.Repeats.Add(r);
            Ok(r.To == "team@example.org" && r.Subject == "Weekly update" && Repeats.Rule(r).StartsWith("Every week on " + start.ToString("dddd")) && Repeats.Rule(r).Contains("09:00") && Repeats.Rule(r).Contains("3 copies"), "1.9 repeat: the rule in words: " + Repeats.Rule(r));
            Ok(Repeats.Occ(r, 0) == start && Repeats.Occ(r, 2) == start.AddDays(14) && Repeats.Next(r) == start && !Repeats.Finished(r, 2) && Repeats.Finished(r, 3), "1.9 repeat: the copies' times and the end after 3");
            Eq(0, Repeats.Tick(E, start.AddMinutes(-1)), "1.9 repeat: nothing before the first copy");
            Eq(1, Repeats.Tick(E, start.AddMinutes(1)), "1.9 repeat: the first copy goes into the Outbox when due");
            Queued q; lock (p) q = p.Outbox.Single();
            MimeMessage sent; using (var ms = new MemoryStream(Convert.FromBase64String(q.Mime))) sent = MimeMessage.Load(ms);
            Ok(q.To == "team@example.org" && sent.Subject == "Weekly update" && sent.MessageId != "orig@example.test" && r.Index == 1 && r.Sent == 1, "1.9 repeat: a fresh copy (its own Message-ID), the same people and text");
            int asked = 0; Repeats.AskOverdue = (x, n) => { asked = n; return "wait"; };
            Eq(0, Repeats.Tick(E, start.AddDays(15)), "1.9 repeat: two copies overdue while locked - it waits");
            Ok(asked == 2 && r.Index == 1, "1.9 repeat: ... and asks with the count later (" + asked + ")");
            Repeats.AskOverdue = (x, n) => { asked = n; return "one"; };
            Eq(1, Repeats.Tick(E, start.AddDays(15)), "1.9 repeat: Send one now - one copy for the missed ones");
            Ok(r.Index == 3 && !p.Repeats.Contains(r), "1.9 repeat: then it's finished (3 used up) and leaves the list");
            var r2 = Repeats.Make(acc, msg, "days", 3, start, start.AddDays(7).ToString("yyyy-MM-dd"), 0); lock (p) p.Repeats.Add(r2);
            Ok(Repeats.Occ(r2, 1) == start.AddDays(3) && !Repeats.Finished(r2, 2) && Repeats.Finished(r2, 3) && Repeats.Rule(r2).StartsWith("Every 3 days") && Repeats.Rule(r2).Contains("until"), "1.9 repeat: every 3 days until a date");
            Repeats.AskOverdue = (x, n) => "skip"; int before; lock (p) before = p.Outbox.Count;
            Eq(0, Repeats.Tick(E, start.AddDays(4)), "1.9 repeat: Skip them sends nothing");
            Ok(r2.Index == 2 && p.Outbox.Count == before, "1.9 repeat: ... and moves on to the next copy");
            Repeats.SkipNext(p, r2); Ok(r2.Index == 3 && !p.Repeats.Contains(r2), "1.9 repeat: Skip next on the last copy ends it");
            var r3 = Repeats.Make(acc, msg, "month", 1, new DateTime(2027, 1, 31, 8, 0, 0), null, 0);
            Ok(Repeats.Occ(r3, 1) == new DateTime(2027, 2, 28, 8, 0, 0) && Repeats.Rule(r3).Contains("on the 31st"), "1.9 repeat: monthly on the 31st (February: the 28th)");
            lock (p) p.Repeats.Add(r3); Repeats.Stop(p, r3); Ok(Repeats.Count(p) == 0, "1.9 repeat: Stop removes it");
        }

        // ---------------- read aloud (never the speakers)
        static void ReadAloudTests190()
        {
            var t = "Hi Sam,\r\n\r\nThe report is ready. See https://files.example.com/r/123?x=1 for it! Thanks.\r\n\r\n-- \r\nAlex\r\nOn Mon, 7 Dec 2026, Sam wrote:\r\n> old text";
            var cut = ReadAloud.CutText(t); Ok(cut.Contains("The report is ready.") && !cut.Contains("Alex") && !cut.Contains("old text"), "1.9 read aloud: just the new part (no signature, no quoted reply)");
            var cut2 = ReadAloud.CutText("Yes.\n\nOn Mon, 7 Dec 2026 at 09:00, Sam <sam@example.org> wrote:\n> Lunch?"); Eq("Yes.", cut2, "1.9 read aloud: stops at 'On ... wrote:'");
            var html = "<p>New words.</p><div class=\"gmail_quote\"><p>Old words.</p></div>"; var np = ReadAloud.NewPart(new BodyView { Html = html });
            Ok(np.Contains("New words") && !np.Contains("Old words"), "1.9 read aloud: an HTML reply's quote is left out");
            var sn = ReadAloud.Sentences(cut);
            Ok(sn.Count == 4 && sn[0] == "Hi Sam," && sn[1] == "The report is ready." && sn[2] == "See files.example.com for it!" && sn[3] == "Thanks.", "1.9 read aloud: sentences, links read as their site: " + string.Join(" | ", sn));
            if (ReadSession.Voices().Count == 0) { Console.WriteLine("skip 1.9 read aloud: no speech voices installed"); return; }
            var ms = new MemoryStream(); ReadSession.Output = sy => sy.SetOutputToWaveStream(ms);
            var S = new MailSettings(); ReadSession rs = null; var reading = new List<int>();
            var th = new Thread(() => { rs = new ReadSession(S, "k", new List<string> { "One.", "Two." }); rs.Reading += i => { lock (reading) reading.Add(i); }; rs.Play(); }); th.SetApartmentState(ApartmentState.MTA); th.Start(); th.Join();
            try
            {
                Ok(Until(() => { lock (reading) return reading.Count == 2 && rs.State == "stopped"; }, 30000), "1.9 read aloud: both sentences read in turn (" + rs.State + ", " + reading.Count + ")");
                Ok(ms.Length > 1000, "1.9 read aloud: speech went to a WAV stream in memory (" + ms.Length + " bytes), not the speakers");
            }
            finally { rs.Stop(); rs.Dispose(); ReadSession.Output = null; }
        }

        // ---------------- signatures
        static byte[] Png190(int size) { var b = new byte[size]; new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(b, 0); return b; }
        static void SignatureTests190()
        {
            var p = P190(); var a = new Account { Id = "s19", Email = "alex@example.test", Signature = "Old sig" }; p.Accounts.Add(a);
            Ok(Signatures190.ReplyText(p, new Account { Id = "none", Signature = "Plain" }) != null, "1.9 signatures: accounts without named ones keep the old signature");
            var work = new SigDef { Id = "w", Account = "s19", Name = "Work", Text = "Alex Rivera\nExample Ltd" }; var short_ = new SigDef { Id = "s", Account = "s19", Name = "Short", Text = "A." };
            p.Signatures.Add(work); p.Signatures.Add(short_); a.SigNew = "w"; a.SigReply = "s"; Signatures190.Sync(p, a);
            Ok(a.Signature == "Alex Rivera\nExample Ltd" && Signatures190.ForNew(p, a) == work, "1.9 signatures: the new-mail one (older code sees it as the account's signature)");
            Eq("-- \nA.", Signatures190.ReplyText(p, a), "1.9 signatures: replies get the reply one");
            a.SigReply = null; Ok(Signatures190.ReplyText(p, a) == null, "1.9 signatures: replies can have none");
            Eq(2, Signatures190.Of(p, "s19").Count, "1.9 signatures: several per account");
            // pictures
            var d = new SigDef { Id = "i", Account = "s19", Text = "Alex" };
            Ok(Signatures190.CheckImage(d, Encoding.ASCII.GetBytes("GIF89a..")) == null && Signatures190.CheckImage(d, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }) != null, "1.9 signatures: PNG / JPEG / GIF only");
            Ok(Signatures190.CheckImage(d, Png190(101 * 1024)).Contains("100 KB"), "1.9 signatures: pictures up to 100 KB");
            for (int i = 0; i < 3; i++) Ok(Signatures190.AddImage(d, "logo" + i + ".png", Png190(200)) == null, "1.9 signatures: picture " + (i + 1) + " added");
            Ok(Signatures190.AddImage(d, "four.png", Png190(200)).Contains("up to 3"), "1.9 signatures: up to 3 pictures");
            Ok(d.Html.Contains("cid:" + d.Images[0][0]) && d.Images[0][1] == "logo0.png", "1.9 signatures: pictures go in by cid (sent inside the email)");
            var cs = new ComposeState(); Signatures190.AddImages(cs, d); Signatures190.AddImages(cs, d); Eq(3, cs.Images.Count, "1.9 signatures: a reply carries the pictures, once each");
            // HTML import: data: pictures kept, web pictures and scripts dropped
            var imp = new SigDef { Id = "h", Account = "s19" }; int dropped;
            var src = "<p style=\"color:#336\"><b>Alex Rivera</b><br>Example Ltd</p><img src=\"data:image/png;base64," + Convert.ToBase64String(Png190(64)) + "\"><img src=\"https://tracker.example/pixel.gif\"><script>alert(1)</script><a href=\"https://example.org\" onclick=\"x()\">Site</a>";
            var err = Signatures190.Import(imp, src, out dropped);
            Ok(err == null && dropped == 1 && imp.Images.Count == 1 && imp.Html.Contains("cid:" + imp.Images[0][0]), "1.9 signatures: imported HTML keeps its pasted-in picture (as cid), drops the web one");
            Ok(!imp.Html.Contains("tracker.example") && !imp.Html.Contains("script") && !imp.Html.Contains("onclick") && imp.Html.Contains("Alex Rivera") && imp.Text.Contains("Example Ltd"), "1.9 signatures: imported HTML is cleaned like incoming mail");
            Ok(Signatures190.Import(new SigDef(), "  ", out dropped) != null, "1.9 signatures: nothing pasted - it says so");
        }

        // ---------------- the lock screen (fake verifier only)
        static void LockTests190()
        {
            var fake = new FakeVerifier { HelloAnswer = "ok" };
            Snap.On = true; try { Ok(AppLock.PickVerifier() is FakeVerifier && ((FakeVerifier)AppLock.PickVerifier()).HelloAnswer == "ok" && !AppLock.LocksAtStart(new MailSettings()), "1.9 lock: --snap uses a fake verifier and never opens locked"); } finally { Snap.On = false; }
            AppLock.Verifier = fake; AppLock.ResetHelloCache();
            var c = Snap160(P190(), new MailStore(Path.Combine(Out, "lock190")) { Memory = true });
            var keepOn = c.S.LockOn; var keepMin = c.S.LockMinutes; var keepEx = c.S.LockExplained;
            Snap.On = true; try { AppLock.Init(c); } finally { Snap.On = false; }   // as a test: no Windows session hook
            try
            {
                c.S.LockOn = true; c.S.LockMinutes = 5;
                Ok(!AppLock.Locked && AppLock.HelloAvailable(), "1.9 lock: starts unlocked in tests; Hello (fake) available");
                AppLock.IdleOverride = () => TimeSpan.FromMinutes(2); AppLock.Tick(); Ok(!AppLock.Locked, "1.9 lock: 2 minutes idle - still open");
                AppLock.IdleOverride = () => TimeSpan.FromMinutes(6); AppLock.Tick(); Ok(AppLock.Locked, "1.9 lock: 6 minutes idle - locked (Lock after 5 min)");
                Ok((bool)c.StatusData(true)["locked"] && (bool)c.StatusData(true)["lockOn"], "1.9 lock: status says locked");
                lock (c.NotifyLog) c.NotifyLog.Clear();
                c.Notify("New mail from Sam Lee", "Lunch on Friday?", false); c.Notify("Reminder: Dentist", "16:30 Elm Street", false); c.Notify("Mail merge finished", "12 sent", false);
                string[][] notes; lock (c.NotifyLog) notes = c.NotifyLog.ToArray();
                Ok(notes.Length == 3 && notes[0][0] == "New mail" && notes[0][1] == "" && notes[1][0] == "Reminder" && notes[1][1] == "" && notes[2][0] == "Hallow Email" && notes[2][1] == "", "1.9 lock: notes say only \"New mail\" / \"Reminder\" while locked - no senders, subjects or counts");
                Ok(!notes.Any(n => (n[0] + n[1]).Contains("Sam") || (n[0] + n[1]).Contains("Dentist") || (n[0] + n[1]).Contains("12")), "1.9 lock: nothing personal leaks into a note");
                var F = fake; string err;
                Ok(F.Hello("x", out err) && err == null && F.HelloCalls == 1, "1.9 lock: the fake Hello answers");
                AppLock.Unlocked(); Ok(!AppLock.Locked && c.S.LockExplained && !(bool)c.StatusData(true)["locked"], "1.9 lock: unlocked (and the one-time explanation is marked seen)");
                lock (c.NotifyLog) c.NotifyLog.Clear(); c.Notify("New mail from Sam Lee", "Lunch on Friday?", false);
                lock (c.NotifyLog) Ok(c.NotifyLog[0][1] == "Lunch on Friday?", "1.9 lock: unlocked notes are as before");
                c.S.LockMinutes = 0; AppLock.IdleOverride = () => TimeSpan.FromHours(5); AppLock.Tick(); Ok(!AppLock.Locked, "1.9 lock: Never - idle time doesn't lock");
                c.S.LockOn = false; AppLock.Lock("test"); Ok(!AppLock.Locked, "1.9 lock: the lock off - Lock does nothing");
                c.S.LockOn = true; c.S.LockOnMinimise = false; AppLock.Minimised(); Ok(!AppLock.Locked, "1.9 lock: minimising doesn't lock unless asked");
                c.S.LockOnMinimise = true; AppLock.Minimised(); Ok(AppLock.Locked, "1.9 lock: Lock when minimised");
                AppLock.Unlocked();
                Ok(Cmd190(c, "lock").StartsWith("ok") && AppLock.Locked, "1.9 lock: the pipe's lock command locks (unlocking is only on the lock screen)");
                AppLock.Unlocked(); c.S.LockOn = false; Ok(Cmd190(c, "lock").StartsWith("error"), "1.9 lock: ... and says so when the lock is off");
                var noHello = new FakeVerifier { HelloAnswer = "unavailable", PasswordAnswer = "ok" }; AppLock.Verifier = noHello; AppLock.ResetHelloCache();
                Ok(!AppLock.HelloAvailable() && noHello.Password(null, out err) && noHello.PasswordCalls == 1, "1.9 lock: no Hello - the Windows password (fake) instead");
                Ok(new FakeVerifier { PasswordAnswer = "wrong" }.Password(null, out err) == false && err != null && new FakeVerifier().Password(null, out err) == false && err == null, "1.9 lock: a wrong password says so; Cancel says nothing");
            }
            finally { AppLock.Locked = false; AppLock.IdleOverride = null; AppLock.Verifier = fake; c.S.LockOn = keepOn; c.S.LockMinutes = keepMin; c.S.LockExplained = keepEx; c.S.LockOnMinimise = false; }
        }

        // ---------------- mail merge: how long it takes, in words
        static void MergeTests190()
        {
            Eq("about 15 seconds", MailMerge.Duration(15), "1.9 merge: 3 people at 5 s is about 15 seconds (1.8 said about 1 minute)");
            Eq("about 1 minute", MailMerge.Duration(60), "1.9 merge: one minute");
            Eq("about 4 minutes", MailMerge.Duration(250), "1.9 merge: minutes");
            Eq("about 1 hour", MailMerge.Duration(3600), "1.9 merge: an hour");
            Eq("about 2 hours 5 minutes", MailMerge.Duration(7500), "1.9 merge: hours and minutes");
        }

        // ---------------- Sweep and Ignore, against the local IMAP stand-in
        static void ImapTests190()
        {
            var imap = new FakeImap(); var smtp = new FakeSmtp(); var dir = Path.Combine(Out, "imap190"); Directory.CreateDirectory(dir);
            var me = "alex@example.test"; var t0 = DateTime.Now;
            for (int i = 1; i <= 4; i++) { var ii = i; imap.Add("INBOX", Mail("Deals", "deals@shop.example", me, "Sale " + i, "Offer " + i, m => m.Date = t0.AddDays(-10 + ii), null, "sale" + i + "@shop.example")); }
            imap.Add("INBOX", Mail("Riley", "riley@example.org", me, "Team lunch", "Friday?", null, null, "tl1@example.org"));
            imap.Add("INBOX", Mail("Sam Lee", "sam@example.org", me, "Project", "Notes attached.", null, null, "pr1@example.org"));
            var p = new Profile(); p.Fix(); var S = new MailSettings();
            var acc = new Account { Id = "t19", Email = me, Name = "Alex", Label = "Test", Preset = "custom", ImapHost = "127.0.0.1", ImapPort = imap.Port, ImapSecurity = "none", SmtpHost = "127.0.0.1", SmtpPort = smtp.Port, SmtpSecurity = "none", SendAs = new List<string>() };
            p.Accounts.Add(acc); Secrets.Set("pw:t19", imap.Pass);
            var store = new MailStore(Path.Combine(dir, "cache"));
            var E = new Engine(p, S, store); var newMail = new List<MailItem>(); E.NewMail += l => { lock (newMail) newMail.AddRange(l); };
            try
            {
                E.Start(); var w = E.W("t19");
                Ok(Until(() => w.State == "idle" && store.Items("t19").Count(i => i.Folder == "INBOX") == 6, 15000), "1.9 imap: synced and idling");
                // Sweep: keep only the latest from Deals
                var sw = new Sweep { Id = "sw1", Sender = "deals@shop.example", Name = "Deals", Kind = "latest", Action = "archive", On = true };
                Eq("Keep only the latest email from deals@shop.example (the rest to the archive)", Engine.SweepText(sw), "1.9 sweep: says what it does");
                Eq(3, E.SweepTargets(sw, DateTime.Now).Count, "1.9 sweep: the 3 older ones would move");
                var old = new Sweep { Sender = "deals@shop.example", Kind = "older", Days = 8, Action = "trash", On = true };
                Eq(2, E.SweepTargets(old, DateTime.Now).Count, "1.9 sweep: older than 8 days - 2 of them");
                lock (p) p.Sweeps.Add(sw);
                var run = E.RunSweeps(new List<Sweep> { sw }, "test", DateTime.Now);
                Ok(run.Error == null && run.Count == 3 && run.Lines.Count == 1 && run.Lines[0].StartsWith("3 - Keep only the latest"), "1.9 sweep: ran - 3 moved: " + (run.Error ?? string.Join("; ", run.Lines)));
                Ok(Until(() => imap.Subjects("INBOX").Count(x => x.StartsWith("Sale")) == 1 && imap.Subjects("INBOX").Contains("Sale 4") && imap.Subjects("Archive").Count(x => x.StartsWith("Sale")) == 3, 10000), "1.9 sweep: on the server - the latest stays, the rest archived");
                Ok(E.LastSweepRun() == run && p.SweepsRan == DateTime.Now.ToString("yyyy-MM-dd"), "1.9 sweep: the run is remembered (for Undo and once a day)");
                Ok(E.CanUndoSweep(run, DateTime.Now.AddHours(23)) && !E.CanUndoSweep(run, DateTime.Now.AddHours(25)), "1.9 sweep: Undo for 24 hours");
                Ok(E.UndoSweep(run) == null && run.Undone && !E.CanUndoSweep(run, DateTime.Now), "1.9 sweep: Undo");
                Ok(Until(() => imap.Subjects("INBOX").Count(x => x.StartsWith("Sale")) == 4 && imap.Subjects("Archive").Count(x => x.StartsWith("Sale")) == 0, 10000), "1.9 sweep: Undo puts them back in the inbox");
                var none = E.RunSweeps(new List<Sweep> { new Sweep { Sender = "nobody@x.example", Kind = "all", Action = "archive", On = true } }, "test", DateTime.Now);
                Ok(none.Count == 0 && E.LastSweepRun() == run, "1.9 sweep: a run that moves nothing isn't logged");
                // Sweep: everything from a sender, now and on arrival
                lock (p) p.Sweeps.Add(new Sweep { Id = "sw2", Sender = "promo@ads.example", Kind = "all", Action = "trash", On = true });
                imap.Add("INBOX", Mail("Promo", "promo@ads.example", me, "Big promo", "Buy now", null, null, "promo1@ads.example"));
                Ok(Until(() => imap.Find("Trash", "Big promo") != null && imap.Find("INBOX", "Big promo") == null, 15000), "1.9 sweep: a \"move all\" sender's new mail goes on arrival (here to Trash)");
                // the "keep only the latest" sender's new mail marks it to run soon
                imap.Add("INBOX", Mail("Deals", "deals@shop.example", me, "Sale 5", "Offer 5", null, null, "sale5@shop.example"));
                Ok(Until(() => { lock (E.SweepSoon) return E.SweepSoon.Contains("sw1"); }, 15000), "1.9 sweep: new mail from a \"keep only the latest\" sender queues that sweep to run soon");
                // Ignore: the conversation to Trash, and later replies too
                var lunch = Until(() => store.Items("t19").Any(i => i.Subject == "Team lunch"), 5000) ? store.Items("t19").Where(i => i.Subject == "Team lunch").ToList() : new List<MailItem>();
                Ok(!E.IsIgnored(lunch), "1.9 ignore: not ignored to start with");
                string ierr; var n = E.Ignore(lunch, out ierr);
                Ok(n == 1 && ierr == null && E.IsIgnored(lunch), "1.9 ignore: ignored - 1 moved to Trash");
                Ok(Until(() => imap.Find("Trash", "Team lunch") != null && imap.Find("INBOX", "Team lunch") == null, 10000), "1.9 ignore: on the server it's in Trash");
                lock (newMail) newMail.Clear();
                imap.Add("INBOX", Mail("Riley", "riley@example.org", me, "Re: Team lunch", "Pizza?", m => m.InReplyTo = "tl1@example.org", null, "tl2@example.org"));
                imap.Add("INBOX", Mail("Sam Lee", "sam@example.org", me, "Re: Project", "More notes.", m => m.InReplyTo = "pr1@example.org", null, "pr2@example.org"));
                Ok(Until(() => { var x = imap.Find("Trash", "Re: Team lunch"); return x != null && x.Flags.Contains("\\Seen") && imap.Find("INBOX", "Re: Team lunch") == null; }, 15000), "1.9 ignore: a new reply goes straight to Trash, read");
                Ok(Until(() => { lock (newMail) return newMail.Any(i => i.Subject == "Re: Project"); }, 10000), "1.9 ignore: other mail arrives as usual");
                lock (newMail) Ok(!newMail.Any(i => i.Subject == "Re: Team lunch"), "1.9 ignore: no note for the ignored reply");
                var marks = E.IgnoredList(); Ok(marks.Count == 1 && marks[0].Subject == "Team lunch" && marks[0].Ids.Contains("tl2@example.org"), "1.9 ignore: listed (Settings > Inbox), the reply remembered with it");
                Ok(E.StopIgnoring(marks[0]) == null && E.IgnoredList().Count == 0 && !E.IsIgnored(lunch), "1.9 ignore: Stop ignoring (from the list - Trash isn't kept on this PC)");
                Ok(Until(() => imap.Subjects("INBOX").Count(x => x.EndsWith("Team lunch")) == 2 && imap.Find("Trash", "Team lunch") == null, 10000), "1.9 ignore: Stop ignoring brings the conversation back to the inbox");
            }
            finally { E.StopAll(); imap.Stop(); smtp.Stop(); Secrets.RemoveAccount("t19"); }
        }

        // ---------------- start-up: the real exe, headless, on files written the way 1.0 - 1.7 wrote them (the 1.8.1 crash)
        static void StartupTests190()
        {
            var exe = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(Run).Assembly.Location), "..", "HallowEmail.exe"));
            var acc = "{\"Id\":\"o1\",\"Email\":\"alex@example.test\",\"Name\":\"Alex Rivera\",\"Label\":\"Home\",\"Preset\":\"custom\",\"ImapHost\":\"127.0.0.1\",\"ImapPort\":1,\"ImapSecurity\":\"none\",\"SmtpHost\":\"127.0.0.1\",\"SmtpPort\":1,\"SmtpSecurity\":\"none\",\"UserName\":\"alex@example.test\",\"Auth\":\"password\",\"Signature\":\"Alex\\nSent from my PC\"}";
            var shapes = new[] {
                new[] { "1.0", "{\"Accounts\":[" + acc + "],\"Rules\":[],\"Outbox\":[]}", "{\"UndoSeconds\":5,\"Look\":\"dark\"}", null },
                new[] { "1.3", "{\"Accounts\":[" + acc + "],\"Rules\":[{\"Id\":\"r1\",\"Name\":\"Old\",\"Label\":\"Work\",\"On\":true}],\"Templates\":[{\"Id\":\"t1\",\"Name\":\"Thanks\",\"Text\":\"Thanks!\"}],\"Contacts\":[{\"Id\":\"c1\",\"Name\":\"Sam Lee\",\"Emails\":[\"sam@example.org\"]}]}", "{\"UndoSeconds\":10,\"Look\":\"light\",\"NotifyPeople\":false}", "cancel" },
                new[] { "1.5", "{\"Accounts\":[" + acc + "],\"Pinned\":[{\"Account\":\"o1\",\"Thread\":\"t1\",\"Ids\":[\"a@example.test\"]}],\"Muted\":[{\"Account\":\"o1\",\"Thread\":\"t2\"}],\"Contacts\":[{\"Id\":\"c1\",\"Name\":\"Sam Lee\",\"Emails\":[\"sam@example.org\"],\"Sent\":3}],\"ContactsBuilt\":true}", "{\"UndoSeconds\":10,\"SpamFilter\":false}", null },
                new[] { "1.7", "{\"Accounts\":[" + acc + "],\"Groups\":[{\"Id\":\"g1\",\"Name\":\"Team\"}],\"Contacts\":[{\"Id\":\"c1\",\"Name\":\"Sam Lee\",\"Emails\":[\"sam@example.org\"]}],\"ContactsBuilt\":true,\"Muted\":[],\"Pinned\":[]}", "{\"UndoSeconds\":10,\"ReadingPane\":\"bottom\",\"Density\":\"compact\",\"ReadReceipts\":\"never\"}", "ok" } };
            foreach (var sh in shapes)
            {
                var v = sh[0]; var env = Path.Combine(Out, "start190-" + v); if (Directory.Exists(env)) Directory.Delete(env, true); Directory.CreateDirectory(env);
                var keepDir = MailSettings.OverrideDir; MailSettings.OverrideDir = env; Vault.ResetKeyForTests();
                try { Vault.WriteFile(Path.Combine(env, "profile.bin"), Encoding.UTF8.GetBytes(sh[1])); File.WriteAllText(Path.Combine(env, "settings.json"), sh[2]); }
                finally { MailSettings.OverrideDir = keepDir; Vault.ResetKeyForTests(); }
                for (int pass = 1; pass <= 2; pass++)
                {
                    var psi = new ProcessStartInfo(exe, "--tray") { UseShellExecute = false, CreateNoWindow = true };
                    psi.EnvironmentVariables["HALLOW_EMAIL_TESTDIR"] = env; psi.EnvironmentVariables["HALLOW_EMAIL_HEADLESS"] = "1";
                    if (sh[3] != null) psi.EnvironmentVariables["HALLOW_EMAIL_LOCK_STUB"] = sh[3];
                    var app = Process.Start(psi); Children.Add(app);
                    try
                    {
                        string ping = null;
                        Ok(Until(() => (ping = Cmd(exe, env, "ping")).StartsWith("0 ok"), 20000) && !app.HasExited, "1.9 start-up: " + v + " files (start " + pass + ") - Program.Main and the Controller start: " + ping);
                        var st = Cmd(exe, env, "status");
                        bool wantLocked = sh[3] != null;
                        Ok(st.Contains("\"locked\":" + (wantLocked ? "true" : "false")) && st.Contains("\"lockOn\":true") && st.Contains("\"repeating\":0"), "1.9 start-up: " + v + " (start " + pass + ") status - " + (wantLocked ? "opens locked" : "test runs open unlocked") + ", the lock on");
                        Ok(Cmd(exe, env, "lock").StartsWith("0 ok") && Cmd(exe, env, "status").Contains("\"locked\":true"), "1.9 start-up: " + v + " (start " + pass + ") Lock now works");
                        Ok(Cmd(exe, env, "quit").StartsWith("0 ok") && app.WaitForExit(10000), "1.9 start-up: " + v + " (start " + pass + ") quits cleanly");
                        Ok(!Directory.Exists(Path.Combine(env, "crashes")) || Directory.GetFiles(Path.Combine(env, "crashes")).Length == 0, "1.9 start-up: " + v + " (start " + pass + ") no crash report");
                    }
                    finally { try { if (!app.HasExited) app.Kill(); } catch { } }
                }
                MailSettings.OverrideDir = env; Vault.ResetKeyForTests();
                try
                {
                    var pr = Profile.Load(); var sv = MailSettings.Load();
                    Ok(pr.Accounts.Count == 1 && pr.SignaturesMoved && pr.Signatures.Count == 1 && pr.Accounts[0].SigNew == pr.Signatures[0].Id && pr.Signatures[0].Text == "Alex\nSent from my PC", "1.9 start-up: " + v + " profile saved and reloaded as 1.9 (signature moved, account kept)");
                    Ok(sv.LockOn && sv.LockMinutes == 15 && sv.Focused, "1.9 start-up: " + v + " settings reload with the 1.9 defaults");
                }
                finally { MailSettings.OverrideDir = keepDir; Vault.ResetKeyForTests(); }
            }
        }
    }
}
