// Hallow Email 2.0 - Hallow Email Sync in the app: the host (runs a sync every 2 minutes in the background, and after "Sync now"),
// Settings > Sync, and its dialogs: set up (first device), join (another PC, with the 12 words), add a device (the words and the QR code
// for the phone), the device list with Remove, Rotate key and Turn off. Never in Safe mode; tests and --snap use made-up folders only.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace HallowEmail
{
    public class SyncHost
    {
        readonly Controller c; readonly Dispatcher ui;
        public SyncState St; volatile bool busy, stopped; byte[] seed;
        public static Func<string, string> Env = n => Environment.GetEnvironmentVariable(n);   // tests: no real OneDrive
        public static Func<string> MachineName = () => Environment.MachineName;
        public int Every = 120;   // seconds between background runs
        public string LastResult;
        public event Action Changed;
        public SyncHost(Controller c, Dispatcher ui, SyncState st = null, byte[] seedForSnap = null)
        {
            this.c = c; this.ui = ui; St = st ?? SyncState.Load();
            seed = seedForSnap ?? ReadSeed();
            if (St.On && seed == null) { St.On = false; St.LastError = "The sync key is missing on this PC - join again with the 12 words."; }
        }
        static byte[] ReadSeed() { try { var s = Secrets.Get("sync:seed"); return string.IsNullOrEmpty(s) ? null : Convert.FromBase64String(s); } catch { return null; } }
        void SaveSeed(byte[] s) { seed = s; if (c != null && c.SnapMode) return; Secrets.Set("sync:seed", Convert.ToBase64String(s)); }
        public bool On { get { return St.On && seed != null; } }
        public bool Busy { get { return busy; } }
        public byte[] Seed { get { return seed; } }
        public string StateWord { get { return SafeStart.On && St.On ? "paused" : St.Removed ? "removed" : St.NeedsPhrase ? "needs-phrase" : !On ? "off" : busy ? "syncing" : St.LastError != null ? "error" : St.Waiting > 0 ? "waiting" : "ok"; } }
        public static string DefaultFolder()
        {
            foreach (var n in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }) { var v = Env(n); if (!string.IsNullOrWhiteSpace(v)) return Path.Combine(v.Trim(), "Hallow Email Sync"); }
            return null;
        }
        public SyncCtx Ctx() { return new SyncCtx { P = c.P, S = c.S, Store = c.Store, Log = c.Log }; }
        public SyncEngine Engine() { return new SyncEngine(St, seed, Ctx()); }

        public void Tick(int secs) { if (On && !SafeStart.On && !busy && secs % Every == 15) Now(); }
        public void Stop() { stopped = true; }
        public void Now(Action done = null)
        {
            if (!On || busy || SafeStart.On) { if (done != null) done(); return; }
            busy = true; Fire();
            var t = new Thread(() =>
            {
                string err = null; int applied = 0;
                try { var e = Engine(); lock (St) err = e.Run(); applied = e.Applied; }
                catch (Exception x) { err = "Couldn't sync: " + x.Message; }
                lock (St) { St.LastError = err; try { St.Save(); } catch { } }
                if (applied > 0 && !stopped) { try { c.P.Save(); c.S.Save(); } catch { } }
                LastResult = err;
                busy = false;
                Action after = () => { if (applied > 0 && c.Main != null) { c.ApplyLook(); c.Main.Rebuild(); } Fire(); if (done != null) done(); };
                if (ui != null && !ui.HasShutdownStarted) ui.BeginInvoke(after); else after();
            }) { IsBackground = true, Name = "hallow email sync" };
            t.Start();
        }
        // tests: one run, here and now
        public string RunNow() { var e = Engine(); string err; lock (St) { err = e.Run(); St.LastError = err; St.Save(); } if (e.Applied > 0) c.P.Save(); return err; }
        void Fire() { var h = Changed; if (h != null) try { h(); } catch { } }

        // ---- set up (first device), join (another device), new words after a rotation, rotate, remove, turn off
        public string Setup(string folder, string deviceName, out byte[] newSeed)
        {
            newSeed = null; folder = (folder ?? "").Trim();
            if (folder.Length == 0) return "Pick a folder for the sync files.";
            if (SyncFormat.ReadManifest(folder) != null) return "That folder already has Hallow Email Sync in it - use \"Join this sync...\" with its 12 words instead.";
            try
            {
                var s = SyncEngine.NewSeed(); SyncEngine.Create(folder, s, 1);
                St = new SyncState { On = true, Folder = folder, DeviceId = St.DeviceId ?? SyncEngine.NewDeviceId(), DeviceName = string.IsNullOrWhiteSpace(deviceName) ? "This PC" : deviceName.Trim(), Epoch = 1, SyncId = SyncFormat.SyncId(s) }; St.Fix();
                SaveSeed(s); St.Save(); newSeed = s; return null;
            }
            catch (Exception x) { return "Couldn't use that folder: " + x.Message; }
        }
        public string Join(string folder, string phrase, string deviceName)
        {
            folder = (folder ?? "").Trim(); string err; var s = SyncWords.ToSeed(phrase, out err); if (s == null) return err;
            var man = SyncFormat.ReadManifest(folder);
            if (man == null) return "There's no Hallow Email Sync in that folder yet. Pick the folder your other PC uses (it has hallow-email-sync.json in it) - with OneDrive, wait for it to finish downloading.";
            if (man.KeyCheck != SyncFormat.KeyCheck(s)) return "Those 12 words don't open the sync in that folder. Check them on the other device (Settings > Sync > Add another device).";
            var keepDevice = St.DeviceId;
            St = new SyncState { On = true, Folder = folder, DeviceId = keepDevice ?? SyncEngine.NewDeviceId(), DeviceName = string.IsNullOrWhiteSpace(deviceName) ? "This PC" : deviceName.Trim(), Epoch = man.Epoch, SyncId = man.Sync }; St.Fix();
            SaveSeed(s); St.Save(); return null;
        }
        // the key was rotated elsewhere: the new words; everything this device knows goes back in under the new key
        public string NewWords(string phrase)
        {
            string err; var s = SyncWords.ToSeed(phrase, out err); if (s == null) return err;
            var man = SyncFormat.ReadManifest(St.Folder); if (man == null || man.KeyCheck != SyncFormat.KeyCheck(s)) return "Those aren't the new words - check them on the device that changed the key.";
            lock (St)
            {
                St.Epoch = man.Epoch; St.SyncId = man.Sync; St.Applied.Clear(); St.NeedsPhrase = false; St.On = true; SaveSeed(s);
                var e = Engine(); e.WriteFile("snapshot", e.Everything()); e.DropOldEpochs(); St.Save();
            }
            return null;
        }
        public string Rotate()
        {
            if (!On) return "Sync is off.";
            try { lock (St) { var e = Engine(); var s = e.Rotate(); SaveSeed(s); St.Save(); } return null; }
            catch (Exception x) { return "Couldn't change the key: " + x.Message; }
        }
        public string Remove(string deviceId)
        {
            if (!On) return "Sync is off."; if (deviceId == St.DeviceId) return "That's this PC - use Turn off instead.";
            try { lock (St) { Engine().RemoveDevice(deviceId); St.Save(); } return null; } catch (Exception x) { return x.Message; }
        }
        public void TurnOff()
        {
            lock (St) { St.On = false; St.Joined = false; St.TypesOn = null; St.Fields.Clear(); St.Applied.Clear(); St.Parked.Clear(); St.LastError = null; St.Removed = false; St.NeedsPhrase = false; St.Save(); }
            seed = null; if (c == null || !c.SnapMode) Secrets.Set("sync:seed", "");
        }
        public List<SyncEngine.Device> Devices() { if (seed == null) return new List<SyncEngine.Device>(); lock (St) return Engine().Devices(); }
        public string Status()
        {
            switch (StateWord)
            {
                case "off": return St.LastError ?? "Off. Your VIPs, rules, signatures, templates and the rest stay on this PC.";
                case "paused": return "Paused - Hallow Email started in Safe mode.";
                case "removed": return "This PC was removed from sync on another device. Join again to carry on.";
                case "needs-phrase": return "The sync key was changed on another device - type its new 12 words to carry on.";
                case "syncing": return "Syncing...";
                case "error": return St.LastError;
            }
            DateTime last; var when = DateTime.TryParse(St.LastSync, out last) ? (last.Date == DateTime.Now.Date ? "today at " + last.ToString("HH:mm") : last.ToString("d MMM, HH:mm")) : "not yet";
            return "On - last synced " + when + "." + (St.Waiting > 0 ? " " + St.Waiting + " file" + (St.Waiting == 1 ? " is" : "s are") + " still arriving (OneDrive) and will be read next time." : "");
        }
    }

    public static class SyncUi
    {
        public static Func<string> PickFolder;   // tests / --snap
        static string Browse(Window owner, string start)
        {
            if (PickFolder != null) return PickFolder();
            using (var d = new System.Windows.Forms.FolderBrowserDialog { Description = "The folder for Hallow Email Sync's encrypted files (a OneDrive folder works well)", ShowNewFolderButton = true })
            { if (!string.IsNullOrEmpty(start) && Directory.Exists(Path.GetDirectoryName(start) ?? "")) d.SelectedPath = Directory.Exists(start) ? start : Path.GetDirectoryName(start); return d.ShowDialog() == System.Windows.Forms.DialogResult.OK ? d.SelectedPath : null; }
        }
        // Settings > Sync
        public static UIElement[] Items(MainWindow w)
        {
            var h = w.c.Sync; var l = new List<UIElement>();
            var st = Ui.Muted(h == null ? "Off." : h.Status(), 12, 8); l.Add(st);
            var row = new WrapPanel { Margin = new Thickness(-10, 0, 0, 0) };
            if (h == null || (!h.On && !h.St.NeedsPhrase))
            {
                row.Children.Add(Ui.Ghost("Set up sync...", () => { SetupWindow(w).ShowDialog(); w.Show("settings"); }, "Start Hallow Email Sync on this PC (the first device)"));
                row.Children.Add(Ui.Ghost("Join this sync...", () => { JoinWindow(w, false).ShowDialog(); w.Show("settings"); }, "Another PC already syncs: join it with its 12 words"));
            }
            else
            {
                row.Children.Add(Ui.Ghost("Sync...", () => { ManageWindow(w).ShowDialog(); w.Show("settings"); }, "Devices, add a device, change the key, turn off"));
                if (h.St.NeedsPhrase) row.Children.Add(Ui.Ghost("Type the new words...", () => { JoinWindow(w, true).ShowDialog(); w.Show("settings"); }));
                else row.Children.Add(Ui.Ghost("Sync now", () => { h.Now(() => { if (w.Page == "settings") w.Show("settings"); w.Say(h.LastResult ?? "Synced."); }); w.Say("Syncing..."); }));
            }
            l.Add(row);
            l.Add(Ui.Muted("Syncs what mail servers don't keep - VIPs, Focused / Other, categories, rules and sweeps, Quick Steps, saved searches, signatures, templates, learned contacts and groups, other people's PGP public keys, snoozes, follow-ups, ignored conversations - between your PCs and the Hallow Email phone app, end-to-end encrypted, through a folder you pick. Never passwords, never mail, never your own PGP secret keys.", 11.5, 0));
            return l.ToArray();
        }
        static StackPanel Body(Window w) { var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; w.Content = sp; return sp; }
        static WrapPanel Bar(StackPanel sp) { var b = new WrapPanel { Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Right }; sp.Children.Add(b); return b; }
        static TextBlock Err(StackPanel sp) { var e = Ui.Muted("", 12, 0); e.Foreground = Ui.R("Red"); e.Margin = new Thickness(0, 6, 0, 0); sp.Children.Add(e); return e; }
        static DockPanel FolderRow(Window owner, TextBox f)
        {
            var d = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var b = Ui.Ghost("Choose...", () => { var p = Browse(owner, f.Text); if (p != null) f.Text = p; }, "Pick the folder"); b.Margin = new Thickness(6, 0, 0, 0); DockPanel.SetDock(b, Dock.Right); d.Children.Add(b);
            d.Children.Add(f); return d;
        }
        public static Window SetupWindow(MainWindow w)
        {
            var c = w.c; var win = Dialogs.Make("Hallow Email", 520, w); var sp = Body(win);
            sp.Children.Add(Ui.T("Set up Hallow Email Sync", 15, true, null, 6));
            sp.Children.Add(Ui.Muted("Your devices share an encrypted folder. A OneDrive folder works well: OneDrive carries the files, only your devices can read them.", 12, 12));
            sp.Children.Add(Ui.Muted("Folder", 12, 4)); var f = Ui.Field(SyncHost.DefaultFolder() ?? ""); AutomationProperties.SetName(f, "Sync folder"); sp.Children.Add(FolderRow(win, f));
            if (SyncHost.DefaultFolder() == null) sp.Children.Add(Ui.Muted("OneDrive isn't set up on this PC - any folder your devices can all reach will do.", 11.5, 8));
            sp.Children.Add(Ui.Muted("This PC's name (other devices see it)", 12, 4)); var n = Ui.Field(Snap.On ? "Desk PC" : SyncHost.MachineName()); AutomationProperties.SetName(n, "This PC's name"); sp.Children.Add(n);
            var look = Ui.Switch("Sync the look too (light / dark, accent, density, reading pane, text size)", c.S.SyncLook, on => { c.S.SyncLook = on; c.S.Save(); }); look.Margin = new Thickness(0, 12, 0, 0); sp.Children.Add(look);
            var err = Err(sp); var bar = Bar(sp);
            bar.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            var ok = Ui.Btn("Set up", () =>
            {
                byte[] s; var e = c.Sync.Setup(f.Text, n.Text, out s); if (e != null) { err.Text = e; return; }
                win.Close(); c.Sync.Now(); if (Dialogs.AutoAnswer == null) PhraseWindow(w, s, true).ShowDialog(); w.Say("Hallow Email Sync is on.");
            }, true); ok.Margin = new Thickness(0); bar.Children.Add(ok);
            return win;
        }
        public static Window JoinWindow(MainWindow w, bool newWords)
        {
            var c = w.c; var win = Dialogs.Make("Hallow Email", 520, w); var sp = Body(win);
            sp.Children.Add(Ui.T(newWords ? "Type the new sync words" : "Join Hallow Email Sync", 15, true, null, 6));
            sp.Children.Add(Ui.Muted(newWords ? "The key was changed on another device. Its new 12 words are in Settings > Sync > Add another device on that device." : "On a device that already syncs: Settings > Sync > Add another device shows the 12 words. Pick the same folder here (with OneDrive, the same OneDrive folder).", 12, 12));
            TextBox f = null, n = null;
            if (!newWords)
            {
                sp.Children.Add(Ui.Muted("Folder", 12, 4)); f = Ui.Field(SyncHost.DefaultFolder() ?? ""); AutomationProperties.SetName(f, "Sync folder"); sp.Children.Add(FolderRow(win, f));
                sp.Children.Add(Ui.Muted("This PC's name", 12, 4)); n = Ui.Field(Snap.On ? "Laptop" : SyncHost.MachineName()); AutomationProperties.SetName(n, "This PC's name"); n.Margin = new Thickness(0, 0, 0, 8); sp.Children.Add(n);
            }
            sp.Children.Add(Ui.Muted("The 12 words", 12, 4)); var p = Ui.Field(""); p.TextWrapping = TextWrapping.Wrap; p.MinHeight = 52; AutomationProperties.SetName(p, "The 12 sync words"); sp.Children.Add(p);
            var err = Err(sp); var bar = Bar(sp);
            bar.Children.Add(Ui.Btn("Cancel", () => win.Close()));
            var ok = Ui.Btn(newWords ? "Carry on syncing" : "Join", () =>
            {
                var e = newWords ? c.Sync.NewWords(p.Text) : c.Sync.Join(f.Text, p.Text, n.Text); if (e != null) { err.Text = e; return; }
                win.Close(); c.Sync.Now(); w.Say(newWords ? "Syncing again with the new key." : "Joined - this PC now syncs with your other devices.");
            }, true); ok.Margin = new Thickness(0); bar.Children.Add(ok);
            return win;
        }
        // the 12 words and the QR code (for the phone app)
        public static Window PhraseWindow(Window owner, byte[] seed, bool first)
        {
            var win = Dialogs.Make("Hallow Email", 560, owner); var sp = Body(win);
            sp.Children.Add(Ui.T(first ? "Sync is on - add your other devices" : "Add another device", 15, true, null, 6));
            sp.Children.Add(Ui.Muted("On the phone: Hallow Email > Settings > Sync > Scan the code. On another PC: Settings > Sync > Join this sync, and type the 12 words. Anyone with these words and the folder can read your synced settings - keep them private.", 12, 14));
            var grid = new WrapPanel();   // the words go under the code in a narrow window
            var qr = QrCode.Encode(SyncFormat.QrPayload(seed)).Image(196); var qb = new Border { Child = qr, CornerRadius = new CornerRadius(12), Background = System.Windows.Media.Brushes.White, Padding = new Thickness(4), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 18, 12) };
            AutomationProperties.SetName(qb, "QR code for the phone app"); grid.Children.Add(qb);
            var words = SyncWords.FromSeed(seed); var wg = new UniformGrid200(3, 4, words.Select((x, i) => (UIElement)WordChip(i + 1, x)).ToList()); wg.Width = 270; grid.Children.Add(wg);
            AutomationProperties.SetName(wg, "The 12 sync words: " + string.Join(" ", words));
            sp.Children.Add(grid);
            var bar = Bar(sp);
            bar.Children.Add(Ui.Ghost("Copy", () => Clip.Set(string.Join(" ", words)), "Copy the 12 words"));
            var ok = Ui.Btn("Done", () => win.Close(), true); ok.Margin = new Thickness(0); ok.IsDefault = true; bar.Children.Add(ok);
            return win;
        }
        static FrameworkElement WordChip(int n, string word)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = n.ToString(), Width = 20, FontSize = 11, Foreground = Ui.R("Muted"), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = word, FontSize = 14, FontWeight = FontWeights.SemiBold, FontFamily = Ui.Mono, VerticalAlignment = VerticalAlignment.Center });
            return new Border { Child = sp, Background = Ui.R("PanelHi"), CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 6, 6) };
        }
        public static Window ManageWindow(MainWindow w)
        {
            var c = w.c; var h = c.Sync; var win = Dialogs.Make("Hallow Email", 560, w); var sp = Body(win);
            Action rebuild = null;
            rebuild = () =>
            {
                sp.Children.Clear();
                sp.Children.Add(Ui.T("Hallow Email Sync", 15, true, null, 4));
                sp.Children.Add(Ui.Muted(h.Status(), 12, 4));
                sp.Children.Add(Ui.Muted("Folder: " + h.St.Folder, 11.5, 12));
                sp.Children.Add(Ui.Caps("Devices")); sp.Children.Add(new Border { Height = 6 });
                var devs = h.Devices();
                if (devs.Count == 0) sp.Children.Add(Ui.Muted("Devices appear after the first sync.", 12, 6));
                foreach (var d in devs.Where(x => !x.Removed))
                {
                    var dd = d; var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                    if (!d.Me) { var rm = Ui.Ghost("Remove", () => { if (!Dialogs.Confirm(win, "Remove " + (dd.Name ?? "this device") + " from sync?", "It stops getting changes from your other devices, and what it sends from now on is ignored. For full peace of mind, change the key afterwards (Rotate key) - your other devices then need the new words.", "Remove", true)) return; var e = h.Remove(dd.Id); w.Say(e ?? (dd.Name ?? "The device") + " was removed from sync."); rebuild(); }, "Stop syncing with " + (d.Name ?? "this device")); DockPanel.SetDock(rm, Dock.Right); row.Children.Add(rm); }
                    var info = new StackPanel();
                    info.Children.Add(Icons.WithText(d.Platform == "android" ? "phone" : "laptop", (d.Name ?? "Device") + (d.Me ? " (this PC)" : ""), 13, Ui.R("Text")));
                    var sub = Ui.Muted((d.Platform == "android" ? "Android" : "Windows") + (d.App != null ? " - Hallow Email " + d.App : "") + (d.Seen.HasValue ? " - seen " + (d.Seen.Value.Date == DateTime.Now.Date ? "today" : d.Seen.Value.ToString("d MMM")) : ""), 11.5, 0); sub.Margin = new Thickness(20, 0, 0, 0); info.Children.Add(sub);
                    row.Children.Add(info); sp.Children.Add(row);
                }
                var look = Ui.Switch("Sync the look too (light / dark, accent, density, reading pane, text size)", c.S.SyncLook, on => { c.S.SyncLook = on; c.S.Save(); }); look.Margin = new Thickness(0, 10, 0, 4); sp.Children.Add(look);
                var acts = new WrapPanel { Margin = new Thickness(-10, 10, 0, 0) };
                acts.Children.Add(Ui.Ghost("Add another device...", () => { if (h.Seed != null) PhraseWindow(win, h.Seed, false).ShowDialog(); }, "Show the 12 words and the QR code"));
                acts.Children.Add(Ui.Ghost("Rotate key...", () => { if (!Dialogs.Confirm(win, "Change the sync key?", "Your synced data is written again under a new key. Your other devices stop syncing until you type the new 12 words on each of them (they'll ask). Nothing is lost.", "Change the key", false)) return; var e = h.Rotate(); w.Say(e ?? "The key was changed - add your other devices again with the new words."); if (e == null && h.Seed != null && Dialogs.AutoAnswer == null) PhraseWindow(win, h.Seed, false).ShowDialog(); rebuild(); }, "Make a new key (after removing a device)"));
                acts.Children.Add(Ui.Ghost("Turn off", () => { if (!Dialogs.Confirm(win, "Turn off sync on this PC?", "This PC stops syncing and forgets the key. Everything stays here and in the folder - join again any time with the 12 words from another device.", "Turn off", false)) return; h.TurnOff(); w.Say("Hallow Email Sync is off on this PC."); win.Close(); }, "Stop syncing on this PC"));
                sp.Children.Add(acts);
                var bar = Bar(sp); var ok = Ui.Btn("Close", () => win.Close(), true); ok.Margin = new Thickness(0); bar.Children.Add(ok);
                A11y.Name(sp);
            };
            rebuild();
            return win;
        }
    }

    // a fixed grid of cells, filled row by row
    public class UniformGrid200 : System.Windows.Controls.Primitives.UniformGrid
    {
        public UniformGrid200(int columns, int rows, List<UIElement> items) { Columns = columns; Rows = rows; foreach (var i in items) Children.Add(i); }
    }
}
