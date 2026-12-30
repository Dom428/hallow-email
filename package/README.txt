HALLOW EMAIL 2.5 - a private desktop email client, Hallow style

INSTALL: right-click the zip > Properties > Unblock, Extract All, then double-click INSTALL.bat (no admin needed).
It installs to %LOCALAPPDATA%\Programs\Hallow Email. Your data: %APPDATA%\HallowEmail (encrypted).

WHAT'S NEW IN 2.5
- A new look: neutral black or clean white, rounder corners, the pages as icons in a slim bar on the left (hover for
  the name): Today, Mail, Calendar, Tasks, Contacts and Settings. Your folders stay a list with names beside it.

WHAT'S NEW IN 2.4
- Switches, tabs and option buttons work for screen readers and other accessibility tools (before, they only looked switched: nothing was saved).

WHAT'S NEW IN 2.3
- Encrypted PGP mail hides its subject too: the real subject (and From, To, Cc, Date, Message-ID) goes inside the
  encrypted part as protected headers, the way Thunderbird and Proton do it, and "..." goes outside. A switch in
  Settings > Encryption keeps the subject outside if you need to. Signed-only mail keeps its subject.
- Encrypted subjects from Thunderbird, Proton and other PGP apps show in the list, the reader, search and replies once
  the email is decrypted. A signed email whose outer subject was changed on the way shows the signed one (in amber).
- Undo send on a PGP email reopens it decrypted, with its real subject.
- Other people's PGP public keys go to your other PCs through Hallow Email Sync - public keys only, never your secret
  keys or passphrases. The same key is merged (the newer copy wins); a different key for someone is a warning you
  choose on, never a silent switch. Removing a key removes it on your other PCs; a key one PC just doesn't use stays.
  Settings > Encryption shows which keys came from Sync. The phone app doesn't read PGP keys yet.

WHAT'S NEW IN 2.2
- PGP (OpenPGP): Settings > Encryption - create a key (Curve25519, or RSA 4096) with a passphrase, import or export
  .asc keys. Your secret keys stay on this PC (DPAPI, and locked by your passphrase) and never go through Sync.
- Encrypt (PGP) and Sign (PGP) when you write (PGP/MIME, attachments included). Encrypting needs everyone's key - it
  says who's missing. PGP doesn't hide the subject or who the email is to.
- PGP mail you get is decrypted and its signature checked: "Encrypted with PGP", "Signed by ...", and a red warning
  when an email was changed after it was signed. Keys from Autocrypt, attachments or WKD (asks only the recipient's
  own mail domain; a setting) - always shown with their fingerprint, and a changed key is a warning.
- Proton Mail through Proton Mail Bridge: Add account > Proton Mail (via Bridge), with the Bridge password that Bridge
  shows (not your Proton password). Bridge's certificate is pinned on this PC after you confirm its fingerprint.
- Ships BouncyCastle.Cryptography.dll 2.7.0 (MIT) for PGP. The phone app doesn't do PGP yet.

WHAT'S NEW IN 2.1.1
- Masked addresses go to your other PCs and the Hallow Email phone app through Hallow Email Sync (never the Cloudflare
  token). Another PC shows them as "from your other PC"; changing one there needs that PC's own Cloudflare setup.
- The phone's Turn off / Turn on / Delete for a masked address are requests: the PC with your domain connected does
  them at its next sync (only for addresses it knows) and logs it.

WHAT'S NEW IN 2.1
- Block sender (right-click an email or the reader's More menu): mail from that address or domain goes straight to Junk -
  also on Outlook, Gmail or your mail server where you already allowed rules on the server. Unblock in Settings > Blocked senders.
- Report phishing: asks first, moves it to Junk and teaches the spam filter.
- DKIM and DMARC are checked by Hallow Email itself; the reader says in plain words whether the sender's domain vouches for
  the email, with your provider's verdict as a second opinion. "Couldn't check" never means "fake".
- Send later, snooze, follow-ups and repeating email now work while Hallow Email is closed (one scheduled task for your
  Windows user, no admin rights, only while something is waiting). Mail more than a day late is never sent without asking.
  Settings > Sending turns it off; uninstalling removes the task.
- Share a Google or Microsoft calendar with View or Edit access (calendar ... menu) - asks first.
- Working hours (Settings > Working hours): shaded in the calendar and used by Find a time. My Day: drag a task onto the
  week to book time for it; Book focus time finds the next free stretch.
- Masked addresses for Hallow Keys: Keys can ask for a new masked address while you sign up - you confirm it here.
  Mail to a masked address shows "via <site>", and replies go out from it.
- No new Google or Microsoft permissions.

WHAT'S NEW IN 2.0
- Hallow Email Sync (Settings > Sync): your VIPs, rules, sweeps, Quick Steps, saved searches, signatures, templates,
  learned contacts, snoozes, follow-ups and more go between your PCs and the phone app through a folder you pick
  (OneDrive suggested). End-to-end encrypted; a new device joins with a QR code or 12 words. Never passwords or mail.
- A Today page: meetings with Join, tasks due, follow-ups, deliveries, VIP mail and snoozes - it can be your home view.
- Safe start: if Hallow Email can't start twice in a row it starts in Safe mode and shows what went wrong.
  Settings > Diagnostics tests each account's connection step by step, keeps an optional scrubbed log, and can
  rebuild the cache or reset the look (both with Undo).
- Big mailboxes stay quick: 50,000 messages open in about a second; search uses an index.
- Accessibility: screen-reader names everywhere, F6 between panes, ? for keyboard shortcuts, text size 90-150%
  (Ctrl+Plus / Minus / 0), Windows high contrast.
- Moving in (Settings > Moving in): contacts from Outlook / Google CSV or vCard, mail from Thunderbird or folders of
  .eml files (Windows Live Mail), and Outlook signatures - you see what's in them first (contacts and
  signatures can be undone).
- A What's new card after updates; Settings > About has the version history and keyboard shortcuts.
- No new Google or Microsoft permissions.

WHAT'S NEW IN 1.9
- Smart cards: deliveries, flights, stays, bookings and bills get a card from what the email itself says (nothing is looked
  up online), with Add to calendar / Make a task / Open tracking page, and a Deliveries & trips page.
- Online meetings: a Join button for Teams, Zoom, Meet, Webex and Jitsi in Next up, reminders and events; new events can
  add a Teams meeting (Microsoft 365) or a Google Meet (Google Calendar).
- VIPs (the crown next to a name) and Focused / Other inside People - always says why; Settings > Inbox.
- Sweep (More menu): keep only the latest from a sender, or move their older / all mail - asks first, undo for 24 hours.
- Ignore conversation: it and its future replies go to Trash. Stop ignoring is in Settings > Inbox.
- Repeating email (Repeat... in a new email) and a Scheduled page for repeating and Send later mail.
- Read aloud (Windows voices) and focus reading (F11).
- Several signatures per account, with pictures and Import from HTML.
- A lock screen: unlock with Windows Hello or your Windows password; locks after 15 minutes away, when Windows locks or
  with Ctrl+L (Settings > Privacy to change or turn it off). Nothing about your mail shows while it's locked.
- Includes the 1.8.1 fix. No new Google or Microsoft permissions.
- For Hallow Hub / Remote: the pipe has `lock`; status.json adds locked, lockOn, vips, focused, sweeps, repeating, scheduled.

WHAT'S NEW IN 1.8
- Meetings you organise: add people to an event and Hallow Email sends the invitations - it always shows who they go
  to and asks first. Answers show on the event; changes and cancellations ask first too. Add a room on Microsoft 365.
- Shared and delegate mailboxes (Settings > Accounts > Shared mailboxes...): a team inbox shows under the account, and
  you can send as / on behalf of it if you've been given that right.
- Rules can run on the server (Microsoft 365, Gmail filters or Sieve), so they work while your PC is off.
- Colour categories like Outlook's (Settings > Categories, Ctrl+F2..F12, "Categorize" on mail and events).
- Folders On this PC: mail kept only on your PC, encrypted and searchable. "Archive old mail to this PC" asks first.
- Better search: a search options button, recent searches and "Search the server" for mail that isn't on your PC yet.
- Calendar: a second time zone, Print / Save as PDF, and a Birthdays calendar from your contacts.
- Mail merge (Settings > Mail merge): one personal email to each person in a group or CSV file, one at a time, with a
  preview, a confirmation listing everyone, and Pause / Cancel the rest.
- New Google / Microsoft permissions are asked for only when you turn that feature on - see the README ("What you need
  to do") for the exact ones.

WHAT'S NEW IN 1.7
- Microsoft 365 work or school accounts (Add an account > Microsoft 365): mail through Microsoft Graph, so it works
  even where IMAP is turned off. Needs your own Entra app with Mail.ReadWrite, Mail.Send and offline_access (README,
  "What you need to do").
- Find a time (Calendar > Find a time): everyone's busy / free times in a grid with the first times that suit everyone.
  Calendars others share with you show under "Shared with me".
- S/MIME: sign and encrypt mail with your own certificate (Settings > Accounts > Certificate...); signed and encrypted
  mail shows a Security card.
- Make Hallow Email your default mail app for mailto: links (Settings > Apps) - Undo takes it back.
- Full offline copy (Settings > Storage): keep the last 3 months, the last year or everything on this PC, encrypted,
  downloaded in the background with Pause. Search covers all of it.
- Gmail labels as folders, All Mail, and "Gmail labels..." to add or take away labels. No duplicates.

WHAT'S NEW IN 1.6
- Tasks, like Outlook's To Do: My Day, Planned, Important, Flagged email, your own lists, due dates, reminders,
  repeating tasks and steps. "Flag as task" on any email. Syncs with Google Tasks, Microsoft To Do or CalDAV task
  lists - only for accounts where you turn it on (Settings > Accounts > Tasks...).
- Contacts sync with Google, Microsoft or CardDAV (Settings > Accounts > Contacts...), merged with the contacts learned
  from your mail. Contact groups you can send to in one go.
- Automatic replies (Settings > Accounts > Automatic replies...), set on the server so they work while your PC is off.
- Writing: spell check, pictures in the text, tables, @mentions, drafts saved as you go, and Reply right from the
  new-mail note.
- Saved searches in the side bar, and Quick Steps: several actions in one click (Ctrl+Shift+1..9).
- Read receipts: you're asked when someone wants one (Settings > Reading), and you can ask for one.
- Open any email in its own window (double-click or Shift+Enter); reading pane right, below or off; compact rows.
- Google / Microsoft accounts: each new feature asks for its own permission only when you turn it on. See the README
  ("What you need to do") for the APIs and permissions to add to your own Google / Entra app.

WHAT'S NEW IN 1.5
- Follow-ups: "Remind me if no reply" when you write (1, 3 or 7 days, or a date). The Waiting for reply view lists
  them. No reply in time: the email comes back to the top of your inbox with "No reply yet" and a quiet note (held while
  you play). A reply clears it by itself. "Remind me" on any email you got brings it back later too.
- Pin a conversation to the top of the inbox (P); mute one so new replies skip the inbox without a note (M).
- An Attachments view: every attachment in your mail, by kind (images, PDFs, documents, archives), search and sort.
  Opening one checks it and scans it with Microsoft Defender first, like the reader.
- Clean up mail from a sender: archive it all, move it all to Trash, or keep the newest few - it asks first, shows
  progress, and Undo moves everything back for 10 minutes. Optionally a rule for their future mail.
- Save an email as .eml or PDF, or print it (you pick the printer). Settings > Backup exports a folder or a whole
  account to .mbox files (Stop any time - it carries on next time) and imports .mbox / .eml files (asks first, skips
  ones already there).

WHAT'S NEW IN 1.4
- A Calendar tab, like Outlook's: day, week, month and agenda views, Today, keyboard shortcuts, time zones, light / dark.
- Make, change and delete events; drag to move or resize; all-day and repeating events, with "just this one / all events".
- Reminders as Hallow-style notes (Open, Snooze, Dismiss); ones missed while it was closed show at start.
- Accepting an invite puts it on your calendar; the organiser's updates and cancellations change it there.
- Two-way sync: iCloud / Fastmail / Yahoo and other CalDAV calendars (app password), Google Calendar and Outlook /
  Microsoft 365 (the sign-in the account already uses). Offline changes wait and go up later; when an event changed in
  both places you choose Keep mine or Keep theirs. Plus an "On this PC" calendar. Show / hide and colour per calendar.
- In the inbox: a "Next up" card and a heads-up 10 minutes before a meeting. Search events; .ics export and import.
- FIRST TIME: Settings > Accounts > Calendar... for each account. Google and Microsoft accounts ask for calendar
  permission then (Google: enable the Calendar API and the .../auth/calendar scope in your own Cloud project first;
  Microsoft: add Graph's Calendars.ReadWrite to your Entra app). CalDAV accounts: check the address, Test and turn on.

WHAT'S NEW IN 1.3
- Contacts: an address book built from your mail (add, edit, merge, favourites) with a card showing your recent mail with
  each person. To / Cc / Bcc suggest people as you type.
- Calendar invites show as a card with the time in your time zone. Accept / Tentative / Decline send a standard calendar
  reply (after you confirm); Add to calendar opens the event in your calendar app.
- Snoozed mail comes back to the inbox, unread and at the top - even if Hallow Email was closed (it catches up when it
  starts). Send later catches up the same way.
- An Unsubscribe button on newsletters in the reader (always asks first).
- Templates and quick replies; a signature per account in new mail, replies and forwards (it swaps when you change From).
- Rules can delete mail (to Trash), and Run now... runs a rule on a folder you pick after showing how many messages match.

WHAT'S NEW IN 1.2.2
- Update prompts show the full version number (e.g. v1.4.1).

WHAT'S NEW IN 1.2.1
- Cleaner wording: Hallow's own names on everyday screens; the parts that power it are listed under Settings > About

WHAT'S NEW IN 1.2
- A cleaner, calmer look matching Hallow Hub: quiet buttons, rounded corners, the accent only on New email / Send,
  unread mail in bold (not colour), quick actions (archive, delete, read / unread, star) when you point at a message,
  Cc / Bcc folded away until you need them, slim scroll bars, and a layout that still fits the narrowest window.

WHAT'S NEW IN 1.1
- Settings > Accounts says why an account needs attention, in plain words: the sign-in failed, an app password is
  needed, the server can't be reached, or the mailbox / provider limit is full.
- Hallow Remote and Hub can show unread mail per account and that reason (by your own account label - Hallow Email never
  adds your address).

WHAT'S NEW IN 1.0
- IMAP / SMTP accounts with app passwords: Gmail, Outlook / Hotmail, Yahoo, iCloud, or any provider. The add-account
  wizard shows how to make an app password. Optional OAuth sign-in for Gmail / Microsoft with a client ID you register.
- One inbox for every account, sorted into People / Newsletters / Receipts / Notifications (move a sender to change it),
  plus each account's folders, conversations, and search across the encrypted local cache. New mail arrives at once (IMAP IDLE).
- Privacy: remote images and tracking pixels blocked (Hallow Shield's lists when present), "Load images from this sender",
  links show where they really go and warn when the text names another site. HTML mail is shown in a locked-down WebView2
  (no scripts, nothing remote) or as plain text.
- Safety: phishing hints (brand-name senders, look-alike domains, SPF / DKIM / DMARC results, first-time senders),
  attachment flags (programs, macros, double extensions, archives with programs) and a Microsoft Defender scan before
  anything opens.
- A private spam filter that learns from your clicks (moves spam to Junk - never deletes), rules, suggestions, the
  Screener for first-time senders, labels and bulk actions.
- Unsubscribe finder with one-click unsubscribe (asks first). Undo send, Send later, Snooze, drafts saved to the server.
- Your own domain with Cloudflare Email Routing, and masked addresses (needs a Cloudflare API token you create).
- Hallow family link: Hallow Hub's icon, quiet notes for mail from People (not while you play), light and dark.

YOU NEED TO
- Make an app password for each account (the wizard explains it), or register your own OAuth client ID.
- For your own domain: turn on Cloudflare Email Routing and verify your inbox there (the "Your addresses" page explains it).

Licences: MailKit / MimeKit (MIT), BouncyCastle (MIT), Microsoft WebView2 SDK, .NET packages (MIT), Font Awesome Free (CC BY 4.0) - see licenses\.
