using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Konbini.Notes
{
    // Building blocks (banner, callout, card…) and moving any block. A block is an atom: the caret sits beside it. Clicking selects it
    // (the workspace then shows its properties); every change goes through Checkpoint (undo) and Edited (autosave).
    public partial class DocView
    {
        class HLay { public int Version, Width, Height; public RNode Root; }
        readonly Dictionary<Block, HLay> hlay = new Dictionary<Block, HLay>();
        readonly Dictionary<string, Bitmap> blockImages = new Dictionary<string, Bitmap>();
        RenderEnv benv;

        /// <summary>Set by the workspace: the full path of a vault-relative image path, or null.</summary>
        public Func<string, string> ImagePath;
        /// <summary>Set by the workspace: the user's saved blocks (name, data).</summary>
        public Func<List<KeyValuePair<string, BlockData>>> MyBlocks;
        /// <summary>The "Block gallery…" entry of the / menu was chosen.</summary>
        public event Action BlockGalleryRequested;

        public Color BlockAccent { get { return AccentColor; } }
        public Color NoteText { get { return TextColor; } }
        public Color NotePage { get { return PageColor; } }
        public string NoteFont { get { return Family; } }
        public float NoteSize { get { return BaseSize; } }
        /// <summary>A picture from the vault for previews (cached; null if missing).</summary>
        public Bitmap BlockImage(string rel) { return LoadBlockImage(rel); }

        // ================= environment and layout =================

        RenderEnv BEnv
        {
            get
            {
                string key = RenderEnv.KeyOf(Family, BaseSize, TextColor, PageColor, AccentColor, KScale);
                if (benv == null || benv.Key != key)
                {
                    if (benv != null) benv.Dispose();
                    benv = new RenderEnv { Family = Family, BaseSize = BaseSize, Text = TextColor, Page = PageColor, Accent = AccentColor, Scale = KScale, Image = LoadBlockImage };
                    hlay.Clear();
                }
                return benv;
            }
        }

        // Images that failed to decode, with the file's write time then: not retried (on every paint) until the file changes.
        readonly Dictionary<string, DateTime> blockImageFailed = new Dictionary<string, DateTime>();

        Bitmap LoadBlockImage(string rel)
        {
            Bitmap bmp;
            if (blockImages.TryGetValue(rel, out bmp)) return bmp;
            string full = ImagePath == null ? null : ImagePath(rel);
            if (full == null || !File.Exists(full)) return null;
            DateTime stamp = DateTime.MinValue, failedAt;
            try { stamp = File.GetLastWriteTimeUtc(full); } catch (Exception) { }
            if (blockImageFailed.TryGetValue(rel, out failedAt) && failedAt == stamp) return null;
            try
            {
                using (var fs = File.OpenRead(full))
                using (var img = Image.FromStream(fs))
                {
                    int w = Math.Min(img.Width, 1400), h = (int)Math.Round(img.Height * (double)w / Math.Max(1, img.Width));
                    bmp = new Bitmap(w, Math.Max(1, h));
                    using (var g = Graphics.FromImage(bmp)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(img, 0, 0, w, bmp.Height); }
                }
                blockImages[rel] = bmp;
                return bmp;
            }
            catch (Exception) { blockImageFailed[rel] = stamp; return null; }
        }

        HLay HtmlLay(Block b, int width)
        {
            var env = BEnv; HLay h;
            if (hlay.TryGetValue(b, out h) && h.Version == b.Version && h.Width == width) return h;
            if (hlay.Count > doc.Blocks.Count * 2 + 16) foreach (var dead in hlay.Keys.Where(k => !doc.Blocks.Contains(k)).ToList()) hlay.Remove(dead);
            var d = b.GetHtml();
            RNode root = null;
            if (d != null && d.T != null) root = d.T.Build(d, new RCtx { Accent = AccentColor });
            h = new HLay { Version = b.Version, Width = width, Root = root };
            h.Height = root != null ? BlockPaint.Layout(root, width, env) : env.S(44);
            if (root != null) root.R.Location = Point.Empty;
            hlay[b] = h;
            return h;
        }

        void BlocksReset()
        {
            hlay.Clear();
            foreach (var b in blockImages.Values) if (b != null) b.Dispose();
            blockImages.Clear(); blockImageFailed.Clear();
            bdragFrom = -1; bpress = false;
        }

        void DisposeBlocks()
        {
            BlocksReset();
            if (benv != null) { benv.Dispose(); benv = null; }
        }

        /// <summary>The note's image files changed (one was added): forget cached pictures.</summary>
        public void RefreshBlockImages() { foreach (var b in blockImages.Values) if (b != null) b.Dispose(); blockImages.Clear(); blockImageFailed.Clear(); hlay.Clear(); layouts.Clear(); Relayout(); Invalidate(); }

        // ================= painting =================

        void PaintHtml(Graphics g, Block b, Rectangle area, bool selected)
        {
            var h = HtmlLay(b, area.Width);
            if (h.Root == null)
            {
                using (var path = Theme.RoundRect(new RectangleF(area.X + 0.5f, area.Y + 0.5f, area.Width - 1, area.Height - 1), 6))
                using (var p = new Pen(Blend(TextColor, PageColor, 0.7f)) { DashStyle = DashStyle.Dash }) g.DrawPath(p, path);
                TextRenderer.DrawText(g, "This block can't be read, so it's kept exactly as it is.", Theme.Body, area, Blend(TextColor, PageColor, 0.45f), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            }
            else BlockPaint.Paint(g, h.Root, area.X, area.Y, PageColor, BEnv);
            if (selected && !readOnly)
            {
                var r = area; r.Inflate(5, 4);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var p = new Pen(AccentColor, 2)) g.DrawRectangle(p, r);
                g.SmoothingMode = SmoothingMode.Default;
            }
        }

        const int HandleW = 20;
        bool HandlesOn { get { return Left0 >= 30 && !readOnly; } }

        Rectangle HandleRect(int bi)
        {
            var bl = L(bi); int top = bl.Top + ScrollPos.Y;
            int h = bl.Lines.Count > 0 ? Math.Min(bl.Lines[0].H, 28) : 24;
            return new Rectangle(Left0 - HandleW - 6, top + Math.Max(0, (h - 24) / 2), HandleW, 24);
        }

        void PaintBlockExtras(Graphics g)
        {
            if (!HandlesOn) return;
            int hb = bdragActive ? bdragFrom : hoverBlock;
            if (hb >= 0 && hb < doc.Blocks.Count)
            {
                var r = HandleRect(hb);
                if (r.Bottom > 0 && r.Top < ClientSize.Height)
                {
                    var col = Blend(TextColor, PageColor, bdragActive ? 0.2f : 0.5f);
                    using (var br = new SolidBrush(col))
                        for (int cx = 0; cx < 2; cx++)
                            for (int cy = 0; cy < 3; cy++)
                                g.FillEllipse(br, r.X + 5 + cx * 6, r.Y + 5 + cy * 6, 3, 3);
                }
            }
            if (bdragActive && bdropAt >= 0)
            {
                int y;
                if (bdropAt >= doc.Blocks.Count) { var bl = L(doc.Blocks.Count - 1); y = bl.Top + bl.Height + ScrollPos.Y + 4; }
                else { var bl = L(bdropAt); y = bl.Top + ScrollPos.Y - Math.Max(2, bl.SpaceAbove / 2); }
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var p = new Pen(AccentColor, 3) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(p, Left0, y, Left0 + TextWidth, y);
                g.SmoothingMode = SmoothingMode.Default;
            }
        }

        // ================= selection =================

        /// <summary>Index of the selected building block, or -1.</summary>
        public int SelectedHtmlIndex { get { return !HasSelection && caret.Block < doc.Blocks.Count && Cur.Kind == BlockKind.Html ? caret.Block : -1; } }

        /// <summary>The selected block's data (a copy), or null.</summary>
        public BlockData SelectedHtmlData
        {
            get { int i = SelectedHtmlIndex; if (i < 0) return null; var d = doc.Blocks[i].GetHtml(); return d == null ? null : d.Clone(); }
        }

        public bool SelectBlock(int bi)
        {
            if (bi < 0 || bi >= doc.Blocks.Count) return false;
            DeactivateDrawing();
            caret = anchor = new DocPos(bi, 0); typing = null; stickyX = -1;
            ResetBlink(); EnsureCaretVisible(); Invalidate(); FireSelection();
            return true;
        }

        // ================= editing =================

        /// <summary>Adds a building block at the caret (in place of an empty line).</summary>
        public void InsertHtml(BlockData d)
        {
            if (readOnly || d == null || d.T == null) return;
            DeactivateDrawing();
            Checkpoint(null);
            DeleteSelection();
            var nb = Block.NewHtml(d.Clone(), BlockHtml.Generate(d, AccentColor));
            int at;
            if (Cur.Kind == BlockKind.Paragraph && Cur.Text.Length == 0) { at = caret.Block; doc.Blocks[at] = nb; }
            else { at = caret.Block + 1; doc.Blocks.Insert(at, nb); }
            if (at + 1 >= doc.Blocks.Count || doc.Blocks[at + 1].IsAtom) doc.Blocks.Insert(at + 1, Block.Of(BlockKind.Paragraph, ""));
            caret = anchor = new DocPos(at, 0); typing = null;
            Edited();
            Focus();
        }

        /// <summary>Changes a block's data. <paramref name="kind"/> groups quick successive edits (typing) into one undo step; null = a step of its own.</summary>
        public void UpdateHtml(int index, BlockData d, string kind)
        {
            if (readOnly || index < 0 || index >= doc.Blocks.Count || doc.Blocks[index].Kind != BlockKind.Html || d == null || d.T == null) return;
            Checkpoint(kind);
            doc.Blocks[index].SetHtml(d.Clone(), BlockHtml.Generate(d, AccentColor));
            Edited(false);
        }

        /// <summary>Moves a block of any kind to another place. One undo step.</summary>
        public bool MoveBlock(int from, int to)
        {
            if (readOnly || from < 0 || to < 0 || from >= doc.Blocks.Count || to >= doc.Blocks.Count || from == to) return false;
            DeactivateDrawing(); KanbanCloseEditor(false);
            Checkpoint(null);
            var b = doc.Blocks[from];
            doc.Blocks.RemoveAt(from); doc.Blocks.Insert(to, b);
            // blocks written back verbatim carry their own blank lines: fix them for the new order (the old last block has none)
            for (int i = 0; i < doc.Blocks.Count; i++)
            {
                var x = doc.Blocks[i]; if (x.Source == null) continue;
                var nx = i + 1 < doc.Blocks.Count ? doc.Blocks[i + 1] : null;
                x.Source = x.Source.TrimEnd('\n') + (nx == null || (x.IsList && nx.IsList) ? "\n" : "\n\n");
            }
            caret = anchor = new DocPos(to, Math.Min(caret.Offset, b.Text.Length)); typing = null; stickyX = -1;
            Edited();
            return true;
        }

        public void DuplicateBlock(int index)
        {
            if (readOnly || index < 0 || index >= doc.Blocks.Count) return;
            Checkpoint(null);
            var nb = doc.Blocks[index].Clone(); nb.Touch();
            if (nb.Kind == BlockKind.Html) { var d = nb.GetHtml(); if (d != null) nb.SetHtml(d, BlockHtml.Generate(d, AccentColor)); }
            doc.Blocks.Insert(index + 1, nb);
            caret = anchor = new DocPos(index + 1, 0); typing = null;
            Edited();
        }

        public void DeleteBlock(int index)
        {
            if (readOnly || index < 0 || index >= doc.Blocks.Count) return;
            DeactivateDrawing(); KanbanCloseEditor(false);
            Checkpoint(null);
            doc.Blocks.RemoveAt(index);
            if (doc.Blocks.Count == 0) doc.Blocks.Add(Block.Of(BlockKind.Paragraph, ""));
            caret = anchor = Clamp(new DocPos(Math.Min(index, doc.Blocks.Count - 1), 0)); typing = null;
            Edited();
        }

        // ================= input =================

        int hoverBlock = -1, bdragFrom = -1, bdropAt = -1;
        bool bpress, bdragActive;
        Point bdown;

        bool InHandle(Point p, out int bi)
        {
            bi = -1;
            if (!HandlesOn) return false;
            int b = BlockAtYNear(p.Y);
            if (b < 0) return false;
            var r = HandleRect(b); r.Inflate(3, 4);
            if (!r.Contains(p)) return false;
            bi = b; return true;
        }

        int BlockAtYNear(int clientY)
        {
            int y = clientY - ScrollPos.Y;
            for (int i = 0; i < doc.Blocks.Count; i++)
            {
                var bl = L(i);
                if (y >= bl.Top - Math.Max(0, bl.SpaceAbove / 2) && y < bl.Top + bl.Height) return i;
            }
            return -1;
        }

        bool BlocksMouseDown(MouseEventArgs e)
        {
            if (readOnly) return false;
            int hb;
            if (InHandle(e.Location, out hb))
            {
                KanbanCloseEditor(true); DeactivateDrawing();
                bpress = true; bdown = e.Location; bdragFrom = hb; bdragActive = false; bdropAt = -1;
                caret = anchor = new DocPos(hb, 0); typing = null; stickyX = -1;
                ResetBlink(); Invalidate(); FireSelection();
                return true;
            }
            int bi = BlockAtY(e.Y);
            if (bi >= 0 && doc.Blocks[bi].Kind == BlockKind.Html && e.X >= Left0 - 6 && e.X < Left0 + TextWidth + 6)
            {
                KanbanCloseEditor(true);
                if (ModifierKeys == Keys.Control)
                {
                    var h = HtmlLay(doc.Blocks[bi], TextWidth);
                    var n = h.Root == null ? null : BlockPaint.LinkAt(h.Root, e.X - Left0, e.Y - ScrollPos.Y - L(bi).Top);
                    if (n != null) { var ev = LinkClicked; if (ev != null) ev(BlockHtml.SafeHref(n.Href)); return true; }
                }
                SelectBlock(bi);
                return true;
            }
            return false;
        }

        bool BlocksMouseMove(MouseEventArgs e)
        {
            int bi = BlockAtYNear(e.Y);
            if (bpress && e.Button == MouseButtons.Left)
            {
                if (!bdragActive && (Math.Abs(e.X - bdown.X) > 4 || Math.Abs(e.Y - bdown.Y) > 4)) bdragActive = true;
                if (bdragActive)
                {
                    int k = doc.Blocks.Count, y = e.Y - ScrollPos.Y;
                    for (int i = 0; i < doc.Blocks.Count; i++) { var bl = L(i); if (y < bl.Top + bl.Height / 2) { k = i; break; } }
                    bdropAt = (k == bdragFrom || k == bdragFrom + 1) ? -1 : k;
                    Cursor = Cursors.SizeAll;
                    if (e.Y < 20) AutoScrollPosition = new Point(0, -ScrollPos.Y - 24); else if (e.Y > ClientSize.Height - 20) AutoScrollPosition = new Point(0, -ScrollPos.Y + 24);
                    Invalidate();
                    return true;
                }
                return true;
            }
            if (bi != hoverBlock) { hoverBlock = bi; Invalidate(); }
            int hb;
            if (InHandle(e.Location, out hb)) { Cursor = Cursors.SizeAll; return true; }
            int bj = BlockAtY(e.Y);
            if (bj >= 0 && doc.Blocks[bj].Kind == BlockKind.Html && e.X >= Left0 && e.X < Left0 + TextWidth)
            {
                bool link = false;
                if (ModifierKeys == Keys.Control) { var h = HtmlLay(doc.Blocks[bj], TextWidth); link = h.Root != null && BlockPaint.LinkAt(h.Root, e.X - Left0, e.Y - ScrollPos.Y - L(bj).Top) != null; }
                Cursor = link ? Cursors.Hand : Cursors.Default;
                return true;
            }
            return false;
        }

        void BlocksMouseUp(MouseEventArgs e)
        {
            if (!bpress) return;
            bpress = false;
            bool was = bdragActive; int from = bdragFrom, at = bdropAt;
            bdragActive = false; bdragFrom = -1; bdropAt = -1;
            Cursor = Cursors.IBeam;
            if (was && at >= 0) MoveBlock(from, at > from ? at - 1 : at);
            else Invalidate();
        }

        void BlocksMouseLeave() { if (hoverBlock != -1 && !bdragActive) { hoverBlock = -1; Invalidate(); } }

        bool BlocksKeyDown(KeyEventArgs e)
        {
            if (readOnly || !e.Alt || e.Control || e.Shift) return false;
            if (e.KeyCode == Keys.Up) { MoveBlock(caret.Block, caret.Block - 1); return true; }
            if (e.KeyCode == Keys.Down) { MoveBlock(caret.Block, caret.Block + 1); return true; }
            return false;
        }

        // ================= the "/" menu =================

        void AddBlockSlashItems(ContextMenuStrip m, Action<Action> run)
        {
            var sub = new ToolStripMenuItem("Blocks");
            foreach (var t in BlockTypes.All)
            {
                var type = t;
                sub.DropDownItems.Add(t.Name, null, delegate { run(delegate { InsertHtml(BlockData.New(type)); }); });
            }
            var mine = MyBlocks == null ? null : MyBlocks();
            if (mine != null && mine.Count > 0)
            {
                sub.DropDownItems.Add(new ToolStripSeparator());
                foreach (var kv in mine)
                {
                    var data = kv.Value;
                    sub.DropDownItems.Add("My block: " + kv.Key, null, delegate { run(delegate { InsertHtml(data); }); });
                }
            }
            sub.DropDownItems.Add(new ToolStripSeparator());
            sub.DropDownItems.Add("Block gallery…", null, delegate { run(delegate { var h = BlockGalleryRequested; if (h != null) h(); }); });
            m.Items.Add(sub);
            sub.DropDown.Renderer = m.Renderer; sub.DropDown.BackColor = m.BackColor; sub.DropDown.ForeColor = m.ForeColor;
            foreach (ToolStripItem it in sub.DropDownItems) { it.BackColor = m.BackColor; it.ForeColor = m.ForeColor; }
        }
    }
}
