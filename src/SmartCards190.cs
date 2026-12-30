// Hallow Email 1.9 - smart cards from mail, offline: schema.org markup the sender put in the mail (JSON-LD and microdata - ParcelDelivery,
// FlightReservation, LodgingReservation, EventReservation, RentalCarReservation, FoodEstablishmentReservation, Invoice) and careful
// patterns for the common carriers' tracking numbers (UPS, FedEx, DHL, USPS, Royal Mail, DPD, Evri, Amazon - with their check digits
// where the format has one, and the carrier's name in the mail). Nothing is looked up on the network: a card only shows fields that
// are actually in the mail, and "Open tracking page" opens the carrier's https page in your browser only after showing the address.
// "Add to calendar" puts a flight, stay, booking or event on your calendar (times converted from the offset the mail gives); "Make a
// task" turns a bill with a due date into a task. The Deliveries & trips view lists what's coming up.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HallowEmail
{
    [DataContract]
    public class SmartCard
    {
        [DataMember] public string Kind;        // parcel, flight, hotel, event, car, food, invoice
        [DataMember] public string Source;      // "schema.org" or "pattern"
        [DataMember] public string Name;        // merchant / airline / hotel / venue / restaurant / rental company / who the bill is from
        [DataMember] public string Title;       // what it is (the item shipped, the event's name, "Flight BA 117")
        [DataMember] public string Status;      // parcel status in plain words, an invoice's payment status
        [DataMember] public string Carrier, Tracking, TrackUrl;
        [DataMember] public string Start, End;  // as written in the mail: ISO date or date-time, maybe with an offset
        [DataMember] public string From, To;    // airports / pick-up and drop-off places
        [DataMember] public string Where;       // address or place
        [DataMember] public string Number;      // reservation / booking / invoice number
        [DataMember] public string Amount, Currency, Due;
        [DataMember] public string Party;       // food: party size
        [DataMember] public string MailKey, Subject, Sender, MailWhen;
        public string Id { get { return (MailKey ?? "") + "|" + Kind + "|" + (Tracking ?? Number ?? Start ?? Title ?? ""); } }
    }

    public static class SmartCards
    {
        public static Action<string> Launch = u => Process.Start(new ProcessStartInfo(u) { UseShellExecute = true });   // tests replace it

        // ---------------- reading a message
        public static List<SmartCard> Find(BodyView v, MailItem m)
        {
            var l = new List<SmartCard>();
            if (v == null) return l;
            try { if (!string.IsNullOrEmpty(v.Html)) { foreach (var o in JsonLd(v.Html)) Map(o, l); foreach (var o in Microdata(v.Html)) Map(o, l); } } catch { }
            var text = v.Text ?? (v.Html != null ? Privacy.ToText(v.Html) : "");
            try { foreach (var t in Tracking(text + "\n" + (m == null ? "" : m.Subject ?? ""))) if (!l.Any(x => x.Tracking != null && x.Tracking.Replace(" ", "") == t.Tracking)) l.Add(t); } catch { }
            foreach (var c in l)
            {
                if (m != null) { c.MailKey = m.Key; c.Subject = m.Subject; c.Sender = m.Sender; c.MailWhen = m.Date; }
                if (c.Kind == "parcel" && c.Status == null) c.Status = StatusFromText(text);
                if (c.Kind == "parcel" && c.Name == null && m != null && c.Source == "pattern") c.Name = m.Sender;   // who the mail is from - shown as "from"
                if (c.TrackUrl != null && !c.TrackUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) c.TrackUrl = null;
                if (c.TrackUrl == null && c.Tracking != null) c.TrackUrl = CarrierUrl(c.Carrier, c.Tracking);
            }
            return l.GroupBy(c => c.Id).Select(g => g.First()).Take(6).ToList();
        }
        // the cards for a message (cached in the encrypted profile so the Deliveries & trips view doesn't reread every mail)
        public static List<SmartCard> For(Controller c, MailItem m, BodyView v)
        {
            List<SmartCard> l; lock (c.P) if (c.P.Cards.TryGetValue(m.Key, out l)) return l;
            if (v == null) { var raw = c.Store.Body(m); if (raw == null) return new List<SmartCard>(); try { v = Parse.Body(raw); } catch { return new List<SmartCard>(); } }
            l = Find(v, m);
            lock (c.P) { c.P.Cards[m.Key] = l; if (c.P.Cards.Count > 3000) foreach (var k in c.P.Cards.Keys.Take(500).ToList()) c.P.Cards.Remove(k); }
            return l;
        }

        // ---------------- JSON-LD: <script type="application/ld+json"> blocks (read before the mail is cleaned - nothing in them runs)
        public static List<Dictionary<string, object>> JsonLd(string html)
        {
            var r = new List<Dictionary<string, object>>();
            foreach (Match mt in Regex.Matches(html, "<script[^>]*type\\s*=\\s*[\"']?application/ld\\+json[\"']?[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                object o; try { o = new JavaScriptSerializer { MaxJsonLength = 2000000 }.DeserializeObject(System.Net.WebUtility.HtmlDecode(mt.Groups[1].Value.Trim())); } catch { continue; }
                Flatten(o, r);
            }
            return r;
        }
        static void Flatten(object o, List<Dictionary<string, object>> into)
        {
            var d = o as Dictionary<string, object>; var a = o as object[];
            if (a != null) { foreach (var x in a) Flatten(x, into); return; }
            if (d == null) return;
            object g; if (d.TryGetValue("@graph", out g)) Flatten(g, into);
            if (d.ContainsKey("@type")) into.Add(d);
        }

        // ---------------- microdata: itemscope / itemtype / itemprop, turned into the same shape as JSON-LD
        public static List<Dictionary<string, object>> Microdata(string html)
        {
            var tops = new List<Dictionary<string, object>>();
            if (html.IndexOf("itemscope", StringComparison.OrdinalIgnoreCase) < 0) return tops;
            var tok = new MimeKit.Text.HtmlTokenizer(new StringReader(html)) { DecodeCharacterReferences = true };
            var scopes = new Stack<Tuple<string, int, Dictionary<string, object>>>();   // tag, depth, scope
            var props = new List<Tuple<string, int, string, StringBuilder, Dictionary<string, object>>>();   // tag, depth, prop, text, into
            int depth = 0; MimeKit.Text.HtmlToken t;
            var voids = new HashSet<string> { "meta", "link", "img", "br", "hr", "input", "source", "area", "base", "col", "embed", "param", "track", "wbr" };
            while (tok.ReadNextToken(out t))
            {
                if (t.Kind == MimeKit.Text.HtmlTokenKind.Tag)
                {
                    var tag = (MimeKit.Text.HtmlTagToken)t; var n = tag.Name.ToLowerInvariant();
                    if (tag.IsEndTag)
                    {
                        if (voids.Contains(n)) continue;
                        depth--;
                        foreach (var p in props.Where(p => p.Item1 == n && p.Item2 == depth).ToList()) { Put(p.Item5, p.Item3, Regex.Replace(p.Item4.ToString(), "\\s+", " ").Trim()); props.Remove(p); }
                        while (scopes.Count > 0 && scopes.Peek().Item1 == n && scopes.Peek().Item2 == depth) scopes.Pop();
                        continue;
                    }
                    var attrs = tag.Attributes.ToDictionary(x => x.Name.ToLowerInvariant(), x => x.Value ?? "", StringComparer.OrdinalIgnoreCase);
                    string prop; attrs.TryGetValue("itemprop", out prop); var cur = scopes.Count > 0 ? scopes.Peek().Item3 : null;
                    bool isVoid = voids.Contains(n) || tag.IsEmptyElement;
                    if (attrs.ContainsKey("itemscope"))
                    {
                        var d = new Dictionary<string, object>(); string type; if (attrs.TryGetValue("itemtype", out type)) d["@type"] = type.TrimEnd('/').Split('/').Last();
                        if (!string.IsNullOrEmpty(prop) && cur != null) Put(cur, prop, d); else tops.Add(d);
                        if (!isVoid) scopes.Push(Tuple.Create(n, depth, d));
                    }
                    else if (!string.IsNullOrEmpty(prop) && cur != null)
                    {
                        string v = null;
                        foreach (var k in new[] { "content", "datetime", "href", "src", "value" }) if (attrs.TryGetValue(k, out v) && v.Length > 0) break; else v = null;
                        if (v != null || isVoid) Put(cur, prop, v ?? "");
                        else props.Add(Tuple.Create(n, depth, prop, new StringBuilder(), cur));
                    }
                    if (!isVoid) depth++;
                }
                else if (t.Kind == MimeKit.Text.HtmlTokenKind.Data) { var s = ((MimeKit.Text.HtmlDataToken)t).Data; foreach (var p in props) p.Item4.Append(s); }
            }
            return tops.Where(d => d.ContainsKey("@type")).ToList();
        }
        static void Put(Dictionary<string, object> d, string prop, object v) { foreach (var p in prop.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) if (!d.ContainsKey(p)) d[p] = v; }

        // ---------------- schema.org -> cards (only fields that are there)
        static object G(object o, params string[] path)
        {
            foreach (var p in path)
            {
                var a = o as object[]; if (a != null) o = a.Length > 0 ? a[0] : null;
                var d = o as Dictionary<string, object>; if (d == null) return null;
                object x; if (!d.TryGetValue(p, out x)) return null; o = x;
            }
            var aa = o as object[]; if (aa != null) o = aa.Length > 0 ? aa[0] : null;
            return o;
        }
        static string S(object o, params string[] path)
        {
            var v = G(o, path); if (v == null) return null;
            var d = v as Dictionary<string, object>;
            if (d != null) { var n = S(d, "name") ?? S(d, "@id"); if (n != null) return n; var addr = Address(d); return addr; }
            var s = Convert.ToString(v, CultureInfo.InvariantCulture).Trim(); return s.Length == 0 ? null : s;
        }
        static string Address(object o)
        {
            var d = o as Dictionary<string, object>; if (d == null) return o == null ? null : Convert.ToString(o, CultureInfo.InvariantCulture);
            var parts = new[] { "streetAddress", "addressLocality", "postalCode", "addressRegion", "addressCountry" }.Select(k => S(d, k)).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }
        static string First(object o, params string[][] paths) { foreach (var p in paths) { var v = S(o, p); if (!string.IsNullOrWhiteSpace(v)) return v; } return null; }
        static string Place(object o) { var d = G(o) as Dictionary<string, object>; if (d == null) return S(o); var n = S(d, "name"); var a = G(d, "address"); var ad = a is Dictionary<string, object> ? Address(a) : S(d, "address"); return n != null && ad != null && !ad.Contains(n) ? n + ", " + ad : n ?? ad; }
        static string Type(object o) { var t = S(o, "@type"); return t == null ? null : t.Split('/').Last(); }
        static void Map(Dictionary<string, object> o, List<SmartCard> l)
        {
            var type = Type(o); if (type == null) return;
            var c = new SmartCard { Source = "schema.org" };
            switch (type)
            {
                case "ParcelDelivery":
                    c.Kind = "parcel"; c.Carrier = First(o, new[] { "carrier", "name" }, new[] { "provider", "name" }, new[] { "carrier" }, new[] { "provider" });
                    c.Tracking = S(o, "trackingNumber"); c.TrackUrl = S(o, "trackingUrl");
                    c.Name = First(o, new[] { "partOfOrder", "merchant", "name" }, new[] { "partOfOrder", "seller", "name" }, new[] { "partOfOrder", "broker", "name" });
                    c.Title = First(o, new[] { "itemShipped", "name" }, new[] { "partOfOrder", "orderedItem", "name" });
                    c.Number = S(o, "partOfOrder", "orderNumber");
                    c.Status = StatusWords(S(o, "deliveryStatus"));
                    c.End = First(o, new[] { "expectedArrivalUntil" }, new[] { "expectedArrivalFrom" }); c.Start = S(o, "expectedArrivalFrom");
                    c.Where = Address(G(o, "deliveryAddress"));
                    break;
                case "FlightReservation":
                    {
                        var f = G(o, "reservationFor");
                        c.Kind = "flight"; c.Number = S(o, "reservationNumber");
                        var air = First(f, new[] { "airline", "iataCode" }); var no = S(f, "flightNumber");
                        c.Name = First(f, new[] { "airline", "name" }, new[] { "airline" });
                        if (no != null) c.Title = "Flight " + (air != null && !no.StartsWith(air) ? air + " " : "") + no;
                        c.From = Airport(G(f, "departureAirport")); c.To = Airport(G(f, "arrivalAirport"));
                        c.Start = S(f, "departureTime"); c.End = S(f, "arrivalTime");
                        break;
                    }
                case "LodgingReservation":
                    c.Kind = "hotel"; c.Number = S(o, "reservationNumber"); c.Name = S(o, "reservationFor", "name"); c.Where = Address(G(o, "reservationFor", "address"));
                    c.Start = First(o, new[] { "checkinTime" }, new[] { "checkinDate" }); c.End = First(o, new[] { "checkoutTime" }, new[] { "checkoutDate" });
                    break;
                case "EventReservation":
                    c.Kind = "event"; c.Number = S(o, "reservationNumber"); c.Title = S(o, "reservationFor", "name"); c.Where = Place(G(o, "reservationFor", "location"));
                    c.Start = S(o, "reservationFor", "startDate"); c.End = S(o, "reservationFor", "endDate"); c.Name = First(o, new[] { "reservationFor", "organizer", "name" }, new[] { "provider", "name" });
                    break;
                case "RentalCarReservation":
                    c.Kind = "car"; c.Number = S(o, "reservationNumber"); c.Name = First(o, new[] { "provider", "name" }, new[] { "reservationFor", "rentalCompany", "name" });
                    var car = First(o, new[] { "reservationFor", "name" }, new[] { "reservationFor", "model" }); var brand = S(o, "reservationFor", "brand");
                    c.Title = car != null && brand != null && !car.Contains(brand) ? brand + " " + car : car ?? brand;
                    c.From = Place(G(o, "pickupLocation")); c.To = Place(G(o, "dropoffLocation")); c.Start = S(o, "pickupTime"); c.End = S(o, "dropoffTime");
                    break;
                case "FoodEstablishmentReservation":
                    c.Kind = "food"; c.Number = S(o, "reservationNumber"); c.Name = S(o, "reservationFor", "name"); c.Where = Address(G(o, "reservationFor", "address"));
                    c.Start = S(o, "startTime"); c.End = S(o, "endTime"); c.Party = S(o, "partySize");
                    break;
                case "Invoice":
                    c.Kind = "invoice"; c.Name = First(o, new[] { "provider", "name" }, new[] { "broker", "name" }, new[] { "provider" }); c.Number = First(o, new[] { "confirmationNumber" }, new[] { "accountId" }, new[] { "identifier" });
                    c.Amount = First(o, new[] { "totalPaymentDue", "price" }, new[] { "totalPaymentDue", "value" }, new[] { "minimumPaymentDue", "price" }, new[] { "minimumPaymentDue", "value" });
                    c.Currency = First(o, new[] { "totalPaymentDue", "priceCurrency" }, new[] { "totalPaymentDue", "currency" }, new[] { "minimumPaymentDue", "priceCurrency" });
                    c.Due = S(o, "paymentDueDate") ?? S(o, "paymentDue"); c.Status = StatusWords(S(o, "paymentStatus")); c.TrackUrl = null;
                    break;
                default: return;
            }
            if (c.Kind == "parcel" && c.Tracking == null && c.Carrier == null && c.End == null) return;   // too little to be useful
            l.Add(c);
        }
        static string Airport(object a) { if (a == null) return null; var code = S(a, "iataCode"); var name = a is Dictionary<string, object> ? S(a, "name") : S(a); return code != null && name != null && name != code ? name + " (" + code + ")" : code ?? name; }
        // schema.org's status names in plain words (only the ones it defines)
        public static string StatusWords(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null; var k = s.Trim().TrimEnd('/').Split('/').Last();
            switch (k)
            {
                case "OrderInTransit": return "In transit"; case "OrderOutForDelivery": case "OutForDelivery": return "Out for delivery"; case "OrderDelivered": case "Delivered": return "Delivered";
                case "OrderPickupAvailable": return "Ready to pick up"; case "OrderProcessing": return "Being prepared"; case "OrderProblem": return "Problem with the delivery"; case "OrderReturned": return "Returned"; case "OrderCancelled": return "Cancelled";
                case "OrderPaymentDue": return "Payment due"; case "PaymentDue": return "Payment due"; case "PaymentComplete": return "Paid"; case "PaymentAutomaticallyApplied": return "Paid automatically"; case "PaymentDeclined": return "Payment declined"; case "PaymentPastDue": return "Past due";
            }
            return null;
        }
        // a parcel's status from the mail's own words (nothing guessed when they aren't there)
        public static string StatusFromText(string t)
        {
            t = (t ?? "").ToLowerInvariant();
            if (Regex.IsMatch(t, @"\bout for delivery\b")) return "Out for delivery";
            if (Regex.IsMatch(t, @"\b(has been|was) delivered\b|\byour (parcel|package|order) (has been |was )?delivered\b")) return "Delivered";
            if (Regex.IsMatch(t, @"\b(arriving|arrives|due) today\b")) return "Arriving today";
            if (Regex.IsMatch(t, @"\b(arriving|arrives|due) tomorrow\b")) return "Arriving tomorrow";
            if (Regex.IsMatch(t, @"\bin transit\b|\bon (its|the) way\b")) return "On its way";
            if (Regex.IsMatch(t, @"\b(has been |was )?(dispatched|shipped)\b")) return "Shipped";
            return null;
        }

        // ---------------- tracking numbers in the text (carrier name in the mail + the format's check digit)
        public static List<SmartCard> Tracking(string text)
        {
            var r = new List<SmartCard>(); if (string.IsNullOrEmpty(text)) return r;
            var low = text.ToLowerInvariant();
            Action<string, string> add = (carrier, num) => { if (!r.Any(x => x.Tracking == num)) r.Add(new SmartCard { Kind = "parcel", Source = "pattern", Carrier = carrier, Tracking = num, TrackUrl = CarrierUrl(carrier, num) }); };
            foreach (Match m in Regex.Matches(text, @"\b1Z ?[0-9A-Z]{3} ?[0-9A-Z]{3} ?[0-9A-Z]{2} ?[0-9A-Z]{4} ?[0-9A-Z]{3} ?[0-9A-Z]\b")) { var n = m.Value.Replace(" ", ""); if (n.Length == 18 && UpsOk(n)) add("UPS", n); }
            foreach (Match m in Regex.Matches(text, @"\bTBA\d{12}\b")) if (low.Contains("amazon")) add("Amazon", m.Value);
            bool fedex = low.Contains("fedex"), dhl = low.Contains("dhl"), usps = low.Contains("usps") || low.Contains("postal service"), royal = low.Contains("royal mail"), dpd = Regex.IsMatch(low, @"\bdpd\b"), evri = low.Contains("evri") || low.Contains("hermes");
            foreach (Match m in Regex.Matches(text, @"\b[A-Z]{2}\d{9}[A-Z]{2}\b"))   // UPU S10 (Royal Mail, USPS international, many posts)
            {
                if (!S10Ok(m.Value)) continue;
                if (m.Value.EndsWith("GB") && royal) add("Royal Mail", m.Value); else if (m.Value.EndsWith("US") && usps) add("USPS", m.Value);
            }
            if (fedex) foreach (Match m in Regex.Matches(text, @"(?<![\d])(\d{12}|\d{15})(?![\d])")) if (Near(low, m.Index, "fedex", "tracking") && (m.Value.Length == 12 ? FedexOk(m.Value) : true)) add("FedEx", m.Value);
            if (dhl) foreach (Match m in Regex.Matches(text, @"(?<![\d])\d{10}(?![\d])")) if (Near(low, m.Index, "dhl", "tracking", "waybill") && DhlOk(m.Value)) add("DHL", m.Value);
            if (usps) foreach (Match m in Regex.Matches(text, @"(?<![\d])(9[2-5]\d{18,20})(?![\d])")) if (UspsOk(m.Value)) add("USPS", m.Value);
            if (dpd) foreach (Match m in Regex.Matches(text, @"(?<![\d])\d{14}(?![\d])")) if (Near(low, m.Index, "dpd", "parcel number", "tracking")) add("DPD", m.Value);
            if (evri) foreach (Match m in Regex.Matches(text, @"\b(?=[0-9A-Z]*\d)(?=[0-9A-Z]*[A-Z])[0-9A-Z]{16}\b")) if (Near(low, m.Index, "evri", "hermes", "tracking", "parcel")) add("Evri", m.Value);
            return r;
        }
        static bool Near(string low, int at, params string[] words) { var s = low.Substring(Math.Max(0, at - 120), Math.Min(low.Length - Math.Max(0, at - 120), 120 + 40)); return words.Any(w => s.Contains(w)); }
        public static bool UpsOk(string n)
        {
            if (n.Length != 18 || !n.StartsWith("1Z")) return false; int sum = 0;
            for (int i = 2; i < 17; i++) { var ch = n[i]; int v = char.IsDigit(ch) ? ch - '0' : (ch - 63) % 10; sum += (i % 2 == 1) ? v * 2 : v; }
            var chk = (10 - sum % 10) % 10; return char.IsDigit(n[17]) && n[17] - '0' == chk;
        }
        public static bool FedexOk(string n)
        {
            if (n.Length != 12) return false; int[] w = { 1, 3, 7 }; int sum = 0;
            for (int i = 0; i < 11; i++) sum += (n[10 - i] - '0') * w[i % 3];
            return sum % 11 % 10 == n[11] - '0';
        }
        public static bool DhlOk(string n) { if (n.Length != 10) return false; long v = long.Parse(n.Substring(0, 9)); return v % 7 == n[9] - '0'; }
        public static bool UspsOk(string n)
        {
            int sum = 0; bool three = true;
            for (int i = n.Length - 2; i >= 0; i--) { sum += (n[i] - '0') * (three ? 3 : 1); three = !three; }
            return (10 - sum % 10) % 10 == n[n.Length - 1] - '0';
        }
        public static bool S10Ok(string n)
        {
            if (!Regex.IsMatch(n, @"^[A-Z]{2}\d{9}[A-Z]{2}$")) return false; int[] w = { 8, 6, 4, 2, 3, 5, 9, 7 }; int sum = 0;
            for (int i = 0; i < 8; i++) sum += (n[2 + i] - '0') * w[i];
            var c = 11 - sum % 11; if (c == 10) c = 0; else if (c == 11) c = 5; return c == n[10] - '0';
        }
        public static string CarrierUrl(string carrier, string n)
        {
            if (string.IsNullOrEmpty(n)) return null; var e = Uri.EscapeDataString(n.Replace(" ", ""));
            switch (carrier)
            {
                case "UPS": return "https://www.ups.com/track?tracknum=" + e;
                case "FedEx": return "https://www.fedex.com/fedextrack/?trknbr=" + e;
                case "DHL": return "https://www.dhl.com/global-en/home/tracking/tracking-express.html?submit=1&tracking-id=" + e;
                case "USPS": return "https://tools.usps.com/go/TrackConfirmAction?tLabels=" + e;
                case "Royal Mail": return "https://www.royalmail.com/track-your-item#/tracking-results/" + e;
                case "DPD": return "https://track.dpd.co.uk/parcels/" + e;
                case "Evri": return "https://www.evri.com/track/parcel/" + e;
                case "Amazon": return "https://track.amazon.com/tracking/" + e;
            }
            return null;
        }

        // ---------------- times: "2027-01-10T08:15:00+01:00" (an exact moment), "2027-01-10T08:15:00" (as written), "2027-01-10" (a day)
        public class When { public DateTime Local; public bool DateOnly, Converted; public string Offset; }
        public static When Time(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null; s = s.Trim();
            DateTime d;
            if (DateTime.TryParseExact(s, new[] { "yyyy-MM-dd", "yyyyMMdd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return new When { Local = d, DateOnly = true };
            var off = Regex.Match(s, @"(Z|[+-]\d{2}:?\d{2})$");
            if (off.Success)
            {
                DateTimeOffset o; if (!DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out o)) return null;
                return new When { Local = TimeZoneInfo.ConvertTime(o, Cal.Zone).DateTime, Converted = true, Offset = off.Value == "Z" ? "UTC" : "UTC" + (off.Value.Contains(":") ? off.Value : off.Value.Insert(3, ":")) };
            }
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return new When { Local = d };
            return null;
        }
        public static string Shown(string s)
        {
            var w = Time(s); if (w == null) return s;
            return w.DateOnly ? w.Local.ToString("ddd d MMM yyyy", CalUi.Ci) : w.Local.ToString("ddd d MMM yyyy, HH:mm", CalUi.Ci) + (w.Converted ? " (your time)" : "");
        }
        public static DateTime? StartOf(SmartCard c) { var w = Time(c.Kind == "invoice" ? c.Due : c.Kind == "parcel" ? c.End ?? c.Start : c.Start); return w == null ? (DateTime?)null : w.Local; }

        // ---------------- add to calendar (flights, stays, bookings, events, rental cars)
        public static bool CanCalendar(SmartCard c) { return c.Kind != "parcel" && c.Kind != "invoice" && Time(c.Start) != null; }
        public static CalEvent ToEvent(SmartCard c)
        {
            var s = Time(c.Start); if (s == null) return null; var e = Time(c.End);
            var ev = new CalEvent { Summary = EventTitle(c), Location = c.Kind == "flight" ? c.From : c.Kind == "car" ? c.From : c.Where, Reminders = new List<int>() };
            if (s.DateOnly)
            {
                ev.AllDay = true; ev.StartWall = s.Local.Date;
                ev.EndWall = e != null && e.Local.Date > s.Local.Date ? (c.Kind == "hotel" ? e.Local.Date : e.Local.Date.AddDays(1)) : s.Local.Date.AddDays(1);
                ev.Reminders.Add(0);
            }
            else
            {
                ev.StartWall = s.Local; ev.TzId = null;   // converted into your own zone when the mail gave an offset; otherwise as written
                ev.EndWall = e != null && !e.DateOnly && e.Local > s.Local ? e.Local : s.Local.AddHours(c.Kind == "food" ? 2 : 1);
                ev.Reminders.Add(c.Kind == "flight" ? 180 : 60);
            }
            var notes = new List<string>();
            if (c.Kind == "flight" && c.From != null && c.To != null) notes.Add(c.From + " to " + c.To);
            if (c.Name != null && c.Kind != "hotel" && c.Kind != "food") notes.Add(c.Name);
            if (c.Number != null) notes.Add("Booking reference: " + c.Number);
            if (c.Party != null) notes.Add("Party of " + c.Party);
            if (!s.DateOnly && !s.Converted) notes.Add("Times as written in the email (it didn't say which time zone).");
            notes.Add("From the email \"" + (c.Subject ?? "") + "\"");
            ev.Description = string.Join("\n", notes);
            return ev;
        }
        static string EventTitle(SmartCard c)
        {
            switch (c.Kind)
            {
                case "flight": return (c.Title ?? "Flight") + (c.To != null ? " to " + Short(c.To) : "");
                case "hotel": return "Stay: " + (c.Name ?? "hotel");
                case "car": return "Car hire" + (c.Name != null ? ": " + c.Name : "");
                case "food": return "Table at " + (c.Name ?? "the restaurant");
                default: return c.Title ?? c.Name ?? "Booking";
            }
        }
        static string Short(string place) { var m = Regex.Match(place ?? "", @"\(([A-Z]{3})\)$"); return m.Success ? place.Substring(0, m.Index).Trim() : place; }
        public static string AddToCalendar(CalStore s, SmartCard c, string account)
        {
            if (s == null) return "Turn the calendar on first (Settings > Accounts > Calendar..., or use the On this PC calendar).";
            var ev = ToEvent(c); if (ev == null) return "The email doesn't say when it is.";
            var cal = s.DefaultFor(account); ev.CalendarId = cal == null ? "local" : cal.Id;
            CalEvent dup; lock (s.Lock) dup = s.Data.Events.FirstOrDefault(x => !x.PendingDelete && x.Summary == ev.Summary && x.Start == ev.Start);
            if (dup != null) return "It's already on your calendar.";
            s.Add(ev); return null;
        }
        // ---------------- make a task (a bill with a due date)
        public static bool CanTask(SmartCard c) { return c.Kind == "invoice" && Time(c.Due) != null; }
        public static TaskItem ToTask(SmartCard c)
        {
            var due = Time(c.Due); if (due == null) return null;
            var t = new TaskItem { Title = "Pay " + (c.Name ?? "the bill") + (c.Amount != null ? " - " + Money(c) : ""), Due = due.Local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ReminderAt = due.Local.Date.AddDays(-1).AddHours(9),
                Notes = (c.Number != null ? "Reference: " + c.Number + "\n" : "") + "From the email \"" + (c.Subject ?? "") + "\"", MailKey = c.MailKey, MailSubject = c.Subject, MailFrom = c.Sender };
            return t;
        }
        public static string MakeTask(TaskStore ts, SmartCard c)
        {
            if (ts == null) return "Tasks aren't ready yet.";
            var t = ToTask(c); if (t == null) return "The email doesn't say when it's due.";
            bool dup; lock (ts.Lock) dup = ts.Data.Tasks.Any(x => !x.PendingDelete && x.Title == t.Title && x.Due == t.Due); if (dup) return "That task is already in Tasks.";
            ts.Add(t); return null;
        }
        public static string Money(SmartCard c)
        {
            if (c.Amount == null) return null; decimal v;
            var sym = c.Currency == "GBP" ? "£" : c.Currency == "USD" ? "$" : c.Currency == "EUR" ? "€" : null;
            if (decimal.TryParse(c.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out v)) return sym != null ? sym + v.ToString("#,0.00", CultureInfo.InvariantCulture) : v.ToString("#,0.00", CultureInfo.InvariantCulture) + (c.Currency != null ? " " + c.Currency : "");
            return c.Amount + (c.Currency != null ? " " + c.Currency : "");
        }

        // ---------------- the words on a card
        public static string Icon(SmartCard c) { switch (c.Kind) { case "parcel": return "truck"; case "flight": return "plane"; case "hotel": return "bed"; case "car": return "car"; case "invoice": return "receipt"; case "event": return "ticket"; default: return "calendar"; } }
        public static string Heading(SmartCard c)
        {
            switch (c.Kind)
            {
                case "parcel": return "Parcel" + (c.Name != null ? " from " + c.Name : c.Carrier != null ? " with " + c.Carrier : "");
                case "flight": return (c.Title ?? "Flight") + (c.From != null && c.To != null ? ": " + Short(c.From) + " to " + Short(c.To) : "");
                case "hotel": return "Stay" + (c.Name != null ? " at " + c.Name : "");
                case "car": return "Car hire" + (c.Name != null ? " with " + c.Name : "");
                case "food": return "Table" + (c.Name != null ? " at " + c.Name : "");
                case "invoice": return "Bill" + (c.Name != null ? " from " + c.Name : "");
                default: return c.Title ?? "Booking";
            }
        }
        public static List<string> Lines(SmartCard c)
        {
            var l = new List<string>();
            Action<string, string> add = (k, v) => { if (!string.IsNullOrWhiteSpace(v)) l.Add(k + v); };
            switch (c.Kind)
            {
                case "parcel": add("", c.Status); add("", c.Title); add("Tracking ", c.Tracking + (c.Carrier != null && c.Name != null ? " (" + c.Carrier + ")" : "")); add("Expected ", c.End != null ? Shown(c.End) : null); add("To ", c.Where); add("Order ", c.Number); break;
                case "flight": add("Departs ", c.Start != null ? Shown(c.Start) : null); add("Arrives ", c.End != null ? Shown(c.End) : null); add("", c.Name); add("Booking reference ", c.Number); break;
                case "hotel": add("Check in ", c.Start != null ? Shown(c.Start) : null); add("Check out ", c.End != null ? Shown(c.End) : null); add("", c.Where); add("Booking reference ", c.Number); break;
                case "car": add("", c.Title); add("Pick up ", Join(c.Start != null ? Shown(c.Start) : null, c.From)); add("Drop off ", Join(c.End != null ? Shown(c.End) : null, c.To)); add("Booking reference ", c.Number); break;
                case "food": add("", c.Start != null ? Shown(c.Start) : null); add("Party of ", c.Party); add("", c.Where); add("Booking reference ", c.Number); break;
                case "invoice": add("", Money(c)); add("Due ", c.Due != null ? Shown(c.Due) : null); add("", c.Status); add("Reference ", c.Number); break;
                default: add("", c.Start != null ? Shown(c.Start) : null); add("", c.Where); add("", c.Name); add("Booking reference ", c.Number); break;
            }
            return l;
        }
        static string Join(string a, string b) { return a != null && b != null ? a + " - " + b : a ?? b; }
        public static string Line(SmartCard c) { return string.Join("  -  ", Lines(c).Take(3)); }

        // ---------------- the card at the top of the reader
        public static FrameworkElement Card(MainWindow w, SmartCard c, Action changed)
        {
            var sp = new StackPanel();
            var head = new DockPanel();
            var x = Ui.IconBtn("Hide this card", () => { lock (w.c.P) if (!w.c.P.CardsDismissed.Contains(c.Id)) w.c.P.CardsDismissed.Add(c.Id); w.c.P.Save(); if (changed != null) changed(); });
            x.Padding = new Thickness(6); x.Margin = new Thickness(0, -4, -6, 0); DockPanel.SetDock(x, Dock.Right); head.Children.Add(x);
            var ic = Icons.Make(Icon(c), 15, Ui.R("AccentBrush")); ic.Margin = new Thickness(0, 1, 10, 0); ic.VerticalAlignment = VerticalAlignment.Top; head.Children.Add(ic);
            var t = Ui.T(Heading(c), 13.5, true); t.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(t);
            sp.Children.Add(head);
            var lines = Lines(c);
            foreach (var ln in lines) { var lt = Ui.T(ln, 12, false, Ui.R(ln == c.Status ? "Text" : "TextSoft")); lt.Margin = new Thickness(25, 2, 0, 0); if (ln == c.Status) lt.FontWeight = FontWeights.SemiBold; sp.Children.Add(lt); }
            var row = new WrapPanel { Margin = new Thickness(17, 6, 0, 0) };
            if (c.TrackUrl != null) row.Children.Add(Ui.Ghost("Open tracking page", () => OpenTracking(w, c), "Shows the address first, then opens it in your browser"));
            if (CanCalendar(c)) row.Children.Add(Ui.Ghost("Add to calendar", () => { var err = AddToCalendar(Cal.Current, c, AccountOf(c)); w.Say(err ?? "Added to your calendar: " + EventTitle(c) + "."); }));
            if (CanTask(c)) row.Children.Add(Ui.Ghost("Make a task", () => { var err = MakeTask(TaskStore.Current, c); w.Say(err ?? "Added to Tasks, due " + Shown(c.Due) + "."); }));
            if (row.Children.Count > 0) sp.Children.Add(row);
            var src = Ui.Muted(c.Source == "schema.org" ? "From details the sender put in the email." : "Found in the email's text - check it against the email.", 11); src.Margin = new Thickness(25, 4, 0, 0); sp.Children.Add(src);
            System.Windows.Automation.AutomationProperties.SetName(sp, Heading(c));
            return new Border { Background = Ui.R("Bg"), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 4, 0, 4), Child = sp };
        }
        static string AccountOf(SmartCard c) { var k = (c.MailKey ?? "").Split('|'); return k.Length > 0 ? k[0] : null; }
        public static void OpenTracking(Window w, SmartCard c)
        {
            if (c.TrackUrl == null || !c.TrackUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
            var host = Privacy.HostOf(c.TrackUrl);
            if (!Dialogs.Confirm(w, "Open " + host + "?", "It opens the tracking page in your web browser:\n" + c.TrackUrl + "\n\nHallow Email doesn't look anything up itself - the carrier's page shows the latest.", "Open in browser", false)) return;
            try { Launch(c.TrackUrl); } catch (Exception e) { var mw = w as MainWindow; if (mw != null) mw.Say("Couldn't open it: " + e.Message); }
        }
        // the reader's cards (not the ones you hid)
        public static List<FrameworkElement> ForReader(MainWindow w, MailItem m, BodyView v, Action changed)
        {
            var l = new List<FrameworkElement>(); List<SmartCard> cards; if (SafeStart.On) return l;   // 2.0: no smart cards in Safe mode
            try { cards = For(w.c, m, v); } catch { return l; }
            foreach (var c in cards) { bool hidden; lock (w.c.P) hidden = w.c.P.CardsDismissed.Contains(c.Id); if (!hidden) l.Add(Card(w, c, changed)); }
            return l;
        }

        // ---------------- Deliveries & trips: upcoming ones from the mail on this PC (the last 120 days)
        public static List<SmartCard> Upcoming(Controller c, DateTime now, int maxRead = 400)
        {
            var since = now.AddDays(-120); var l = new List<SmartCard>(); int read = 0; if (SafeStart.On) return l;   // 2.0
            foreach (var m in c.Store.All().Where(i => i.When >= since).OrderByDescending(i => i.When))
            {
                bool cached; lock (c.P) cached = c.P.Cards.ContainsKey(m.Key);
                if (!cached) { if (!m.BodyCached || read >= maxRead) continue; read++; }
                foreach (var s in For(c, m, null)) if (IsUpcoming(s, now)) l.Add(s);
            }
            return l.GroupBy(x => x.Kind + "|" + (x.Tracking ?? x.Number ?? x.Start ?? x.Title)).Select(g => g.OrderByDescending(x => x.MailWhen).First())
                .OrderBy(x => StartOf(x) ?? DateTime.MinValue).ToList();   // parcels without a date (on the way) first
        }
        public static bool IsUpcoming(SmartCard s, DateTime now)
        {
            var at = StartOf(s); DateTime mail; DateTime.TryParse(s.MailWhen ?? "", CultureInfo.InvariantCulture, DateTimeStyles.None, out mail);
            switch (s.Kind)
            {
                case "parcel": return s.Status != "Delivered" && s.Status != "Cancelled" && s.Status != "Returned" && (at != null ? at.Value.Date >= now.Date.AddDays(-1) : mail >= now.AddDays(-14));
                case "invoice": return s.Status != "Paid" && s.Status != "Paid automatically" && at != null && at.Value.Date >= now.Date.AddDays(-7);
                default: { var end = Time(s.End); var last = end != null ? end.Local : at; return last != null && last.Value >= now.AddHours(-12); }
            }
        }
        public static FrameworkElement Page(MainWindow w)
        {
            var c = w.c; var now = Snap.On ? SnapShots.Now : Cal.Now;
            var sp = new StackPanel { Margin = new Thickness(32, 24, 32, 32), MaxWidth = 960, HorizontalAlignment = HorizontalAlignment.Left };
            sp.Children.Add(Ui.T("Deliveries & trips", 22, true, null, 4));
            sp.Children.Add(Ui.Muted("Parcels on their way, flights, stays, bookings and bills due - read from your mail on this PC. Nothing is looked up online; only what the emails say is shown.", 12, 16));
            var list = Upcoming(c, now);
            if (list.Count == 0) sp.Children.Add(Ui.Muted("Nothing coming up. Shipping and booking emails show here when they arrive.", 12.5));
            string lastGroup = null;
            foreach (var s in list)
            {
                var at = StartOf(s); var grp = at == null ? "On the way" : at.Value.Date < now.Date ? "Earlier" : at.Value.Date == now.Date ? "Today" : at.Value.Date == now.Date.AddDays(1) ? "Tomorrow" : at.Value.Date < now.Date.AddDays(7) ? "This week" : "Later";
                if (grp != lastGroup) { var cap = Ui.Caps(grp); cap.Margin = new Thickness(0, lastGroup == null ? 0 : 10, 0, 6); sp.Children.Add(cap); lastGroup = grp; }
                var ss = s; var row = new DockPanel();
                var b = new WrapPanel { VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(b, Dock.Right);
                if (s.TrackUrl != null) b.Children.Add(Ui.Ghost("Open tracking page", () => OpenTracking(w, ss)));
                if (CanCalendar(s)) b.Children.Add(Ui.Ghost("Add to calendar", () => { var err = AddToCalendar(Cal.Current, ss, AccountOf(ss)); w.Say(err ?? "Added to your calendar."); }));
                if (CanTask(s)) b.Children.Add(Ui.Ghost("Make a task", () => { var err = MakeTask(TaskStore.Current, ss); w.Say(err ?? "Added to Tasks."); }));
                b.Children.Add(Ui.Ghost("Show the email", () => { var it = c.Store.Find(ss.MailKey); if (it == null) { w.Say("That email isn't on this PC any more."); return; } w.Show("inbox"); w.Open(it, null); }));
                row.Children.Add(b);
                var ic = Icons.Make(Icon(s), 16, Ui.R("AccentBrush")); ic.Margin = new Thickness(0, 2, 14, 0); ic.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(ic, Dock.Left); row.Children.Add(ic);
                var info = new StackPanel(); var ht = Ui.T(Heading(s), 13.5, true); info.Children.Add(ht);
                var ln = Ui.Muted(Line(s), 12); ln.TextWrapping = TextWrapping.Wrap; info.Children.Add(ln);
                info.Children.Add(Ui.Muted("Email: " + (s.Subject ?? "(no subject)") + (s.Sender != null ? " - " + s.Sender : ""), 11));
                row.Children.Add(info);
                var card = Ui.Card(row, 12); card.Margin = new Thickness(0, 0, 0, 8); sp.Children.Add(card);
            }
            return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }
    }
}
