using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Konbini.Conversion;

namespace Konbini
{
    public class ExtractTextTool : ITool
    {
        public string Name { get { return "Extract Text"; } }
        public string Category { get { return "Files"; } }
        public string Description { get { return "Read the text in screenshots, photos of documents and scanned PDFs, using Windows' built-in text recognition. Save it as .txt or copy it."; } }

        private static bool IsPdf(string p)
        {
            try { var k = FileDetector.Detect(p); return k != null && k.Category == Conversion.Category.Pdf; } catch { return false; }
        }

        public Control CreateView()
        {
            var opts = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
            var langs = Ocr.Languages();
            var lang = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
            foreach (var l in langs) lang.Items.Add(l);
            if (lang.Items.Count > 0) lang.SelectedIndex = 0;
            var langHint = Theme.MutedLabel(langs.Count == 0
                ? "No text recognition language is installed. Add one in Windows Settings > Time & language > Language & region (choose a language with \"Optical character recognition\")."
                : "More languages: Windows Settings > Time & language > Language & region.");
            langHint.MaximumSize = new Size(400, 0); langHint.UseMnemonic = false; // show the "&" in "Time & language"
            var perFile = new RadioButton { Text = "A .txt file next to each file", Checked = true, AutoSize = true };
            var oneFile = new RadioButton { Text = "One .txt file for everything", AutoSize = true };
            var outRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
            outRow.Controls.AddRange(new Control[] { perFile, oneFile });
            var copy = new CheckBox { Text = "Copy the text to the clipboard when done", Checked = true, AutoSize = true };
            opts.Controls.Add(Ui.L("Language:"), 0, 0); opts.Controls.Add(lang, 1, 0);
            opts.Controls.Add(langHint, 1, 1);
            opts.Controls.Add(Ui.L("Save as:"), 0, 2); opts.Controls.Add(outRow, 1, 2);
            opts.Controls.Add(copy, 0, 3); opts.SetColumnSpan(copy, 2);

            var panel = new BatchImagePanel("Extract text", opts) { Suffix = "", WarnOnEmptySuffix = false, MaxWorkers = 2 };
            panel.Noun = "file"; panel.DetailsHeader = "Details";
            panel.Accept = p => ImageUtil.IsImage(p) || IsPdf(p);
            panel.Thumbnail = (p, box) =>
            {
                if (IsPdf(p)) return PdfConv.FirstPageThumb(p, box) ?? ImageUtil.IconThumb(p, box);
                Size s; return ImageUtil.MakeThumb(p, box, out s);
            };
            panel.Describe = p =>
            {
                if (IsPdf(p)) { try { var n = PdfMerge.PageCount(p); return "PDF · " + n + " page" + (n == 1 ? "" : "s"); } catch (InvalidDataException) { return "PDF"; } }
                using (var fs = File.OpenRead(p)) using (var img = Image.FromStream(fs, false, false)) return img.Width + " × " + img.Height;
            };

            // Text preview of the selected file, filled in as files finish.
            var texts = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var pane = new Card { Title = "TEXT" };
            var box2 = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, WordWrap = true, BorderStyle = BorderStyle.None };
            var copyBtn = Theme.SecondaryButton("Copy");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Margin = Padding.Empty, FlowDirection = FlowDirection.RightToLeft };
            bar.Controls.Add(copyBtn);
            pane.Controls.Add(box2); pane.Controls.Add(bar);
            const string emptyText = "Select a file after extracting to see its text here.";
            box2.Text = emptyText;
            panel.SetSidePane(pane, 58);
            Func<string> selected = () => panel.List.SelectedItems.Count > 0 ? (string)panel.List.SelectedItems[0].Tag : null;
            Action showSelected = () =>
            {
                var p = selected(); string t;
                box2.Text = p != null && texts.TryGetValue(p, out t) ? (t.Length > 0 ? t : "(No text was found in this file.)") : emptyText;
                copyBtn.Enabled = p != null && texts.ContainsKey(p);
            };
            panel.List.SelectedIndexChanged += delegate { showSelected(); };
            copyBtn.Click += delegate { if (box2.Text.Length > 0 && box2.Text != emptyText) try { Clipboard.SetText(box2.Text); } catch (Exception) { } };
            panel.ItemsChanged += delegate
            {
                foreach (var k in texts.Keys) if (Array.IndexOf(panel.Files, k) < 0) { string x; texts.TryRemove(k, out x); }
            };

            string tag = null; bool copyWhenDone = true;
            Func<string, string> read = src =>
            {
                var engine = Ocr.Engine(tag);
                var pages = Ocr.Read(src, engine, () => panel.CancelRequested, (done, total) => { if (total > 1) panel.ReportProgress(src, "Reading page " + done + " of " + total + "…"); });
                string text = Ocr.Join(pages);
                texts[src] = pages.All(pg => pg.Text.Length == 0) ? "" : text;
                return text;
            };
            Func<string, string> summary = src =>
            {
                string t; texts.TryGetValue(src, out t); t = t ?? "";
                int words = t.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Count(w => !w.StartsWith("---"));
                return t.Length == 0 ? "No text found" : words + " word" + (words == 1 ? "" : "s");
            };
            var utf8 = new UTF8Encoding(true); // with BOM, so Notepad and Excel read accents correctly

            panel.BeforeRun = delegate
            {
                if (lang.SelectedItem == null)
                {
                    MessageBox.Show(panel.FindForm(), langHint.Text, "Extract Text", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    throw new OperationCanceledException();
                }
                tag = ((OcrLanguage)lang.SelectedItem).Tag;
                try { Ocr.Engine(tag); }
                catch (InvalidOperationException ex) { MessageBox.Show(panel.FindForm(), ex.Message, "Extract Text", MessageBoxButtons.OK, MessageBoxIcon.Warning); throw new OperationCanceledException(); }
                copyWhenDone = copy.Checked;
                texts.Clear();
                panel.ProcessAll = oneFile.Checked ? (Func<string[], string, Action<int>, string>)((files, baseOut, setDone) =>
                {
                    var all = new StringBuilder();
                    for (int i = 0; i < files.Length; i++)
                    {
                        if (panel.CancelRequested) throw new OperationCanceledException();
                        panel.ReportProgress(files[i], "Reading…");
                        try { read(files[i]); panel.ReportProgress(files[i], summary(files[i])); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) { texts[files[i]] = ""; panel.ReportProgress(files[i], "Error: " + BatchImagePanel.FriendlyError(ex)); }
                        string t; texts.TryGetValue(files[i], out t);
                        if (all.Length > 0) all.Append("\r\n\r\n");
                        all.Append("===== ").Append(Path.GetFileName(files[i])).Append(" =====\r\n").Append(string.IsNullOrEmpty(t) ? "(no text found)" : t);
                        setDone(i + 1);
                    }
                    string outPath = panel.ReservePath(Path.Combine(Path.GetDirectoryName(baseOut), "Extracted text.txt"));
                    File.WriteAllText(outPath, all.ToString(), utf8);
                    return Path.GetFileName(outPath) + " · " + files.Length + " file" + (files.Length == 1 ? "" : "s");
                }) : null;
            };
            panel.Process = (src, baseOut) =>
            {
                panel.ReportProgress(src, "Reading…");
                string text = read(src);
                string t; texts.TryGetValue(src, out t);
                if (string.IsNullOrEmpty(t)) return "No text found";
                string outPath = panel.ReservePath(baseOut + ".txt");
                File.WriteAllText(outPath, text, utf8);
                return summary(src) + " · " + Path.GetFileName(outPath);
            };
            panel.RunCompleted += (ok, failed, stopped) =>
            {
                showSelected();
                if (panel.List.SelectedItems.Count == 0 && panel.List.Items.Count > 0) panel.List.Items[0].Selected = true;
                if (!copyWhenDone || stopped) return;
                var parts = panel.OrderedFiles.Select(f => { string t; return texts.TryGetValue(f, out t) ? t : ""; }).Where(t => t.Length > 0).ToList();
                if (parts.Count == 0) return;
                try { Clipboard.SetText(string.Join("\r\n\r\n", parts)); } catch (Exception) { } // clipboard busy, or an MTA thread (tests)
            };
            return panel;
        }
    }
}
