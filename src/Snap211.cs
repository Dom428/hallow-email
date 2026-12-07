// Hallow Email 2.1.1 - the --snap pictures for masked addresses in Hallow Email Sync: Your addresses with addresses learned from your
// other PC ("from your other PC") and a request from the phone that waits for the PC with the domain, normal and narrow. Made-up data
// only; nothing is saved, nothing touches the network.
using System;
using System.Linq;

namespace HallowEmail
{
    public static class Snap211
    {
        public static void Shots(Controller c, MainWindow w, Func<string, string> F)
        {
            var p = c.P; var keep = p.MaskedAddresses.ToList();
            try
            {
                lock (p)
                {
                    p.MaskedAddresses.Add(new Masked { Address = "trailhead.5e0c7b2d@rivera-family.example", Site = "trailhead-store.example", Source = "keys", Created = SnapShots.Now.AddDays(-2).ToString("s"), FromSync = true, To = "alex@example.com" });
                    p.MaskedAddresses.Add(new Masked { Address = "newsletter.0b4471ce@rivera-family.example", Site = "garden-weekly.example", Source = "app", Created = SnapShots.Now.AddDays(-9).ToString("s"), FromSync = true, To = "alex@example.com", Want = "off" });
                }
                w.Show("masked"); Snap.Save(w, F("masked-211"), 1360, 840); Snap.Save(w, F("masked-211-narrow"), 1000, 640);
                Snap.Save(w, F("masked-211-full"), 1360, 0); Snap.Save(w, F("masked-211-narrow-full"), 1000, 0);
            }
            finally { lock (p) { p.MaskedAddresses.Clear(); p.MaskedAddresses.AddRange(keep); } w.Rebuild(); }
        }
    }
}
