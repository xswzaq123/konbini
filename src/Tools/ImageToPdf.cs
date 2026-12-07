using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Konbini.Conversion;

namespace Konbini
{
    public class ImageToPdfTool : ITool
    {
        public string Name { get { return "Image to PDF"; } }
        public string Category { get { return "PDF"; } }
        public string Description { get { return "Turn photos, scans and screenshots into a PDF, one image per page, in the order you choose. JPEGs go in without losing quality."; } }

        public Control CreateView()
        {
            var opts = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
            var up = Theme.SecondaryButton("▲ Move up");
            var down = Theme.SecondaryButton("▼ Move down");
            var sort = Theme.SecondaryButton("Sort by name");
            var orderRow = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = true };
            orderRow.Controls.AddRange(new Control[] { up, down, sort });
            var size = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
            size.Items.AddRange(new object[] { "A4", "US Letter", "Same shape as each image" });
            size.SelectedIndex = System.Globalization.RegionInfo.CurrentRegion.IsMetric ? 0 : 1;
            var margin = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
            margin.Items.AddRange(new object[] { "None", "Small (¼ inch)", "Normal (½ inch)" });
            margin.SelectedIndex = 1;
            var combine = new CheckBox { Text = "Combine into one PDF (off: one PDF per image)", Checked = true, AutoSize = true };
            var hint = Theme.MutedLabel("Wide images get landscape pages. Each image is fitted to its page and centred.");
            hint.MaximumSize = new Size(420, 0);

            opts.Controls.Add(Ui.L("Order:"), 0, 0); opts.Controls.Add(orderRow, 1, 0);
            opts.Controls.Add(Ui.L("Page size:"), 0, 1); opts.Controls.Add(size, 1, 1);
            opts.Controls.Add(Ui.L("Margins:"), 0, 2); opts.Controls.Add(margin, 1, 2);
            opts.Controls.Add(hint, 1, 3);
            opts.Controls.Add(combine, 0, 4); opts.SetColumnSpan(combine, 2);

            var panel = new BatchImagePanel("Make PDF", opts) { Suffix = "", WarnOnEmptySuffix = false, MaxWorkers = 2 };
            up.Click += delegate { panel.MoveSelected(-1); panel.List.Focus(); };
            down.Click += delegate { panel.MoveSelected(1); panel.List.Focus(); };
            sort.Click += delegate { panel.SortByName(); };
            panel.List.KeyDown += (s, e) =>
            {
                if (e.Alt && (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)) { panel.MoveSelected(e.KeyCode == Keys.Up ? -1 : 1); e.Handled = true; }
            };
            EventHandler sync = delegate
            {
                bool one = combine.Checked;
                up.Enabled = down.Enabled = sort.Enabled = one;
            };
            combine.CheckedChanged += sync; sync(null, EventArgs.Empty);

            var o = new ImagePdfOptions();
            Func<string[], string, Action<int>, string> all = (files, baseOut, setDone) =>
            {
                string outPath = panel.ReservePath(baseOut + ".pdf");
                string tmp = Temp(outPath);
                try
                {
                    ImagePdf.Write(files, tmp, o, () => panel.CancelRequested, n =>
                    {
                        if (n > 0) panel.ReportProgress(files[n - 1], "✓ Added");
                        if (n < files.Length) panel.ReportProgress(files[n], "Adding…");
                        setDone(n);
                    });
                    File.Move(tmp, outPath);
                }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                return Path.GetFileName(outPath) + " · " + files.Length + " page" + (files.Length == 1 ? "" : "s") + " · " + ImageUtil.FormatBytes(new FileInfo(outPath).Length);
            };
            panel.BeforeRun = delegate
            {
                o = new ImagePdfOptions
                {
                    Size = size.SelectedIndex == 1 ? ImagePageSize.Letter : size.SelectedIndex == 2 ? ImagePageSize.FitImage : ImagePageSize.A4,
                    Margin = margin.SelectedIndex == 0 ? 0 : margin.SelectedIndex == 1 ? 18 : 36
                };
                panel.ProcessAll = combine.Checked ? all : null;
            };
            panel.Process = (src, baseOut) =>
            {
                string outPath = panel.ReservePath(baseOut + ".pdf");
                string tmp = Temp(outPath);
                try { ImagePdf.Write(new[] { src }, tmp, o, () => panel.CancelRequested, null); File.Move(tmp, outPath); }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                return "Done · " + ImageUtil.FormatBytes(new FileInfo(outPath).Length);
            };
            return panel;
        }

        private static string Temp(string outPath)
        {
            return Path.Combine(Path.GetDirectoryName(outPath), "." + Path.GetFileNameWithoutExtension(outPath) + ".konbini-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".pdf");
        }
    }
}
