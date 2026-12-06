// Hallow Email 1.9 - the --snap pictures for smart cards (Deliveries & trips), online meetings, VIPs and Focused / Other, Sweep,
// Ignore, repeating email and Scheduled, read aloud and focus reading, signatures and the lock screen. Made-up data only, never the
// network, never the speakers or the real Windows Hello / password prompt; everything added is taken away again.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MimeKit;

namespace HallowEmail
{
    public static class Snap190
    {
        static MailItem Put(Controller c, string acc, string fromName, string from, string subject, string text, string html, double hours, string id = null, string inReplyTo = null)
        {
            var m = new MimeMessage(); m.From.Add(new MailboxAddress(fromName, from)); m.To.Add(new MailboxAddress("Alex Rivera", acc == "acc1" ? "alex.rivera@example.com" : "alex@northwind.example"));
            m.Subject = subject; m.Date = new DateTimeOffset(SnapShots.Now.AddHours(-hours)); m.MessageId = id ?? "snap190-" + subject.GetHashCode().ToString("x") + "@example.com"; if (inReplyTo != null) m.InReplyTo = inReplyTo;
            var b = new BodyBuilder { TextBody = text }; if (html != null) b.HtmlBody = html; m.Body = b.ToMessageBody();
            byte[] raw; using (var ms = new MemoryStream()) { m.WriteTo(ms); raw = ms.ToArray(); }
            var idx = c.Store.Index(acc); FolderInfo fi; lock (c.Store.Lock) fi = idx.Folders.First(f => f.Role == "inbox");
            var it = Parse.Item(acc, fi, new MailKit.UniqueId(1, (uint)(9000 + Math.Abs(subject.GetHashCode() % 900))), MailKit.MessageFlags.None, m.Headers, raw.Length, null);
            it.Category = "people"; it.Classified = true; it.Screened = false; it.Seen = false; it.BodyCached = true;
            c.Store.Put(it); c.Store.PutBody(it, raw); try { var v = Parse.Body(raw); it.Text = v.Text; it.Preview = Parse.Preview(v.Text ?? ""); c.Store.Put(it); } catch { }
            return it;
        }
        static void Open(MainWindow w, string subject)
        {
            var cv = w.Conversations().FirstOrDefault(x => x.Items.Any(i => i.Subject == subject));
            if (cv != null) w.Open(cv.Items.First(i => i.Subject == subject), cv);
        }
        static void Click(ToggleButton b) { if (b == null) return; b.IsChecked = true; b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }

        public static void Shots(Controller c, MainWindow w, Func<string, string> F)
        {
            var p = c.P; var acc1 = p.Accounts.First(a => a.Id == "acc1"); var acc2 = p.Accounts.First(a => a.Id == "acc2");
            Action<string> shot = n => Snap.Save(w, F(n), 1360, 840); Action<string> narrow = n => Snap.Save(w, F(n), 1000, 640);
            var made = new List<MailItem>(); var keepAuto = Dialogs.AutoAnswer;
            var keepVips = p.Vips.ToList(); var keepSweeps = p.Sweeps.ToList(); var keepRuns = p.SweepRuns.ToList(); var keepRepeats = p.Repeats.ToList(); var keepOutbox = p.Outbox.ToList(); var keepIgnored = p.Ignored.ToList();
            var keepSigs = p.Signatures.ToList(); var keepSig1 = new[] { acc1.SigNew, acc1.SigReply, acc1.Signature }; var keepCards = p.Cards.ToDictionary(kv => kv.Key, kv => kv.Value); var keepMoves = p.FocusMoves.ToDictionary(kv => kv.Key, kv => kv.Value);
            var keepVer = AppLock.Verifier; var keepExplained = c.S.LockExplained; var keepContent = w.Content; var cs = Cal.Current; var addedEvents = new List<CalEvent>();
            try
            {
                // ---- smart cards in the reader, and Deliveries & trips
                var flightHtml = "<html><head><script type=\"application/ld+json\">{\"@context\":\"http://schema.org\",\"@type\":\"FlightReservation\",\"reservationNumber\":\"RXJ34P\",\"reservationFor\":{\"@type\":\"Flight\",\"flightNumber\":\"117\",\"airline\":{\"@type\":\"Airline\",\"name\":\"Example Air\",\"iataCode\":\"EX\"},"
                    + "\"departureAirport\":{\"@type\":\"Airport\",\"name\":\"London Heathrow\",\"iataCode\":\"LHR\"},\"departureTime\":\"2026-12-10T08:15:00+00:00\",\"arrivalAirport\":{\"@type\":\"Airport\",\"name\":\"New York JFK\",\"iataCode\":\"JFK\"},\"arrivalTime\":\"2026-12-10T11:20:00-05:00\"}}</script></head>"
                    + "<body><p>Hi Alex,</p><p>Thanks for booking with Example Air. Your flight EX 117 from London Heathrow to New York JFK is confirmed. Booking reference RXJ34P.</p><p>Have a good trip!</p></body></html>";
                made.Add(Put(c, "acc1", "Example Air", "bookings@air.example", "Your flight to New York - RXJ34P", "Your flight EX 117 is confirmed. Booking reference RXJ34P.", flightHtml, 0.2));
                var hotelHtml = "<html><head><script type=\"application/ld+json\">{\"@context\":\"http://schema.org\",\"@type\":\"LodgingReservation\",\"reservationNumber\":\"H-4471\",\"reservationFor\":{\"@type\":\"LodgingBusiness\",\"name\":\"Harbour Hotel\",\"address\":{\"@type\":\"PostalAddress\",\"streetAddress\":\"12 Pier Road\",\"addressLocality\":\"Brooklyn\"}},\"checkinDate\":\"2026-12-10\",\"checkoutDate\":\"2026-12-14\"}</script></head><body><p>Your stay at Harbour Hotel is booked.</p></body></html>";
                made.Add(Put(c, "acc1", "Harbour Hotel", "stay@hotel.example", "Booking confirmed: Harbour Hotel", "Your stay is booked.", hotelHtml, 26));
                made.Add(Put(c, "acc1", "Trail Outfitters", "orders@outfitters.example", "Your order has been dispatched", "Good news - your order (hiking boots) has been dispatched with Royal Mail.\n\nTracking number: RR123456785GB\n\nTrail Outfitters", null, 5));
                var billHtml = "<html><body><div itemscope itemtype=\"http://schema.org/Invoice\"><span itemprop=\"provider\" itemscope itemtype=\"http://schema.org/Organization\"><span itemprop=\"name\">Example Power</span></span><meta itemprop=\"paymentDueDate\" content=\"2026-12-01\"><span itemprop=\"totalPaymentDue\" itemscope itemtype=\"http://schema.org/PriceSpecification\"><meta itemprop=\"price\" content=\"84.50\"><meta itemprop=\"priceCurrency\" content=\"GBP\"></span><link itemprop=\"paymentStatus\" href=\"http://schema.org/PaymentDue\"><p>Your November bill is ready: 84.50 GBP, due 1 December.</p></div></body></html>";
                made.Add(Put(c, "acc2", "Example Power", "bills@power.example", "Your November bill", "Your November bill is ready.", billHtml, 30));
                var tix = "<html><body><div itemscope itemtype=\"http://schema.org/EventReservation\"><meta itemprop=\"reservationNumber\" content=\"T-77\"><div itemprop=\"reservationFor\" itemscope itemtype=\"http://schema.org/Event\"><p><span itemprop=\"name\">Jazz Night</span></p><meta itemprop=\"startDate\" content=\"2026-11-28T19:30:00\"><div itemprop=\"location\" itemscope itemtype=\"http://schema.org/Place\"><span itemprop=\"name\">The Blue Room</span></div></div></div></body></html>";
                made.Add(Put(c, "acc1", "Blue Room Tickets", "tickets@blueroom.example", "Your tickets: Jazz Night", "Two tickets for Jazz Night.", tix, 50));
                w.Tab = "all"; w.Show("inbox"); Open(w, "Your flight to New York - RXJ34P"); shot("cards-flight"); narrow("cards-flight-narrow");
                Open(w, "Your order has been dispatched"); shot("cards-parcel");
                Open(w, "Your November bill"); shot("cards-bill");
                w.Show("trips"); shot("deliveries-trips"); narrow("deliveries-trips-narrow");

                // ---- VIPs and Focused / Other
                Vips.Toggle(p, "sam@example.org"); Vips.Toggle(p, "mum@example.net");
                w.Show("vip"); shot("vip-view"); narrow("vip-view-narrow");
                w.Tab = "people"; w.FocusTab = "focused"; w.Show("inbox"); var cvs = w.Conversations(); if (cvs.Count > 0) w.Open(cvs[0].Items[0], cvs[0]); shot("focused-inbox"); narrow("focused-inbox-narrow");
                w.FocusTab = "other"; w.Show("inbox"); cvs = w.Conversations(); if (cvs.Count > 0) w.Open(cvs[0].Items[0], cvs[0]); shot("focused-other");
                w.FocusTab = "focused"; w.Tab = "all";

                // ---- Sweep: the dialog, Settings > Rules > Sweeps
                var deals = Enumerable.Range(1, 4).Select(i => Put(c, "acc1", "Deals Daily", "deals@shop.example", "Today's deals #" + i, "Big savings today.", null, 24 * i)).ToList(); made.AddRange(deals);
                var sd = new SweepDialog(w, "deals@shop.example", "Deals Daily", "acc1") { SnapItems = deals }; sd.Build(); Snap.Save(sd.Win, F("dialog-sweep"), 500, 0);
                var sd2 = new SweepDialog(w, "deals@shop.example", "Deals Daily", "acc1") { SnapItems = deals, Kind = "older", Action = "move", Folder = "Receipts", Days = 30 }; sd2.Build(); Snap.Save(sd2.Win, F("dialog-sweep-narrow"), 420, 0);
                lock (p)
                {
                    p.Sweeps.Add(new Sweep { Id = "sw1", Sender = "deals@shop.example", Name = "Deals Daily", Account = "acc1", Kind = "latest", Action = "archive", On = true, Created = SnapShots.Now.AddDays(-5).ToString("s") });
                    p.Sweeps.Add(new Sweep { Id = "sw2", Sender = "news@paper.example", Name = "The Paper", Kind = "older", Days = 10, Action = "trash", On = true, Created = SnapShots.Now.AddDays(-9).ToString("s") });
                    p.Sweeps.Add(new Sweep { Id = "sw3", Sender = "promo@ads.example", Name = "Promo", Kind = "all", Action = "move", Folder = "Receipts", On = false, Created = SnapShots.Now.AddDays(-20).ToString("s") });
                    var run = new SweepRun { Id = "r1", When = SnapShots.Now.AddHours(-2).ToString("s"), Why = "daily" }; run.Lines.Add("3 - Keep only the latest email from deals@shop.example (the rest to the archive)");
                    for (int i = 0; i < 3; i++) run.Moves.Add(new SweepMove { Account = "acc1", From = "INBOX", To = "Archive", MessageId = "x" + i, OldUid = (uint)i + 1, NewUid = (uint)i + 50 });
                    p.SweepRuns.Insert(0, run);
                }
                w.Show("rules"); Snap.Save(w, F("rules-sweeps-full"), 1360, 0); Snap.Save(w, F("rules-sweeps-narrow-full"), 1000, 0);

                // ---- Ignore: the question, the bar in the reader, Settings > Inbox
                var lunch = Put(c, "acc2", "Jordan Blake", "jordan@northwind.example", "Reply-all: office party playlist", "Adding my favourites to the list...", null, 3, "party1@northwind.example"); made.Add(lunch);
                Snap.Save(Dialogs.ConfirmWindow("Ignore this conversation?", "\"Reply-all: office party playlist\" (1 message) goes to Trash, and so will every new reply to it - read, without a note.\n\nTo undo it: Settings > Inbox > Ignored conversations > Stop ignoring.", "Ignore", true, null), F("dialog-ignore"), 520, 0);
                lock (p) { var mk = Engine.MarkOf(new List<MailItem> { lunch }); mk.Subject = "Reply-all: office party playlist"; p.Ignored.Add(mk); }
                w.Show("inbox"); Open(w, "Reply-all: office party playlist"); shot("ignored-reader");

                // ---- Settings: Inbox (Focused, VIPs, ignored conversations) and Privacy (the lock)
                w.Show("settings"); Snap.Save(w, F("settings-190-full"), 1360, 0); Snap.Save(w, F("settings-190-narrow-full"), 1000, 0);

                // ---- repeating email: the dialog, the Scheduled page, the overdue question
                var rd = new RepeatDialog(w, "team@northwind.example", null); Snap.Save(rd.Win, F("dialog-repeat"), 480, 0);
                var rd2 = new RepeatDialog(w, "team@northwind.example", null) { Freq = "days", Every = 3, Ends = "count", Count = 6 }; rd2.Build(); Snap.Save(rd2.Win, F("dialog-repeat-narrow"), 400, 0);
                var msg = new MimeMessage(); msg.From.Add(new MailboxAddress("Alex Rivera", "alex@northwind.example")); msg.To.Add(new MailboxAddress("Team", "team@northwind.example")); msg.Subject = "Weekly status - please send yours by Friday"; msg.Body = new TextPart("plain") { Text = "Hi all,\n\nPlease send your status by Friday.\n\nAlex" };
                var mon = SnapShots.Now.Date; while (mon.DayOfWeek != DayOfWeek.Monday) mon = mon.AddDays(1);
                var rep = Repeats.Make(acc2, msg, "week", 1, mon.AddHours(9), null, 0); rep.Index = 0;
                var msg2 = new MimeMessage(); msg2.From.Add(new MailboxAddress("Alex Rivera", "alex.rivera@example.com")); msg2.To.Add(new MailboxAddress("Mum", "mum@example.net")); msg2.Subject = "Monthly photos"; msg2.Body = new TextPart("plain") { Text = "Photos from this month attached." };
                var rep2 = Repeats.Make(acc1, msg2, "month", 1, SnapShots.Now.Date.AddDays(10).AddHours(18), SnapShots.Now.AddMonths(6).ToString("yyyy-MM-dd"), 0);
                var later = new Queued { Id = "snaplater", Account = "acc2", SendAt = SnapShots.Now.Date.AddDays(1).AddHours(8).ToString("o"), Subject = "Harbour project - draft plan", To = "priya@northwind.example", Undoable = false, Mime = Convert.ToBase64String(new byte[] { 32 }) };
                lock (p) { p.Repeats.Add(rep); p.Repeats.Add(rep2); p.Outbox.Add(later); }
                w.Show("scheduled"); shot("scheduled"); narrow("scheduled-narrow");
                Snap.Save(Dialogs.ConfirmWindow("Join the Teams meeting?", "It opens in your web browser (which may hand it to the Teams app):\nhttps://teams.microsoft.com/l/meetup-join/19%3ameeting_example%40thread.v2/0", "Join", false, null), F("dialog-join"), 520, 0);

                // ---- online meetings: Next up, the heads-up, the event editor
                if (cs != null)
                {
                    var soon = new CalEvent { Summary = "Design review", CalendarId = "c-work", StartWall = SnapShots.Now.AddMinutes(8), EndWall = SnapShots.Now.AddMinutes(53), Reminders = new List<int> { 10 },
                        OnlineUrl = "https://teams.microsoft.com/l/meetup-join/19%3ameeting_example%40thread.v2/0", OnlineProvider = "Teams" };
                    var later2 = new CalEvent { Summary = "1:1 with Priya", CalendarId = "c-work", StartWall = SnapShots.Now.AddHours(2), EndWall = SnapShots.Now.AddHours(2.5), Reminders = new List<int>(), Description = "Video: https://meet.google.com/abc-defg-hij" };
                    cs.Add(soon); cs.Add(later2); addedEvents.Add(soon); addedEvents.Add(later2);
                    w.Show("inbox"); shot("nextup-join"); narrow("nextup-join-narrow");
                    EventEditor.Form f1; var ed1 = EventEditor.Make(w, cs, null, soon, out f1); Snap.Save(ed1, F("dialog-event-online-existing"), 560, 0);
                    lock (cs.Lock) { var g = cs.Data.Calendars.FirstOrDefault(x => x.Id == "c-personal"); if (g != null) g.OnlineProviders = new List<string> { "hangoutsMeet" }; }
                    var fresh = new CalEvent { Summary = "Planning", CalendarId = "c-personal", StartWall = SnapShots.Now.Date.AddDays(2).AddHours(11), EndWall = SnapShots.Now.Date.AddDays(2).AddHours(12), Reminders = new List<int> { 10 } };
                    EventEditor.Form f2; var ed2 = EventEditor.Make(w, cs, null, fresh, out f2); Click(f2.Online); Snap.Save(ed2, F("dialog-event-online-meet"), 560, 0);
                    var fresh2 = new CalEvent { Summary = "Club call", CalendarId = "c-work", StartWall = SnapShots.Now.Date.AddDays(3).AddHours(19), EndWall = SnapShots.Now.Date.AddDays(3).AddHours(20), Reminders = new List<int>() };
                    EventEditor.Form f3; var ed3 = EventEditor.Make(w, cs, null, fresh2, out f3); Click(f3.Online); if (f3.OnlineLink != null) f3.OnlineLink.Text = "https://example.zoom.us/j/1234567890"; Snap.Save(ed3, F("dialog-event-online-link-narrow"), 440, 0);
                }

                // ---- read aloud (the panel only - nothing is spoken) and focus reading
                var long_ = Put(c, "acc2", "Priya Shah", "priya@northwind.example", "Harbour project - notes from today", "Hi Alex,\n\nThanks for a great session today. Here are the main points we agreed.\n\nThe first phase starts in January. Sam will lead the design work, and Riley will handle the budget. We meet again on the 3rd to check progress.\n\nCould you send the updated plan by Friday? Let me know if anything is missing.\n\nThanks,\nPriya\n\n-- \nPriya Shah, Design lead", null, 0.1); made.Add(long_);
                w.Show("inbox"); Open(w, "Harbour project - notes from today");
                var body = Parse.Body(c.Store.Body(long_));
                ReadAloud.Current = new ReadSession(c.S, long_.Key, ReadAloud.Sentences(ReadAloud.NewPart(body))) { Index = 2, State = "paused" };
                if (w.Reader != null) w.Reader.Refresh(); shot("read-aloud"); narrow("read-aloud-narrow");
                ReadAloud.Current = null; if (w.Reader != null) w.Reader.Refresh();
                FocusReader.Open(w, long_, body); shot("focus-reading"); narrow("focus-reading-narrow"); FocusReader.Exit();

                // ---- signatures: the manager, the editor, the compose picker
                var work = new SigDef { Id = "snap-sig-w", Account = "acc1", Name = "Work", Text = "Alex Rivera\nProject lead, Northwind\n+44 20 7946 0000", Html = "<p><b>Alex Rivera</b><br>Project lead, Northwind<br>+44 20 7946 0000</p>" };
                var shortSig = new SigDef { Id = "snap-sig-s", Account = "acc1", Name = "Short", Text = "Alex" };
                Signatures190.AddImage(work, "logo.png", SnapLogo());
                lock (p) { p.Signatures.RemoveAll(x => x.Account == "acc1"); p.Signatures.Add(work); p.Signatures.Add(shortSig); } acc1.SigNew = work.Id; acc1.SigReply = shortSig.Id;
                Snap.Save(SignaturesUi.ManageWindow(c, w, acc1), F("dialog-signatures"), 520, 0); Snap.Save(SignaturesUi.ManageWindow(c, w, acc1), F("dialog-signatures-narrow"), 420, 0);
                Snap.Save(SignaturesUi.EditorWindow(c, w, acc1, work, null), F("dialog-signature-editor"), 620, 0); Snap.Save(SignaturesUi.EditorWindow(c, w, acc1, shortSig, null), F("dialog-signature-editor-narrow"), 480, 0);
                var st = new ComposeState { Account = "acc1", To = "sam@example.org", Subject = "Saturday hike", Text = "Hi Sam,\n\nAre we still on for Saturday?\n\n" + Signatures190.TextOf(work) };
                Snap.Save(new ComposeWindow(c, st), F("compose-repeat-signature"), 900, 620);

                // ---- the lock screen (a fake verifier - nothing real is asked)
                AppLock.Verifier = new FakeVerifier { HelloAnswer = "ok" }; AppLock.ResetHelloCache(); AppLock.Locked = true; AppLock.Message = null; c.S.LockExplained = false;
                w.Content = new LockHost(w); shot("lock-hello"); narrow("lock-hello-narrow");
                c.S.LockExplained = true; AppLock.Message = "Windows Hello didn't confirm it's you."; w.Content = new LockHost(w); shot("lock-hello-failed");
                AppLock.Verifier = new FakeVerifier { HelloAnswer = "unavailable" }; AppLock.ResetHelloCache(); AppLock.Message = null; w.Content = new LockHost(w); shot("lock-password"); narrow("lock-password-narrow");
            }
            finally
            {
                AppLock.Locked = false; AppLock.Message = null; AppLock.Verifier = keepVer; AppLock.ResetHelloCache(); c.S.LockExplained = keepExplained; w.Content = keepContent;
                ReadAloud.Current = null; if (FocusReader.Active) FocusReader.Exit(); Dialogs.AutoAnswer = keepAuto;
                foreach (var m in made) { c.Store.Remove(m.Account, x => x.Key == m.Key); }
                if (cs != null) lock (cs.Lock) { foreach (var e in addedEvents) cs.Data.Events.Remove(e); var g = cs.Data.Calendars.FirstOrDefault(x => x.Id == "c-personal"); if (g != null) g.OnlineProviders = null; }
                lock (p)
                {
                    p.Vips.Clear(); p.Vips.AddRange(keepVips); p.Sweeps.Clear(); p.Sweeps.AddRange(keepSweeps); p.SweepRuns.Clear(); p.SweepRuns.AddRange(keepRuns); p.Repeats.Clear(); p.Repeats.AddRange(keepRepeats);
                    p.Outbox.Clear(); p.Outbox.AddRange(keepOutbox); p.Ignored.Clear(); p.Ignored.AddRange(keepIgnored); p.Signatures.Clear(); p.Signatures.AddRange(keepSigs);
                    p.Cards.Clear(); foreach (var kv in keepCards) p.Cards[kv.Key] = kv.Value; p.FocusMoves.Clear(); foreach (var kv in keepMoves) p.FocusMoves[kv.Key] = kv.Value;
                }
                acc1.SigNew = keepSig1[0]; acc1.SigReply = keepSig1[1]; acc1.Signature = keepSig1[2];
                w.Tab = "people"; w.FocusTab = "focused"; w.Show("inbox");
            }
        }
        // a small made-up logo (a rounded square in the accent colour), drawn here - no file
        static byte[] SnapLogo()
        {
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRoundedRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4F, 0x8E, 0xF7)), null, new Rect(0, 0, 96, 32), 6, 6);
                var ft = new System.Windows.Media.FormattedText("NORTHWIND", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new System.Windows.Media.Typeface("Segoe UI Semibold"), 13, System.Windows.Media.Brushes.White);
                dc.DrawText(ft, new Point((96 - ft.Width) / 2, (32 - ft.Height) / 2));
            }
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(96, 32, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bmp.Render(dv);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using (var ms = new MemoryStream()) { enc.Save(ms); return ms.ToArray(); }
        }
    }
}
