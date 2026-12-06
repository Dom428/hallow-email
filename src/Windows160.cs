// Hallow Email 1.6 - windows and layout, like Outlook:
//  - a message in its own window (double-click it, Shift+Enter, or the reader's pop-out button) - as many as you like at once
//  - drafts in their own windows keep saving to Drafts every 30 seconds while you write (the newest copy replaces the last)
//  - Settings > Look: the reading pane on the right, at the bottom or off (then a message opens in its own window), Comfortable or
//    Compact rows, and conversations on or off
//  - a short Undo bar for things that are easy to take back (a deleted task, a removed Quick Step...)
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MimeKit;

namespace HallowEmail
{
    public class ReaderWindow : Window
    {
        public static readonly List<ReaderWindow> Open = new List<ReaderWindow>();
        public readonly Reader Reader; public readonly MailItem Item;
        public ReaderWindow(MainWindow main, MailItem m, List<MailItem> conv)
        {
            Item = m;
            Ui.Dress(this, (string.IsNullOrEmpty(m.Subject) ? "(no subject)" : m.Subject) + " - Hallow Email", 860);
            SizeToContent = SizeToContent.Manual; Height = 760; MinWidth = 520; MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.Manual;
            var n = Open.Count(x => x.IsVisible); var wa = SystemParameters.WorkArea; Left = Math.Min(wa.Right - Width, wa.Left + 120 + 28 * n); Top = Math.Min(wa.Bottom - Height, wa.Top + 60 + 28 * n);
            Reader = new Reader(main) { PoppedOut = true }; Reader.AfterAct = () => Close();
            Content = Reader.Root;
            Reader.Show(m, conv);
            Open.Add(this);
            Closed += (s, e) => { Open.Remove(this); Reader.Dispose(); };
            KeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
        }
    }

    public static class WindowsUi
    {
        public static ReaderWindow PopOut(MainWindow w, MailItem m, List<MailItem> conv)
        {
            if (m == null) return null;
            var have = ReaderWindow.Open.FirstOrDefault(x => x.Item.Key == m.Key); if (have != null && !Snap.On) { have.Activate(); return have; }
            var rw = new ReaderWindow(w, m, conv ?? new List<MailItem> { m });
            if (!m.Seen) { w.c.E.SetSeen(m, true); w.MailChanged(); }
            if (!Snap.On) rw.Show();
            return rw;
        }
        public static readonly string[][] Panes = { new[] { "right", "Right" }, new[] { "bottom", "Bottom" }, new[] { "off", "Off" } };
        public static readonly string[][] Densities = { new[] { "comfortable", "Comfortable" }, new[] { "compact", "Compact" } };
        // Settings > Look: reading pane, density, conversations
        public static FrameworkElement LookItems(MainWindow w)
        {
            var c = w.c; var S = c.S; var sp = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            Func<string, string[][], string, Action<string>, FrameworkElement> chips = (label, opts, cur, set) =>
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                var t = Ui.Muted(label, 12.5); t.Width = 130; t.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(t);
                var wp = new WrapPanel();
                foreach (var o in opts) { var v = o[0]; var b = new ToggleButton { Style = Ui.S("Chip"), Content = o[1], IsChecked = cur == v, Margin = new Thickness(0, 0, 6, 0) }; b.Click += (s, e) => { set(v); S.Save(); w.Show("settings"); }; wp.Children.Add(b); }
                row.Children.Add(wp); return row;
            };
            sp.Children.Add(chips("Reading pane", Panes, S.ReadingPane, v => S.ReadingPane = v));
            sp.Children.Add(chips("Message list", Densities, S.Density, v => S.Density = v));
            sp.Children.Add(Ui.Switch("Group messages into conversations", S.Conversations, on => { S.Conversations = on; S.Save(); }));
            sp.Children.Add(Ui.Muted("Reading pane off: a message opens in its own window. Double-click any message (or Shift+Enter) to open it in its own window anyway.", 11.5, 0));
            return sp;
        }
    }

    public partial class Reader
    {
        public bool PoppedOut;     // 1.6: in its own window (no pop-out button; closes after Archive / Delete)
        public Action AfterAct;
        // Archive / Delete / Spam / Move: in its own window, the window closes afterwards
        void Act(Func<string> f) { w.Act(f); if (AfterAct != null) AfterAct(); }
    }

    public partial class MainWindow
    {
        public bool Compact { get { return c.S.Density == "compact"; } }
        // the list and the reader side by side, one above the other, or the list alone
        Grid Layout(FrameworkElement left, out bool readerShown)
        {
            var g = new Grid(); var pane = c.S.ReadingPane; readerShown = pane != "off";
            if (pane == "off") { g.Children.Add(left); return g; }
            if (pane == "bottom")
            {
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 160 });
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 200 });
                g.Children.Add(left);
                var split = new GridSplitter { Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent, ResizeBehavior = GridResizeBehavior.PreviousAndNext, ResizeDirection = GridResizeDirection.Rows, Cursor = Cursors.SizeNS };
                Grid.SetRow(split, 1); g.Children.Add(split);
                Reader = new Reader(this); Grid.SetRow(Reader.Root, 2); g.Children.Add(Reader.Root);
                return g;
            }
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 330 });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 400 });
            g.Children.Add(left);
            var sp2 = new GridSplitter { Width = 6, Background = Brushes.Transparent, ResizeBehavior = GridResizeBehavior.PreviousAndNext, ResizeDirection = GridResizeDirection.Columns, Cursor = Cursors.SizeWE };
            Grid.SetColumn(sp2, 1); g.Children.Add(sp2);
            Reader = new Reader(this); Grid.SetColumn(Reader.Root, 2); g.Children.Add(Reader.Root);
            return g;
        }
        public ReaderWindow PopOutCurrent() { var m = CurrentItem(); if (m == null) return null; return WindowsUi.PopOut(this, m, OpenConv(m)); }
        public ReaderWindow PopOut(Conv cv) { return WindowsUi.PopOut(this, cv.Newest, cv.Items); }

        // ---------------- a short Undo bar (15 s)
        Border actBar; TextBlock actText; Action actUndo; DateTime actUntil; DispatcherTimer actTimer;
        Border ActionUndoBar()
        {
            actText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            var row = new DockPanel { Margin = new Thickness(16, 6, 12, 6) };
            var undo = Ui.Btn("Undo", () => { var u = actUndo; actUndo = null; actBar.Visibility = Visibility.Collapsed; if (u != null) { u(); Say("Undone."); } }); undo.Margin = new Thickness(0); DockPanel.SetDock(undo, Dock.Right); row.Children.Add(undo);
            var ic = Icons.Make("rotate-left", 13, Ui.R("AccentBrush")); ic.Margin = new Thickness(0, 0, 10, 0); ic.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(ic); row.Children.Add(actText);
            actBar = new Border { Background = Ui.R("PanelHi"), Child = row, Visibility = actUndo != null && DateTime.Now < actUntil ? Visibility.Visible : Visibility.Collapsed };
            return actBar;
        }
        public void Undoable(string text, Action undo)
        {
            actUndo = undo; actUntil = DateTime.Now.AddSeconds(15); Say(text);
            if (actBar == null) return;
            actText.Text = text; actBar.Visibility = Visibility.Visible;
            if (actTimer == null) { actTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; actTimer.Tick += (s, e) => { if (DateTime.Now >= actUntil && !Snap.On) { actTimer.Stop(); actUndo = null; if (actBar != null) actBar.Visibility = Visibility.Collapsed; } }; }
            actTimer.Stop(); actTimer.Start();
        }
        public bool HasUndo { get { return actUndo != null; } }
        public void RunUndo() { var u = actUndo; actUndo = null; if (actBar != null) actBar.Visibility = Visibility.Collapsed; if (u != null) u(); }
    }

    // ---------------- drafts keep saving (every 30 s while something changed)
    public partial class ComposeWindow
    {
        DispatcherTimer autosave; public static TimeSpan AutosaveEvery = TimeSpan.FromSeconds(30);
        public DateTime? LastAutosave; public string LastAutosaveError;
        void StartAutosave()
        {
            if (Snap.On || MailSettings.Headless) return;
            autosave = new DispatcherTimer { Interval = AutosaveEvery }; autosave.Tick += (o, e) => Autosave(); autosave.Start();
            Closed += (o, e) => autosave.Stop();
        }
        public void Autosave()
        {
            if (!dirty || sentOrDiscarded) return;
            Collect(); var a = Acc(); if (a == null) return;
            MimeMessage m; try { m = st.Build(a); } catch { return; }   // half-typed addresses: wait for the next round
            var old = st.DraftUid; var acc = a.Id; dirty = false;
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                uint nu; var err = c.E.SaveDraft(acc, m, old, out nu);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    LastAutosaveError = err;
                    if (err != null) { dirty = true; Say("Couldn't save the draft yet - it'll try again."); return; }
                    if (st.DraftUid == old) st.DraftUid = nu; LastAutosave = DateTime.Now; Say("Draft saved " + DateTime.Now.ToString("HH:mm") + ".");
                }));
            });
        }
    }
}
