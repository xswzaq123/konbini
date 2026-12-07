using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Konbini.Conversion;

namespace Konbini
{
    public class MergePdfTool : ITool
    {
        public string Name { get { return "Merge PDF"; } }
        public string Category { get { return "PDF"; } }
        public string Description { get { return "Combine PDFs into one file, in the order you choose. Pick pages from each file. Pages are copied as they are, so text stays sharp and selectable."; } }

        public Control CreateView()
        {
            var opts = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
            var up = Theme.SecondaryButton("▲ Move up");
            var down = Theme.SecondaryButton("▼ Move down");
            var sort = Theme.SecondaryButton("Sort by name");
            var orderRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = true };
            orderRow.Controls.AddRange(new Control[] { up, down, sort });
            var pagesBox = new TextBox { Width = 200, Enabled = false };
            var pagesHint = Theme.MutedLabel("Select a file, then type pages like 1-3, 7, 10-. Blank means every page.");
            pagesHint.MaximumSize = new Size(380, 0);
            var bookmarks = new CheckBox { Text = "Add a bookmark for each file", Checked = true, AutoSize = true };

            opts.Controls.Add(Ui.L("Order:"), 0, 0); opts.Controls.Add(orderRow, 1, 0);
            opts.Controls.Add(Ui.L("Pages:"), 0, 1); opts.Controls.Add(pagesBox, 1, 1);
            opts.Controls.Add(pagesHint, 1, 2);
            opts.Controls.Add(bookmarks, 0, 3); opts.SetColumnSpan(bookmarks, 2);

            var panel = new BatchImagePanel("Merge PDFs", opts) { Suffix = "_merged", MaxWorkers = 1, WarnOnEmptySuffix = false };
            panel.Noun = "PDF"; panel.DetailsHeader = "Pages";
            panel.Accept = p =>
            {
                try { var k = FileDetector.Detect(p); return k != null && k.Category == Conversion.Category.Pdf; } catch { return false; }
            };
            var counts = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var ranges = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Func<int, string> pagesText = n => n + " page" + (n == 1 ? "" : "s");
            panel.Describe = p =>
            {
                try { int n = PdfMerge.PageCount(p); counts[p] = n; return pagesText(n); }
                catch (InvalidDataException ex) { return "Can't merge: " + ex.Message; }
            };
            panel.Thumbnail = (p, box) => PdfConv.FirstPageThumb(p, box) ?? ImageUtil.IconThumb(p, box);

            // The Result column shows which pages will be used.
            Action<string> showRange = p =>
            {
                string r; int n;
                if (!ranges.TryGetValue(p, out r) || r.Trim().Length == 0) { panel.ReportProgress(p, ""); return; }
                if (!counts.TryGetValue(p, out n)) { panel.ReportProgress(p, "Pages " + r); return; }
                try { panel.ReportProgress(p, "Using " + pagesText(PdfMerge.ParseRanges(r, n).Count) + ": " + r.Trim()); }
                catch (FormatException ex) { panel.ReportProgress(p, "⚠ " + ex.Message); }
            };

            bool loading = false;
            Func<string> selected = () => panel.List.SelectedItems.Count == 1 ? (string)panel.List.SelectedItems[0].Tag : null;
            panel.List.SelectedIndexChanged += delegate
            {
                var p = selected();
                loading = true;
                string r; pagesBox.Text = p != null && ranges.TryGetValue(p, out r) ? r : "";
                pagesBox.Enabled = p != null && !panel.Busy;
                loading = false;
            };
            pagesBox.TextChanged += delegate
            {
                var p = selected();
                if (loading || p == null) return;
                ranges[p] = pagesBox.Text;
                showRange(p);
            };
            panel.ItemsChanged += delegate
            {
                var files = new HashSet<string>(panel.Files, StringComparer.OrdinalIgnoreCase);
                foreach (var k in ranges.Keys) if (!files.Contains(k)) { string x; ranges.TryRemove(k, out x); }
                foreach (var k in counts.Keys) if (!files.Contains(k)) { int x; counts.TryRemove(k, out x); }
            };
            up.Click += delegate { panel.MoveSelected(-1); panel.List.Focus(); };
            down.Click += delegate { panel.MoveSelected(1); panel.List.Focus(); };
            sort.Click += delegate { panel.SortByName(); };
            panel.List.KeyDown += (s, e) =>
            {
                if (e.Alt && (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)) { panel.MoveSelected(e.KeyCode == Keys.Up ? -1 : 1); e.Handled = true; }
            };

            List<PdfMergeInput> inputs = null; bool addMarks = true;
            panel.BeforeRun = delegate
            {
                var files = panel.OrderedFiles;
                bool anyRange = files.Any(f => { string r; return ranges.TryGetValue(f, out r) && r.Trim().Length > 0; });
                if (files.Length < 2 && !anyRange)
                {
                    MessageBox.Show(panel.FindForm(), "Add at least two PDFs to merge, or choose pages to take out of this one.", "Merge PDF", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    throw new OperationCanceledException();
                }
                foreach (var f in files)
                {
                    string r; int n;
                    if (!ranges.TryGetValue(f, out r) || !counts.TryGetValue(f, out n)) continue;
                    try { PdfMerge.ParseRanges(r, n); }
                    catch (FormatException ex)
                    {
                        MessageBox.Show(panel.FindForm(), Path.GetFileName(f) + ": " + ex.Message, "Merge PDF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        throw new OperationCanceledException();
                    }
                }
                inputs = files.Select(f => { string r; ranges.TryGetValue(f, out r); return new PdfMergeInput { Path = f, Pages = r ?? "", Title = Path.GetFileNameWithoutExtension(f) }; }).ToList();
                addMarks = bookmarks.Checked;
            };
            panel.ProcessAll = (files, baseOut, setDone) =>
            {
                string outPath = panel.ReservePath(baseOut + ".pdf");
                string tmp = Path.Combine(Path.GetDirectoryName(outPath), "." + Path.GetFileNameWithoutExtension(outPath) + ".konbini-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".pdf");
                int pages;
                try
                {
                    string current = null;
                    try
                    {
                        pages = PdfMerge.Merge(inputs, tmp, addMarks, () => panel.CancelRequested, i =>
                        {
                            if (current != null) panel.ReportProgress(current, "✓ Added");
                            current = inputs[i].Path; panel.ReportProgress(current, "Adding…"); setDone(i);
                        });
                    }
                    catch (Exception ex)
                    {
                        if (current != null && !(ex is OperationCanceledException)) panel.ReportProgress(current, "Error: " + BatchImagePanel.FriendlyError(ex));
                        throw;
                    }
                    if (current != null) panel.ReportProgress(current, "✓ Added");
                    setDone(inputs.Count);
                    File.Move(tmp, outPath);
                }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                return Path.GetFileName(outPath) + " · " + pagesText(pages) + " · " + ImageUtil.FormatBytes(new FileInfo(outPath).Length);
            };
            return panel;
        }
    }
}
