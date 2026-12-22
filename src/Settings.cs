// Hallow Email settings. Two files in %APPDATA%\HallowEmail:
//   settings.json - only the look and app switches (nothing personal, nothing secret)
//   profile.bin   - accounts, rules, sender lists, the spam filter, snoozes and the send queue: encrypted with the cache key (Vault.cs)
//   secrets.dat   - passwords, app passwords, OAuth refresh tokens and the Cloudflare token: DPAPI (this Windows user only)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;

namespace HallowEmail
{
    [DataContract]
    public class MailSettings
    {
        // developer tests: HALLOW_EMAIL_TESTDIR = data folder (and a separate pipe); HALLOW_EMAIL_HEADLESS=1 = no windows or tray.
        public static readonly string TestDir = Env("HALLOW_EMAIL_TESTDIR");
        public static readonly bool Headless = TestDir != null && Env("HALLOW_EMAIL_HEADLESS") == "1";
        public static bool Frozen;   // --snap: never saved
        public static string OverrideDir;   // unit tests point this at a temp folder
        static string Env(string n) { var v = Environment.GetEnvironmentVariable(n); return string.IsNullOrWhiteSpace(v) ? null : v; }
        public static string Dir { get { return OverrideDir ?? TestDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HallowEmail"); } }
        static string FilePath { get { return Path.Combine(Dir, "settings.json"); } }

        [DataMember] public bool UseHallowIcon = true;
        [DataMember] public bool UseHallowAccent = true;
        [DataMember] public string Look = "hallow";          // "hallow" (theme.json's mode), "light", "dark"
        [DataMember] public bool NotifyPeople = true;         // a note through Hallow Hub for new mail from People
        [DataMember] public bool NotifyDuringGames;           // off: nothing while a game runs
        [DataMember] public bool SafeTextView;                // always show mail as plain text (no WebView2)
        [DataMember] public int UndoSeconds = 10;
        [DataMember] public bool Screener;                    // first-time senders wait in the Screener
        [DataMember] public bool SpamFilter = true;
        [DataMember] public string LastUpdateCheck;
        [DataMember] public string LastCrashShown;
        [DataMember] public bool TrayHintShown;
        [DataMember] public List<string> ExtraGames;
        // 1.6: the reading pane (right / bottom / off), density, conversations, spell check, read receipts (ask / always / never),
        // the new-mail note with Reply, contact photos (Windows160.cs, Writing160.cs, Receipts160.cs, ContactSync160.cs)
        [DataMember] public string ReadingPane = "right"; [DataMember] public string Density = "comfortable"; [DataMember] public bool Conversations = true;
        [DataMember] public bool SpellCheck = true; [DataMember] public string ReadReceipts = "ask"; [DataMember] public bool ReplyNotes = true; [DataMember] public bool ContactPhotos;
        // 1.8: a second time zone in the calendar's day / week (null = off), the Birthdays calendar, mail merge pace (seconds between mails), search on the server too
        [DataMember] public string CalSecondZone; [DataMember] public bool BirthdaysOn = true; [DataMember] public int MergeSeconds = 5; [DataMember] public bool ServerSearch = true;
        // 1.9: Focused / Other inside People, notes only for VIPs, the read-aloud voice and speed (-10..10), the lock screen (Lock190.cs): on, idle minutes (0 = never),
        // when Windows locks, when minimised, and whether its one-time explanation was seen
        [DataMember] public bool Focused = true; [DataMember] public bool NotifyVipOnly; [DataMember] public string ReadVoice; [DataMember] public int ReadRate;
        [DataMember] public bool LockOn = true; [DataMember] public int LockMinutes = 15; [DataMember] public bool LockWithWindows = true; [DataMember] public bool LockOnMinimise; [DataMember] public bool LockExplained;

        // 2.0: the home view ("inbox" or "today", Today200.cs), text size in % (90-150, A11y200.cs), whether Hallow Email Sync carries the look too
        // (Sync200.cs), the scrubbed diagnostic log (Diag200.cs), the What's new card that was dismissed and the version that last ran (Welcome200.cs)
        [DataMember] public string StartPage = "inbox"; [DataMember] public int TextSize = 100; [DataMember] public bool SyncLook; [DataMember] public bool DiagLog;
        [DataMember] public string WhatsNewSeen; [DataMember] public string LastVersion;
        // 2.1: Send later / snooze / follow-ups / repeating email while the app is closed (Due210.cs): on by default, armed only after its one-time
        // explanation card; working hours per day (Monday first, "09:00-17:00" or "" = not working; null = Monday-Friday 9-5), their time zone
        // (null = this PC's) and where they came from ("graph:<account id>" = Outlook's mailbox settings, null = kept on this PC) (WorkHours210.cs)
        [DataMember] public bool DueTaskOn = true; [DataMember] public bool DueExplained;
        [DataMember] public List<string> WorkDays; [DataMember] public string WorkZone; [DataMember] public string WorkFrom;
        // 2.2: PGP (Pgp220.cs) - how long an unlocked key is remembered (minutes; 0 = only for what you're doing), WKD lookups of recipients'
        // keys, and your public key in an Autocrypt header on mail you send
        [DataMember] public int PgpRememberMinutes = 15; [DataMember] public bool PgpWkd = true; [DataMember] public bool PgpAutocrypt = true;
        [DataMember] public bool PgpHideSubject = true;   // 2.3: encrypted PGP mail goes out with "..." as its subject, the real one inside (protected headers, PgpHeaders230.cs)

        [OnDeserializing] void Defaults(StreamingContext c) { UseHallowIcon = true; UseHallowAccent = true; Look = "hallow"; NotifyPeople = true; UndoSeconds = 10; SpamFilter = true; ReadingPane = "right"; Density = "comfortable"; Conversations = true; SpellCheck = true; ReadReceipts = "ask"; ReplyNotes = true; BirthdaysOn = true; MergeSeconds = 5; ServerSearch = true; Focused = true; LockOn = true; LockMinutes = 15; LockWithWindows = true; StartPage = "inbox"; TextSize = 100; DueTaskOn = true; PgpRememberMinutes = 15; PgpWkd = true; PgpAutocrypt = true; PgpHideSubject = true; }

        public static MailSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    using (var f = File.OpenRead(FilePath))
                    {
                        var s = (MailSettings)new DataContractJsonSerializer(typeof(MailSettings)).ReadObject(f);
                        if (s != null) { s.Fix(); return s; }
                    }
            }
            catch { }
            var d = new MailSettings(); d.Fix(); return d;
        }
        internal void Fix()
        {
            if (ExtraGames == null) ExtraGames = new List<string>();
            if (Look != "light" && Look != "dark") Look = "hallow";
            UndoSeconds = Math.Max(0, Math.Min(30, UndoSeconds));
            if (ReadingPane != "bottom" && ReadingPane != "off") ReadingPane = "right"; if (Density != "compact") Density = "comfortable";   // 1.6
            if (ReadReceipts != "always" && ReadReceipts != "never") ReadReceipts = "ask";
            MergeSeconds = Math.Max(1, Math.Min(600, MergeSeconds));   // 1.8
            if (LockMinutes != 0 && LockMinutes != 1 && LockMinutes != 5 && LockMinutes != 30) LockMinutes = 15; ReadRate = Math.Max(-10, Math.Min(10, ReadRate));   // 1.9
            if (StartPage != "today") StartPage = "inbox"; TextSize = TextSize <= 0 ? 100 : Math.Max(90, Math.Min(150, TextSize));   // 2.0
            WorkDays = WorkHours.Fix(WorkDays); WorkZone = WorkHours.FixZone(WorkZone);   // 2.1
            if (PgpRememberMinutes != 0 && PgpRememberMinutes != 5 && PgpRememberMinutes != 60) PgpRememberMinutes = 15;   // 2.2
        }
        static readonly object saveLock = new object();
        public void Save()
        {
            if (Frozen) return;
            lock (saveLock) { try { Files.WriteAtomic(FilePath, Json.Bytes(this)); } catch { } }
        }
    }

    public static class Json
    {
        public static byte[] Bytes<T>(T o) { using (var ms = new MemoryStream()) { new DataContractJsonSerializer(typeof(T)).WriteObject(ms, o); return ms.ToArray(); } }
        public static T Read<T>(byte[] b) where T : class { if (b == null) return null; using (var ms = new MemoryStream(b)) return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(ms); }
    }
    public static class Files
    {
        public static void WriteAtomic(string path, byte[] data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, data);
            for (int i = 0; ; i++) { try { if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path); break; } catch { if (i >= 5) throw; Thread.Sleep(50); } }
        }
    }

    // ---- one mail account. Server settings only - the password / token is in secrets.dat
    [DataContract]
    public class Account
    {
        [DataMember] public string Id;
        [DataMember] public string Email;
        [DataMember] public string Name;            // the name people see ("Alex Rivera")
        [DataMember] public string Label;           // short label in the list ("Personal")
        [DataMember] public string Preset;          // gmail, outlook, yahoo, icloud, custom
        [DataMember] public string ImapHost; [DataMember] public int ImapPort = 993; [DataMember] public string ImapSecurity = "ssl";   // ssl, starttls, none (none = local tests only)
        [DataMember] public string SmtpHost; [DataMember] public int SmtpPort = 465; [DataMember] public string SmtpSecurity = "ssl";
        [DataMember] public string UserName;
        [DataMember] public string Auth = "password";  // password, oauth-google, oauth-microsoft
        [DataMember] public string OAuthClientId;      // the user's own registered app (not secret)
        [DataMember] public string Signature;          // plain text signature, added to new mail
        [DataMember] public List<string> SendAs;       // extra From addresses (e.g. you@hallowservices.com via Cloudflare routing)
        [DataMember] public string Sensitivity = "normal";   // spam filter: low, normal, high
        [DataMember] public bool SentSavedByServer;    // Gmail / Outlook.com save sent mail themselves
        [DataMember] public bool Off;
        // 1.4: the calendar for this account (CalSync140.cs) - off until you turn it on; CalDAV address and user name if they differ
        [DataMember] public bool CalendarOn; [DataMember] public string CalDavUrl; [DataMember] public string CalUser;
        // 1.6: tasks and contacts sync (off until you turn them on), the address book new contacts go to, CardDAV / ManageSieve addresses
        [DataMember] public bool TasksOn; [DataMember] public bool ContactsOn; [DataMember] public string AddressBook; [DataMember] public string CardDavUrl;
        [DataMember] public string SieveHost; [DataMember] public int SievePort;
        // 1.7: "graph" = a Microsoft 365 account read and sent through Microsoft Graph (Graph170.cs), null = IMAP / SMTP;
        // S/MIME (Smime170.cs): the certificate (thumbprint, from CurrentUser\My) and whether new mail is signed / encrypted by default;
        // the offline copy (Offline170.cs): newest400 (default), 3months, 1year, all - and whether its download is paused
        [DataMember] public string Kind; [DataMember] public string SmimeCert; [DataMember] public bool SmimeSign, SmimeEncrypt;
        [DataMember] public string OfflineScope; [DataMember] public bool OfflinePaused;
        [DataMember] public string BridgeCert;   // 2.2: Proton Mail Bridge - the SHA-256 of the certificate you trusted for it on this PC (Proton220.cs)
        [DataMember] public string SigNew, SigReply;   // 1.9: the signatures (Profile.Signatures ids) for new mail and for replies / forwards; null = none (Signatures190.cs)
        public string Display { get { return string.IsNullOrEmpty(Label) ? Email : Label; } }
    }

    // ---- a sorting rule (Settings > Rules, or "Create rule from this email")
    [DataContract]
    public class Rule
    {
        [DataMember] public string Id;
        [DataMember] public string Name;
        [DataMember] public bool On = true;
        [DataMember] public string Account;            // null = every account
        // conditions (all that are set must match; text matches are "contains", case-insensitive)
        [DataMember] public string From; [DataMember] public string Subject; [DataMember] public string To; [DataMember] public string ListId;
        [DataMember] public bool? HasAttachment;
        // actions
        [DataMember] public string MoveTo;             // folder name on the server
        [DataMember] public string Label;              // local label (and an IMAP keyword where the server takes them)
        [DataMember] public bool MarkRead; [DataMember] public bool Star; [DataMember] public bool SkipInbox; [DataMember] public bool Notify;
        [DataMember] public bool Delete;              // 1.3: move it to Trash (never deleted for good)
        [DataMember] public string Category;           // people, newsletters, receipts, notifications
        [DataMember] public int Hits;
        // 1.8: where it runs (ServerRules180.cs): null = this PC, "server" = the mail server too (Sieve, Outlook inbox rules or Gmail filters);
        // the server's id for it, the actions the server does (this PC skips those), and what couldn't be converted
        [DataMember] public string RunsOn; [DataMember] public string ServerId; [DataMember] public List<string> ServerDoes; [DataMember] public string ServerNote;
    }

    [DataContract] public class Snooze { [DataMember] public string Key; [DataMember] public string Until; [DataMember] public string Subject; [DataMember] public string Account; [DataMember] public string MessageId; }   // 1.3: Account + Message-ID find it again after a move
    [DataContract]
    public class Queued
    {
        [DataMember] public string Id; [DataMember] public string Account; [DataMember] public string SendAt; [DataMember] public string Mime;   // base64 of the whole message
        [DataMember] public string To; [DataMember] public string Subject; [DataMember] public bool Undoable; [DataMember] public string Error; [DataMember] public int Tries;
        [DataMember] public bool OkLate;   // 2.1: more than a day overdue, and you said send it anyway (Due210.cs)
    }
    [DataContract] public class MoveNote { [DataMember] public string Sender; [DataMember] public string Folder; [DataMember] public string When; }
    [DataContract] public class Masked { [DataMember] public string Address; [DataMember] public string RuleId; [DataMember] public string Note; [DataMember] public string Created; [DataMember] public bool Off;
        [DataMember] public string Site; [DataMember] public string Source; [DataMember] public bool Kept;   // 2.1: the site it's for, "keys" / "app", and Off with its rule kept (disabled) so it can be turned on again
        // 2.1.1 (MaskedSync211.cs): learned through Hallow Email Sync from another PC (no rule id here), where its mail is forwarded to, and a
        // request from the phone ("on" / "off" / "delete") that waits for a PC with the domain set up. Missing in 2.1 files: false / null.
        [DataMember] public bool FromSync; [DataMember] public string To; [DataMember] public string Want; }

    // ---- everything personal, encrypted (Vault)
    [DataContract]
    public class Profile
    {
        [DataMember] public List<Account> Accounts = new List<Account>();
        [DataMember] public List<Rule> Rules = new List<Rule>();
        [DataMember] public Dictionary<string, string> SenderCategory = new Dictionary<string, string>();   // address or @domain -> category the user picked
        [DataMember] public List<string> ImageSenders = new List<string>();      // "Load images from this sender"
        [DataMember] public List<string> Known = new List<string>();             // addresses mail has come from (first-time note)
        [DataMember] public List<string> Trusted = new List<string>();           // people you've written to: never spam
        [DataMember] public List<string> ScreenerOk = new List<string>();        // approved in the Screener
        [DataMember] public List<string> ScreenerNo = new List<string>();        // screened out
        [DataMember] public Dictionary<string, List<string>> Labels = new Dictionary<string, List<string>>();   // message key -> labels
        [DataMember] public List<Snooze> Snoozed = new List<Snooze>();
        [DataMember] public List<Queued> Outbox = new List<Queued>();
        [DataMember] public List<MoveNote> Moves = new List<MoveNote>();        // for "you always move X to Y" (newest 400)
        [DataMember] public Dictionary<string, int[]> Opens = new Dictionary<string, int[]>();   // newsletter sender -> [received, opened]
        [DataMember] public List<string> Dismissed = new List<string>();         // suggestions the user said no to
        [DataMember] public BayesData Bayes;
        [DataMember] public List<Masked> MaskedAddresses = new List<Masked>();
        [DataMember] public string CfZone;            // Cloudflare: the domain (e.g. hallowservices.com) - the token itself is in secrets.dat
        [DataMember] public string CfZoneId; [DataMember] public string CfForwardTo;
        // 1.3: contacts, templates, invite answers, unsubscribes, snoozed mail on its way back to the inbox (Contacts130.cs, Templates130.cs, Invites130.cs)
        [DataMember] public List<Contact> Contacts = new List<Contact>();
        [DataMember] public List<string> ContactsHidden = new List<string>();   // addresses you removed: not added again by themselves
        [DataMember] public bool ContactsBuilt;
        [DataMember] public List<Template> Templates = new List<Template>();
        [DataMember] public bool TemplatesSeeded;
        [DataMember] public Dictionary<string, string> InviteReplies = new Dictionary<string, string>();   // event UID -> ACCEPTED / TENTATIVE / DECLINED
        [DataMember] public Dictionary<string, string> Unsubscribed = new Dictionary<string, string>();    // sender -> when
        [DataMember] public List<string> Returning = new List<string>();        // account|Message-ID of snoozed mail moved back to the inbox
        // 1.5: follow-ups ("Remind me if no reply" / "Remind me"), pinned and muted conversations (FollowUps150.cs, Pin150.cs)
        [DataMember] public List<FollowUp> FollowUps = new List<FollowUp>();
        [DataMember] public List<ConvMark> Pinned = new List<ConvMark>();
        [DataMember] public List<ConvMark> Muted = new List<ConvMark>();
        // 1.6: saved searches, Quick Steps, contact groups and synced address books, automatic replies, read receipts you answered
        [DataMember] public List<SavedSearch> Searches = new List<SavedSearch>();
        [DataMember] public List<QuickStep> QuickSteps = new List<QuickStep>(); [DataMember] public bool QuickStepsSeeded;
        [DataMember] public List<ContactGroup> Groups = new List<ContactGroup>(); [DataMember] public List<ContactBook> Books = new List<ContactBook>();
        [DataMember] public List<ContactLink> ContactDeletes = new List<ContactLink>(); [DataMember] public Dictionary<string, string> ContactSyncState = new Dictionary<string, string>();
        [DataMember] public Dictionary<string, string> SmimeCerts = new Dictionary<string, string>();   // 1.7: senders' certificates (address -> DER, base64) from signed mail you got
        [DataMember] public string NewContactsAccount;   // the account whose address book (Account.AddressBook) gets contacts you make; null = this PC only
        [DataMember] public List<AutoReply> AutoReplies = new List<AutoReply>();
        [DataMember] public Dictionary<string, string> Receipts = new Dictionary<string, string>();   // account|Message-ID -> sent / declined
        // 1.8: colour categories (Categories180.cs), recent searches (Search180.cs), shared and delegate mailboxes (Shared180.cs), mail merges (MailMerge180.cs)
        [DataMember] public List<CategoryDef> Categories = new List<CategoryDef>(); [DataMember] public bool CategoriesSeeded;
        [DataMember] public List<string> RecentSearches = new List<string>();
        [DataMember] public List<SharedBox> SharedBoxes = new List<SharedBox>();
        [DataMember] public List<MergeRun> Merges = new List<MergeRun>();
        // 1.9: VIPs and the Focused / Other teaching (Vip190.cs), sweeps and their last run (Sweep190.cs), ignored conversations (Ignore190.cs),
        // repeating mail (Repeat190.cs), several signatures per account (Signatures190.cs), smart cards found in mail (SmartCards190.cs)
        [DataMember] public List<string> Vips = new List<string>(); [DataMember] public Dictionary<string, string> FocusMoves = new Dictionary<string, string>(); [DataMember] public Dictionary<string, int> FocusOpens = new Dictionary<string, int>();
        [DataMember] public List<Sweep> Sweeps = new List<Sweep>(); [DataMember] public List<SweepRun> SweepRuns = new List<SweepRun>(); [DataMember] public string SweepsRan;
        [DataMember] public List<ConvMark> Ignored = new List<ConvMark>();
        [DataMember] public List<RepeatMail> Repeats = new List<RepeatMail>();
        [DataMember] public List<SigDef> Signatures = new List<SigDef>(); [DataMember] public bool SignaturesMoved;
        [DataMember] public Dictionary<string, List<SmartCard>> Cards = new Dictionary<string, List<SmartCard>>(); [DataMember] public List<string> CardsDismissed = new List<string>();
        [DataMember] public List<BlockedSender> Blocked = new List<BlockedSender>();   // 2.1: blocked senders and domains (Block210.cs)
        [DataMember] public List<PgpPeer> PgpPeers = new List<PgpPeer>();   // 2.2: other people's PGP public keys (Pgp220.cs); 2.3: in Hallow Email Sync too (PgpSync230.cs)
        [DataMember] public List<PgpSyncKey> PgpSyncKeys = new List<PgpSyncKey>();   // 2.3: every public key that came through Sync (this PC's copy of what's shared)
        [DataMember] public List<string> PgpRemoved = new List<string>();   // 2.3: fingerprints you removed here, until the removal is in Sync
        [DataMember] public List<string> PgpDropped = new List<string>();   // 2.3: "FINGERPRINT|address" - an address taken off a key that other addresses still use

        public void Fix()
        {
            if (Accounts == null) Accounts = new List<Account>(); if (Rules == null) Rules = new List<Rule>();
            if (SenderCategory == null) SenderCategory = new Dictionary<string, string>(); if (ImageSenders == null) ImageSenders = new List<string>();
            if (Known == null) Known = new List<string>(); if (Trusted == null) Trusted = new List<string>();
            if (ScreenerOk == null) ScreenerOk = new List<string>(); if (ScreenerNo == null) ScreenerNo = new List<string>();
            if (Labels == null) Labels = new Dictionary<string, List<string>>(); if (Snoozed == null) Snoozed = new List<Snooze>();
            if (Outbox == null) Outbox = new List<Queued>(); if (Moves == null) Moves = new List<MoveNote>();
            if (Opens == null) Opens = new Dictionary<string, int[]>(); if (Dismissed == null) Dismissed = new List<string>();
            if (MaskedAddresses == null) MaskedAddresses = new List<Masked>();
            if (Contacts == null) Contacts = new List<Contact>(); if (ContactsHidden == null) ContactsHidden = new List<string>(); if (Templates == null) Templates = new List<Template>();
            if (InviteReplies == null) InviteReplies = new Dictionary<string, string>(); if (Unsubscribed == null) Unsubscribed = new Dictionary<string, string>(); if (Returning == null) Returning = new List<string>();
            if (FollowUps == null) FollowUps = new List<FollowUp>(); if (Pinned == null) Pinned = new List<ConvMark>(); if (Muted == null) Muted = new List<ConvMark>();   // 1.5
            foreach (var f in FollowUps) if (f.Refs == null) f.Refs = new List<string>();
            if (Searches == null) Searches = new List<SavedSearch>(); if (QuickSteps == null) QuickSteps = new List<QuickStep>(); if (Groups == null) Groups = new List<ContactGroup>();   // 1.6
            if (Books == null) Books = new List<ContactBook>(); if (ContactDeletes == null) ContactDeletes = new List<ContactLink>(); if (ContactSyncState == null) ContactSyncState = new Dictionary<string, string>();
            if (AutoReplies == null) AutoReplies = new List<AutoReply>(); if (Receipts == null) Receipts = new Dictionary<string, string>();
            if (SmimeCerts == null) SmimeCerts = new Dictionary<string, string>();   // 1.7
            if (Categories == null) Categories = new List<CategoryDef>(); if (RecentSearches == null) RecentSearches = new List<string>(); if (SharedBoxes == null) SharedBoxes = new List<SharedBox>(); if (Merges == null) Merges = new List<MergeRun>();   // 1.8
            foreach (var r in Rules) if (r.ServerDoes == null) r.ServerDoes = new List<string>();
            foreach (var mr in Merges) { if (mr.Ids == null) mr.Ids = new List<string>(); if (mr.Failed == null) mr.Failed = new List<string>(); }
            CategoryList.Migrate(this);
            if (Vips == null) Vips = new List<string>(); if (FocusMoves == null) FocusMoves = new Dictionary<string, string>(); if (FocusOpens == null) FocusOpens = new Dictionary<string, int>();   // 1.9
            if (Sweeps == null) Sweeps = new List<Sweep>(); if (SweepRuns == null) SweepRuns = new List<SweepRun>(); if (Ignored == null) Ignored = new List<ConvMark>(); if (Repeats == null) Repeats = new List<RepeatMail>();
            if (Signatures == null) Signatures = new List<SigDef>(); if (Cards == null) Cards = new Dictionary<string, List<SmartCard>>(); if (CardsDismissed == null) CardsDismissed = new List<string>();
            foreach (var m in Ignored) if (m.Ids == null) m.Ids = new List<string>(); foreach (var r in SweepRuns) { if (r.Moves == null) r.Moves = new List<SweepMove>(); if (r.Lines == null) r.Lines = new List<string>(); } foreach (var r in Repeats) if (r.Every < 1) r.Every = 1; foreach (var g in Signatures) if (g.Images == null) g.Images = new List<string[]>();
            Signatures190.Migrate(this);
            if (Blocked == null) Blocked = new List<BlockedSender>(); Blocked.RemoveAll(b => b == null || string.IsNullOrWhiteSpace(b.Value)); foreach (var b in Blocked) { if (b.Server == null) b.Server = new List<string>(); b.Value = b.Value.Trim().ToLowerInvariant(); }   // 2.1
            if (PgpPeers == null) PgpPeers = new List<PgpPeer>(); PgpPeers.RemoveAll(x => x == null || string.IsNullOrEmpty(x.Email) || string.IsNullOrEmpty(x.Key));   // 2.2
            if (PgpSyncKeys == null) PgpSyncKeys = new List<PgpSyncKey>(); PgpSyncKeys.RemoveAll(x => x == null || string.IsNullOrEmpty(x.Fp) || string.IsNullOrEmpty(x.Key)); foreach (var k in PgpSyncKeys) if (k.Emails == null) k.Emails = new List<string>();   // 2.3
            if (PgpRemoved == null) PgpRemoved = new List<string>(); if (PgpDropped == null) PgpDropped = new List<string>(); foreach (var x in PgpPeers) if (x.KeptOld == null) x.KeptOld = new List<string>();
            foreach (var q in QuickSteps) if (q.Actions == null) q.Actions = new List<QuickAction>();
            foreach (var g in Groups) if (g.Members == null) g.Members = new List<string>();
            foreach (var m in Pinned.Concat(Muted)) if (m.Ids == null) m.Ids = new List<string>();
            foreach (var ct in Contacts) { if (ct.Emails == null) ct.Emails = new List<string>(); if (ct.Links == null) ct.Links = new List<ContactLink>(); }
            foreach (var a in Accounts) { if (a.SendAs == null) a.SendAs = new List<string>(); if (string.IsNullOrEmpty(a.Sensitivity)) a.Sensitivity = "normal"; }
        }
        static string FilePath { get { return Path.Combine(MailSettings.Dir, "profile.bin"); } }
        public static Profile Load()
        {
            try { var b = Vault.ReadFile(FilePath); var p = b == null ? null : Json.Read<Profile>(b); if (p != null) { p.Fix(); return p; } } catch { }
            var d = new Profile(); d.Fix(); return d;
        }
        static readonly object saveLock = new object();   // 1.8.1: static - DataContract loading skips field initialisers, so an instance lock was null for a loaded profile
        public void Save()
        {
            if (MailSettings.Frozen) return;
            lock (saveLock) { byte[] b; lock (this) b = Json.Bytes(this); Vault.WriteFile(FilePath, b); }
        }
        public Account Find(string id) { return Accounts.Find(a => a.Id == id); }
    }
}
