// Hallow Email 2.5 tests - the bar on the left (Rail.cs): every section has an icon and a name, they all fit at the smallest window, the open
// page's section is lit, and everything that left the folder list is in the bar. Made-up mail only, off-screen.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace HallowEmail.Tests
{
    public static partial class Run
    {
        static void Tests250()
        {
            EnsureApp200(); Snap.On = true; var keepClock = Cal.Clock; Cal.Clock = () => Now200; var keepTasks = TaskStore.Current;
            var dir = Path.Combine(Out, "ui250"); Directory.CreateDirectory(dir);
            try
            {
                Profile p; MailStore store; var c = UiController200(out p, out store);
                var ts = new TaskStore(Path.Combine(Out, "tasks250.bin")); TaskStore.Current = ts; ts.Add(new TaskItem { Title = "Send the invoice", Due = Now200.ToString("yyyy-MM-dd") });
                var w = new MainWindow(c); c.Main = w; w.Show("inbox");
                var rail = Find200<Rail>((DependencyObject)w.Content, r => true); Ok(rail != null, "2.5 bar: it's there");
                Func<List<RailButton>> all = () => rail.Pages.Children.OfType<RailButton>().Concat(rail.End.Children.OfType<RailButton>()).ToList();
                Eq("Today,Mail,Calendar,Tasks,Contacts,Settings", string.Join(",", all().Select(b => (string)b.Content)), "2.5 bar: the sections, Settings last");
                Ok(all().All(b => b.Icon != null && !b.Icon.IsEmpty()), "2.5 bar: every section has an icon");
                Ok(all().All(b => AutomationProperties.GetName(b) == (string)b.Content && b.ToolTip is string && ((string)b.ToolTip).StartsWith((string)b.Content)), "2.5 bar: every section has its name for screen readers and as the tooltip");
                Func<string, RailButton> of = id => all().First(b => (string)b.Tag == id);
                Ok(of("inbox").Badge == RailButton.Count(w.View("inbox", "all").Count(i => !i.Seen)) && of("inbox").Badge != "" && of("tasks").Badge == "1" && of("calendar").Badge == "", "2.5 bar: unread mail and tasks due have a count, nothing else");
                // the smallest window: all of them in sight, none cut off
                foreach (var light in new[] { false, true })
                {
                    Program.ForceLight = light; Program.LoadTheme(Application.Current, new MailSettings()); w.Rebuild(); rail = Find200<Rail>((DependencyObject)w.Content, r => true);
                    Snap.Save(w, Path.Combine(dir, "small" + (light ? "-light" : "") + ".png"), w.MinWidth, w.MinHeight - 40);
                    var host = new Border { Width = w.MinWidth, Height = w.MinHeight - 40 }; var root = (UIElement)w.Content; w.Content = null; host.Child = root;
                    host.Measure(new Size(host.Width, host.Height)); host.Arrange(new Rect(0, 0, host.Width, host.Height)); host.UpdateLayout(); rail.Fit(); host.UpdateLayout();
                    double top = -1; bool ok = true;
                    foreach (var b in all()) { var at = b.TransformToAncestor(host).Transform(new Point(0, 0)); ok &= at.Y > top && at.Y + b.ActualHeight <= host.Height && b.ActualHeight >= 34; top = at.Y + b.ActualHeight - 0.5; }
                    Ok(ok, "2.5 bar: all " + all().Count + " icons fit at the smallest window (" + (light ? "light" : "dark") + ")");
                    host.Child = null; w.Content = root;
                }
                // a click opens the page; the section stays lit for everything that belongs to it
                foreach (var id in new[] { "today", "calendar", "tasks", "contacts", "settings", "inbox" })
                {
                    of(id).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Ok(w.Page == id && all().Where(b => b.IsChecked == true).Select(b => (string)b.Tag).SequenceEqual(new[] { id }), "2.5 bar: " + id + " opens and is the only one lit");
                }
                foreach (var pg in new[] { "starred", "folder:u1|INBOX", "rules", "templates", "unsubscribe", "masked" }) { w.Show(pg); Ok(of("inbox").IsChecked == true && all().Count(b => b.IsChecked == true) == 1, "2.5 bar: " + pg + " belongs to Mail"); }
                // nothing went missing: every page is in the bar or in the folder list
                Ok(MainWindow.Pages.Concat(MainWindow.Tools).All(x => MainWindow.PageId(x[0]) == x[0]) && MainWindow.Sections.All(s => MainWindow.Pages.Concat(MainWindow.Tools).Any(x => x[0] == s[0])), "2.5 bar: every section is one of the app's pages");
                w.Show("inbox"); Snap.Save(w, Path.Combine(dir, "list.png"), 1360, 1600); var side = TextsIn((DependencyObject)w.sidePane);
                var missing = MainWindow.Pages.Concat(MainWindow.Tools).Where(x => !MainWindow.Sections.Any(s => s[0] == x[0]) && !new[] { "screener", "outbox", "vip", "scheduled" }.Contains(x[0]) && !side.Contains(x[1])).Select(x => x[1]).ToList();
                Ok(missing.Count == 0 && side.Contains("Inbox"), "2.5 list: the mail views and tools are still there by name" + (missing.Count == 0 ? "" : " - missing: " + string.Join(", ", missing)));
            }
            finally { TaskStore.Current = keepTasks; Cal.Clock = keepClock; Program.ForceLight = null; Program.LoadTheme(Application.Current, new MailSettings()); }
        }
    }
}
