// Hallow Email 1.9 test stand-ins: what Google Calendar and Microsoft Graph do with an online-meeting request. Made-up join links only.
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace HallowEmail.Tests
{
    public static class FakeOnline190
    {
        public static int Made;
        // Google: conferenceData.createRequest is honoured only with ?conferenceDataVersion=1 (as the real API does)
        public static void Google(Dictionary<string, object> j, FakeWeb.Req q)
        {
            object cd; if (!j.TryGetValue("conferenceData", out cd)) return;
            var d = cd as Dictionary<string, object>; if (d == null || !d.ContainsKey("createRequest")) return;
            if (q.Q("conferenceDataVersion") != "1") { j.Remove("conferenceData"); return; }
            Made++; var url = "https://meet.google.com/abc-defg-h" + (char)('a' + Made % 26) + "j";
            j["hangoutLink"] = url;
            j["conferenceData"] = new Dictionary<string, object> {
                { "conferenceSolution", new Dictionary<string, object> { { "name", "Google Meet" } } },
                { "entryPoints", new object[] { new Dictionary<string, object> { { "entryPointType", "video" }, { "uri", url } }, new Dictionary<string, object> { { "entryPointType", "phone" }, { "uri", "tel:+1-555-0100" } } } } };
        }
        // Graph: isOnlineMeeting = true makes a Teams meeting
        public static void Graph(Dictionary<string, object> j)
        {
            object on; if (!j.TryGetValue("isOnlineMeeting", out on) || !(on is bool) || !(bool)on || j.ContainsKey("onlineMeeting")) return;
            Made++;
            j["onlineMeetingProvider"] = "teamsForBusiness";
            j["onlineMeeting"] = new Dictionary<string, object> { { "joinUrl", "https://teams.microsoft.com/l/meetup-join/19%3ameeting_fake" + Made + "%40thread.v2/0" } };
        }
    }
}
