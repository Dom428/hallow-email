// Hallow Email 1.6 - one more permission per feature, asked for only when you turn that feature on for an account (like 1.4's
// calendar): tasks, contacts and automatic replies each get their own sign-in with just their own scope, kept in secrets.dat under
// their own key ("trt:<account>", "pct:<account>", "art:<account>"). Mail keeps working whether or not you ever grant them, and turning
// the feature off forgets the permission on this PC. FeatureWindow is the shared "turn it on" dialog (permission text, the scope, the
// one-time console step, or the CalDAV / CardDAV address and Test for app-password accounts).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace HallowEmail
{
    public class FeatureAuth
    {
        public string Key, What, Where;   // secret key prefix, "tasks", "Settings > Accounts > Tasks..."
        public OAuthProvider Google, Microsoft;
        public static readonly List<FeatureAuth> All = new List<FeatureAuth>();
        // every key a feature may keep for an account (Secrets.RemoveAccount forgets them all)
        public static readonly string[] Keys = { "trt", "pct", "art", "frt", "srt", "mrt", "rrt", "xrt", "rlt", "cgt" };   // 1.8: rooms, shared mailboxes, server rules, category list
        public FeatureAuth(string key, string what, string where) { Key = key; What = what; Where = where; lock (All) All.Add(this); }
        public OAuthProvider For(Account a) { return a == null ? null : a.Auth == OAuth.Google.Id ? Google : a.Auth == OAuth.Microsoft.Id ? Microsoft : null; }
        public bool Needs(Account a) { return a != null && (a.Auth == OAuth.Google.Id || a.Auth == OAuth.Microsoft.Id); }
        public bool Granted(Account a) { return For(a) == null ? !Needs(a) : Secrets.Has(Key + ":" + a.Id); }
        readonly Dictionary<string, OAuth.Tokens> tokens = new Dictionary<string, OAuth.Tokens>();
        public void Forget(Account a) { lock (tokens) tokens.Remove(a.Id); Secrets.Set(Key + ":" + a.Id, null); }
        public Func<Account, string> TokenOverride;   // tests: a fixed access token
        public string Token(Account a)
        {
            if (TokenOverride != null) return TokenOverride(a);
            var p = For(a); if (p == null) throw new CalAuthException("This account can't use " + What + " that way.");
            OAuth.Tokens t; lock (tokens) tokens.TryGetValue(a.Id, out t);
            if (t != null && t.Access != null && t.Expires > DateTime.UtcNow) return t.Access;
            var rt = Secrets.Get(Key + ":" + a.Id); if (rt == null) throw new CalAuthException("Access to " + What + " isn't allowed yet. " + Where + " to allow it.");
            t = OAuth.Refresh(p, a.OAuthClientId, Secrets.Get("cs:" + a.Id), rt);
            if (t.Access == null) throw new CalAuthException("Sign in to " + What + " again (" + Where + "): " + t.Error);
            if (t.Refresh != rt) Secrets.Set(Key + ":" + a.Id, t.Refresh);
            lock (tokens) tokens[a.Id] = t; return t.Access;
        }
        // the browser sign-in that grants this one scope; returns an error or null
        public string Grant(Account a, Action<string> openBrowser, CancellationToken ct)
        {
            var p = For(a); if (p == null) return "This account signs in with a password - " + What + " use the server's own address instead.";
            if (string.IsNullOrEmpty(a.OAuthClientId)) return "This account has no client ID.";
            var t = OAuth.SignIn(p, a.OAuthClientId, Secrets.Get("cs:" + a.Id), a.Email, openBrowser, ct);
            if (t.Error != null) return t.Error; if (t.Refresh == null) return "The sign-in didn't give Hallow Email a lasting token. Try again.";
            Secrets.Set(Key + ":" + a.Id, t.Refresh); lock (tokens) tokens[a.Id] = t; return null;
        }
        public static OAuthProvider G(string id, string scope, string help) { return new OAuthProvider { Id = id, Name = "Google", AuthUrl = OAuth.Google.AuthUrl, TokenUrl = OAuth.Google.TokenUrl, Scope = scope, ConsoleHelp = help }; }
        public static OAuthProvider M(string id, string scope, string help) { return new OAuthProvider { Id = id, Name = "Microsoft", AuthUrl = OAuth.Microsoft.AuthUrl, TokenUrl = OAuth.Microsoft.TokenUrl, Scope = scope + " offline_access", ConsoleHelp = help }; }
    }

    // what the shared "turn it on" window needs to know about one feature
    public class FeatureSpec
    {
        public string Name, Button, Thing;          // "Tasks", "Tasks...", "your tasks"
        public string GooglePerm, MicrosoftPerm;    // the permission in plain words
        public string PasswordText, DavLabel;       // app-password accounts (CalDAV / CardDAV)
        public FeatureAuth Auth;
        public Func<Account, bool> IsOn; public Action<Account, bool> SetOn;
        public Func<Account, string> DavUrl, DavUser; public Action<Account, string, string> SetDav;
        public Func<Account, string, string, string> Test;   // account, url, user -> error or null
        public Func<Account, string> State;          // "Synced 14:25" etc.
        public Action SyncNow; public Action<Controller, Account> TurnOff;
        public Func<Account, string> NotHere;        // why this account can't have it (null = it can)
        public Action<StackPanel, Controller, Account> Extra;   // more settings while it's on (e.g. the address book for new contacts)
        public static Func<Account, string> AutoGrant;   // tests
    }

    public static class FeatureWindow
    {
        public static void Open(MainWindow owner, Account a, FeatureSpec f) { var w = Make(owner, owner.c, a, f); w.ShowDialog(); }
        public static Window Make(Window owner, Controller c, Account a, FeatureSpec f)
        {
            var w = Dialogs.Make("Hallow Email", 560, owner); var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) }; w.Content = sp;
            sp.Children.Add(Ui.T(f.Name + " for " + a.Email, 16, true, null, 8));
            var p = f.Auth.For(a); var status = Ui.Muted("", 12); status.Margin = new Thickness(0, 10, 0, 0);
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            CancellationTokenSource cts = null;
            var why = f.NotHere == null ? null : f.NotHere(a);
            if (f.IsOn(a))
            {
                var st = Snap.On ? "Synced 14:25" : f.State == null ? null : f.State(a);
                sp.Children.Add(Ui.Muted(f.Name + " is on" + (st != null ? " - " + st : "") + ". " + Cap(f.Thing) + " sync both ways.", 12.5, 6));
                if (f.Extra != null) f.Extra(sp, c, a);
                row.Children.Add(Ui.Danger("Turn off " + f.Name.ToLowerInvariant(), () =>
                {
                    if (!Dialogs.Confirm(w, "Turn off " + f.Name.ToLowerInvariant() + " for " + a.Email + "?", Cap(f.Thing) + " stay on the server. Changes not sent yet are kept on this PC." + (p != null ? " The permission is forgotten on this PC." : ""), "Turn off", true)) return;
                    f.TurnOff(c, a); w.Close();
                }));
                row.Children.Add(Ui.Btn("Sync now", () => { if (f.SyncNow != null) f.SyncNow(); w.Close(); }, true));
            }
            else if (why != null)
            {
                sp.Children.Add(Ui.Muted(why, 12.5, 6));
                row.Children.Add(Ui.Btn("Close", () => w.Close(), true));
            }
            else if (p != null)
            {
                var google = p.Name == "Google";
                sp.Children.Add(Ui.T("Hallow Email needs one more permission for " + f.Thing + ":", 12.5, false, Ui.R("Text"), 6));
                sp.Children.Add(new Border { Background = Ui.R("PanelHi"), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 8),
                    Child = Ui.T((google ? f.GooglePerm : f.MicrosoftPerm) + "\n" + p.Scope.Split(' ')[0], 12, true, Ui.R("Text")) });
                sp.Children.Add(Ui.Muted("Why: so " + f.Thing + " show here and changes you make go back to " + p.Name + ". It's asked for separately, in your own browser - your mail sign-in doesn't change, and nothing else is read. You can take it back any time (here, or in your " + p.Name + " account's security settings).", 12, 8));
                sp.Children.Add(Ui.Muted("Before you start (once): " + p.ConsoleHelp, 11.5, 4));
                row.Children.Add(Ui.Btn("Cancel", () => { if (cts != null) cts.Cancel(); w.Close(); }));
                row.Children.Add(Ui.Btn("Allow access", () =>
                {
                    if (FeatureSpec.AutoGrant != null) { Done(c, a, f, FeatureSpec.AutoGrant(a), status, w); return; }
                    cts = new CancellationTokenSource(); status.Text = "Waiting for your browser... (sign in as " + a.Email + " and allow it)"; status.Foreground = Ui.R("Muted");
                    var tok = cts.Token;
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        string err; try { err = f.Auth.Grant(a, u => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u) { UseShellExecute = true }); } catch { } }, tok); } catch (Exception ex) { err = ex.Message; }
                        w.Dispatcher.BeginInvoke(new Action(() => Done(c, a, f, err, status, w)));
                    });
                }, true));
            }
            else
            {
                sp.Children.Add(Ui.Muted(f.PasswordText, 12.5, 10));
                var url = Ui.Field(f.DavUrl(a)); var user = Ui.Field(f.DavUser(a));
                sp.Children.Add(Ui.Muted(f.DavLabel, 11.5, 4)); sp.Children.Add(url);
                var ul = Ui.Muted("User name", 11.5, 4); ul.Margin = new Thickness(0, 10, 0, 4); sp.Children.Add(ul); sp.Children.Add(user);
                row.Children.Add(Ui.Btn("Cancel", () => w.Close()));
                row.Children.Add(Ui.Btn("Test and turn on", () =>
                {
                    var u = url.Text.Trim(); var n = user.Text.Trim();
                    status.Text = "Checking..."; status.Foreground = Ui.R("Muted");
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        string err; try { err = f.Test(a, u, n); } catch (Exception ex) { err = ex.Message; }
                        w.Dispatcher.BeginInvoke(new Action(() => { if (err == null) f.SetDav(a, u, n); Done(c, a, f, err, status, w); }));
                    });
                }, true));
            }
            sp.Children.Add(status); sp.Children.Add(row);
            w.Closed += (o, e) => { if (cts != null) cts.Cancel(); };
            return w;
        }
        static string Cap(string s) { return string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }
        static void Done(Controller c, Account a, FeatureSpec f, string err, TextBlock status, Window w)
        {
            if (err != null) { status.Text = err; status.Foreground = Ui.R("Red"); return; }
            f.SetOn(a, true); c.P.Save(); c.Log(f.Name.ToLowerInvariant() + " turned on");
            if (f.SyncNow != null) f.SyncNow();
            if (c.Main != null) c.Main.Say(f.SyncNow != null ? f.Name + " turned on for " + a.Email + " - fetching..." : "Access allowed for " + a.Email + ".");
            w.Close();
        }
    }
}
