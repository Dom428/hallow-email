// Hallow Email - Font Awesome icons (path data in Icons.g.cs). Buttons get their icon from their label,
// so a label that changes ("Mute" -> "Muted") changes its icon too.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace HallowEmail
{
    public static partial class Icons
    {
        static readonly Dictionary<string, Geometry> cache = new Dictionary<string, Geometry>();

        // exact label -> icon
        static readonly Dictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "New email", "pen-to-square" }, { "Reply", "reply" }, { "Reply all", "reply-all" }, { "Forward", "share" }, { "Archive", "box-archive" }, { "Delete", "trash" },
            { "Spam", "ban" }, { "Not spam", "circle-check" }, { "Star", "star" }, { "Unstar", "star" }, { "Snooze", "clock" }, { "More", "chevron-down" },
            { "Send", "paper-plane" }, { "Send later...", "hourglass-half" }, { "Save draft", "file" }, { "Discard", "trash" }, { "Attach...", "paperclip" }, { "Signature", "font" },
            { "Undo", "rotate-left" }, { "Check now", "arrows-rotate" }, { "Cancel", "xmark" }, { "OK", "check" }, { "Set", "check" }, { "Save rule", "check" },
            { "Open", "folder-open" }, { "Save as...", "download" }, { "Unsubscribe", "bell-slash" }, { "Unsubscribe...", "bell-slash" }, { "Archive automatically", "box-archive" },
            { "Make the rule", "list-check" }, { "Not now", "xmark" }, { "Load images from this sender", "image" }, { "Block images again", "eye-slash" },
            { "Yes, let them in", "check" }, { "No - archive their mail", "ban" }, { "Add an account", "user-plus" }, { "Edit", "pen-to-square" }, { "Remove", "xmark" },
            { "Signature...", "font" }, { "Send as...", "at" }, { "New rule", "plus" }, { "Check for updates", "arrows-rotate" }, { "Open data folder", "folder-open" },
            { "Show details", "eye" }, { "Open folder", "folder-open" }, { "Save and check", "cloud" }, { "Create masked address", "user-secret" }, { "Copy", "copy" }, { "Turn off", "ban" }, { "Turn on", "check" },
            { "Test and save", "check" }, { "Save anyway", "file" }, { "Sign in in my browser", "key" }, { "Signed in - sign in again", "key" },
            { "Send now", "paper-plane" }, { "Edit (take it out)", "pen-to-square" }, { "Move to...", "folder" }, { "Mark read", "envelope-open" }, { "Clear", "xmark" },
            { "Update", "download" }, { "Scan and open", "shield-halved" }, { "Open in browser", "globe" }, { "Open the page", "globe" }, { "Discard draft", "trash" },
            // 1.2: the calm look's icon buttons
            { "More actions", "ellipsis" }, { "Mark as read", "envelope-open" }, { "Mark as unread", "envelope" }, { "Settings", "gear" }, { "Check for mail now", "arrows-rotate" },
            { "Remove star", "star" }, { "Cc / Bcc", "plus" },
            // 1.3: contacts, invites, templates, rules on a folder
            { "New contact", "user-plus" }, { "Add to favourites", "star" }, { "Remove from favourites", "star" }, { "Write email", "pen-to-square" }, { "Merge...", "users" }, { "Merge them", "users" },
            { "Show all mail", "magnifying-glass" }, { "Save contact", "check" }, { "Contact card", "user" }, { "Accept", "check" }, { "Tentative", "circle-info" }, { "Decline", "xmark" },
            { "Send answer", "paper-plane" }, { "New template", "plus" }, { "Save template", "check" }, { "Save signature", "check" }, { "Templates", "file" },
            // 1.4: the calendar
            { "Previous", "chevron-left" }, { "Next", "chevron-right" }, { "New event", "plus" }, { "Save event", "check" }, { "Keep mine", "check" }, { "Keep theirs", "cloud" },
            { "Snooze 5 min", "clock" }, { "Dismiss", "xmark" }, { "Allow calendar access", "key" }, { "Test and turn on", "check" }, { "Turn off calendar", "ban" }, { "Sync now", "arrows-rotate" },
            { "Calendar...", "calendar" }, { "Calendar", "calendar" }, { "Just this one", "check" },
            { "Quick reply", "reply" }, { "Run now...", "wand-magic-sparkles" }, { "Run it", "check" }, { "Unsubscribed", "circle-check" },
            // 1.5: follow-ups, pin and mute, attachments, clean up, save / print / back up
            { "Pin to top", "thumbtack" }, { "Unpin", "thumbtack" }, { "Show the email", "envelope-open" }, { "Done", "check" }, { "Remind me again", "clock" }, { "Change...", "clock" },
            { "Stop waiting", "xmark" }, { "Cancel reminder", "xmark" }, { "Unmute", "bell" }, { "Clean up...", "wand-magic-sparkles" }, { "Clean up mail...", "wand-magic-sparkles" },
            { "Stop", "circle-xmark" }, { "Close", "check" }, { "Remind me", "bell" }, { "Export to .mbox...", "download" }, { "Import mail...", "folder-open" }, { "Print", "print" }, { "Save as PDF...", "file" },
            // 1.6: tasks, contacts sync, automatic replies, writing, saved searches and Quick Steps, read receipts, windows
            { "Allow access", "key" }, { "Tasks", "list-check" }, { "Tasks...", "list-check" }, { "New list", "plus" }, { "Delete task", "trash" }, { "No reminder", "xmark" },
            { "Contacts...", "users" }, { "Groups...", "users" }, { "New group", "plus" }, { "Save group", "check" }, { "Automatic replies...", "reply" }, { "Save automatic replies", "check" },
            { "Picture...", "image" }, { "Table", "layer-group" }, { "Open in full editor", "pen-to-square" }, { "Send receipt", "paper-plane" }, { "Don't send", "xmark" },
            { "Save search", "magnifying-glass" }, { "New Quick Step", "plus" }, { "Add an action", "plus" }, { "Save", "check" }, { "Pop out", "pop-out" }, { "Quick Steps...", "wand-magic-sparkles" },
            // 1.7: S/MIME, Gmail labels, offline copy, default mail app, Find a time
            { "Certificate...", "shield-halved" }, { "Use this certificate", "check" }, { "Don't use a certificate", "xmark" }, { "Save labels", "tag" }, { "Gmail labels...", "tag" },
            { "Pause", "clock" }, { "Resume", "download" }, { "Make Hallow Email the default", "envelope-open" }, { "Open Default apps", "envelope-open" },
            { "Find a time", "clock" }, { "Find a time...", "clock" }, { "Look up", "magnifying-glass" },
            // 1.8
            { "Search options", "sliders" }, { "Search the server", "magnifying-glass" }, { "Categorize", "tag" }, { "Print / Save as PDF...", "print" },
            // 1.9
            { "Hide this card", "xmark" }, { "Close read aloud", "xmark" }, { "Add to calendar", "calendar" }, { "Make a task", "list-check" }, { "Make VIP", "crown" }, { "VIP", "crown" }, { "Remove from VIPs", "crown" },
            { "Set up sync...", "cloud" }, { "Sync...", "cloud" }, { "Add another device...", "phone" }, { "Rotate key...", "key" }, { "Join this sync...", "cloud" },
            { "Keyboard shortcuts", "keyboard" }, { "Diagnostics...", "gauge" }, { "Test connection", "gauge" }, { "Rebuild cache...", "rotate-left" }, { "Reset look...", "rotate-left" }, { "Show what went wrong", "eye" }, { "Copy report", "copy" }, { "Try normal start", "arrows-rotate" },
            { "Import contacts...", "users" }, { "Import a Thunderbird profile...", "download" }, { "Import .eml folders...", "download" }, { "Import Outlook signatures...", "font" }, { "Version history", "list-check" }, { "What's new", "lightbulb" },
            { "Open inbox", "inbox" }, { "Move to Other", "inbox" }, { "Move to Focused", "inbox" }, { "Sweep...", "broom" }, { "Run sweeps now", "broom" }, { "Undo last run", "rotate-left" }, { "Ignore conversation...", "eye-slash" }, { "Stop ignoring", "eye" },
            { "Repeat...", "arrows-rotate" }, { "Skip next", "chevron-right" }, { "Stop repeating", "stop" }, { "Read aloud", "volume" }, { "Play", "play" }, 
            { "Focus reading", "book-open" }, { "Exit focus", "xmark" }, { "Lock now", "lock" }, { "Unlock with Windows Hello", "lock" }, { "Use my Windows password", "key" }, { "Unlock with my Windows password", "key" },
            { "Signatures...", "font" }, { "New signature", "plus" }, { "Import from HTML...", "download" }, { "Add picture...", "image" }, { "Scheduled", "hourglass-half" },
        };
        // drawn here, not Font Awesome: three dots for the "More actions" button (same 512-high box as Icons.g.cs)
        static readonly Dictionary<string, string> Own = new Dictionary<string, string> {
            { "calendar", "M0 0L0 0M448 512L448 512M96 32a32 32 0 0 1 64 0v32h128v-32a32 32 0 0 1 64 0v32h48c26.5 0 48 21.5 48 48v48H0v-48c0-26.5 21.5-48 48-48h48v-32zM0 192h448v272c0 26.5-21.5 48-48 48H48c-26.5 0-48-21.5-48-48V192z" },   // 1.3
            { "chevron-left", "M0 0L0 0M320 512L320 512M9.4 233.4c-12.5 12.5-12.5 32.8 0 45.3l160 160c12.5 12.5 32.8 12.5 45.3 0s12.5-32.8 0-45.3L77.3 256 214.6 118.6c12.5-12.5 12.5-32.8 0-45.3s-32.8-12.5-45.3 0l-160 160z" },   // 1.4
            { "thumbtack", "M0 0L0 0M384 512L384 512M96 32h192v32h-32v128l64 64v32H224v160l-32 32-32-32V288H64v-32l64-64V64H96z" },   // 1.5
            { "print", "M0 0L0 0M512 512L512 512M128 32h224l32 32v96H128zM64 192h384c35 0 64 29 64 64v128h-64v-64H64v64H0V256c0-35 29-64 64-64zM96 352h320v128H96z" },   // 1.5
            { "pop-out", "M0 0L0 0M512 512L512 512M320 0h192v192l-68-68-164 164-44-44 164-164zM64 64h176v64H96v288h288V272h64v176c0 17.7-14.3 32-32 32H64c-17.7 0-32-14.3-32-32V96c0-17.7 14.3-32 32-32z" },   // 1.6
            { "ellipsis", "M0 0L0 0M448 512L448 512M24 256a48 48 0 1 1 96 0a48 48 0 1 1 -96 0zM176 256a48 48 0 1 1 96 0a48 48 0 1 1 -96 0zM328 256a48 48 0 1 1 96 0a48 48 0 1 1 -96 0z" },
            // 1.9
            { "truck", "M0 0L0 0M512 512L512 512M16 96h304v240H16zM320 176h104l72 88v72H320zM72 384a40 40 0 1 0 80 0a40 40 0 1 0 -80 0zM368 384a40 40 0 1 0 80 0a40 40 0 1 0 -80 0z" },
            { "plane", "M0 0L0 0M512 512L512 512M480 224c18 0 32 14 32 32s-14 32-32 32H344L232 480h-56l56-192H128l-48 64H32l32-96-32-96h48l48 64h104L176 32h56l112 192z" },
            { "bed", "M0 0L0 0M512 512L512 512M32 96h64v192h384c17.7 0 32 14.3 32 32v128h-64v-64H96v64H32zM128 176a48 48 0 1 1 96 0a48 48 0 1 1 -96 0zM256 160h176c26.5 0 48 21.5 48 48v48H256z" },
            { "car", "M0 0L0 0M512 512L512 512M112 96h288l48 128h32c17.7 0 32 14.3 32 32v128H0V256c0-17.7 14.3-32 32-32h32zM148 144l-28 80h272l-28-80zM64 416h96v48H64zM352 416h96v48h-96z" },
            { "ticket", "M0 0L0 0M512 512L512 512M32 128h448v80a48 48 0 0 0 0 96v80H32v-80a48 48 0 0 0 0-96z" },
            { "crown", "M0 0L0 0M512 512L512 512M32 128l112 96 112-160 112 160 112-96-48 240H80zM80 400h352v56H80z" },
            { "video", "M0 0L0 0M512 512L512 512M32 128h304c17.7 0 32 14.3 32 32v192c0 17.7-14.3 32-32 32H32c-17.7 0-32-14.3-32-32V160c0-17.7 14.3-32 32-32zM392 224l120-80v224l-120-80z" },
            { "volume", "M0 0L0 0M512 512L512 512M32 184h96l128-104v352L128 328H32zM320 176l32-32c64 64 64 160 0 224l-32-32c48-48 48-112 0-160zM392 104l32-32c104 104 104 264 0 368l-32-32c88-88 88-216 0-304z" },
            { "play", "M0 0L0 0M512 512L512 512M112 64l336 192-336 192z" },
            { "pause", "M0 0L0 0M512 512L512 512M112 64h96v384h-96zM304 64h96v384h-96z" },
            { "stop", "M0 0L0 0M512 512L512 512M96 96h320v320H96z" },
            { "broom", "M0 0L0 0M512 512L512 512M392 24l56 32-112 184-56-32zM248 216l104 64-24 56H136zM120 352h224l-24 128H40z" },
            { "book-open", "M0 0L0 0M512 512L512 512M16 96c80-32 160-32 224 16v336c-64-48-144-48-224-16zM496 96c-80-32-160-32-224 16v336c64-48 144-48 224-16z" },
        };
        // 2.0 (drawn here too)
        static readonly Dictionary<string, string> Own200 = new Dictionary<string, string> {
            { "sun", "M0 0L0 0M512 512L512 512M256 160a96 96 0 1 1 0 192a96 96 0 1 1 0-192zM240 16h32v88h-32zM240 408h32v88h-32zM16 240h88v32H16zM408 240h88v32h-88zM83 106l23-23 62 62-23 23zM344 367l23-23 62 62-23 23zM83 406l62-62 23 23-62 62zM344 145l62-62 23 23-62 62z" },
            { "keyboard", "F0 M0 0L0 0M512 512L512 512M32 112h448c17.7 0 32 14.3 32 32v224c0 17.7-14.3 32-32 32H32c-17.7 0-32-14.3-32-32V144c0-17.7 14.3-32 32-32zM64 160v48h48v-48zM144 160v48h48v-48zM224 160v48h48v-48zM304 160v48h48v-48zM384 160v48h64v-48zM64 240v48h48v-48zM144 240v48h48v-48zM224 240v48h48v-48zM304 240v48h48v-48zM384 240v48h64v-48zM128 320v40h256v-40z" },
            { "phone", "F0 M0 0L0 0M512 512L512 512M160 16h192c26.5 0 48 21.5 48 48v384c0 26.5-21.5 48-48 48H160c-26.5 0-48-21.5-48-48V64c0-26.5 21.5-48 48-48zM160 80v320h192V80zM232 424h48v32h-48z" },
            { "laptop", "F0 M0 0L0 0M512 512L512 512M96 80h320c17.7 0 32 14.3 32 32v224H64V112c0-17.7 14.3-32 32-32zM112 128v176h288V128zM0 368h512v32c0 17.7-14.3 32-32 32H32c-17.7 0-32-14.3-32-32z" },
            { "gauge", "F0 M0 0L0 0M512 512L512 512M256 64C123.5 64 16 171.5 16 304c0 49 14.7 94.6 40 132.6h400C481.3 398.6 496 353 496 304 496 171.5 388.5 64 256 64zM256 128c97.2 0 176 78.8 176 176 0 27-6.1 52.6-17 75.5H98.9C88 356.6 80 331 80 304c0-97.2 78.8-176 176-176zM243 312l-60-124 28-14 69 120a32 32 0 1 1-37 18z" }
        };
        static readonly string[][] Prefixes = { new[] { "Update to", "download" }, new[] { "Open ", "globe" }, new[] { "Join", "video" } };
        public static string ForLabel(string label)
        {
            if (string.IsNullOrEmpty(label)) return null;
            string n; if (Labels.TryGetValue(label.Trim(), out n)) return n;
            foreach (var p in Prefixes) if (label.StartsWith(p[0], StringComparison.OrdinalIgnoreCase)) return p[1];
            return null;
        }

        public static Geometry Get(string name)
        {
            if (name == null) return null;
            Geometry g;
            if (!cache.TryGetValue(name, out g))
            {
                string d; if (!Data.TryGetValue(name, out d) && !Own.TryGetValue(name, out d) && !Own200.TryGetValue(name, out d)) return null;
                g = Geometry.Parse(d); g.Freeze(); cache[name] = g;
            }
            return g;
        }

        // A standalone icon (strip headers, the header bar).
        public static FrameworkElement Make(string name, double size, Brush fill)
        {
            return new Path { Data = Get(name), Fill = fill, Stretch = Stretch.Uniform, Width = size, Height = size, SnapsToDevicePixels = true };
        }
        // Icon + text for places that aren't styled buttons.
        public static FrameworkElement WithText(string name, string text, double size, Brush fill)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var ic = Make(name, size, fill); ic.Margin = new Thickness(0, 0, 7, 0); ic.VerticalAlignment = VerticalAlignment.Center;
            sp.Children.Add(ic); sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            return sp;
        }
    }

    // Used by the button styles in Theme.xaml.
    public class IconConv : IValueConverter
    {
        public object Convert(object v, Type t, object p, CultureInfo c) { return Icons.Get(Icons.ForLabel(v as string)); }
        public object ConvertBack(object v, Type t, object p, CultureInfo c) { throw new NotSupportedException(); }
    }
    public class IconVis : IValueConverter
    {
        public object Convert(object v, Type t, object p, CultureInfo c) { return Icons.ForLabel(v as string) != null ? Visibility.Visible : Visibility.Collapsed; }
        public object ConvertBack(object v, Type t, object p, CultureInfo c) { throw new NotSupportedException(); }
    }
    // Space between icon and text (none when the text is hidden).
    public class IconGap : IValueConverter
    {
        public object Convert(object v, Type t, object p, CultureInfo c)
        {
            var s = v as string;
            return s != null && s.Length > 1 ? new Thickness(0, 0, 7, 0) : new Thickness(0);
        }
        public object ConvertBack(object v, Type t, object p, CultureInfo c) { throw new NotSupportedException(); }
    }
    // Hides the text of one-character labels that have an icon ("+", "x").
    public class LabelVis : IValueConverter
    {
        public object Convert(object v, Type t, object p, CultureInfo c)
        {
            var s = v as string;
            return s != null && s.Length == 1 && Icons.ForLabel(s) != null ? Visibility.Collapsed : Visibility.Visible;
        }
        public object ConvertBack(object v, Type t, object p, CultureInfo c) { throw new NotSupportedException(); }
    }
}
