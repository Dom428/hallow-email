// Hallow Email 2.0 - accessibility:
//  - every button, switch, box and list gets an AutomationProperties name (from its text, tooltip or the label beside it) - Name() runs
//    over each page and dialog as it's built, so a screen reader never meets an unnamed control;
//  - a visible focus ring (accent, 2 px) on everything reachable with Tab, in light, dark and high contrast;
//  - F6 / Shift+F6 move between the folder list, the message list and the reader; "?" opens the keyboard shortcut sheet;
//  - Windows high contrast: the theme's colours are swapped for the system's high-contrast ones (live, when it's turned on or off);
//  - text size: Settings > Look > Text size (90 - 150 %) times Windows' own "Text size" (Accessibility) - the window's contents scale;
//  - announcements for screen readers (a polite live region): the status line, new mail counts, "Sending ... Undo".
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace HallowEmail
{
    public static class A11y
    {
        public static readonly List<string> Announced = new List<string>();   // what was said (tests)
        public static bool? HighContrastOverride;    // tests / --snap
        public static MailSettings Settings;   // the running app's settings (text size for dialogs)
        public static Func<double> WindowsTextScaleOverride;   // tests / --snap: Windows' Accessibility > Text size (1.0 - 2.25)

        // ---------------- names
        public static string TextOf(object content)
        {
            if (content == null) return null;
            var s = content as string; if (s != null) return s;
            var tb = content as TextBlock; if (tb != null) return string.IsNullOrEmpty(tb.Text) ? string.Concat(tb.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)) : tb.Text;
            var tt = content as ToolTip; if (tt != null) return TextOf(tt.Content);
            var p = content as Panel; if (p != null) { var parts = p.Children.OfType<object>().Select(TextOf).Where(x => !string.IsNullOrWhiteSpace(x)).ToList(); return parts.Count == 0 ? null : string.Join(" ", parts); }
            var b = content as Border; if (b != null) return TextOf(b.Child);
            var cc = content as ContentControl; if (cc != null && !(cc is ButtonBase)) return TextOf(cc.Content);
            var dec = content as Decorator; if (dec != null) return TextOf(dec.Child);
            return null;
        }
        static string Clean(string s) { if (s == null) return null; s = Regex.Replace(s, @"\s+", " ").Trim(); return s.Length == 0 ? null : s.Length > 120 ? s.Substring(0, 117) + "..." : s; }
        // the label just before a box in the same panel ("Name" then the field)
        static string LabelBefore(FrameworkElement e)
        {
            var p = e.Parent as Panel; if (p == null) return null;
            int i = p.Children.IndexOf(e);
            for (int j = i - 1; j >= 0 && j >= i - 2; j--) { var t = p.Children[j] as TextBlock; if (t != null && !string.IsNullOrWhiteSpace(t.Text)) return t.Text; }
            return null;
        }
        public static string Want(DependencyObject d)
        {
            var fe = d as FrameworkElement; if (fe == null) return null;
            var tip = TextOf(fe.ToolTip);
            if (d is ButtonBase) return Clean(TextOf(((ButtonBase)d).Content) ?? tip ?? (fe.Tag as string));
            if (d is TextBox || d is PasswordBox || d is ComboBox || d is Slider || d is RichTextBox || d is DatePicker) return Clean(tip ?? LabelBefore(fe) ?? (d is ComboBox ? "Choice" : d is Slider ? "Slider" : "Text"));
            if (d is ListBox) return Clean(tip ?? "List");
            if (d is TabItem) return Clean(TextOf(((TabItem)d).Header));
            if (d is Expander) return Clean(TextOf(((Expander)d).Header));
            return null;
        }
        public static bool NeedsName(DependencyObject d) { return d is ButtonBase || d is TextBoxBase || d is PasswordBox || d is ComboBox || d is Slider || d is ListBox || d is DatePicker; }
        // names every control under root that has none yet, and gives each focusable one the visible focus ring
        public static void Name(object root)
        {
            var d = root as DependencyObject; if (d == null) return;
            var ring = FocusRing(); var seen = new HashSet<DependencyObject>(); var stack = new Stack<DependencyObject>(); stack.Push(d);
            while (stack.Count > 0)
            {
                var x = stack.Pop(); if (!seen.Add(x)) continue;
                if (NeedsName(x) && string.IsNullOrEmpty(AutomationProperties.GetName(x))) { var n = Want(x); if (n != null) AutomationProperties.SetName(x, n); }
                var ctl = x as Control; if (ctl != null && ctl.Focusable && !(ctl is ScrollViewer) && !(ctl is ListBoxItem && ctl.FocusVisualStyle != null && ctl.FocusVisualStyle != ring)) ctl.FocusVisualStyle = ring;
                foreach (var child in LogicalTreeHelper.GetChildren(x).OfType<DependencyObject>()) stack.Push(child);
                var fe = x as FrameworkElement; if (fe != null && fe.ContextMenu != null) stack.Push(fe.ContextMenu);
            }
        }
        // every control under root without a name (tests)
        public static List<string> Unnamed(object root)
        {
            var bad = new List<string>(); var d = root as DependencyObject; if (d == null) return bad;
            var seen = new HashSet<DependencyObject>(); var stack = new Stack<DependencyObject>(); stack.Push(d);
            while (stack.Count > 0)
            {
                var x = stack.Pop(); if (!seen.Add(x)) continue;
                if (NeedsName(x) && string.IsNullOrWhiteSpace(AutomationProperties.GetName(x)) && ((UIElement)x).Visibility == Visibility.Visible) bad.Add(x.GetType().Name + " (" + (TextOf(((FrameworkElement)x).ToolTip) ?? "no tooltip") + ")");
                foreach (var child in LogicalTreeHelper.GetChildren(x).OfType<DependencyObject>()) stack.Push(child);
            }
            return bad;
        }
        public static FrameworkElement Wrap(FrameworkElement page) { if (page != null) KeyboardNavigation.SetTabNavigation(page, KeyboardNavigationMode.Continue); return page; }

        // ---------------- the focus ring
        static Style ring; static string ringFor;
        public static Style FocusRing()
        {
            var key = Program.AccentHex + "|" + Program.Light + "|" + HighContrast;
            if (ring != null && ringFor == key) return ring;
            var t = new ControlTemplate(typeof(Control));
            var r = new FrameworkElementFactory(typeof(Rectangle));
            Brush b; try { b = HighContrast ? SystemColors.HighlightBrush : Ui.R("AccentBrush"); } catch { b = Brushes.DodgerBlue; }
            r.SetValue(Shape.StrokeProperty, b); r.SetValue(Shape.StrokeThicknessProperty, 2.0); r.SetValue(Rectangle.RadiusXProperty, 11.0); r.SetValue(Rectangle.RadiusYProperty, 11.0);
            r.SetValue(FrameworkElement.MarginProperty, new Thickness(-2)); r.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
            t.VisualTree = r;
            var s = new Style(typeof(Control)); s.Setters.Add(new Setter(Control.TemplateProperty, t));
            ring = s; ringFor = key; return s;
        }

        // ---------------- announcements (a polite live region)
        public static void Live(FrameworkElement e, string text)
        {
            lock (Announced) { Announced.Add(text); if (Announced.Count > 100) Announced.RemoveAt(0); }
            if (e == null) return;
            try
            {
                if (AutomationProperties.GetLiveSetting(e) == AutomationLiveSetting.Off) AutomationProperties.SetLiveSetting(e, AutomationLiveSetting.Polite);
                if (!AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
                var peer = UIElementAutomationPeer.FromElement(e) ?? UIElementAutomationPeer.CreatePeerForElement(e);
                if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
            catch { }
        }
        public static void Announce(MainWindow w, string text) { if (w == null) { Live(null, text); return; } w.Announce(text); }

        // ---------------- F6: the next pane
        public static bool NextPane(MainWindow w, bool back)
        {
            var panes = new List<FrameworkElement>();
            if (w.sidePane != null) panes.Add(w.sidePane);
            if (w.listBox != null) panes.Add(w.listBox); else if (w.PageContent != null) panes.Add(w.PageContent);
            if (w.Reader != null && w.listBox != null) panes.Add(w.Reader.Root);
            if (w.railPane != null) panes.Add(w.railPane);   // 2.5: the pages on the left, last
            if (panes.Count == 0) return false;
            var focused = Keyboard.FocusedElement as DependencyObject; int at = -1;
            for (int i = 0; i < panes.Count; i++) if (focused != null && (focused == panes[i] || IsInside(focused, panes[i]))) at = i;
            int next = at < 0 ? 0 : (at + (back ? panes.Count - 1 : 1)) % panes.Count;
            for (int k = 0; k < panes.Count; k++)
            {
                var p = panes[(next + k) % panes.Count];
                if (FocusFirst(p)) return true;
            }
            return false;
        }
        static bool IsInside(DependencyObject d, DependencyObject root)
        {
            for (var x = d; x != null; x = VisualTreeHelper.GetParent(x) ?? LogicalTreeHelper.GetParent(x)) if (x == root) return true;
            return false;
        }
        public static bool FocusFirst(FrameworkElement p)
        {
            var lb = p as ListBox;
            if (lb != null && lb.Items.Count > 0)
            {
                var idx = Math.Max(0, lb.SelectedIndex); var li = lb.ItemContainerGenerator.ContainerFromIndex(idx) as ListBoxItem;
                if (li == null) { lb.ScrollIntoView(lb.Items[idx]); lb.UpdateLayout(); li = lb.ItemContainerGenerator.ContainerFromIndex(idx) as ListBoxItem; }
                if (li != null) return li.Focus();
            }
            var stack = new Stack<DependencyObject>(); stack.Push(p);
            var order = new List<UIElement>();
            while (stack.Count > 0)
            {
                var x = stack.Pop(); var ue = x as UIElement;
                if (ue != null && ue != p && ue.Focusable && ue.IsVisible && ue.IsEnabled && (!(ue is Control) || ((Control)ue).IsTabStop)) { order.Add(ue); }
                int n = VisualTreeHelper.GetChildrenCount(x); for (int i = n - 1; i >= 0; i--) stack.Push(VisualTreeHelper.GetChild(x, i));
            }
            foreach (var u in order) if (u.Focus()) return true;
            return p.Focus();
        }

        // ---------------- the shortcut sheet ("?")
        public static readonly string[][] Shortcuts = {
            new[] { "Everywhere", "" },
            new[] { "Ctrl+N", "New email" }, new[] { "Ctrl+F", "Search" }, new[] { "F6 / Shift+F6", "Move between the folder list, the message list and the reader" },
            new[] { "Tab / Shift+Tab", "Move between buttons and boxes" }, new[] { "?", "This list of shortcuts" }, new[] { "Ctrl+L", "Lock Hallow Email (when the lock is on)" },
            new[] { "Ctrl+Plus / Ctrl+Minus / Ctrl+0", "Text size bigger / smaller / back to 100 %" },
            new[] { "The message list", "" },
            new[] { "Up / Down", "The next or previous conversation (it opens in the reader)" }, new[] { "Enter", "Open the conversation" }, new[] { "Shift+Enter", "Open it in its own window" },
            new[] { "E", "Archive" }, new[] { "Delete", "Move to Trash" }, new[] { "Ctrl+R", "Reply" }, new[] { "P", "Pin / unpin to the top of the inbox" }, new[] { "M", "Mute / unmute" },
            new[] { "Ctrl+S", "Save as .eml" }, new[] { "Ctrl+P", "Print" }, new[] { "F11", "Focus reading" },
            new[] { "Ctrl+F2 .. Ctrl+F12", "Colour categories (Settings > Categories)" }, new[] { "Ctrl+Shift+1 .. 9", "Quick Steps" },
            new[] { "Calendar", "" },
            new[] { "T", "Today" }, new[] { "D / W / M / A", "Day, week, month or agenda view" }, new[] { "Left / Right", "Back or forward" },
            new[] { "Tasks", "" },
            new[] { "N", "Add a task" }, new[] { "Space", "Done / not done" }, new[] { "Delete", "Delete the task (Undo brings it back)" } };
        public static Window ShortcutWindow(Window owner)
        {
            var w = Dialogs.Make("Hallow Email", 560, owner);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(Ui.T("Keyboard shortcuts", 15, true, null, 10));
            var list = new StackPanel();
            foreach (var s in Shortcuts)
            {
                if (s[1] == "") { var cap = Ui.Caps(s[0]); cap.Margin = new Thickness(0, list.Children.Count == 0 ? 0 : 12, 0, 6); list.Children.Add(cap); continue; }
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var k = new Border { Background = Ui.R("PanelHi"), CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 2, 8, 3), Width = 210, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Child = new TextBlock { Text = s[0], FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis } };
                DockPanel.SetDock(k, Dock.Left); row.Children.Add(k);
                var t = Ui.T(s[1], 12.5); t.Margin = new Thickness(12, 2, 0, 0); row.Children.Add(t);
                AutomationProperties.SetName(row, s[0] + ": " + s[1]);
                list.Children.Add(row);
            }
            sp.Children.Add(new ScrollViewer { Content = list, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var bar = new WrapPanel { Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            var ok = Ui.Btn("Close", () => w.Close(), true); ok.Margin = new Thickness(0); ok.IsDefault = true; ok.IsCancel = true; bar.Children.Add(ok); sp.Children.Add(bar);
            w.Content = sp; Name(sp);
            return w;
        }

        // ---------------- high contrast and text size
        public static bool HighContrast { get { return HighContrastOverride ?? (Snap.On || MailSettings.TestDir != null ? false : SystemParameters.HighContrast); } }
        static string Hex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
        static string Alpha(Color c, byte a) { return "#" + a.ToString("X2") + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
        public static Dictionary<string, string> HighContrastColours()
        {
            var win = Hex(SystemColors.WindowColor); var text = Hex(SystemColors.WindowTextColor); var gray = Hex(SystemColors.GrayTextColor);
            var hi = Hex(SystemColors.HighlightColor); var hiText = Hex(SystemColors.HighlightTextColor); var btn = Hex(SystemColors.ControlColor);
            var d = new Dictionary<string, string>();
            foreach (var k in new[] { "Bg", "Side", "Panel", "Well", "FieldBg", "NavHover", "GraphBg", "Knob" }) d[k] = win;
            foreach (var k in new[] { "Line", "LineDim", "BtnLine", "BarLine", "Text", "TextSoft", "Green", "Amber", "Red", "Lilac", "LilacDim", "GraphGrid", "TileText" }) d[k] = text;
            foreach (var k in new[] { "Muted", "Faint", "SwitchOff" }) d[k] = gray;
            d["PanelHi"] = btn; d["BtnBg"] = btn; d["TileBg"] = btn;
            d["AccentBrush"] = hi; d["AccentSoft"] = hi; d["OnAccent"] = hiText; d["NavOn"] = Alpha(SystemColors.HighlightColor, 0x55);
            d["RowSel"] = Alpha(SystemColors.HighlightColor, 0x55); d["RowHover"] = Alpha(SystemColors.HotTrackColor, 0x33); d["RowChild"] = Alpha(SystemColors.WindowTextColor, 0x10);
            foreach (var k in new[] { "RedBg", "AmberBg", "GreenBg", "LilacBg", "AccentGlow", "CheckedBg" }) d[k] = Alpha(SystemColors.HighlightColor, 0x33);
            return d;
        }
        public static string ToHighContrast(string xaml)
        {
            foreach (var kv in HighContrastColours())
                xaml = Regex.Replace(xaml, "(x:Key=\"" + kv.Key + "\" Color=\")#[0-9A-Fa-f]{6,8}(\")", "${1}" + kv.Value + "${2}");
            return xaml;
        }
        public static string HighlightHex { get { return Hex(SystemColors.HighlightColor); } }
        // Windows' own text size (Settings > Accessibility > Text size), read only; 1.0 in tests and --snap
        public static double WindowsTextScale()
        {
            if (WindowsTextScaleOverride != null) return WindowsTextScaleOverride();
            if (Snap.On || MailSettings.TestDir != null) return 1.0;
            try { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility")) { var v = k == null ? null : k.GetValue("TextScaleFactor"); if (v is int) return Math.Max(1.0, Math.Min(2.25, (int)v / 100.0)); } } catch { }
            return 1.0;
        }
        public static double Scale(MailSettings s) { return Math.Max(0.9, Math.Min(2.25, (s == null ? 100 : s.TextSize) / 100.0 * WindowsTextScale())); }
        public static void ApplyScale(FrameworkElement root, MailSettings s)
        {
            if (root == null) return; var f = Scale(s);
            root.LayoutTransform = Math.Abs(f - 1.0) < 0.001 ? Transform.Identity : new ScaleTransform(f, f);
        }
        public static readonly int[] Sizes = { 90, 100, 110, 125, 150 };
        public static UIElement[] SettingsItems(MainWindow w)
        {
            var c = w.c; var S = c.S;
            var row = new WrapPanel();
            foreach (var n in Sizes) { var nn = n; var t = new SwitchToggle { Style = Ui.S("Chip"), Content = n + " %", IsChecked = S.TextSize == n, Margin = new Thickness(0, 0, 6, 0) }; AutomationProperties.SetName(t, "Text size " + n + " percent"); t.Click += (s, e) => SetSize(w, nn); row.Children.Add(t); }
            var lbl = Ui.Muted("Text size", 12.5); lbl.Margin = new Thickness(0, 4, 0, 6);
            var ws = WindowsTextScale();
            return new UIElement[] { lbl, row, Ui.Muted("Makes everything in Hallow Email bigger or smaller (Ctrl+Plus / Ctrl+Minus / Ctrl+0)." + (ws > 1.001 ? " Windows' own text size (" + Math.Round(ws * 100) + " %) is added on top." : " Windows' own text size (Settings > Accessibility) is added on top.") + (HighContrast ? " High contrast is on in Windows, so Hallow Email uses its colours." : " When high contrast is on in Windows, Hallow Email uses its colours."), 11.5, 0) };
        }
        public static void SetSize(MainWindow w, int n)
        {
            n = Math.Max(90, Math.Min(150, n)); if (w.c.S.TextSize == n) return;
            w.c.S.TextSize = n; w.c.S.Save(); w.Rebuild(); w.Say("Text size: " + n + " %.");
        }
        public static bool SizeKey(MainWindow w, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return false;
            var cur = w.c.S.TextSize; int i = Array.IndexOf(Sizes, cur); if (i < 0) i = 1;
            if (e.Key == Key.OemPlus || e.Key == Key.Add) { SetSize(w, Sizes[Math.Min(Sizes.Length - 1, i + 1)]); return true; }
            if (e.Key == Key.OemMinus || e.Key == Key.Subtract) { SetSize(w, Sizes[Math.Max(0, i - 1)]); return true; }
            if (e.Key == Key.D0 || e.Key == Key.NumPad0) { SetSize(w, 100); return true; }
            return false;
        }
    }
}
