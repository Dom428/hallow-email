// Hallow Email 1.5 - save, print: the reader's More menu has Save as .eml, Save as PDF and Print. The PDF and the printout use the
// same cleaned HTML as the reader (Privacy.Sanitize) in a locked-down WebView2 - remote images stay blocked, nothing is loaded from the
// network - with the subject, sender, recipients and date on top. Print shows WebView2's own print dialog, where you pick the printer.
// Without WebView2 (or with "Always show mail as plain text") a plain-text PDF is written here and printing uses Windows' print dialog.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace HallowEmail
{
    public static class SavePrint
    {
        public static string FileName(MailItem m, string ext)
        {
            var s = AttachmentActions.SafeName(string.IsNullOrWhiteSpace(m.Subject) ? "email" : m.Subject.Trim(), "email");
            if (s.Length > 80) s = s.Substring(0, 80).Trim();
            return s + ext;
        }
        // the message exactly as the server has it (the cache), or as it was read
        public static byte[] Eml(Engine e, MailItem m, BodyView v)
        {
            var raw = e.Store.Body(m); if (raw != null) return raw;
            if (v == null || v.Message == null) return null;
            using (var ms = new MemoryStream()) { v.Message.WriteTo(ms); return ms.ToArray(); }
        }
        static string Enc(string s) { return System.Net.WebUtility.HtmlEncode(s ?? ""); }
        public static string[] HeadLines(MailItem m)
        {
            var l = new List<string> { "From: " + (string.IsNullOrEmpty(m.FromName) ? m.FromAddr : m.FromName + " <" + m.FromAddr + ">"), "To: " + (m.To ?? "") };
            if (!string.IsNullOrEmpty(m.Cc)) l.Add("Cc: " + m.Cc);
            l.Add("Date: " + m.When.ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture));
            return l.ToArray();
        }
        // light, cleaned, remote images blocked (and their placeholders hidden on paper), the headers on top
        public static string PrintHtml(MailItem m, BodyView v)
        {
            string doc;
            if (v != null && v.Html != null) { Func<string, string> cid = id => { string d; return v.Cid.TryGetValue(id, out d) ? d : null; }; doc = Privacy.Sanitize(v.Html, false, cid, false).Html; }
            else doc = Privacy.TextToHtml(v == null ? m.Text ?? "" : v.Text ?? "", false);
            var head = "<div style=\"font:13px/1.45 'Segoe UI',sans-serif;color:#1E1A26;border-bottom:1px solid #D9D3E3;padding:0 0 10px 0;margin:0 0 14px 0\">" +
                "<div style=\"font-size:19px;font-weight:600;margin:0 0 6px 0\">" + Enc(string.IsNullOrEmpty(m.Subject) ? "(no subject)" : m.Subject) + "</div>" +
                string.Concat(HeadLines(m).Select(x => "<div>" + Enc(x) + "</div>")) + "</div>";
            var style = "<style>@media print{img[data-hallow-blocked]{display:none}html,body{background:#FFFFFF}}</style>";
            var i = doc.IndexOf("</head>", StringComparison.OrdinalIgnoreCase); if (i >= 0) doc = doc.Insert(i, style);
            var b = doc.IndexOf("<body>", StringComparison.OrdinalIgnoreCase);
            return b >= 0 ? doc.Insert(b + 6, head) : head + doc;
        }
        public static void SaveEml(MainWindow w, MailItem m, BodyView v)
        {
            var raw = Eml(w.c.E, m, v); if (raw == null) { w.Say("The message isn't on this PC yet - open it first."); return; }
            var d = new Microsoft.Win32.SaveFileDialog { FileName = FileName(m, ".eml"), Filter = "Email message (*.eml)|*.eml", Title = "Save as .eml" };
            if (d.ShowDialog(w) != true) return;
            try { File.WriteAllBytes(d.FileName, raw); w.Say("Saved " + Path.GetFileName(d.FileName) + "."); } catch (Exception e) { w.Say("Couldn't save it: " + e.Message); }
        }
        public static void SavePdf(MainWindow w, MailItem m, BodyView v)
        {
            if (v == null) return;
            var d = new Microsoft.Win32.SaveFileDialog { FileName = FileName(m, ".pdf"), Filter = "PDF (*.pdf)|*.pdf", Title = "Save as PDF" };
            if (d.ShowDialog(w) != true) return;
            var path = d.FileName;
            if (!Reader.WebView2Available() || w.c.S.SafeTextView)
            {
                try { File.WriteAllBytes(path, TextPdf(m.Subject, HeadLines(m), v.Text ?? Privacy.ToText(v.Html ?? ""))); w.Say("Saved " + Path.GetFileName(path) + " (as plain text)."); } catch (Exception e) { w.Say("Couldn't save it: " + e.Message); }
                return;
            }
            w.Say("Making the PDF...");
            var html = PrintHtml(m, v);
            Reader.SharedEnv().ContinueWith(t =>
            {
                if (t.Exception != null) { Fallback(w, m, v, path, t.Exception.InnerException.Message); return; }
                HtmlToPdf(t.Result, html, path).ContinueWith(t2 => { if (t2.Result != null) Fallback(w, m, v, path, t2.Result); else w.Say("Saved " + Path.GetFileName(path) + "."); }, TaskScheduler.FromCurrentSynchronizationContext());
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        static void Fallback(MainWindow w, MailItem m, BodyView v, string path, string why)
        {
            try { File.WriteAllBytes(path, TextPdf(m.Subject, HeadLines(m), v.Text ?? Privacy.ToText(v.Html ?? ""))); w.Say("Saved " + Path.GetFileName(path) + " as plain text (the formatted view wasn't available: " + why + ")."); }
            catch (Exception e) { w.Say("Couldn't save it: " + e.Message); }
        }
        // the cleaned HTML -> PDF in a WebView2 that's never on screen; null = done, otherwise what went wrong. Nothing is printed.
        public static async Task<string> HtmlToPdf(CoreWebView2Environment env, string html, string path)
        {
            var win = new Window { Left = -32000, Top = -32000, Width = 820, Height = 1100, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None, Title = "Hallow Email PDF" };
            var web = new WebView2(); win.Content = web;
            try
            {
                win.Show();
                await web.EnsureCoreWebView2Async(env);
                web.CoreWebView2.IsMuted = true;
                Reader.Lockdown(web.CoreWebView2, env, () => false, u => { });
                var loaded = new TaskCompletionSource<bool>();
                web.CoreWebView2.NavigationCompleted += (s, e) => loaded.TrySetResult(e.IsSuccess);
                web.CoreWebView2.NavigateToString(html);
                if (await Task.WhenAny(loaded.Task, Task.Delay(20000)) != loaded.Task) return "the page didn't load in time";
                var st = env.CreatePrintSettings(); st.ShouldPrintBackgrounds = true; st.ShouldPrintHeaderAndFooter = false;
                var ok = await web.CoreWebView2.PrintToPdfAsync(path, st);
                return ok ? null : "WebView2 couldn't write the PDF";
            }
            catch (Exception e) { return e.Message; }
            finally { try { web.Dispose(); } catch { } try { win.Close(); } catch { } }
        }
        // Print: WebView2's own print dialog (you pick the printer there); plain text uses Windows' print dialog
        public static void Print(MainWindow w, MailItem m, BodyView v)
        {
            if (v == null) return;
            if (!Reader.WebView2Available() || w.c.S.SafeTextView) { PrintText(w, m, v); return; }
            var html = PrintHtml(m, v);
            var win = Dialogs.Make("Print - Hallow Email", 860, w); win.SizeToContent = SizeToContent.Manual; win.Height = 760; win.ResizeMode = ResizeMode.CanResize; win.ShowInTaskbar = true;
            var web = new WebView2(); win.Content = new Border { Background = Ui.R("Bg"), Child = web };
            win.Loaded += async (s, e) =>
            {
                try
                {
                    var env = await Reader.SharedEnv(); await web.EnsureCoreWebView2Async(env);
                    Reader.Lockdown(web.CoreWebView2, env, () => false, u => { });
                    bool asked = false;
                    web.CoreWebView2.NavigationCompleted += (a, b) => { if (asked) return; asked = true; try { web.CoreWebView2.ShowPrintUI(CoreWebView2PrintDialogKind.Browser); } catch (Exception x) { w.Say("Couldn't open the print dialog: " + x.Message); } };
                    web.CoreWebView2.NavigateToString(html);
                }
                catch (Exception x) { win.Close(); w.Say("The formatted view isn't available (" + x.Message + ") - printing as plain text."); PrintText(w, m, v); }
            };
            win.Closed += (s, e) => { try { web.Dispose(); } catch { } };
            win.Show();
        }
        public static FlowDocument TextDocument(MailItem m, BodyView v)
        {
            var d = new FlowDocument { PagePadding = new Thickness(56), ColumnWidth = double.PositiveInfinity, FontFamily = new System.Windows.Media.FontFamily("Segoe UI"), FontSize = 12, Foreground = System.Windows.Media.Brushes.Black, Background = System.Windows.Media.Brushes.White };
            d.Blocks.Add(new Paragraph(new Run(string.IsNullOrEmpty(m.Subject) ? "(no subject)" : m.Subject)) { FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
            foreach (var l in HeadLines(m)) d.Blocks.Add(new Paragraph(new Run(l)) { Margin = new Thickness(0), Foreground = System.Windows.Media.Brushes.DimGray });
            d.Blocks.Add(new Paragraph(new Run((v.Text ?? Privacy.ToText(v.Html ?? "")).Replace("\r\n", "\n"))) { Margin = new Thickness(0, 14, 0, 0) });
            return d;
        }
        static void PrintText(MainWindow w, MailItem m, BodyView v)
        {
            var pd = new PrintDialog(); if (pd.ShowDialog() != true) return;
            var d = TextDocument(m, v); d.PageWidth = pd.PrintableAreaWidth; d.PageHeight = pd.PrintableAreaHeight;
            try { pd.PrintDocument(((IDocumentPaginatorSource)d).DocumentPaginator, m.Subject ?? "Email"); w.Say("Sent to the printer."); } catch (Exception e) { w.Say("Couldn't print: " + e.Message); }
        }

        // ---- a small plain-text PDF (A4, Helvetica, wrapped lines, as many pages as it takes) - the fallback without WebView2
        public static byte[] TextPdf(string title, string[] head, string text)
        {
            const double W = 595, H = 842, M = 54, Size = 10.5, Lead = 14; int perLine = 92;
            var lines = new List<Tuple<string, bool, double>>();   // text, bold, size
            foreach (var l in Wrap(string.IsNullOrEmpty(title) ? "(no subject)" : title, 62)) lines.Add(Tuple.Create(l, true, 15.0));
            lines.Add(Tuple.Create("", false, Size));
            foreach (var h in head ?? new string[0]) foreach (var l in Wrap(h, perLine)) lines.Add(Tuple.Create(l, false, Size));
            lines.Add(Tuple.Create("", false, Size));
            foreach (var para in (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')) foreach (var l in Wrap(para, perLine)) lines.Add(Tuple.Create(l, false, Size));
            var pages = new List<string>(); var sb = new StringBuilder(); double y = H - M;
            foreach (var l in lines)
            {
                var lead = l.Item3 > Size ? l.Item3 + 5 : Lead;
                if (y - lead < M) { pages.Add(sb.ToString()); sb.Clear(); y = H - M; }
                y -= lead;
                if (l.Item1.Length > 0) sb.Append("BT /" + (l.Item2 ? "F2 " : "F1 ") + l.Item3.ToString("0.#", CultureInfo.InvariantCulture) + " Tf " + M.ToString(CultureInfo.InvariantCulture) + " " + y.ToString("0.##", CultureInfo.InvariantCulture) + " Td (" + Esc(l.Item1) + ") Tj ET\n");
            }
            pages.Add(sb.ToString());
            var objs = new List<byte[]>(); var latin = Encoding.GetEncoding(1252);
            Func<string, byte[]> A = s => latin.GetBytes(s);
            int n = pages.Count; var kids = string.Join(" ", Enumerable.Range(0, n).Select(i => (5 + i * 2) + " 0 R"));
            objs.Add(A("<< /Type /Catalog /Pages 2 0 R >>"));
            objs.Add(A("<< /Type /Pages /Kids [" + kids + "] /Count " + n + " >>"));
            objs.Add(A("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"));
            objs.Add(A("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>"));
            foreach (var p in pages)
            {
                var content = latin.GetBytes(p);
                objs.Add(A("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + W + " " + H + "] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents " + (objs.Count + 2) + " 0 R >>"));
                var stream = new MemoryStream(); var hd = A("<< /Length " + content.Length + " >>\nstream\n"); stream.Write(hd, 0, hd.Length); stream.Write(content, 0, content.Length); var tl = A("\nendstream"); stream.Write(tl, 0, tl.Length);
                objs.Add(stream.ToArray());
            }
            using (var ms = new MemoryStream())
            {
                Action<byte[]> put = b => ms.Write(b, 0, b.Length);
                put(A("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n")); var offs = new List<long>();
                for (int i = 0; i < objs.Count; i++) { offs.Add(ms.Position); put(A((i + 1) + " 0 obj\n")); put(objs[i]); put(A("\nendobj\n")); }
                var xref = ms.Position;
                put(A("xref\n0 " + (objs.Count + 1) + "\n0000000000 65535 f \n")); foreach (var o in offs) put(A(o.ToString("0000000000") + " 00000 n \n"));
                put(A("trailer\n<< /Size " + (objs.Count + 1) + " /Root 1 0 R /Info << /Producer (Hallow Email " + Program.Version + ") >> >>\nstartxref\n" + xref + "\n%%EOF\n"));
                return ms.ToArray();
            }
        }
        static string Esc(string s)
        {
            var sb = new StringBuilder();
            foreach (var ch in s) { if (ch == '\\' || ch == '(' || ch == ')') sb.Append('\\').Append(ch); else if (ch == '\t') sb.Append("    "); else if (ch < 32) continue; else if (ch > 255 && "€‚ƒ„…†‡ˆ‰Š‹ŒŽ‘’“”•–—˜™š›œžŸ".IndexOf(ch) < 0) sb.Append('?'); else sb.Append(ch); }
            return sb.ToString();
        }
        static IEnumerable<string> Wrap(string s, int n)
        {
            s = (s ?? "").TrimEnd(); if (s.Length == 0) { yield return ""; yield break; }
            while (s.Length > n) { var cut = s.LastIndexOf(' ', n); if (cut < n / 2) cut = n; yield return s.Substring(0, cut).TrimEnd(); s = s.Substring(cut).TrimStart(); }
            yield return s;
        }
    }
}
