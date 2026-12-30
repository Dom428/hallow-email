// Hallow Email 1.9 - read aloud and focus reading. Read aloud speaks the email with Windows' own voices (System.Speech): a voice and speed
// picker, play / pause / stop, and the sentence being read is highlighted. Quoted history ("On ... wrote:", "> ", the forwarded or
// replied-to message) and the signature are skipped. Focus reading (F11 in the reader, Esc or F11 to leave) shows just the email: bigger
// text, a narrow column, and line focus - the paragraph you're on stays bright (Up / Down to move). It follows light / dark.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Speech.Synthesis;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace HallowEmail
{
    public static class ReadAloud
    {
        // what to read: the new part of the mail only
        public static string NewPart(BodyView v)
        {
            if (v == null) return "";
            if (!string.IsNullOrEmpty(v.Text)) return CutText(v.Text);
            return CutText(Privacy.ToText(CutHtml(v.Html ?? "")));
        }
        public static string CutHtml(string h)
        {
            var m = Regex.Match(h, @"<(div|blockquote)[^>]*(gmail_quote|divRplyFwdMsg|moz-cite-prefix|yahoo_quoted|OutlookMessageHeader)", RegexOptions.IgnoreCase);
            if (m.Success) h = h.Substring(0, m.Index);
            for (int i = 0; i < 5; i++) { var n = Regex.Replace(h, @"<blockquote\b[^>]*>(?:(?!<blockquote\b).)*?</blockquote>", "", RegexOptions.IgnoreCase | RegexOptions.Singleline); if (n == h) break; h = n; }
            return h;
        }
        public static string CutText(string t)
        {
            var keep = new List<string>();
            foreach (var raw in (t ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                var l = raw.TrimEnd();
                if (l == "-- " || l == "--" || Regex.IsMatch(l, @"^-{2,}\s*(Original Message|Forwarded message)\s*-{2,}", RegexOptions.IgnoreCase) || Regex.IsMatch(l, @"^_{10,}$")) break;
                if (Regex.IsMatch(l, @"^On .{4,200}wrote:\s*$", RegexOptions.IgnoreCase) || Regex.IsMatch(l, @"^Le .{4,200}a écrit\s*:\s*$") || Regex.IsMatch(l, @"^Am .{4,200}schrieb .{1,80}:\s*$")) break;
                if (Regex.IsMatch(l, @"^From: .+") && keep.Count > 0 && keep.Last().Trim().Length == 0) break;   // an Outlook-style reply header
                if (l.TrimStart().StartsWith(">")) continue;
                keep.Add(l);
            }
            return string.Join("\n", keep).Trim();
        }
        // sentences (and paragraph breaks), links read as their site
        public static List<string> Sentences(string text)
        {
            var l = new List<string>();
            foreach (var para in Regex.Split(text ?? "", @"\n\s*\n"))
            {
                var p = Regex.Replace(para, @"\s+", " ").Trim(); if (p.Length == 0) continue;
                p = Regex.Replace(p, @"https?://([^/\s]+)\S*", "$1");
                foreach (var s in Regex.Split(p, @"(?<=[.!?…])\s+(?=[\p{Lu}0-9""'(\[])")) { var x = s.Trim(); if (x.Length > 0) l.Add(x); }
            }
            return l;
        }
        public static ReadSession Current;
        public static void Start(MainWindow w, MailItem m, BodyView v, Action changed)
        {
            if (Current != null) Current.Stop();
            var sentences = Sentences(NewPart(v));
            if (sentences.Count == 0) { w.Say("There's no text to read in this email."); return; }
            Current = new ReadSession(w.c.S, m.Key, sentences); Current.Changed += () => { if (changed != null) changed(); };
            Current.Play();
            if (changed != null) changed();
        }
        public static void Close() { if (Current != null) { Current.Stop(); Current.Dispose(); } Current = null; }
    }

    public class ReadSession : IDisposable
    {
        public readonly string Key; public readonly List<string> Sentences; public int Index; public string State = "stopped";   // playing | paused | stopped
        public static Action<SpeechSynthesizer> Output;   // tests: SetOutputToWaveStream / file in temp. Tests and --snap never use the speakers.
        public event Action Changed; public event Action<int> Reading;
        readonly MailSettings s; SpeechSynthesizer synth; readonly List<Border> rows = new List<Border>();
        public ReadSession(MailSettings s, string key, List<string> sentences) { this.s = s; Key = key; Sentences = sentences; }
        SpeechSynthesizer Synth()
        {
            if (synth != null) return synth;
            synth = new SpeechSynthesizer();
            if (Output != null) Output(synth);
            else if (Snap.On || MailSettings.TestDir != null) synth.SetOutputToNull();
            else synth.SetOutputToDefaultAudioDevice();
            try { if (!string.IsNullOrEmpty(s.ReadVoice) && Voices().Contains(s.ReadVoice)) synth.SelectVoice(s.ReadVoice); } catch { }
            synth.Rate = Math.Max(-10, Math.Min(10, s.ReadRate));
            synth.SpeakCompleted += (o, e) => { if (e.Cancelled || State != "playing") return; Index++; if (Index >= Sentences.Count) { State = "stopped"; Index = 0; Fire(); Highlight(-1); return; } SpeakNow(); };
            return synth;
        }
        public static List<string> Voices()
        {
            try { using (var t = new SpeechSynthesizer()) return t.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo.Name).ToList(); } catch { return new List<string>(); }
        }
        void SpeakNow() { Highlight(Index); if (Reading != null) Reading(Index); Synth().SpeakAsync(Sentences[Index]); }
        public void Play()
        {
            if (State == "paused") { State = "playing"; Synth().Resume(); Fire(); return; }
            if (State == "playing") return;
            State = "playing"; if (Index >= Sentences.Count) Index = 0; Fire(); SpeakNow();
        }
        public void Pause() { if (State != "playing") return; State = "paused"; Synth().Pause(); Fire(); }
        public void Stop()
        {
            if (synth != null) { try { if (State == "paused") synth.Resume(); synth.SpeakAsyncCancelAll(); } catch { } }
            State = "stopped"; Index = 0; Highlight(-1); Fire();
        }
        public void SetRate(int r) { s.ReadRate = Math.Max(-10, Math.Min(10, r)); s.Save(); if (synth != null) synth.Rate = s.ReadRate; }
        public void SetVoice(string v) { s.ReadVoice = v; s.Save(); if (synth != null && State == "stopped") { try { synth.SelectVoice(v); } catch { } } else if (synth != null) { var at = Index; Stop(); Index = at; try { synth.SelectVoice(v); } catch { } Play(); } }
        void Fire() { if (Changed != null) Changed(); }
        void Highlight(int i)
        {
            for (int k = 0; k < rows.Count; k++)
            {
                bool on = k == i; rows[k].Background = on ? Ui.R("PanelHi") : System.Windows.Media.Brushes.Transparent;
                var t = rows[k].Child as TextBlock; if (t != null) { t.Foreground = Ui.R(on ? "Text" : "TextSoft"); t.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal; }
                if (on) rows[k].BringIntoView();
            }
        }
        public void Dispose() { try { if (synth != null) synth.Dispose(); } catch { } synth = null; }

        // the panel in the reader: controls, then the sentences (the one being read highlighted)
        public FrameworkElement Panel(Action close)
        {
            var sp = new StackPanel();
            var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var x = Ui.IconBtn("Close read aloud", close, "Stop and close"); x.Padding = new Thickness(6); x.Margin = new Thickness(0, -4, -6, 0); DockPanel.SetDock(x, Dock.Right); bar.Children.Add(x);
            var ctl = new WrapPanel();
            var ic = Icons.Make("volume", 14, Ui.R("AccentBrush")); ic.Margin = new Thickness(0, 0, 10, 0); ic.VerticalAlignment = VerticalAlignment.Center; ctl.Children.Add(ic);
            var play = Ui.Btn(State == "playing" ? "Pause" : "Play", () => { if (State == "playing") Pause(); else Play(); }, true); play.Margin = new Thickness(0, 0, 6, 0); play.Padding = new Thickness(12, 4, 12, 4); ctl.Children.Add(play);
            var stop = Ui.Ghost("Stop", Stop); stop.IsEnabled = State != "stopped"; ctl.Children.Add(stop);
            var voices = Voices();
            if (voices.Count > 1)
            {
                var cb = new ComboBox { Style = Ui.S("Combo"), MinWidth = 150, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center }; System.Windows.Automation.AutomationProperties.SetName(cb, "Voice");
                foreach (var v in voices) { var it = new ComboBoxItem { Content = v.Replace("Microsoft ", "").Replace(" Desktop", ""), Tag = v, Style = Ui.S("ComboItem") }; cb.Items.Add(it); if (v == s.ReadVoice) cb.SelectedItem = it; }
                if (cb.SelectedItem == null) cb.SelectedIndex = 0;
                cb.SelectionChanged += (o, e) => { var it = cb.SelectedItem as ComboBoxItem; if (it != null) SetVoice((string)it.Tag); };
                ctl.Children.Add(cb);
            }
            var sl = new Slider { Minimum = -10, Maximum = 10, Value = s.ReadRate, Width = 110, VerticalAlignment = VerticalAlignment.Center, IsSnapToTickEnabled = true, TickFrequency = 1, Margin = new Thickness(6, 0, 4, 0), ToolTip = "Speed" };
            System.Windows.Automation.AutomationProperties.SetName(sl, "Speed");
            var sv = Ui.Muted(Speed(s.ReadRate), 11.5, 0); sv.VerticalAlignment = VerticalAlignment.Center; sv.Width = 52;
            sl.ValueChanged += (o, e) => { SetRate((int)sl.Value); sv.Text = Speed((int)sl.Value); };
            var sp2 = new StackPanel { Orientation = Orientation.Horizontal }; var sl0 = Ui.Muted("Speed", 11.5, 0); sl0.VerticalAlignment = VerticalAlignment.Center; sl0.Margin = new Thickness(6, 0, 0, 0);
            sp2.Children.Add(sl0); sp2.Children.Add(sl); sp2.Children.Add(sv); ctl.Children.Add(sp2);
            bar.Children.Add(ctl); sp.Children.Add(bar);
            var list = new StackPanel(); rows.Clear();
            for (int i = 0; i < Sentences.Count; i++)
            {
                var ii = i; var t = new TextBlock { Text = Sentences[i], TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = Ui.R("TextSoft") };
                var b = new Border { Child = t, CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 2, 6, 2), Cursor = Cursors.Hand, ToolTip = "Read from here" };
                b.MouseLeftButtonUp += (o, e) => { var wasPlaying = State != "stopped"; if (synth != null) { try { if (State == "paused") synth.Resume(); synth.SpeakAsyncCancelAll(); } catch { } } State = "stopped"; Index = ii; Play(); };
                rows.Add(b); list.Children.Add(b);
            }
            sp.Children.Add(new ScrollViewer { Content = list, MaxHeight = 170, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            sp.Children.Add(Ui.Muted("Quoted replies and the signature are skipped.", 11, 0));
            Highlight(State == "stopped" ? -1 : Index);
            System.Windows.Automation.AutomationProperties.SetName(sp, "Read aloud");
            return new Border { Background = Ui.R("Bg"), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 4, 0, 6), Child = sp };
        }
        static string Speed(int r) { return r == 0 ? "Normal" : r < 0 ? "Slower " + (-r) : "Faster " + r; }
    }

    public partial class Reader
    {
        public void Refresh() { if (item != null) Build(item, conversation, false); }
        FrameworkElement ReadAloudPanel(MailItem m)
        {
            var s = ReadAloud.Current; if (s == null || s.Key != m.Key) return null;
            return s.Panel(() => { ReadAloud.Close(); Refresh(); });
        }
        void StartReadAloud(MailItem m)
        {
            ReadAloud.Start(w, m, body, null);
            var s = ReadAloud.Current; if (s != null) s.Changed += () => { };
            Refresh();
        }
    }

    // ---------------- focus reading: the window shows only the email
    public static class FocusReader
    {
        public static MainWindow Window; static object hidden; public static MailItem Item; static BodyView Body; static int line; public static bool LineFocus = true; public static double Size = 19;
        static readonly List<TextBlock> paras = new List<TextBlock>();
        public static bool Active { get { return Window != null; } }
        public static void Open(MainWindow w, MailItem m, BodyView v)
        {
            if (m == null || v == null) return;
            if (!(w.Content is FocusHost)) hidden = w.Content;
            Window = w; Item = m; Body = v; line = 0; Draw();
            w.c.Log("focus reading on");
        }
        public static void Exit()
        {
            var w = Window; if (w == null) return; Window = null; Item = null; Body = null; paras.Clear();
            if (hidden != null && !AppLock.Locked) w.Content = hidden; hidden = null;
            if (ReadAloud.Current != null) ReadAloud.Close();
            w.c.Log("focus reading off");
            if (w.Reader != null) w.Reader.Refresh();
        }
        // the main window rebuilt (theme change, unlock): focus reading stays, redrawn in the new look
        public static void AfterRebuild(MainWindow w) { if (Window == w) { hidden = w.Content; Draw(); } }
        public static bool Key(MainWindow w, KeyEventArgs e)
        {
            if (Window != w) return false;
            if (e.Key == System.Windows.Input.Key.Escape || e.Key == System.Windows.Input.Key.F11) { Exit(); return true; }
            if (e.Key == System.Windows.Input.Key.Down || e.Key == System.Windows.Input.Key.J) { Move(1); return true; }
            if (e.Key == System.Windows.Input.Key.Up || e.Key == System.Windows.Input.Key.K) { Move(-1); return true; }
            if ((e.Key == System.Windows.Input.Key.OemPlus || e.Key == System.Windows.Input.Key.Add) && Keyboard.Modifiers == ModifierKeys.Control) { Size = Math.Min(30, Size + 2); Draw(); return true; }
            if ((e.Key == System.Windows.Input.Key.OemMinus || e.Key == System.Windows.Input.Key.Subtract) && Keyboard.Modifiers == ModifierKeys.Control) { Size = Math.Max(14, Size - 2); Draw(); return true; }
            return true;   // nothing else while focus reading is on (the list's keys would act on mail you can't see)
        }
        static void Move(int d) { if (paras.Count == 0) return; line = Math.Max(0, Math.Min(paras.Count - 1, line + d)); Shade(); paras[line].BringIntoView(); }
        public static int Line { get { return line; } }
        static void Shade() { for (int i = 0; i < paras.Count; i++) paras[i].Opacity = !LineFocus || i == line ? 1 : 0.38; }
        static void Draw()
        {
            var w = Window; if (w == null) return; var m = Item;
            var root = new DockPanel { Background = Ui.R("Bg") };
            var bar = new DockPanel { Margin = new Thickness(20, 12, 20, 6) };
            var right = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(right, Dock.Right);
            var lf = new SwitchToggle { Style = Ui.S("Chip"), Content = "Line focus", IsChecked = LineFocus, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Dim everything but the paragraph you're on (Up / Down)" };
            lf.Click += (o, e) => { LineFocus = lf.IsChecked == true; Shade(); }; right.Children.Add(lf);
            right.Children.Add(Ui.Ghost("A-", () => { Size = Math.Max(14, Size - 2); Draw(); }, "Smaller text (Ctrl+-)"));
            right.Children.Add(Ui.Ghost("A+", () => { Size = Math.Min(30, Size + 2); Draw(); }, "Bigger text (Ctrl+=)"));
            right.Children.Add(Ui.Ghost("Read aloud", () => { ReadAloud.Start(w, m, Body, null); var s = ReadAloud.Current; if (s != null) s.Reading += i => { }; }, "Read it to me"));
            right.Children.Add(Ui.Ghost("Exit focus", Exit, "Back to your mail (Esc or F11)"));
            bar.Children.Add(right);
            var cap = Ui.Muted("Focus reading", 12, 0); cap.VerticalAlignment = VerticalAlignment.Center; bar.Children.Add(cap);
            DockPanel.SetDock(bar, Dock.Top); root.Children.Add(bar);
            var col = new StackPanel { MaxWidth = 680, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(32, 18, 32, 60) };
            col.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(m.Subject) ? "(no subject)" : m.Subject, FontSize = Size + 7, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = Ui.R("Text"), Margin = new Thickness(0, 0, 0, 6) });
            col.Children.Add(Ui.Muted((string.IsNullOrEmpty(m.FromName) ? m.FromAddr : m.FromName + "  " + m.FromAddr) + "   " + m.When.ToString("ddd d MMM yyyy, HH:mm"), Math.Max(12, Size - 6), 22));
            paras.Clear();
            var text = Body.Text ?? Privacy.ToText(Body.Html ?? "");
            foreach (var p in Regex.Split((text ?? "").Replace("\r\n", "\n"), @"\n\s*\n"))
            {
                var t = p.Trim('\n', ' '); if (t.Length == 0) continue;
                var tb = new TextBlock { Text = t, FontSize = Size, LineHeight = Size * 1.6, TextWrapping = TextWrapping.Wrap, Foreground = Ui.R("Text"), Margin = new Thickness(0, 0, 0, Size * 0.8), Cursor = Cursors.Hand };
                var ii = paras.Count; tb.MouseLeftButtonUp += (o, e) => { line = ii; Shade(); };
                paras.Add(tb); col.Children.Add(tb);
            }
            if (line >= paras.Count) line = Math.Max(0, paras.Count - 1);
            Shade();
            root.Children.Add(new ScrollViewer { Content = col, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
            w.Content = new FocusHost { Child = root };
            if (AppLock.Locked) AppLock.Cover(w);
        }
    }
    public class FocusHost : Border { }
}
