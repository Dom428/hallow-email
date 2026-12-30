# Hallow Email

**A private desktop email client, Hallow style.**

Part of the Hallow family of Windows apps. Hallow Email reads your IMAP accounts (Gmail, Outlook / Hotmail, Yahoo, iCloud or any
provider) and Microsoft 365 work or school accounts in **one inbox sorted into People, Newsletters, Receipts and Notifications**, keeps an **encrypted** copy on your PC for
fast search, blocks **remote images and trackers**, warns about **phishing** and risky **attachments**, filters **spam** privately
on your PC, and lets you **unsubscribe** in one click. No company server, no cloud account, no telemetry: your PC talks only to your
own mail servers (and Cloudflare, if you set up masked addresses). Light and dark mode.

**New in 2.5:** A new look: neutral black or clean white, rounder corners, the pages as icons in a slim bar on the left (hover for the name) - Today, Mail, Calendar, Tasks, Contacts and Settings. The folders stay a list with names.

**New in 2.4:** Switches, tabs and option buttons work for screen readers and other accessibility tools (before, they only looked switched: nothing was saved).

**New in 2.3: encrypted subjects (PGP protected headers), and other people's PGP keys on all your PCs.**
- **The subject is encrypted too.** Encrypted PGP mail now carries the real From, To, Cc, Reply-To, Subject, Date, Message-ID,
  In-Reply-To and References inside the encrypted part (`protected-headers="v1"`, the way Thunderbird, Proton, K-9 and Enigmail
  write it - never Bcc), and goes out with **"..."** as its subject. A switch in Settings > Encryption (**Hide the subject of
  encrypted mail**, on) keeps the subject outside if you need it. Signed-only mail carries the same headers under its signature and
  keeps its subject. The outbox, Undo send, follow-ups and Waiting for reply show the real subject.
- **Reading**: when the decrypted part (or a signature that checks out) has protected headers - `protected-headers="v1"` or RFC 9788's
  `hp="cipher"` / `hp="clear"` - its subject is the one in the list, the reader, search and replies ("Re: Cabin keys", not "Re: ...").
  Locked mail shows "..." until you unlock your key. The "Subject: ..." part Thunderbird and Enigmail add for older apps, and RFC
  9788's legacy display lines, are hidden. If a signed email's outer subject was changed on the way, the signed one is shown and the
  card (amber) says what the outside said. Mail from apps without protected headers is shown as before, and the card says its
  subject wasn't hidden. "..." subjects no longer join unrelated encrypted mail into one conversation.
- **Undo send** on a PGP email opens it again as you wrote it - decrypted with your key (asks to unlock if needed), the real subject,
  Encrypt / Sign (PGP) back on, your attached key not doubled. (Before, it reopened the encrypted blob.)
- **Other people's PGP public keys in Hallow Email Sync** (a new record type, `pgpkey`): the keys you added for your contacts go to your
  other PCs - **public keys only, never your own secret keys or passphrases**, never a changed key you haven't accepted. They're merged
  by fingerprint: of two copies of the same key the newer one wins (a renewed expiry or a revocation spreads). A key from Sync for an
  address that has none is used; if this PC's key for that address also came from Sync, a newer key replaces it; if you added a
  different key here yourself, it's shown as **"A different key arrived ... (from your other PC)"** and you choose - never switched
  silently, and a key you decline isn't offered again. Settings > Encryption marks keys **from your other PC (Hallow Email Sync)**
  and says how many came from Sync.
- **Nothing another PC still has is deleted** unless you removed it: a key that's merely not used here (you kept your own, or chose
  Use the new key) stays in Sync. **Remove** takes the address off that key on all your PCs, or - when no other address uses the key -
  writes a tombstone and removes it everywhere. Adding it again brings it back.
- Older versions ignore the new record type and keep it, so the sync format stays v1. The phone app doesn't read PGP keys yet.

**New in 2.2: PGP (OpenPGP) encryption, and Proton Mail through Proton Mail Bridge.**
- **Your PGP keys** (Settings > Encryption): **Create a key** (Curve25519 - Ed25519 for signing, X25519 for encryption - or RSA
  4096 for older PGP apps) with a passphrase, **Import** an armored `.asc` (your secret key or someone's public key), **Export
  public key**, **Export secret key** (asks first, with a warning), **Delete** (asks first). Your secret keys stay on this PC only
  (see Privacy below) and never go through Sync. After you unlock a key it's remembered for this session only - 15 minutes by
  default (Never / 5 / 15 / 60 minutes); locking Hallow Email forgets it at once.
- **Other people's keys** come from their mail (an **Autocrypt** header, or an attached `.asc` / `application/pgp-keys` key - shown
  with **Add key**, never trusted silently), from **Import a key...**, or from **WKD** (Web Key Directory). Every key shows its
  fingerprint. If someone's key changes, Hallow Email warns you and keeps the old one until you choose **Use the new key** - it
  won't encrypt to them meanwhile. (2.3: they go to your other PCs through Hallow Email Sync.)
- **Writing**: **Encrypt (PGP)** and **Sign (PGP)** in the composer (shown when you have a key for the From address). Encrypting
  needs a key for every recipient - it says who's missing - and also encrypts to you, so the Sent copy opens. The email is PGP/MIME
  (RFC 3156) with the whole body inside, attachments included. **Attach my key** adds your public key; an Autocrypt header with
  your key goes on every email from that address (a setting, on). S/MIME and PGP can't be used on the same email.
- **Reading**: PGP/MIME and inline PGP (`-----BEGIN PGP MESSAGE-----`) are decrypted, and detached and cleartext signatures checked.
  The reader says **Encrypted with PGP**, **Signed by <name> <address> - key <short fingerprint>**, **Signature doesn't match - the
  email was changed after it was signed** (red), **Signed with a key you don't have** (with Look up their key / Add key), or
  **Unlock your key to read this** (asks for your passphrase). Like S/MIME, decrypted text is kept in the encrypted cache so search
  finds it.
- **What PGP doesn't hide**: who it's from and to, and when (2.2 didn't hide the subject either; 2.3 does).
- **WKD** ("Look up recipients' keys (WKD)", on by default): asks only the recipient's own mail domain - `openpgpkey.<domain>`
  then `<domain>` - over HTTPS. That server learns that someone looked up that address (and your IP address). No key servers.
- **Proton Mail (via Bridge)**: a new Add account choice. Proton Mail Bridge (Proton's app, paid plans) runs on this PC: Hallow
  Email talks to it at **127.0.0.1:1143 (IMAP) and 127.0.0.1:1025 (SMTP)**, STARTTLS - the ports stay editable. Use the **Bridge
  password** that Bridge shows, not your Proton password. Bridge's own certificate is shown with its SHA-256 fingerprint the first
  time ("Trust Proton Mail Bridge's certificate on this PC?") and then pinned: only that exact certificate is accepted, and you're
  asked again if it changes. This only ever applies to a Bridge account on 127.0.0.1 / ::1 / localhost - certificate checks are
  never turned off otherwise. If Bridge isn't running, it says so. Proton folders and labels show with their own names.
  Proton mail is already end-to-end encrypted on Proton's servers; Bridge decrypts it on this PC and hands it to Hallow Email.
- Hallow Email ships **BouncyCastle.Cryptography 2.7.0** (MIT) next to the exe for PGP. The phone app doesn't do PGP yet.

**New in 2.1.1: masked addresses on all your devices.**
- **Masked addresses sync** through Hallow Email Sync (a new record type, `masked`), so your other PCs and the Hallow Email phone app
  know them: the site, who made it (you or Hallow Keys), on / off, where its mail is forwarded and when it was made. **Never the
  Cloudflare token**, the zone or the rule ids.
- On another PC, Your addresses lists them as **from your other PC**, and mail sent to one shows **via <site>** with replies going out
  from it. Turning one off or on, or deleting it, there needs that PC's own Cloudflare setup for the same domain (its rule is found by
  address, and only Hallow Email's own rules are touched); otherwise the page says to connect the domain or use the PC that made it.
- The phone app has no Cloudflare token, so its **Turn off / Turn on / Delete are requests**: a PC with the domain connected carries
  one out at its next sync - only for an address it already knows, on its own domain - and writes it in the log. The page shows a
  request that is still waiting. A request for an address nobody shared is ignored and logged.
- Older versions ignore the new record, so nothing changes for them; the sync format stays the same (v1).
- **Fix for upgrades with sync on:** a record type that is new to a device (`masked` now, `blocked` in 2.1) is read from what the
  older version already kept before this device writes anything for it. Before, the first sync after the upgrade could write
  deletions for the other devices' entries of that type.

**New in 2.1: Block sender and Report phishing, DKIM and DMARC checked by the app, Send later while it's closed, calendar sharing, working hours and timeboxing, and masked addresses for Hallow Keys.**
- **Block sender** (right-click an email, or the reader's More menu): mail from that address - or everyone at its domain - goes
  straight to Junk, saying why. The mail already in your inbox from them moves to Junk too.
  - Where it can, the block is also made **on the server**, so your phone and webmail get it: an inbox rule on Outlook / Microsoft
    365, a filter on Gmail, and a Sieve rule on servers that use one. That only happens on accounts where you already allowed
    rules on the server - no new permission is asked. Elsewhere it's "this PC", and Settings says so for each sender.
  - **Unblock** is on the same menu and in Settings > Blocked senders. Blocked senders go to your other devices through Sync.
  - Webmail domains (gmail.com, outlook.com...) can't be blocked as a whole.
- **Report phishing** (same menus): asks first, moves the email to Junk and teaches the spam filter.
- **DKIM and DMARC checked on this PC**: Hallow Email checks each signature (DKIM, RFC 6376) with the sender's published key, and
  the sender's policy (DMARC, RFC 7489), itself. The reader says in plain words whether the domain vouches for the email.
  - Your provider's own verdict is shown as a second opinion, and the reader says when the two disagree.
  - It never calls mail "fake" just because the check couldn't run (offline, DNS down). Ed25519 signatures are "can't check here".
  - Answers from DNS are kept for a while, so the same sender isn't looked up again and again.
- **Send later, snooze, follow-ups and repeating email work while Hallow Email is closed**: when something is due, Windows starts
  Hallow Email in the background for a moment, with no window, to send it or bring it back.
  - It uses one scheduled task for your Windows user (no admin rights), only while something is waiting. A one-time card explains
    it; Settings > Sending turns it off.
  - Mail more than a day late (the PC was off) is never sent without asking: a card offers **Send it now** or **Open the Outbox**.
  - If Hallow Email is already open, the background start just hands over to it. Uninstalling removes the task.
- **Share your calendar** (the calendar's ... menu, or right-click a calendar): give someone **View** or **Edit** access to a Google
  or Microsoft calendar, see who has it, and remove it. It asks before sharing and before removing; Google or Microsoft emails them.
  CalDAV calendars say why they can't be shared from here.
- **Working hours** (Settings > Working hours): the calendar shades the time outside them, Find a time only suggests times inside
  them, and they can follow Outlook's working hours on a Microsoft account that already allows mailbox settings.
- **Timeboxing**: **My Day** in the calendar lists today's tasks - drag one onto the week to book time for it, or use **Book time on
  the calendar...** on a task. **Book focus time** (calendar ... menu) finds the next free stretch. Finishing a task offers to free the
  time booked for it.
- **Masked addresses for Hallow Keys**: Hallow Keys can ask for a new masked address while you sign up somewhere. Hallow Email always
  asks you first, then makes it. Mail sent to a masked address shows **via <site>**, and replies go out from that address.
  Your addresses lists each one's site, where it came from and how many emails came to it, with Copy, Turn off / Turn on and Delete.
- No new Google or Microsoft permissions.

**New in 2.0: Hallow Email Sync between your PCs and the phone app, a Today page, Safe start and diagnostics, fast big mailboxes, accessibility, and moving in from other apps.**
- **Hallow Email Sync** (Settings > Sync): Hallow Email's own data goes between your PCs and the Hallow Email phone app through a
  folder you pick. The suggested folder is OneDrive\Hallow Email Sync, and there is no Hallow server. That data is:
  - VIPs and Focused / Other teaching
  - colour categories, rules, sweeps, Quick Steps and saved searches
  - signatures, templates, learned contacts and groups
  - other people's PGP public keys (2.3 - never your own secret keys or passphrases)
  - snoozes, follow-ups and ignored conversations
  - card dismissals, image permissions and trusted senders
  - the look, if you want it too

  **Never passwords or mail.**
  - **Encryption:** everything in the folder is end-to-end encrypted (AES-256-GCM) with a key only your devices know. A new device
    joins by **scanning a QR code** (phone) or **typing 12 words** (PC).
  - **Conflicts:** each change is kept per field, so two devices editing different things never clash. For the same field, the
    newest change wins. OneDrive's conflict copies and half-downloaded files are handled.
  - **Sync...** lists your devices. From there you can **Remove** a lost one, **Add another device**, **Rotate key** (the other
    devices then ask for the new words) and **Turn off**.
  - **Safe for existing data:** joining never overwrites what the folder already has with this PC's older copies.
  - The format is a written contract for the phone app (EMAIL-SYNC-CONTRACT.md), with test vectors.
- **Today page** (it can be your home view: Settings > Home and readability > Start on Today):
  - A greeting, then today's meetings with **Join**, tasks due or overdue (tick them off there), follow-ups that came back,
    deliveries arriving, unread VIP mail and snoozed mail coming back today.
  - Every row opens what it's about. Nothing shows while the lock screen is up.
- **Safe start**: if Hallow Email doesn't finish starting twice in a row, it starts in **Safe mode**.
  - Paused in Safe mode: sync, calendar / tasks / contacts sync, rules, sweeps and smart cards. Your mail is still there and new
    mail still arrives.
  - A calm banner offers **Show what went wrong**, **Try normal start** and **Copy report** (scrubbed of names and addresses).
  - `HallowEmail.exe --safe` asks for Safe mode.
- **Diagnostics** (Settings > Diagnostics):
  - **Test connection** checks each account step by step in plain words: finding the server, the secure connection, signing in,
    instant new mail, sending. Nothing is sent.
  - An optional **diagnostic log** is scrubbed of addresses, names and passwords and capped at 2 MB.
  - **Rebuild cache...** fetches the cache again; the old one is kept aside until it finishes, and the rebuild can be undone.
  - **Reset look...** goes back to the default look and can be undone.
- **Big mailboxes stay quick**:
  - The message list and folder list only draw what's on screen.
  - Search uses a word index built in the background. Until it's ready, search reads everything, so it never misses mail.
  - Measured with 50,000 messages: the cache loads in about 0.75 s and the inbox is drawn and usable in about 1.1 s (test budget
    3 s). The real app starts with them in about 1.5 s (budget 15 s).
- **Accessibility**:
  - Every button, box and row has a name for screen readers, and message rows read as one sentence.
  - **F6** moves between the folder list, the message list and the reader, and **?** shows all keyboard shortcuts.
  - Every control shows a focus ring when you Tab to it.
  - **Text size** 90-150% (Ctrl+Plus / Minus / 0), multiplied by Windows' own text size.
  - **Windows high contrast** uses the system's colours.
  - Screen readers hear "Sent", the Undo send countdown and the number of new messages (never who they're from).
- **Moving in** (Settings > Moving in). You pick the files and see what's in them first. Added contacts and signatures can be undone straight away.
  - **Contacts** from Outlook or Google CSV files and vCards. Contacts you already have keep their names; only missing details are added.
  - **Mail** from a Thunderbird profile, or from folders of .eml files (Windows Live Mail and others), into folders On this PC or
    a server folder. Duplicates are skipped and you can stop part way.
  - **Outlook signatures**, with their pictures.
- **What's new** card after an update. **Settings > About** has What's new (every version back to 1.0) and Keyboard shortcuts.
- Light and dark mode throughout. No new Google or Microsoft permissions.

| | |
|---|---|
| ![The Today page (made-up data)](docs/today.png) | ![Adding the phone: the QR code and the 12 words (a made-up key), light mode](docs/sync-words-light.png) |
| ![Safe mode after two unfinished starts](docs/safe-mode.png) | ![Moving in: mail from a Thunderbird profile](docs/import-mail.png) |

**New in 1.9: smart cards for deliveries and trips, online meetings, VIPs and Focused, Sweep, ignore, repeating emails, read aloud, signatures and a lock screen.** 1.9 includes the 1.8.1 fix (the start-up crash after updating from an older version).
- **Smart cards**: shipping, flight, hotel, event, restaurant, car hire and bill emails get a card above the message - read offline
  from the schema.org data the sender put in the email (JSON-LD or microdata), or a tracking number whose carrier is named in the
  email and whose check digit adds up (UPS, FedEx, DHL, USPS, Royal Mail, DPD, Evri, Amazon). Nothing is looked up online and
  nothing is guessed. **Add to calendar**, **Make a task** (bills), **Open tracking page** (shows the address first). The new
  **Deliveries & trips** page lists what's still to come.
- **Online meetings**: Teams, Zoom, Google Meet, Webex and Jitsi links are found in events and invitations, with a **Join** button
  in Next up, the 10-minute heads-up, reminders, the event and the invitation card (it shows the address first). New events can
  **Add a Teams meeting** (Microsoft 365), **Add a Google Meet** (Google Calendar) or take a pasted link (other calendars).
- **VIPs**: the crown next to a name (reader, contact card) - VIP mail stands out, has its own **VIPs** view and can be the only
  mail that notifies you. **Focused / Other** inside People, worked out on this PC from who you reply to, open, star, your VIPs and
  favourites; every message says why, and **Move to Focused / Other** teaches it (Settings > Inbox).
- **Sweep** (a message's More menu): keep only the latest email from a sender, move theirs older than N days, or move all of it now
  and in future - to the archive, Trash or a folder. It asks first with the count, runs daily, and the last run can be undone for
  24 hours (Settings > Rules > Sweeps).
- **Ignore conversation**: it goes to Trash and so does every new reply, read and without a note (asks first). Settings > Inbox
  lists them with **Stop ignoring**, which brings the conversation back to the inbox.
- **Repeating email** (**Repeat...** in a new email): every day, week, month or few days, until a date or for a number of copies.
  It shows the recipients and asks first. The new **Scheduled** page lists repeating and Send later mail (Edit, Skip next, Stop).
- **Read aloud** (More menu) with Windows' own voices - just the new part, sentence by sentence, with play / pause, speed and
  voice. **Focus reading** (F11): only the email, large, with line focus.
- **Signatures**: several per account, one for new mail and one for replies, a picker in compose, pictures (up to 3, 100 KB each,
  sent inside the email) and **Import from HTML** (cleaned like incoming mail; web pictures dropped).
- **Lock screen** (Settings > Privacy): Hallow Email opens locked and unlocks with **Windows Hello** or your **Windows password**
  (the signed-in user's). It locks after 1 / 5 / 15 / 30 minutes away, when Windows locks, when minimised (optional) and with
  **Ctrl+L**. While locked nothing about your mail shows - not in the window, its taskbar preview or notes. Sync and scheduled mail
  keep going. Turning it off asks you to unlock first.
- Mail merge says how long it takes in seconds when it's under a minute, and its message box starts at the top.
- No new Google or Microsoft permissions: Teams and Meet links use the calendar permissions you already gave.

| | |
|---|---|
| ![A flight card above a booking email (made-up mail)](docs/cards-flight.png) | ![Deliveries & trips, light mode](docs/deliveries-trips-light.png) |
| ![Focused / Other with VIPs and the reason shown](docs/focused-inbox.png) | ![The lock screen with Windows Hello](docs/lock-hello.png) |

**New in 1.8: meetings you organise, shared mailboxes, server rules, colour categories, folders on this PC, better search, calendar print and mail merge.**
- **Meetings you organise**: add people to an event (Required or Optional) and Hallow Email sends them a proper invitation - through
  Google Calendar or Microsoft 365 where the calendar lives there, or as an iCalendar email from your own address on CalDAV / On this
  PC. It always shows who it goes to and asks first. Their answers (Accepted, Maybe, Declined) appear on the event; moving it sends an
  update and deleting it sends a cancellation (both ask first). **Add a room...** lists your organisation's meeting rooms with free / busy
  on Microsoft 365.
- **Shared and delegate mailboxes** (Settings > Accounts > **Shared mailboxes...**): a team inbox or someone you're a delegate for
  shows under the account in the folder list - Microsoft 365 by address, IMAP from the server's "Other Users" / "Shared" folders.
  Send **as** or **on behalf of** it from the From box (only if you've been given that right).
- **Server rules**: **Run on the server...** on a rule hands it to Microsoft 365 (inbox rules), Gmail (filters) or Sieve, so it works
  while this PC is off. It shows exactly what the server will do and what stays on this PC; **This PC only** takes it back.
- **Colour categories**, like Outlook's: names and colours (Settings > Categories), Ctrl+F2..F12, **Categorize** on any message or
  event, pills in the list, the reader and the calendar. Microsoft 365 keeps them on the message (and can sync the master list),
  Gmail as labels, other IMAP servers as keywords.
- **Folders On this PC**: folders that live only on this PC (encrypted, searchable, in backups). Move or copy mail into them, or
  **Archive old mail to this PC** (asks first; the server's copy goes to its Trash, so it can be undone there).
- **Better search**: the **search options** button (from, to, subject, words, dates, size, folder, category, attachment name, unread,
  starred), recent searches, more search words (`category:`, `filename:`, `larger:`, `in:pc`...), and **Search the server** for mail
  that isn't on this PC yet.
- **Calendar extras**: a **second time zone** beside your own in the day and week views, **Print / Save as PDF** (day, week, month or
  agenda), and a read-only **Birthdays** calendar made from your contacts (Google, Microsoft and CardDAV birthdays sync too).
- **Mail merge** (Settings > Mail merge > **New mail merge...**): one personal email to each person in a contact group or CSV file,
  with {first name} and any CSV column, a preview of each one, and a confirmation that lists who it goes to. It sends one at a time
  at the pace you pick, with Pause, Resume and Cancel the rest, and a short report at the end.
- Fixed: a repeating all-day event showed the first day's date on every repeat.

| | |
|---|---|
| ![Colour categories in the list and reader (made-up mail)](docs/categories.png) | ![A rule running on the server, light mode](docs/rules-server-light.png) |
| ![Week view with a second time zone and Birthdays](docs/calendar-second-zone.png) | ![Mail merge from a CSV file with a preview](docs/mail-merge.png) |

**New in 1.7: Microsoft 365 work accounts, Find a time and shared calendars, S/MIME, default mail app, full offline copy, Gmail labels.**
- **Microsoft 365 work or school accounts** (Add an account > Microsoft 365): mail through **Microsoft Graph**, so it works where
  your organisation has turned IMAP off - folders and sub-folders, quick sync with delta links, read / star / categories, moves,
  drafts, sending (big attachments go up in pieces through an upload session), with your own Entra client ID.
- **Find a time** (Calendar > Find a time, or **Find a time...** in an event): everyone's busy / free times in one grid - from
  Microsoft 365 (getSchedule), Google Calendar (freeBusy) or your CalDAV server's scheduling outbox - with the first times that suit
  everyone. Picking one fills in the event and adds "With: ..." to its notes. Calendars other people share with you are listed under
  **Shared with me** (read-only where you can only read them).
- **S/MIME**: pick your certificate in Settings > Accounts > **Certificate...**, then **Sign** and **Encrypt** when you write
  (defaults per account). Signed and encrypted mail shows a **Security card** in the reader (signed, encrypted, changed after
  signing, not trusted, signed by someone else); senders' certificates are remembered so you can encrypt to them.
- **Default mail app** (Settings > Apps): Hallow Email registers itself for mailto: links for your Windows user and opens Windows'
  Default apps page so you can pick it; **Undo** takes the registration away again.
- **Full offline copy** (Settings > Storage, per account): the newest 400 per folder (as before), the last 3 months, the last year or
  everything - downloaded in the background with progress, size and Pause, kept in the same encrypted cache; search covers all of it.
- **Gmail labels as folders**: one message, every label - it shows once in your inbox and views, each label is a folder, **All Mail**
  is there too, and **Gmail labels...** (More menu, right-click) adds or takes labels away. Archiving keeps the labels.

| | |
|---|---|
| ![Find a time with suggested times (made-up people)](docs/find-a-time.png) | ![A signed email's Security card, light mode](docs/smime-light.png) |
| ![Shared with me calendars and Find a time in the Calendar](docs/calendar-shared.png) | ![Gmail labels on a message](docs/gmail-labels.png) |

**New in 1.6: tasks, contacts sync, automatic replies, better writing, saved searches and Quick Steps, read receipts, pop-out windows.**
- **Tasks**, like Outlook's To Do: a **Tasks** view with **My Day**, Planned, Important, **Flagged email** and All, your own lists,
  due dates, reminders (Hallow toasts, held during games), repeating tasks, steps and notes. **Flag as task** on any message (More
  menu, right-click) puts a task pill on it; open tasks show in the calendar's agenda and the Next up card. Synced both ways -
  only for accounts where you turn it on - with **Google Tasks**, **Microsoft To Do** or **CalDAV task lists** (iCloud Reminders,
  Fastmail, Nextcloud), with Keep mine / Keep theirs when a task changed in two places. An "On this PC" list needs nothing.
- **Contacts sync**: your address book on **Google**, **Microsoft** or **CardDAV**, merged with the contacts learned from your mail
  by email address (no duplicates); edits, merges and deletes go back. Optional photos, phone and company on the card.
  **Contact groups** you can type into To / Cc / Bcc (they become their members when you send).
- **Automatic replies** (Settings > Accounts > Automatic replies...): on, off or between two dates, set on the server so they
  answer while this PC is off - Microsoft 365 / Outlook (separate inside / outside messages, only my contacts), Gmail, or any
  server with ManageSieve. A banner above the mail list while they're on, with Turn off.
- **Writing**: spell check as you type (Windows' own, with Add to dictionary), **pictures** pasted or dropped inline, **tables**,
  **@mentions** that add the person to To, contact groups, drafts saved every 30 seconds, and **reply straight from the new-mail
  note**.
- **Saved searches** in the side bar (with unread counts) and **Quick Steps** - several actions in one click (move, label, read,
  star, pin, archive, delete, reply with text, forward to, make a task), from the More menu, right-click or Ctrl+Shift+1..9.
- **Read receipts**: when someone asks for one, a bar asks you (Settings > Reading: Ask / Always send / Never send - "Always" only
  for people you've written to). You can ask for one when you write.
- **Pop-out windows and layout**: open any message in its own window (double-click, Shift+Enter or the Pop out button); the
  reading pane on the right, below or off; comfortable or compact rows; conversations on or off; a 15-second Undo after an action.

| | |
|---|---|
| ![The Tasks view (made-up tasks)](docs/tasks.png) | ![Tasks in Next up, a task pill and automatic replies on, light mode](docs/inbox-tasks-light.png) |
| ![Automatic replies for a Microsoft 365 account](docs/autoreply.png) | ![A picture, a table, a contact group and a read receipt while writing](docs/compose-table.png) |

**New in 1.5: follow-ups, pin and mute, an Attachments view, clean up by sender, save / print / back up.**
- **Follow-ups**: when you write, **Remind me if no reply** (off, 1 / 3 / 7 days or a date you pick). The **Waiting for reply**
  view lists what you're waiting on. If nobody answers in time, the sent message comes back to the **top of your inbox** with a
  "**No reply yet**" chip and a quiet note (held while a game runs, like reminders); a reply in the same conversation (from anyone
  but you) clears it by itself. **Remind me** on any message you received is a reminder to yourself (it clears when you answer).
  Kept on this PC, encrypted with the rest of your profile; ones due while Hallow Email was closed come back when it starts.
- **Pin and mute**: **pin** a conversation to the top of the inbox (P), **mute** one so new replies skip the inbox - read, kept
  in the archive / its folder, no note (M; Unmute from the reader). From the reader's More menu, the right-click menu and a hover
  action. Per account, kept between restarts.
- **Attachments view**: every attachment in the mail on this PC across your accounts - name, kind, size, sender, date - with
  **Images / PDFs / Documents / Archives / Other**, search by name and newest / largest first. **Open** (the same safety flags and
  Microsoft Defender scan as the reader), **Save as...**, **Show the email**. Mail whose body isn't downloaded yet is listed from
  the server's structure (BODYSTRUCTURE), or says "open the email to load them".
- **Clean up by sender** (reader More menu, right-click, contact card): how many messages from them in each folder, then
  **Archive all**, **Move all to Trash** or **Keep the newest N and archive the rest** - always asks first with the count, runs in
  the background with progress and Stop, and **Undo** moves everything back for 10 minutes. Optionally "do the same with their
  future mail" (a rule). Nothing is deleted for good.
- **Save, print, back up**: **Save as .eml** (Ctrl+S), **Save as PDF** and **Print** (Ctrl+P, Windows' print dialog - you pick
  the printer) from the reader, using the same cleaned mail with remote images still blocked (a plain-text PDF without WebView2).
  **Settings > Backup**: export a folder or a whole account to **.mbox** files straight from the server (progress, Stop - it picks
  up where it left off), and **import** an .mbox file or a folder of .eml files into a folder on the server (it shows the count
  and asks first; messages already there are skipped by Message-ID).

| | |
|---|---|
| ![Waiting for reply (made-up mail)](docs/waiting.png) | ![The Attachments view in light mode](docs/attachments-light.png) |
| ![Remind me if no reply, while writing](docs/compose-followup.png) | ![Clean up by sender, with Undo](docs/cleanup.png) |

**New in 1.4: a Calendar tab, like Outlook's.**
- **Day, week, month and agenda** views with Today, a mini month, keyboard navigation (T, arrows, D / W / M / A, N for a new
  event, Ctrl+F to search), time zones (an event keeps its own zone; you see it in yours) and light / dark.
- **Make, change and delete events** - drag to move (between days too) or drag the bottom edge to resize, all-day events,
  **repeating events** (daily / weekly / monthly / yearly, "the last Friday", every weekday, until a date or n times) with
  "**just this one / all events**" for changes and deletes.
- **Reminders** as Hallow-style notes in the corner (Open, Snooze 5 min, Dismiss) - ones missed while Hallow Email was closed
  show when it starts if the meeting hasn't ended. Held while a game runs, like new-mail notes.
- **Invites land on the calendar**: Accept / Tentative puts the event on that account's calendar; the organiser's updates move
  it and cancellations mark it cancelled (a cancelled meeting of a series is left out).
- **Sync, two-way**: **CalDAV** (iCloud, Fastmail, Yahoo and others) with the account's app password, **Google Calendar** and
  **Outlook / Microsoft 365** with the sign-in the account already uses. Calendar access is asked for **only when you turn the
  calendar on for that account**, with an explanation first. Changes made offline wait and go up later; if an event changed
  here and on the server, nothing is overwritten - you pick **Keep mine** or **Keep theirs**. An **"On this PC"** calendar for
  events that stay here. Show / hide and a colour per calendar.
- **In the inbox**: a **Next up** card (today's meetings and the next ones) and a "**starts in 8 min**" heads-up.
- **Search** across events, **.ics export and import**.

| | |
|---|---|
| ![The week view (made-up calendar)](docs/calendar-week.png) | ![The month view in light mode](docs/calendar-month-light.png) |
| ![An event with its repeat and reminder](docs/calendar-event.png) | ![Turning the calendar on for a Google account](docs/calendar-permission.png) |

**New in 1.3:**
- **Contacts**: an address book built from the mail you send and receive (no newsletters or no-reply senders), with add, edit,
  merge (it spots the same name twice), favourites and a contact card showing your recent mail with that person. **To / Cc / Bcc
  suggest people as you type** - favourites first, then the people you write to most.
- **Calendar invites**: an invite shows as a card - when (in your time zone, and the organiser's when it differs), where, who
  organises it and who's invited. **Accept / Tentative / Decline** send a standard calendar reply (iTIP, after you confirm);
  **Add to calendar** saves an .ics and opens it in your calendar app.
- **Snooze that really comes back**: snoozed mail returns to the inbox unread and at the top (moved back from wherever it was) -
  while Hallow Email runs, or as soon as it starts if it was closed. More snooze times, and Send later catches up the same way.
- **Unsubscribe** button on newsletters in the reader - one click, always asks first (one-click unsubscribe or a mailto that
  you see before it's sent).
- **Templates and quick replies**, and **signatures per account** that go into new mail, replies and forwards and swap when
  you pick another From account.
- **Rules** can delete (to Trash), and **Run now...** runs a rule on a folder you already have - it shows how many messages
  match and asks first.

**New in 1.2.2:** Update prompts show the full version number (e.g. v1.4.1).

**New in 1.2.1:** Cleaner wording: Hallow's own names on everyday screens; the parts that power it are listed under Settings > About.

**New in 1.2:** a cleaner, calmer look matching Hallow Hub - quiet buttons, rounded corners, the accent only on New email and Send,
unread mail in bold rather than colour, quick actions when you point at a message, and a layout that fits narrow windows.

![The unified inbox: People, with a conversation open (made-up mailboxes)](docs/inbox.png)

| | |
|---|---|
| ![A calendar invite with Accept / Tentative / Decline (1.3)](docs/invite.png) | ![Contacts and the contact card (1.3)](docs/contacts.png) |
| ![Suggestions while typing an address (1.3)](docs/compose-autocomplete.png) | ![Templates and signatures (1.3)](docs/templates.png) |

## What it does

- **Accounts**: IMAP + SMTP with **app passwords**. Presets for Gmail, Outlook / Hotmail, Yahoo and iCloud (servers and ports filled
  in, step-by-step help for making the app password), plus any other provider (custom servers, SSL/TLS or STARTTLS). "Test and save"
  signs in to IMAP and SMTP first. **OAuth** (optional) for Gmail and Microsoft with a client ID **you** register - the wizard shows
  how; sign-in happens in your own browser (PKCE, a one-time 127.0.0.1 redirect) and only the refresh token is kept, encrypted.
- **Unified inbox** across accounts with tabs **People / Newsletters / Receipts / Notifications / All** (from List-Unsubscribe,
  List-Id, Precedence, Auto-Submitted, sender patterns and subject words; right-click > "Always show this sender in ..." to move a
  sender or a whole domain), each account's **folders**, **conversations** (Message-ID / In-Reply-To / References, then the subject),
  Starred, Snoozed, Sent, Drafts, Spam and the Outbox.
- **Fast, encrypted local cache**: summaries, a text copy of each body for search, and the messages you opened or that were
  pre-fetched - AES-256 + HMAC with a key protected by Windows DPAPI (only your Windows user on this PC can open it).
  **Search** across every account: words, `from:`, `to:`, `with:` (from or to someone), `subject:`, `has:attachment`, `has:invite`, `is:unread`, `is:starred`, `label:`, "quoted phrases".
- **Push**: IMAP **IDLE** on each inbox - new mail appears at once; other folders are checked every 5 minutes.
- **Privacy**: every HTML mail is rebuilt token by token (MimeKit's HTML tokenizer) without scripts, frames, forms, event handlers,
  `javascript:` links, `<base>`, meta refresh or remote CSS. **Remote images are blocked by default**; "Load images from this sender"
  allows them (https only) - **tracking pixels stay blocked even then**: 1x1 / hidden images, known tracking hosts (**Hallow Shield's
  lists** - EasyPrivacy, Peter Lowe's - read from Hallow Browser's built-in Shield when it's on this PC, plus a short built-in list)
  and image URLs carrying a unique ID. Every link shows its **real destination** on hover, and a visible warning when the link text
  names a different site. The reader is a locked-down **Microsoft Edge WebView2**: scripts off, every network request refused unless
  allowed, links never open inside it (a click asks, then opens your browser), downloads and permissions refused. Or "Always show
  mail as plain text".
- **Safety**: **phishing hints** - a brand in the display name ("PayPal") from a domain that isn't the brand's, an address in the
  name that isn't the sender, **look-alike domains** (punycode, rn/m, 0/o, 1/l, swapped letters, brand + "secure"...), your
  provider's **SPF / DKIM / DMARC** results (Authentication-Results), Reply-To to another domain, and a "first mail from this sender"
  note. **Attachments** are flagged (programs and scripts, Office macros, double extensions like `invoice.pdf.exe`, right-to-left
  tricks, disk images, archives containing programs) and **scanned with Microsoft Defender** (MpCmdRun, at Idle priority) before
  they open - anything that isn't clean isn't opened.
- **Private spam filter**: a learning (naive Bayes, Robinson / Fisher) filter that starts from a small made-up seed corpus and learns
  from your **Spam / Not spam** clicks, plus rule signals with reasons: your provider's spam headers, SPF / DKIM / DMARC failures,
  brand / look-alike senders, link text vs destination, URL shorteners, image-only mail, spam wording, first-time sender + urgency,
  Hallow Shield's badware hosts. Spam is **moved to the account's Junk folder** (so it syncs) with **"Why is this spam?"** -
  never deleted. People you've written to are never marked as spam. Sensitivity Low / Normal / High per account.
- **Sorting help**: **rules** (sender / subject / to / list / attachment -> move to a folder, label, mark read, star, skip the inbox,
  show in a tab, notify, delete to Trash) on new mail, or **Run now...** on a folder you pick (it counts the matches and asks first), "Create rule from this email", **suggestions** ("You always move mail from X to Y - make a rule?", "You
  never open these newsletters - unsubscribe or archive automatically?"), **labels** (kept locally and as IMAP keywords where the
  server allows), the **Screener** (first-time senders wait until you let them in; screened-out senders are archived quietly) and
  **bulk actions** (select all from a sender > archive / delete to Trash / move).
- **Unsubscribe finder**: newsletters by volume with how often you opened them; **one-click unsubscribe** (RFC 8058
  List-Unsubscribe-Post) or the mailto / web link - always after you confirm, and a rule archives anything that still comes. The
  reader has an **Unsubscribe** button on mailing-list mail too (it asks first; a mailto unsubscribe is never sent silently).
- **Contacts**: built from your mail (people you write to, and people who write to you - not newsletters, mailing lists, no-reply
  senders, spam or the Screener), add / edit / merge / delete (a deleted contact isn't learned again), favourites, a note, and a
  card with your recent mail with them (from or to) and "Show all mail". **Autocomplete** in To / Cc / Bcc (Up / Down, Enter or
  Tab, Esc; screen readers hear how many suggestions there are).
- **Calendar invites** (text/calendar or .ics): a card with the time in your time zone (Windows zones, IANA zones via Windows'
  ICU or a built-in list, or the invite's own VTIMEZONE rules), the organiser's own time when it differs, all-day and repeating
  events, place, organiser and who's invited. **Accept / Tentative / Decline** queue an RFC 5546 iTIP REPLY (text/calendar;
  method=REPLY, your own ATTENDEE line with PARTSTAT, the same UID / SEQUENCE) to the organiser - after you confirm. **Add to
  calendar** saves an .ics (METHOD:PUBLISH, without the guest list) in the data folder and opens it with your calendar app.
- **Writing**: rich text or plain, attachments, **templates** (insert at the cursor; "{first name}" fills in) and **quick replies**
  from the reader, a **signature** per account (in new mail, replies and forwards, swapped when you change From), **Send as**
  addresses, **drafts saved to the server**, **Undo send** (10 s by default, 0-30 s), **Send later** and **Snooze** (both wait on
  this PC: due ones are handled every second while Hallow Email runs and at the next start if it was closed; snoozed mail comes
  back to the inbox unread, at the top, moved back on the server if it had been archived), an Outbox that keeps and retries failed sends.
- **Your own domain and masked addresses**: how to use **Cloudflare Email Routing** for your domain (e.g. hallowservices.com):
  forwarding to your inbox, and replying "as" your domain through your provider's SMTP. **Masked addresses** (`shop.7c2e91a4@yourdomain`)
  are created and turned off through the Cloudflare API with a token **you** create (Email Routing Rules: Edit) - off until it's set,
  stored encrypted.
- **Hallow family**: the family pipe, status.json, Hallow Hub's tray icon, quiet notes for new mail from People (through Hub;
  never while a game runs unless you switch it on), the Hallow accent, light / dark, crash reports kept on this PC, updates from
  GitHub with a checksum check.

| | |
|---|---|
| ![Newsletter with trackers blocked](docs/newsletter-trackers.png) | ![Phishing hints and "Why is this spam?"](docs/spam-phishing.png) |
| ![Attachment flags](docs/receipt-attachments.png) | ![Writing an email](docs/compose.png) |
| ![Adding a Gmail account with an app password](docs/wizard-gmail.png) | ![The Unsubscribe finder](docs/unsubscribe.png) |
| ![Your addresses: Cloudflare and masked addresses](docs/masked.png) | ![Light mode](docs/inbox-light.png) |

## Install

1. Download **Hallow.Email.zip** from [Releases](https://github.com/Dom428/hallow-email/releases), right-click > Properties >
   **Unblock**, Extract All.
2. Double-click **INSTALL.bat** (no admin). It installs to `%LOCALAPPDATA%\Programs\Hallow Email`, with Start menu and Desktop
   shortcuts and an entry in Settings > Apps.
3. Open Hallow Email > **Add an account**.

Needs Windows 10/11 with .NET Framework 4.8 (built in) and, for HTML mail, the **Microsoft Edge WebView2 Runtime** (part of
Windows 11; without it mail is shown as plain text).

### What you need to do

- **Make an app password** for each account (your normal password won't work, and shouldn't be used):
  - Gmail: turn on 2-Step Verification, then myaccount.google.com/apppasswords.
  - Outlook / Hotmail: turn on two-step verification, then account.microsoft.com > Security > Advanced security options > App
    passwords. Microsoft is phasing out app passwords for IMAP on personal accounts - if it's refused, use OAuth.
  - Yahoo: Account security > Generate app password. iCloud: account.apple.com > Sign-In and Security > App-Specific Passwords.
- **Microsoft 365 work or school account (1.7)**: Add an account > **Microsoft 365 (work or school)**. In the Microsoft Entra admin
  center (entra.microsoft.com) > App registrations > **New registration** (any name; "Accounts in any organizational directory and
  personal Microsoft accounts"; redirect URI type **Public client/native** = `http://localhost`), then **API permissions** > Add a
  permission > Microsoft Graph > Delegated: **Mail.ReadWrite**, **Mail.Send** and **offline_access** - scopes
  `https://graph.microsoft.com/Mail.ReadWrite https://graph.microsoft.com/Mail.Send offline_access`. Your organisation's admin may
  have to approve them ("Grant admin consent"). Paste the Application (client) ID into the wizard and **Sign in in my browser**.
- **Proton Mail (2.2)**: install **Proton Mail Bridge** from proton.me/mail/bridge (it needs a paid Proton plan), open it and sign in
  with your Proton account. In Bridge, pick your account and open **IMAP/SMTP** (Mailbox details / configuration): it shows the
  user name (your Proton address), the **Bridge password** and the ports. In Hallow Email: Add an account > **Proton Mail (via
  Bridge)**, enter your Proton address and paste the Bridge password (not your Proton password). If Bridge shows other ports than
  1143 / 1025, change them on the form. The first time, Hallow Email shows Bridge's certificate fingerprint and asks whether to
  trust it on this PC. Bridge has to be running for mail to come in.
  The calendar, tasks, contacts and automatic replies on that account ask for their own permissions when you turn them on, as
  below. Backup (.mbox export / import) works with these accounts too (1.8).
- **OAuth instead (optional)**: register your own app - Google Cloud console (OAuth client ID, type Desktop app, scope
  `https://mail.google.com/`) or Microsoft Entra (public client, redirect `http://localhost`, delegated IMAP.AccessAsUser.All,
  SMTP.Send, offline_access) - and paste the client ID into the wizard.
- **Calendar (1.4, optional)**: Settings > Accounts > **Calendar...** for the account (or "Turn on for ..." in the Calendar tab).
  - **Google** (OAuth accounts): in your own Google Cloud project, enable the **Google Calendar API** and add the scope
    `https://www.googleapis.com/auth/calendar` to the OAuth consent screen; then **Allow calendar access** and approve it in the
    browser. It's a separate permission with its own token - your mail sign-in isn't changed.
  - **Outlook / Microsoft 365** (OAuth accounts): in Microsoft Entra, add the delegated Microsoft Graph permission
    **Calendars.ReadWrite** to your app registration; then **Allow calendar access** and approve it in the browser.
  - **iCloud, Fastmail, Yahoo and other app-password accounts** (CalDAV): check the calendar address it suggests (iCloud
    `https://caldav.icloud.com/`, Fastmail `https://caldav.fastmail.com/`, otherwise your provider's) and press **Test and turn on** -
    it uses the account's app password.
  - Turning it off (or removing the account) forgets the calendar permission and takes that account's calendars off this PC.
- **Tasks, Contacts and Automatic replies (1.6, optional)**: Settings > Accounts > **Tasks...**, **Contacts...** or **Automatic
  replies...** for the account (Tasks also from "Turn on for ..." in the Tasks view). Each permission is asked for only when you turn
  that feature on, in your browser, with its own token - your mail sign-in isn't changed.
  - **Google** (OAuth accounts): in your own Google Cloud project enable the **Google Tasks API**, the **People API** and/or the
    **Gmail API**, and add the matching scope to the OAuth consent screen: tasks `https://www.googleapis.com/auth/tasks`, contacts
    `https://www.googleapis.com/auth/contacts`, automatic replies `https://www.googleapis.com/auth/gmail.settings.basic`.
  - **Outlook / Microsoft 365** (OAuth accounts): in Microsoft Entra add the delegated Microsoft Graph permissions you want -
    **Tasks.ReadWrite** (tasks), **Contacts.ReadWrite** (contacts), **MailboxSettings.ReadWrite** (automatic replies); each is asked
    for together with offline_access.
  - **iCloud, Fastmail and other app-password accounts**: tasks use the account's **CalDAV** address and contacts its **CardDAV**
    address (iCloud `https://contacts.icloud.com/`, Fastmail `https://carddav.fastmail.com/`) - check it and press **Test and
    turn on**; the app password you saved for mail is used. Automatic replies use **ManageSieve** (port 4190, TLS) where the
    server has it; Gmail / Outlook.com without OAuth, iCloud and Yahoo say where to set them instead.
  - Turning one off (or removing the account) forgets that permission and takes that account's task lists / address books off this
    PC (they stay on the server).
- **Find a time and shared calendars (1.7, optional)**: nothing new to allow - busy / free times come through the calendar access
  you already gave (Calendars.ReadWrite on Microsoft, `https://www.googleapis.com/auth/calendar` on Google, the app password on
  CalDAV). Turn the calendar on for the account first. People outside your organisation often don't share free / busy times;
  they show as "Not shared". Calendars shared with you appear by themselves once the owner has shared them (in Outlook / Google
  Calendar / your server).
- **S/MIME (1.7, optional)**: get an email (S/MIME) certificate from your organisation or a certificate provider and install it for
  your Windows user (Current user > Personal, with its private key). Then Settings > Accounts > **Certificate...**. Hallow Email only
  reads that certificate store - it never adds, changes or exports certificates. To encrypt to someone you need one signed email
  from them first (their certificate is remembered, encrypted). For PGP see below.
- **PGP (2.2, optional)**: Settings > Encryption > **Create a key...** (or **Import a key...** to bring a key from GnuPG, Thunderbird,
  Proton - in Proton: Settings > Encryption and keys > Export). Pick a passphrase you won't forget: nobody can recover it. **Export
  secret key...** for a backup, and keep that file safe. To encrypt to someone you need their public key: from an email of theirs
  (**Add key**), a file they sent (**Import a key...**), or found by WKD.
- **Default mail app (1.7, optional)**: Settings > Apps > **Make Hallow Email the default**, then choose Hallow Email for "Email" /
  MAILTO on the Windows page that opens. It writes only to your own user's part of the registry
  (`HKCU\Software\Clients\Mail\Hallow Email`, `HKCU\Software\Classes\HallowEmail.mailto`, `HKCU\Software\RegisteredApplications`);
  **Undo** (or uninstalling) removes them.
- **Full offline copy (1.7, optional)**: Settings > Storage - pick how much each account keeps on this PC. "Everything" asks first;
  it can take a while and use a lot of disk space. Pause any time.
- **1.8 features (all optional)** - each new permission is asked for only when you turn that feature on, in your browser, with its
  own token (your mail sign-in isn't changed):
  - **Meetings you organise**: nothing new - invitations go through the calendar access you already gave (Calendars.ReadWrite /
    `https://www.googleapis.com/auth/calendar`) or, for CalDAV and On this PC calendars, as an email from your account.
    **Meeting rooms** (Microsoft 365 only): add the delegated Graph permission **Place.Read.All** -
    `https://graph.microsoft.com/Place.Read.All` (often needs admin consent).
  - **Shared mailboxes**: Microsoft 365 - add **Mail.ReadWrite.Shared** and **Mail.Send.Shared** -
    `https://graph.microsoft.com/Mail.ReadWrite.Shared https://graph.microsoft.com/Mail.Send.Shared`. The mailbox's owner or
    your admin must give you access (Full access, and Send as / Send on behalf if you want to send). IMAP: nothing new - the
    server must share the folders with you.
  - **Server rules**: Microsoft 365 / Outlook - **MailboxSettings.ReadWrite** (`https://graph.microsoft.com/MailboxSettings.ReadWrite`);
    Gmail - enable the **Gmail API** and add `https://www.googleapis.com/auth/gmail.settings.basic` (Gmail filters need a Google
    sign-in account); other servers - **ManageSieve** with the app password.
  - **Category list sync** (Microsoft 365, optional): **MailboxSettings.ReadWrite** (`https://graph.microsoft.com/MailboxSettings.ReadWrite`).
    Categories on messages need nothing new.
  - **Folders On this PC, search, second time zone, print / PDF, Birthdays and mail merge**: nothing new. Mail merge sends through
    your normal account, one email at a time - keep the pace slow for big lists, providers limit how much you can send a day.
- **Your own domain (optional)**: Cloudflare dashboard > your domain > Email > Email Routing > Enable, add and verify your inbox as
  a destination, add a rule (or catch-all). To reply from it, add it as a "Send as" address in your provider (e.g. Gmail >
  Settings > Accounts > Send mail as) and in Hallow Email (Settings > Accounts > Send as...). For **masked addresses**, create an
  API token (My Profile > API Tokens > Custom: Zone > Email Routing Rules > Edit, Zone > Zone > Read) and paste it on the
  "Your addresses" page.

## Privacy and data

- Data: `%APPDATA%\HallowEmail` - `settings.json` (look and switches only), `profile.bin` (accounts' server settings, rules, sender
  lists, the spam filter, snoozes, the Outbox, contacts, templates, 1.5's follow-ups, pins and mutes, 1.6's saved searches, Quick Steps, contact groups, synced address books and automatic replies - encrypted), `calendar.bin` (1.4: your calendars and events, encrypted the same way), `tasks.bin` (1.6: your tasks, encrypted the same way), `custom.lex` (1.6: words you added to the spelling dictionary), `invites\` (.ics files you chose to add
  to your calendar), `secrets.dat` (app passwords, refresh tokens, the Cloudflare token -
  DPAPI), `pgp-keys.dat` (2.2: your PGP secret keys - DPAPI for your Windows user, and each key also locked by its own passphrase
  inside; other people's public keys are in `profile.bin`, and since 2.3 in Hallow Email Sync - public keys only), `cache.key` (the cache key, DPAPI), `cache\<account>\` (the encrypted mail cache), `status.json`, `crashes\`. WebView2's
  own scratch folder: `%LOCALAPPDATA%\HallowEmail\WebView2` (no mail is kept there - mail is loaded from memory).
- Passwords and tokens are never logged, never in status or over the pipe, and scrubbed from crash reports.
- Network: only your IMAP / SMTP servers (or Microsoft Graph for a Microsoft 365 work account); your calendar servers when the calendar is on for an account (CalDAV, Google Calendar
  or Microsoft Graph); Cloudflare's API when you create or turn off a masked address; a recipient's own mail domain (WKD, HTTPS) when you look up their PGP key
  and "Look up recipients' keys (WKD)" is on; one-click unsubscribe
  requests when you confirm one; GitHub for update checks; images you chose to load.
- "Forget this account" (Settings > Accounts > Remove) deletes its password and its cache on this PC; the mail on the server stays.

## Hallow family link

- Pipe `HallowFamily.Email.<user>` (this user only): `ping`, `status` (unread count per account - no subjects, senders or
  addresses), `open [inbox|people|newsletters|receipts|notifications|screener|spam|sent|drafts|unsubscribe|masked|rules|contacts|templates|settings]`
  (1.5 adds `open waiting` - the Waiting for reply view - and `open attachments`; 1.6 adds `open tasks`; 1.7 adds no pipe commands),
  `accounts` (1.1: just the per-account list below), `compose <address>` (opens a new email - never sends), `menu`, `invoke <id>`, `sync`, `lock` (1.9: locks Hallow Email if the lock is on; unlocking is only on the lock screen), `quit`. `HallowEmail.exe --cmd "<line>"`
  prints the reply (exit 0 ok, 1 error, 2 not running). `HallowEmail.exe mailto:someone@example.com` opens a new email.
- `%APPDATA%\HallowEmail\status.json`: `{"app":"Email","version":"1.0","running":true,"accounts":[{"account":"Personal","unread":3,"state":"idle","id":"3f9a1c07","label":"Personal","labelUserChosen":true,"labelHasAddress":false,"needsAttention":false,"attention":null,"attentionText":null}],"unread":3,"needsAttention":0,"outbox":0,"snoozed":1,"screener":false,"spamFilter":true,"look":"dark","startsWithWindows":false,"lastCrash":null}`.
- 1.5 adds two counts to status.json (and `status`): `"waiting"` - follow-ups still waiting for a reply - and `"followUpsDue"` -
  follow-ups and reminders that came back to the inbox and aren't done yet. Just numbers: no subjects or addresses.
- 1.6 adds `"tasksDue"` (open tasks due today or overdue - a number) and `"autoReplyOn"` (true while automatic replies are on for
  any account).
- 1.7 adds `"offlineCopyDownloading"` (how many accounts are downloading their full offline copy right now - a number) and
  `"defaultMailApp"` (true when Hallow Email is registered as a mail app for mailto: links).
- 1.8 adds `"mailMergePending"` (mail merge emails still waiting to go - a number), `"localFolderMessages"` (messages kept
  only On this PC - a number), `"sharedMailboxes"` (how many shared mailboxes are shown - a number) and `"categories"` (how many
  colour categories you have - a number). Just numbers: no names, subjects or addresses.
- 1.9 adds `"locked"` (true while the lock screen is up), `"lockOn"` (the lock is turned on), `"vips"`, `"sweeps"` (sweeps
  turned on), `"repeating"` and `"scheduled"` (repeating plus Send later emails) - numbers - and `"focused"` (Focused / Other on).
  Nothing else is shown while locked.
- Per account (1.1): `id` is opaque (random when the account was added, never derived from the address); `label` is the label you
  typed, or a made-up one ("Gmail", "Account 2") when you left it empty or kept the wizard's default - `labelUserChosen` says which,
  and `labelHasAddress` says whether your own label looks like an email address, so Hallow Remote can decide whether to show it.
  Addresses are never added by Hallow Email itself.
- `needsAttention` / `attention` / `attentionText`: why an account isn't syncing, as a code and plain words - `sign-in-failed`,
  `app-password-needed`, `server-unreachable`, `quota` (mailbox full or the provider's connection limits) or `error` (anything else).
  Worked out from the error type and a few well-known server phrases; the server's own text and any mail content are never passed on.
  The same reason shows on Settings > Accounts.
- Hallow Hub hosts the tray icon (`tray-host`) and shows the new-mail notes (`notify`).
- 2.1.1 adds no status fields; `"maskedAddresses"` counts addresses learned from another PC too.
- 2.1 adds `"maskedAddresses"` (masked addresses turned on - a number), `"blockedSenders"` (a number) and `"dueTaskArmed"` (true
  while the scheduled task for Send later / snooze is set). Just numbers and a flag: no addresses. 2.1 also adds the pipe command
  `due-now` (the scheduled task uses it to hand over to a running copy).

### Masked addresses for Hallow Keys (2.1)

Hallow Keys can ask Hallow Email for a fresh masked address while you sign up to a site. The contract:

- Command, on the pipe above: `masked-new <site>`. `<site>` is the site's name or the sign-up page's URL; Hallow Email keeps only the
  host name (`https://www.shop.example/join` becomes `shop.example`).
- Hallow Email always shows its own window first: "Make a masked address for <site>?". Nothing is made without a yes. Keys
  waits for the answer (up to 90 seconds).
- Success: `ok {"address":"shop.1a2b3c4d@yourdomain.example","site":"shop.example"}` (exit 0 with `--cmd`).
- Failure: `error <code>` (exit 1), one of:
  - `bad-site` - no usable site name was given
  - `not-set-up` - masked addresses aren't set up (no domain or Cloudflare token in Your addresses)
  - `locked` - the lock screen is up; nothing was asked
  - `no-window` - Hallow Email couldn't show the question
  - `busy` - another request is already waiting for an answer
  - `timeout` - nobody answered in time; nothing was made, and the question never opens late
  - `declined` - you said no
  - `cloudflare <words>` - Cloudflare refused; the words say why
- Keys never sees the Cloudflare token, and Hallow Email never reads Keys' data. The address appears in Your addresses marked
  "from Hallow Keys", with the site as its note.

## Build and test

`build.ps1` builds `HallowEmail.exe` with the C# compiler that ships with Windows (.NET Framework 4.8) against MailKit 5.0.0 /
MimeKit.Core 5.0.0 and the WebView2 SDK in `lib\` (versions, hashes and licences: [licenses/THIRD-PARTY.md](licenses/THIRD-PARTY.md)).
`build.ps1 -Tests` also builds `tests\EmailTests.exe`: 948 checks (with a 5-minute kill timeout) against **local stand-ins only** - a small IMAP4rev1 + SMTP server
on 127.0.0.1 (sync, IDLE push, folders, search, conversations, flags, moves, rules, the Screener, spam to Junk, drafts, Undo send,
Send later, retries, XOAUTH2, the attention reasons from its sign-in answers or a closed port, and 1.3's invite answers, rules that
delete or run on a folder, snoozed mail coming back after a restart and overdue Send later), the 1.3 contacts / autocomplete /
.ics / time zone / iTIP / template / signature checks, stand-in web endpoints for one-click unsubscribe, Cloudflare and the OAuth token endpoint, a stand-in
Microsoft Defender, the HTML / tracker / phishing / attachment fixtures, the spam filter on made-up ham and spam, cache encryption,
the light palette's contrast, the WebView2 sandbox in an off-screen window, and the family pipe of a headless test copy.
1.4 adds 162 calendar checks: repeating rules (last Friday, BYSETPOS, leap years, UNTIL), daylight-saving changes in London and New
York, .ics round trips with VTIMEZONE, exceptions and left-out days, "this one / all" edits, reminders and catching up, invite
updates and cancellations, search, and two-way sync against a **stand-in CalDAV server and stand-in Google Calendar / Microsoft
Graph endpoints on 127.0.0.1** (discovery, ctag / sync-token / delta paging, If-Match and 412 conflicts with Keep mine / Keep
theirs, deletes both ways, one meeting of a series, the offline queue, refused sign-ins, the calendar's own token and scope).
1.5 adds 109 checks: follow-ups coming back and being cleared by replies (not by your own mail or Spam), reminders to yourself,
catch-up at start, Undo send taking the follow-up away, notes held during games, pin / mute (a muted conversation's new reply
archived and read on the stand-in server, with no note), attachment kinds / filters / search and BODYSTRUCTURE from the stand-in,
clean up by sender with progress, Stop and Undo (archive and Trash), .eml, the plain-text PDF and a WebView2 PrintToPdf into the
test folder (nothing is ever printed), mboxrd escaping, export with Stop and resume, whole-account export, and import from .eml
files and .mbox with duplicates skipped.
1.6 adds 175 checks: tasks (due words, repeats, My Day / Planned, reminders, flag as task) and two-way task sync against stand-in
CalDAV (VTODO), Google Tasks and Microsoft To Do servers (subtasks / checklist items, If-Match conflicts, deletes both ways,
refused sign-ins); contacts sync against stand-in CardDAV, Google People and Graph servers (vCard round trips, merge with learned
contacts, etag conflicts, deletes, groups expanded on send); automatic replies on stand-in Graph and Gmail endpoints and a
stand-in ManageSieve server (STARTTLS, PUTSCRIPT / SETACTIVE, your own rules kept); read receipts (RFC 8098 reports, who gets
one automatically); writing (inline pictures as cid: parts, tables, mentions, spell-check settings); saved searches, Quick Steps,
the new settings' defaults and each feature's own scope.
1.7 adds 109 checks: Microsoft 365 mail against a **stand-in Microsoft Graph server on 127.0.0.1** (well-known folders and
sub-folders, delta paging, @removed, an expired delta link, the MIME `$value`, isRead / flag / categories, moves with new ids, a
folder made on the fly, drafts, sendMail, attachments and a 4 MB upload session in 320 KiB-multiple pieces); Find a time against
stand-in getSchedule, Google freeBusy and a CalDAV schedule outbox (VFREEBUSY, durations, tentative, people who don't share) and the
suggested times; shared calendars from all three; S/MIME round trips with **self-made certificates in memory only** (sign, encrypt,
opaque signed-data, a changed message, no certificate, remembered senders); the default mail app through a **stand-in registry**
(every key, Undo, the Windows page it opens, Uninstall.ps1); the full offline copy (3 months / everything, Pause / Resume, search,
the encrypted cache); and Gmail labels on a stand-in X-GM-EXT-1 server (All Mail, one entry per message, add / remove labels,
archive keeping them). `EmailTests.exe Tests170` runs just one group.
2.0 adds 245 checks (`EmailTests.exe Tests200`):
- AES-GCM against the NIST vectors, HKDF, the 12 words and their checksum, and the QR encoder read back by an independent decoder (versions 1-10, all 8 masks).
- The sync contract's test vectors byte for byte.
- Two and three devices sharing a folder: per-field merges, deletions, joining, conflict copies, half-written files, parking, compaction, Rotate key, Remove device and the look.
- The Today page, Safe start (crashed starts counted by the **real exe headless**, and `--safe`), Diagnostics on the stand-in servers, Moving in (CSV, vCard, Thunderbird mbox, .eml folders, Outlook signatures, Undo), accessibility (names, focus rings, text size, high contrast, announcements) and the What's new card.
- Start-up with **1.8, 1.9 and 2.0 profile / settings / sync files** in the real exe.
- Speed with 50,000 made-up messages, with budgets in `testsTests200Ui.cs`: `SpeedBudgetMs` = 3000 for the inbox drawn and usable after loading the cache (measured about 1.1 s), and `ExeStartBudgetMs` = 15000 for the real exe starting with them headless (measured about 1.5 s).

2.2 adds 136 checks (`EmailTests.exe Tests220`), with keys made in the test only (and RFC 9580's published sample key and signature):
- Curve25519 and RSA 4096 keys, the key file on disk (no key readable without DPAPI, still passphrase-locked inside), unlocking and
  forgetting, armored import / export.
- PGP/MIME encrypt + sign round trips with an attachment, sign only, a changed email (red), no key, a locked key, a signer you don't
  have, inline PGP and cleartext signatures, Attach my key, missing recipients, a changed recipient key.
- WKD hashes and URLs (the draft's own example) and answers from a stand-in (never the network), Autocrypt headers, and RFC 9580's
  sample Ed25519 signature checked.
- Proton Mail Bridge: the preset, certificate pinning with made-up certificates (pinned, changed, declined, never for a server that
  isn't this PC), "Bridge isn't running" on a closed port of 127.0.0.1, folder and label names.

`HallowEmail.exe --snap <folder>` renders every window in dark and light with made-up mailboxes.

Font Awesome Free icons (CC BY 4.0). MailKit and MimeKit by Jeffrey Stedfast / .NET Foundation (MIT). PGP by
BouncyCastle.Cryptography 2.7.0, The Legion of the Bouncy Castle Inc. (MIT, `licenses\BouncyCastle-LICENSE.txt`).
