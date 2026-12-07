using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Konbini.Conversion;

namespace Konbini
{
    public class CompressPdfTool : ITool
    {
        public string Name { get { return "Compress PDF"; } }
        public string Category { get { return "PDF"; } }
        public string Description { get { return "Make PDFs smaller to email or upload: shrinks large photos and scans, drops unused data. Text, links and bookmarks are kept."; } }

        private static readonly string[] Slugs = { "light", "", "strong", "max" };
        private static readonly string[] Hints =
        {
            "Photos up to 3000 px at JPEG quality 85. Barely visible changes.",
            "Photos up to 2000 px at quality 75. Good for email and most uploads.",
            "Photos up to 1400 px at quality 60. Fine on screen, softer when printed.",
            "Every page becomes a 150 dpi picture. Usually the smallest file, but text can no longer be selected or searched, and links stop working."
        };

        public Control CreateView()
        {
            var opts = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
            var level = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
            level.Items.AddRange(new object[] { "Light (best quality)", "Recommended", "Strong (smallest, keeps text)", "Maximum (pages become images)" });
            level.SelectedIndex = 1;
            var hint = Theme.MutedLabel(Hints[1]); hint.MaximumSize = new Size(420, 0);
            var keep = new CheckBox { Text = "Keep the original if it can't be made smaller", Checked = true, AutoSize = true };
            opts.Controls.Add(Ui.L("Level:"), 0, 0); opts.Controls.Add(level, 1, 0);
            opts.Controls.Add(hint, 1, 1);
            opts.Controls.Add(keep, 0, 2); opts.SetColumnSpan(keep, 2);

            var panel = new BatchImagePanel("Compress PDFs", opts) { Suffix = "_compressed", MaxWorkers = 2, WarnOnEmptySuffix = false };
            panel.Noun = "PDF"; panel.DetailsHeader = "Pages";
            panel.AutoSuffix = () => "_compressed" + (Slugs[Math.Max(0, level.SelectedIndex)].Length > 0 ? "-" + Slugs[level.SelectedIndex] : "");
            level.SelectedIndexChanged += delegate { hint.Text = Hints[Math.Max(0, level.SelectedIndex)]; };
            panel.Accept = p =>
            {
                try { var k = FileDetector.Detect(p); return k != null && k.Category == Conversion.Category.Pdf; } catch { return false; }
            };
            panel.Describe = p =>
            {
                try { int n = PdfMerge.PageCount(p); return n + " page" + (n == 1 ? "" : "s"); }
                catch (InvalidDataException ex) { return "Can't read: " + ex.Message; }
            };
            panel.Thumbnail = (p, box) => PdfConv.FirstPageThumb(p, box) ?? ImageUtil.IconThumb(p, box);

            PdfCompressLevel lv = PdfCompressLevel.Recommended; bool keepOriginal = true;
            panel.BeforeRun = delegate { lv = (PdfCompressLevel)Math.Max(0, level.SelectedIndex); keepOriginal = keep.Checked; };
            panel.Process = (src, baseOut) =>
            {
                string outPath = panel.ReservePath(baseOut + ".pdf");
                string tmp = Path.Combine(Path.GetDirectoryName(outPath), "." + Path.GetFileNameWithoutExtension(outPath) + ".konbini-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".pdf");
                long before = new FileInfo(src).Length, after;
                try
                {
                    panel.ReportProgress(src, "Compressing…");
                    string unit = lv == PdfCompressLevel.Pages ? "page" : "image";
                    PdfCompress.Run(src, tmp, lv, () => panel.CancelRequested, n => panel.ReportProgress(src, "Compressing… " + unit + " " + n));
                    after = new FileInfo(tmp).Length;
                    if (keepOriginal && after >= before)
                        return "Already compact: no saving, so no copy was made (" + ImageUtil.FormatBytes(before) + ")";
                    File.Move(tmp, outPath);
                }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                long pct = before > 0 ? (long)Math.Round(100.0 * (before - after) / before) : 0;
                return ImageUtil.FormatBytes(before) + " → " + ImageUtil.FormatBytes(after) + (pct > 0 ? " (−" + pct + "%)" : " (no saving)");
            };
            return panel;
        }
    }
}
