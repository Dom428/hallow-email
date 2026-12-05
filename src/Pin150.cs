// Hallow Email 1.5 - pin and mute. A pinned conversation stays at the top of the inbox; a muted one is archived and its new replies skip
// the inbox quietly (marked read, kept in the archive / All Mail, no note). Both are kept on this PC, per account, in profile.bin, and
// survive restarts. A conversation is remembered by its id and the Message-IDs in it, so later replies (which carry those ids in
// In-Reply-To / References) are recognised even before the conversation grouping runs.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace HallowEmail
{
    [DataContract]
    public class ConvMark
    {
        [DataMember] public string Account;
        [DataMember] public string Thread;
        [DataMember] public List<string> Ids = new List<string>();
        [DataMember] public string Subject;
        [DataMember] public string When;
    }

    public partial class Engine
    {
        public static ConvMark MarkOf(IEnumerable<MailItem> conv)
        {
            var l = conv.ToList(); var f = l[0];
            var ids = l.SelectMany(i => new[] { i.MessageId, i.InReplyTo }.Concat(i.References ?? new List<string>())).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            return new ConvMark { Account = f.Account, Thread = f.Thread ?? f.Key, Ids = ids, Subject = Threads.Norm(f.Subject), When = Clock().ToString("s") };
        }
        static bool Hit(ConvMark k, MailItem i) { return i.Account == k.Account && ((i.Thread != null && i.Thread == k.Thread) || (!string.IsNullOrEmpty(i.MessageId) && k.Ids.Contains(i.MessageId))); }
        static bool Hit(ConvMark k, IEnumerable<MailItem> conv) { return conv.Any(i => Hit(k, i)); }
        public bool IsPinned(IEnumerable<MailItem> conv) { lock (P) return P.Pinned.Any(k => Hit(k, conv)); }
        public bool IsMuted(IEnumerable<MailItem> conv) { lock (P) return P.Muted.Any(k => Hit(k, conv)); }
        // returns true when it's pinned now
        public bool TogglePin(List<MailItem> conv)
        {
            bool on;
            lock (P) { var hits = P.Pinned.Where(k => Hit(k, conv)).ToList(); on = hits.Count == 0; if (on) P.Pinned.Add(MarkOf(conv)); else foreach (var h in hits) P.Pinned.Remove(h); }
            P.Save(); Note(on ? "conversation pinned" : "conversation unpinned"); Fire(); return on;
        }
        // mute: remembered, unpinned, and the copies in the inbox are marked read and archived. Returns how many were archived.
        public int Mute(List<MailItem> conv)
        {
            lock (P) { if (!P.Muted.Any(k => Hit(k, conv))) P.Muted.Add(MarkOf(conv)); P.Pinned.RemoveAll(k => Hit(k, conv)); }
            P.Save(); int n = 0;
            foreach (var i in conv.Where(i => RoleOf(i) == "inbox").ToList()) { if (!i.Seen) SetSeen(i, true); if (Archive(i) == null) n++; }
            Note("conversation muted"); Fire(); return n;
        }
        public void Unmute(List<MailItem> conv) { lock (P) P.Muted.RemoveAll(k => Hit(k, conv)); P.Save(); Note("conversation unmuted"); Fire(); }
        // new mail: is it a reply in a muted conversation? (its id is remembered, so replies to it are caught too)
        public bool MutedReply(MailItem it)
        {
            var refs = (it.References ?? new List<string>()).Concat(new[] { it.InReplyTo }).Where(x => !string.IsNullOrEmpty(x)).ToList();
            if (refs.Count == 0) return false;
            lock (P)
                foreach (var k in P.Muted)
                {
                    if (k.Account != it.Account || !refs.Any(r => k.Ids.Contains(r))) continue;
                    if (!string.IsNullOrEmpty(it.MessageId) && !k.Ids.Contains(it.MessageId)) k.Ids.Add(it.MessageId);
                    return true;
                }
            return false;
        }
    }
}
