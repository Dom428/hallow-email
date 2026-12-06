// Hallow Email 2.0 - big mailboxes stay quick:
//  - LazyList: the message list (and anything else long) is a virtualising list - only the rows on screen are built, laid out and
//    drawn, so 100k messages scroll like 100 (it replaces 1.x's "newest 400" cap). Rows are keyboard-reachable list items.
//  - SearchIndex: an incremental word index of every cached message (subject, people, preview and cached text). It is built in the
//    background after start and kept up to date as mail is added, changed or removed (MailStore.Put / Remove). A search asks it which
//    messages could match, then checks just those with the 1.x rules - so results are exactly what 1.x found, only sooner.
//  - StartClock: how long a start takes until the inbox is usable (status.json "startMs", the diagnostic log).
// Bodies are already lazy: whole messages are read from the encrypted cache only when one is opened.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace HallowEmail
{
    // ---------------- the search index
    public class SearchIndex
    {
        public static SearchIndex Current;   // the running app's index (null in --snap and most tests: search then reads everything, as 1.x did)
        public const int MinToken = 3;       // shorter words aren't indexed: a search word under 3 letters reads everything
        readonly object gate = new object();
        readonly Dictionary<string, List<int>> vocab = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        readonly List<string> keyOf = new List<string>();                 // doc id -> message key (null = replaced or removed)
        readonly Dictionary<string, int> idOf = new Dictionary<string, int>(StringComparer.Ordinal);   // message key -> its live doc id
        HashSet<string> droppedWhileBuilding;
        int dead;
        public volatile bool Ready; int building;
        public int Messages { get { lock (gate) return idOf.Count; } }
        public int Words { get { lock (gate) return vocab.Count; } }

        public static IEnumerable<string> Tokens(MailItem m)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in new[] { m.Subject, m.FromName, m.FromAddr, m.To, m.Cc, m.Preview, m.Text }) Split(s, set);
            return set;
        }

        public static void Split(string s, HashSet<string> into)
        {
            if (string.IsNullOrEmpty(s)) return;
            int start = -1;
            for (int i = 0; i <= s.Length; i++)
            {
                bool tok = i < s.Length && char.IsLetterOrDigit(s[i]);
                if (tok && start < 0) start = i;
                else if (!tok && start >= 0) { if (i - start >= MinToken) into.Add(s.Substring(start, i - start).ToLowerInvariant()); start = -1; }
            }
        }
        // the search word's parts (runs of letters and digits): a message can only match if each part is inside one of its words
        public static List<string> Parts(string word)
        {
            var set = new HashSet<string>(StringComparer.Ordinal); var l = new List<string>();
            int start = -1;
            for (int i = 0; i <= word.Length; i++)
            {
                bool tok = i < word.Length && char.IsLetterOrDigit(word[i]);
                if (tok && start < 0) start = i; else if (!tok && start >= 0) { l.Add(word.Substring(start, i - start).ToLowerInvariant()); start = -1; }
            }
            return l;
        }

        void Apply(string key, IEnumerable<string> tokens)
        {
            int old; if (idOf.TryGetValue(key, out old)) { keyOf[old] = null; dead++; }
            int id = keyOf.Count; keyOf.Add(key); idOf[key] = id;
            foreach (var t in tokens) { List<int> p; if (!vocab.TryGetValue(t, out p)) vocab[t] = p = new List<int>(2); p.Add(id); }
        }
        public void Update(MailItem m)
        {
            var key = m.Key; var toks = Tokens(m).ToList();
            lock (gate) { if (droppedWhileBuilding != null) droppedWhileBuilding.Remove(key); Apply(key, toks); }
            MaybeCompact();
        }
        public void Drop(string key)
        {
            lock (gate) { int old; if (idOf.TryGetValue(key, out old)) { keyOf[old] = null; idOf.Remove(key); dead++; } if (droppedWhileBuilding != null) droppedWhileBuilding.Add(key); }
        }
        // a whole account (start, or an account added later): in the background; what Put indexed meanwhile is newer and wins
        public void AddAll(IEnumerable<MailItem> items, Action done = null)
        {
            var list = items.ToList();
            lock (gate) { if (droppedWhileBuilding == null) droppedWhileBuilding = new HashSet<string>(StringComparer.Ordinal); }
            Interlocked.Increment(ref building); Ready = false;   // until every account is in, search reads everything (never misses a message)
            new Thread(() =>
            {
                try { Build(list); } catch { }
                if (Interlocked.Decrement(ref building) > 0) Ready = false;
                if (done != null) try { done(); } catch { }
            }) { IsBackground = true, Name = "search index", Priority = ThreadPriority.BelowNormal }.Start();
        }
        public void Build(List<MailItem> list)
        {
            lock (gate) { if (droppedWhileBuilding == null) droppedWhileBuilding = new HashSet<string>(StringComparer.Ordinal); }
            foreach (var m in list)
            {
                if (m == null) continue; var key = m.Key; var toks = Tokens(m).ToList();
                lock (gate) { if (idOf.ContainsKey(key) || droppedWhileBuilding.Contains(key)) continue; Apply(key, toks); }
            }
            lock (gate) { if (building <= 1) droppedWhileBuilding = null; }
            Ready = building <= 1;
        }
        // many replaced entries: rebuild the postings without them
        void MaybeCompact()
        {
            lock (gate)
            {
                if (dead < 20000 || dead < keyOf.Count / 3) return;
                var remap = new int[keyOf.Count]; var keys = new List<string>(idOf.Count);
                for (int i = 0; i < keyOf.Count; i++) { if (keyOf[i] != null && idOf.ContainsKey(keyOf[i]) && idOf[keyOf[i]] == i) { remap[i] = keys.Count; keys.Add(keyOf[i]); } else remap[i] = -1; }
                foreach (var t in vocab.Keys.ToList()) { var p = vocab[t].Where(i => remap[i] >= 0).Select(i => remap[i]).ToList(); if (p.Count == 0) vocab.Remove(t); else vocab[t] = p; }
                keyOf.Clear(); keyOf.AddRange(keys); idOf.Clear(); for (int i = 0; i < keys.Count; i++) idOf[keys[i]] = i; dead = 0;
            }
        }

        // which message keys could match these search words (null = can't narrow it down: read everything)
        public HashSet<string> Candidates(IList<string> words)
        {
            if (!Ready || words == null || words.Count == 0) return null;
            HashSet<int> result = null;
            lock (gate)
            {
                foreach (var w in words)
                {
                    var lw = w.ToLowerInvariant();
                    if (lw.Contains(":") && !lw.StartsWith("http")) continue;   // from:, subject:, has:... - checked by the 1.x rules
                    foreach (var part in Parts(lw))
                    {
                        if (part.Length < MinToken) continue;
                        var ids = new HashSet<int>();
                        foreach (var kv in vocab) if (kv.Key.IndexOf(part, StringComparison.Ordinal) >= 0) foreach (var id in kv.Value) ids.Add(id);
                        if (result == null) result = ids; else result.IntersectWith(ids);
                        if (result.Count == 0) return new HashSet<string>();
                    }
                }
                if (result == null) return null;
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var id in result) { var k = keyOf[id]; int live; if (k != null && idOf.TryGetValue(k, out live) && live == id) keys.Add(k); }
                return keys;
            }
        }
    }

    // ---------------- a virtualising list: only the visible rows exist
    public class LazyList : ListBox
    {
        public Func<object, FrameworkElement> Make;   // builds a row when it scrolls into view
        public Func<object, string> Speak;            // what a screen reader says for a row
        public Action<object> Activate;               // Enter on a row (and Up / Down move to it and open it)
        public LazyList()
        {
            VirtualizingPanel.SetIsVirtualizing(this, true); VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel); ScrollViewer.SetCanContentScroll(this, true);
            ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
            Background = Brushes.Transparent; BorderThickness = new Thickness(0); Padding = new Thickness(0); Focusable = false;
            KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Once); KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Contained);
            var lt = new ControlTemplate(typeof(ListBox));
            var sv = new FrameworkElementFactory(typeof(ScrollViewer)); sv.SetValue(FocusableProperty, false); sv.SetValue(ScrollViewer.CanContentScrollProperty, true);
            sv.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled); sv.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            sv.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter))); lt.VisualTree = sv; Template = lt;
            var it = new ControlTemplate(typeof(ListBoxItem)); it.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
            var st = new Style(typeof(ListBoxItem));
            st.Setters.Add(new Setter(TemplateProperty, it)); st.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            st.Setters.Add(new Setter(ForegroundProperty, new DynamicResourceExtension("Text")));   // rows that set no colour (the sender name) follow the theme
            st.Setters.Add(new Setter(FocusableProperty, true)); st.Setters.Add(new Setter(IsTabStopProperty, true)); st.Setters.Add(new Setter(FocusVisualStyleProperty, A11y.FocusRing()));
            ItemContainerStyle = st;
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None)
                { var li = System.Windows.Input.Keyboard.FocusedElement as ListBoxItem; if (li != null && Activate != null) { Activate(ItemContainerGenerator.ItemFromContainer(li)); e.Handled = true; } }
            };
            KeyUp += (s, e) =>
            {
                if (e.Key != System.Windows.Input.Key.Up && e.Key != System.Windows.Input.Key.Down && e.Key != System.Windows.Input.Key.Home && e.Key != System.Windows.Input.Key.End && e.Key != System.Windows.Input.Key.PageUp && e.Key != System.Windows.Input.Key.PageDown) return;
                var li = System.Windows.Input.Keyboard.FocusedElement as ListBoxItem; if (li != null && Activate != null) Activate(ItemContainerGenerator.ItemFromContainer(li));
            };
        }
        protected override DependencyObject GetContainerForItemOverride() { return new ListBoxItem(); }
        protected override bool IsItemItsOwnContainerOverride(object item) { return item is ListBoxItem; }
        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            var li = (ListBoxItem)element;
            li.Content = Make != null ? Make(item) : null; if (li.Content != null) A11y.Name(li.Content);   // names and the focus ring for what the row holds
            var name = Speak != null ? Speak(item) : null; if (!string.IsNullOrEmpty(name)) AutomationProperties.SetName(li, name);
        }
        protected override void ClearContainerForItemOverride(DependencyObject element, object item) { ((ListBoxItem)element).Content = null; base.ClearContainerForItemOverride(element, item); }
        public ScrollViewer Scroller { get { if (VisualTreeHelper.GetChildrenCount(this) == 0) ApplyTemplate(); return VisualTreeHelper.GetChildrenCount(this) > 0 ? VisualTreeHelper.GetChild(this, 0) as ScrollViewer : null; } }
        // new items, keeping the place the person had scrolled to
        public void Fill(System.Collections.IList items)
        {
            var sv = Scroller; var off = sv == null ? 0 : sv.VerticalOffset;
            ItemsSource = items;
            if (off > 0 && sv != null) Dispatcher.BeginInvoke(new Action(() => sv.ScrollToVerticalOffset(off)), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        // how many rows exist right now (tests: virtualisation really happens)
        public int Realized
        {
            get
            {
                int n = 0; var stack = new Stack<DependencyObject>(); stack.Push(this);
                while (stack.Count > 0) { var d = stack.Pop(); if (d is ListBoxItem && ((ListBoxItem)d).Content != null) n++; for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) stack.Push(VisualTreeHelper.GetChild(d, i)); }
                return n;
            }
        }
    }

    // a virtualising column of ready-made elements (the folder list): only what's on screen is laid out and drawn
    public static class LazyColumn
    {
        public static ItemsControl Make(IEnumerable<UIElement> items)
        {
            var ic = new ItemsControl { Focusable = false };
            VirtualizingPanel.SetIsVirtualizing(ic, true); VirtualizingPanel.SetScrollUnit(ic, ScrollUnit.Pixel); ScrollViewer.SetCanContentScroll(ic, true);
            var panel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel))); ic.ItemsPanel = panel;
            var lt = new ControlTemplate(typeof(ItemsControl));
            var sv = new FrameworkElementFactory(typeof(ScrollViewer)); sv.SetValue(UIElement.FocusableProperty, false); sv.SetValue(ScrollViewer.CanContentScrollProperty, true);
            sv.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled); sv.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            sv.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter))); lt.VisualTree = sv; ic.Template = lt;
            foreach (var e in items) ic.Items.Add(e);
            return ic;
        }
    }

    // ---------------- how long a start takes
    public static class StartClock
    {
        static Stopwatch sw; public static long UsableMs = -1;
        public static void Begin() { sw = Stopwatch.StartNew(); }
        public static void Usable(Controller c)
        {
            if (sw == null || UsableMs >= 0) return;
            UsableMs = sw.ElapsedMilliseconds; if (c != null) c.Log("start: the inbox was usable after " + UsableMs + " ms");
        }
    }
}
