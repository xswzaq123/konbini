using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace Konbini.Notes
{
    // Kanban boards. A board is an atom block (like a drawing) whose Markdown is in Block.Data. Every change goes through KanbanEdit:
    // one Checkpoint (undo step), a fresh board stored on the block, then Edited (autosave). Columns wrap onto more rows when narrow.
    public partial class DocView
    {
        /// <summary>Asks a yes/no question about a board (delete a column or board). Tests replace it.</summary>
        public static Func<string, bool> KanbanConfirm = q => MessageBox.Show(q, "Board", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

        const TextFormatFlags KWrap = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.Left | TextFormatFlags.Top;
        const TextFormatFlags KLine = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.Left;

        enum KDragKind { None, Card, Col }
        KDragKind kdrag, kpend;                 // kpend: pressed on something, not yet moved far enough to be a drag
        int kBi = -1, kCol, kCard, kDropCol = -1, kDropIdx = -1;
        Point kDown, kMouse, kGrab;
        DateTime kClickAt; Point kClickPt;
        float kScale;

        // inline editor (add card, add column, rename)
        TextBox kbEdit; Block kbBlock; Func<KanbanLayout, Rectangle> kbRect; Action<string> kbCommit; bool kbKeep, kbClosing;

        public bool BoardDragging { get { return kdrag != KDragKind.None; } }

        float KScale
        {
            get
            {
                if (kScale <= 0) { try { using (var g = CreateGraphics()) kScale = Math.Max(1f, g.DpiX / 96f); } catch { kScale = 1f; } }
                return kScale;
            }
        }

        Font KTitle(bool done) { return GetFont(Family, BaseSize * 0.95f, done ? FontStyle.Strikeout : FontStyle.Regular); }
        Font KBold { get { return GetFont(Family, BaseSize * 0.95f, FontStyle.Bold); } }
        Font KSmall { get { return GetFont(Family, BaseSize * 0.78f, FontStyle.Regular); } }

        int[] KMeasureCard(KCard c, int inner)
        {
            string t = c.Title.Length == 0 ? "Untitled" : c.Title;
            int th = Math.Max(KTitle(false).Height, TextRenderer.MeasureText(mg, t, KTitle(c.Done), new Size(inner, int.MaxValue), KWrap).Height);
            int sc4 = (int)Math.Round(4 * KScale);
            return new[] { th, (c.Due.Length > 0 || c.Items.Count > 0) ? KSmall.Height + sc4 : 0, c.NotesPreview.Length > 0 ? KSmall.Height : 0 };
        }

        KanbanLayout BuildKanban(Block b, int width)
        {
            var m = b.GetBoard() ?? new KanbanModel();
            return KanbanLayout.Build(m, width, KScale, KMeasureCard);
        }

        bool PageDark { get { return PageColor.GetBrightness() < 0.5f; } }

        // ================= painting =================

        static string DueText(KCard c)
        {
            var d = c.DueDate; if (!d.HasValue) return "";
            return d.Value.ToString(d.Value.Year == KanbanModel.Today.Year ? "d MMM" : "d MMM yyyy", CultureInfo.CurrentCulture);
        }

        static Rectangle Off(Rectangle r, Point o) { return new Rectangle(r.X + o.X, r.Y + o.Y, r.Width, r.Height); }

        void PaintKanban(Graphics g, Block b, BlockLayout bl, Point origin)
        {
            var m = b.GetBoard(); var lay = bl.Kan;
            if (m == null || lay == null) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color text = TextColor, page = PageColor, muted = Blend(text, page, 0.5f);
            Color colBg = Blend(text, page, PageDark ? 0.90f : 0.955f);
            Color line = Blend(text, page, PageDark ? 0.80f : 0.86f);
            int rad = (int)Math.Round(8 * lay.Scale);
            for (int ci = 0; ci < m.Cols.Count && ci < lay.Cols.Count; ci++)
            {
                var col = m.Cols[ci]; var cl = lay.Cols[ci];
                var rc = Off(cl.Rect, origin);
                using (var path = Theme.RoundRect(rc, rad)) using (var br = new SolidBrush(colBg)) g.FillPath(br, path);
                // header: name, count, menu dots
                var nm = Off(cl.Name, origin);
                bool renaming = kbEdit != null && kbBlock == b && kbKeepRename == ci;
                if (!renaming)
                {
                    int nameW = Math.Min(nm.Width, TextRenderer.MeasureText(mg, col.Name, KBold, Size.Empty, MeasureFlags).Width);
                    TextRenderer.DrawText(g, col.Name, KBold, new Rectangle(nm.X, nm.Y, nm.Width, nm.Height), text, KLine);
                    string cnt = col.Cards.Count.ToString(CultureInfo.InvariantCulture);
                    int cx = nm.X + nameW + lay.S(8);
                    if (cx + lay.S(20) < nm.Right) TextRenderer.DrawText(g, cnt, KSmall, new Rectangle(cx, nm.Y, lay.S(30), nm.Height), muted, KLine);
                }
                var mn = Off(cl.Menu, origin);
                int dr = Math.Max(2, lay.S(2)), mid = mn.Y + mn.Height / 2;
                using (var br = new SolidBrush(muted))
                    for (int d = -1; d <= 1; d++) g.FillEllipse(br, mn.X + mn.Width / 2 + d * lay.S(6) - dr / 2f, mid - dr / 2f, dr + 1, dr + 1);
                // cards
                for (int k = 0; k < col.Cards.Count && k < cl.Cards.Count; k++)
                {
                    bool lifted = kdrag == KDragKind.Card && kBi >= 0 && doc.Blocks[kBi] == b && kCol == ci && kCard == k;
                    PaintCard(g, col.Cards[k], cl.Cards[k], Off(cl.Cards[k].Rect, origin), lay, lifted, false);
                }
                // add card
                bool adding = kbEdit != null && kbBlock == b && kbKeep && kbKeepCol == ci;
                if (!adding)
                {
                    var ar = Off(cl.AddCard, origin);
                    TextRenderer.DrawText(g, "+  Add card", KSmall, new Rectangle(ar.X + lay.S(6), ar.Y, ar.Width - lay.S(6), ar.Height), muted, KLine);
                }
            }
            // add column tile
            bool addingCol = kbEdit != null && kbBlock == b && kbKeepRename == -2;
            if (!addingCol)
            {
                var ac = Off(lay.AddCol, origin);
                using (var path = Theme.RoundRect(new RectangleF(ac.X + 0.5f, ac.Y + 0.5f, ac.Width - 1, ac.Height - 1), rad))
                using (var p = new Pen(line) { DashStyle = DashStyle.Dash }) g.DrawPath(p, path);
                TextRenderer.DrawText(g, "+  Add column", Theme.Body, ac, muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
            // drag overlays
            if (kdrag != KDragKind.None && kBi >= 0 && doc.Blocks[kBi] == b)
            {
                using (var br = new SolidBrush(AccentColor))
                {
                    if (kdrag == KDragKind.Card && kDropCol >= 0 && kDropCol < lay.Cols.Count)
                    {
                        var cl = lay.Cols[kDropCol]; int gap = lay.S(4);
                        int y = kDropIdx < cl.Cards.Count ? cl.Cards[kDropIdx].Rect.Y - gap : cl.AddCard.Y - gap;
                        var mk = Off(new Rectangle(cl.Rect.X + lay.S(8), y - lay.S(1), cl.Rect.Width - lay.S(16), Math.Max(3, lay.S(3))), origin);
                        using (var path = Theme.RoundRect(mk, mk.Height / 2f)) g.FillPath(br, path);
                        var src = lay.Cols[kCol].Cards[kCard];
                        var mm = m.Cols[kCol].Cards[kCard];
                        var ghost = new Rectangle(kMouse.X - kGrab.X, kMouse.Y - kGrab.Y, src.Rect.Width, src.Rect.Height);
                        PaintCard(g, mm, src, ghost, lay, false, true);
                    }
                    else if (kdrag == KDragKind.Col && kDropCol >= 0 && lay.Cols.Count > 0)
                    {
                        int at = Math.Min(kDropCol, lay.Cols.Count);
                        Rectangle r = at < lay.Cols.Count ? lay.Cols[at].Rect : lay.Cols[lay.Cols.Count - 1].Rect;
                        int x = at < lay.Cols.Count ? r.X - lay.S(6) : r.Right + lay.S(5);
                        var mk = Off(new Rectangle(x - lay.S(1), r.Y, Math.Max(3, lay.S(3)), r.Height), origin);
                        using (var path = Theme.RoundRect(mk, mk.Width / 2f)) g.FillPath(br, path);
                        var h = lay.Cols[kCol].Header;
                        var gh = new Rectangle(kMouse.X - kGrab.X, kMouse.Y - kGrab.Y, h.Width, h.Height);
                        using (var path = Theme.RoundRect(gh, rad)) using (var gb = new SolidBrush(Color.FromArgb(200, colBg))) { g.FillPath(gb, path); using (var p = new Pen(AccentColor, 1.5f)) g.DrawPath(p, path); }
                        TextRenderer.DrawText(g, m.Cols[kCol].Name, KBold, new Rectangle(gh.X + lay.S(12), gh.Y, gh.Width - lay.S(24), gh.Height), text, KLine);
                    }
                }
            }
            g.SmoothingMode = SmoothingMode.Default;
        }

        void PaintCard(Graphics g, KCard c, KCardLay cd, Rectangle r, KanbanLayout lay, bool lifted, bool ghost)
        {
            Color text = TextColor, page = PageColor;
            Color muted = Blend(text, page, 0.5f);
            Color bg = PageDark ? Blend(text, page, 0.84f) : Blend(Color.White, page, 0.0f);
            if (!PageDark && page.GetBrightness() > 0.97f) bg = Color.White;
            Color line = Blend(text, page, PageDark ? 0.74f : 0.84f);
            if (lifted) bg = Blend(bg, page, 0.55f);
            if (ghost) bg = Color.FromArgb(215, bg);
            int rad = lay.S(6), pad = lay.S(10);
            using (var path = Theme.RoundRect(r, rad))
            {
                using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                if (cd.Strip > 0)
                {
                    var old = g.Clip;
                    g.SetClip(path, CombineMode.Intersect);
                    using (var br = new SolidBrush(KanbanModel.LabelColour(c.Label))) g.FillRectangle(br, r.X, r.Y, r.Width, cd.Strip);
                    g.Clip = old;
                }
                using (var p = new Pen(ghost ? AccentColor : line, ghost ? 1.5f : 1f)) g.DrawPath(p, path);
            }
            int x = r.X + pad, w = r.Width - 2 * pad, y = r.Y + cd.Strip + pad;
            string t = c.Title.Length == 0 ? "Untitled" : c.Title;
            Color tc = lifted ? muted : (c.Done || c.Title.Length == 0 ? muted : text);
            TextRenderer.DrawText(g, t, KTitle(c.Done), new Rectangle(x, y, w, cd.TitleH), tc, KWrap);
            y += cd.TitleH;
            if (cd.MetaH > 0)
            {
                y += lay.S(6);
                int cx = x;
                if (c.Due.Length > 0)
                {
                    string dt = DueText(c);
                    bool over = c.IsOverdue(KanbanModel.Today);
                    int tw = TextRenderer.MeasureText(mg, dt, KSmall, Size.Empty, MeasureFlags).Width;
                    var chip = new Rectangle(cx, y, tw + lay.S(12), cd.MetaH);
                    using (var path = Theme.RoundRect(chip, chip.Height / 2f)) using (var br = new SolidBrush(over ? Color.FromArgb(220, 38, 38) : Blend(text, page, PageDark ? 0.82f : 0.9f))) g.FillPath(br, path);
                    TextRenderer.DrawText(g, dt, KSmall, chip, over ? Color.White : muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    cx = chip.Right + lay.S(6);
                }
                if (c.Items.Count > 0)
                {
                    string pr = c.ChecksDone + "/" + c.Items.Count;
                    bool all = c.ChecksDone == c.Items.Count;
                    Color pc = all ? Color.FromArgb(22, 163, 74) : muted;
                    int bs = lay.S(10), by = y + (cd.MetaH - bs) / 2;
                    using (var p = new Pen(pc, 1.3f))
                    {
                        g.DrawRectangle(p, cx + 1, by, bs, bs);
                        if (all) g.DrawLines(p, new[] { new PointF(cx + 1 + bs * 0.2f, by + bs * 0.55f), new PointF(cx + 1 + bs * 0.42f, by + bs * 0.78f), new PointF(cx + 1 + bs * 0.82f, by + bs * 0.22f) });
                    }
                    TextRenderer.DrawText(g, pr, KSmall, new Rectangle(cx + bs + lay.S(6), y, lay.S(60), cd.MetaH), pc, KLine);
                }
                y += cd.MetaH;
            }
            if (cd.NotesH > 0)
            {
                y += lay.S(4);
                TextRenderer.DrawText(g, c.NotesPreview, KSmall, new Rectangle(x, y, w, cd.NotesH), muted, KLine);
            }
        }

        // ================= hit testing =================

        struct KHit { public string Kind; public int Col, Card; }   // Kind: addcol, menu, header, card, addcard, col, none

        KHit KHitTest(KanbanLayout lay, Point p)
        {
            if (lay.AddCol.Contains(p)) return new KHit { Kind = "addcol" };
            for (int i = 0; i < lay.Cols.Count; i++)
            {
                var cl = lay.Cols[i];
                if (!cl.Rect.Contains(p)) continue;
                if (cl.Menu.Contains(p)) return new KHit { Kind = "menu", Col = i };
                if (cl.Header.Contains(p)) return new KHit { Kind = "header", Col = i };
                for (int k = 0; k < cl.Cards.Count; k++) if (cl.Cards[k].Rect.Contains(p)) return new KHit { Kind = "card", Col = i, Card = k };
                if (cl.AddCard.Contains(p)) return new KHit { Kind = "addcard", Col = i };
                return new KHit { Kind = "col", Col = i };
            }
            return new KHit { Kind = "none" };
        }

        int KBoardAt(Point client)
        {
            int bi = BlockAtY(client.Y);
            return bi >= 0 && doc.Blocks[bi].Kind == BlockKind.Kanban && L(bi).Kan != null ? bi : -1;
        }

        Point KOrigin(int bi) { return new Point(Left0, L(bi).Top + ScrollPos.Y); }

        // ================= mouse =================

        bool KanbanMouseDown(MouseEventArgs e)
        {
            if (readOnly) return false;
            int bi = KBoardAt(e.Location);
            if (bi < 0) return false;
            KanbanCloseEditor(true);
            DeactivateDrawing();
            caret = anchor = new DocPos(bi, 0); typing = null; stickyX = -1;
            ResetBlink(); FireSelection();
            var lay = L(bi).Kan; var o = KOrigin(bi);
            var p = new Point(e.X - o.X, e.Y - o.Y);
            var hit = KHitTest(lay, p);
            bool dbl = (DateTime.Now - kClickAt).TotalMilliseconds < SystemInformation.DoubleClickTime && Math.Abs(e.X - kClickPt.X) < 5 && Math.Abs(e.Y - kClickPt.Y) < 5;
            kClickAt = DateTime.Now; kClickPt = e.Location;
            kdrag = kpend = KDragKind.None; kBi = bi; kDown = e.Location; kMouse = e.Location;
            switch (hit.Kind)
            {
                case "addcol": KanbanBeginAddColumn(bi); break;
                case "addcard": KanbanBeginAddCard(bi, hit.Col); break;
                case "menu": KanbanColumnMenu(bi, hit.Col); break;
                case "header":
                    if (dbl) { KanbanBeginRename(bi, hit.Col); break; }
                    kpend = KDragKind.Col; kCol = hit.Col;
                    kGrab = new Point(e.X - o.X - lay.Cols[hit.Col].Header.X, e.Y - o.Y - lay.Cols[hit.Col].Header.Y);
                    break;
                case "card":
                    kpend = KDragKind.Card; kCol = hit.Col; kCard = hit.Card;
                    var cr = lay.Cols[hit.Col].Cards[hit.Card].Rect; kGrab = new Point(p.X - cr.X, p.Y - cr.Y);
                    break;
            }
            Invalidate();
            return true;
        }

        bool KanbanMouseMove(MouseEventArgs e)
        {
            if (kpend != KDragKind.None && e.Button == MouseButtons.Left)
            {
                if (kdrag == KDragKind.None && (Math.Abs(e.X - kDown.X) > 5 || Math.Abs(e.Y - kDown.Y) > 5)) kdrag = kpend;
                if (kdrag != KDragKind.None)
                {
                    kMouse = e.Location;
                    if (kBi < 0 || kBi >= doc.Blocks.Count || doc.Blocks[kBi].Kind != BlockKind.Kanban) { KanbanCancelDrag(); return true; }
                    KUpdateDrop();
                    if (e.Y < 24) AutoScrollPosition = new Point(0, -ScrollPos.Y - 20);
                    else if (e.Y > ClientSize.Height - 24) AutoScrollPosition = new Point(0, -ScrollPos.Y + 20);
                    Cursor = Cursors.SizeAll; Invalidate();
                }
                return true;
            }
            if (readOnly) return false;
            int bi = KBoardAt(e.Location);
            if (bi < 0) return false;
            var o = KOrigin(bi);
            var hit = KHitTest(L(bi).Kan, new Point(e.X - o.X, e.Y - o.Y));
            Cursor = hit.Kind == "none" || hit.Kind == "col" ? Cursors.Default : Cursors.Hand;
            return true;
        }

        void KanbanMouseUp(MouseEventArgs e)
        {
            var pend = kpend; var drag = kdrag;
            kpend = KDragKind.None;
            if (pend == KDragKind.None) return;
            if (drag == KDragKind.None)
            {
                if (pend == KDragKind.Card && kBi >= 0 && kBi < doc.Blocks.Count && doc.Blocks[kBi].Kind == BlockKind.Kanban) KanbanOpenCard(kBi, kCol, kCard);
                return;
            }
            kdrag = KDragKind.None;
            if (kBi >= 0 && kBi < doc.Blocks.Count && doc.Blocks[kBi].Kind == BlockKind.Kanban && kDropCol >= 0)
            {
                int bi = kBi, fc = kCol, fi = kCard, dc = kDropCol, di = kDropIdx;
                if (drag == KDragKind.Card) { if (!(fc == dc && (di == fi || di == fi + 1))) KanbanMoveCard(bi, fc, fi, dc, di); }
                else if (di != fc && di != fc + 1) KanbanMoveColumn(bi, fc, di);
            }
            kDropCol = kDropIdx = -1; Cursor = Cursors.Default; Invalidate();
        }

        void KanbanCancelDrag() { kdrag = kpend = KDragKind.None; kDropCol = kDropIdx = -1; Cursor = Cursors.Default; Invalidate(); }

        /// <summary>Where a dragged card or column would land, from the mouse position.</summary>
        void KUpdateDrop()
        {
            var lay = L(kBi).Kan; var o = KOrigin(kBi);
            var p = new Point(kMouse.X - o.X, kMouse.Y - o.Y);
            kDropCol = kDropIdx = -1;
            if (lay.Cols.Count == 0) return;
            if (kdrag == KDragKind.Card)
            {
                int best = -1; long bd = long.MaxValue;
                for (int i = 0; i < lay.Cols.Count; i++)
                {
                    var r = lay.Cols[i].Rect;
                    // columns on the same row as the pointer, nearest horizontally (the gaps between columns count too)
                    if (p.Y < r.Y - lay.S(12) || p.Y > r.Bottom + lay.S(12)) continue;
                    long d = p.X < r.X ? r.X - p.X : p.X > r.Right ? p.X - r.Right : 0;
                    if (d < bd) { bd = d; best = i; }
                }
                if (best < 0)
                {
                    for (int i = 0; i < lay.Cols.Count; i++)
                    {
                        var r = lay.Cols[i].Rect; long dy = p.Y < r.Y ? r.Y - p.Y : p.Y > r.Bottom ? p.Y - r.Bottom : 0, dx = p.X < r.X ? r.X - p.X : p.X > r.Right ? p.X - r.Right : 0;
                        long d = dx + dy * 3; if (d < bd) { bd = d; best = i; }
                    }
                }
                var cl = lay.Cols[best]; int idx = 0;
                for (int k = 0; k < cl.Cards.Count; k++) if (cl.Cards[k].Rect.Y + cl.Cards[k].Rect.Height / 2 < p.Y) idx = k + 1;
                kDropCol = best; kDropIdx = idx;
            }
            else
            {
                int best = 0; long bd = long.MaxValue;
                for (int i = 0; i < lay.Cols.Count; i++)
                {
                    var r = lay.Cols[i].Rect;
                    long dx = p.X - (r.X + r.Width / 2), dy = (p.Y - (r.Y + r.Height / 2)) * 3;
                    long d = dx * dx + dy * dy; if (d < bd) { bd = d; best = i; }
                }
                var rc = lay.Cols[best].Rect;
                kDropCol = p.X < rc.X + rc.Width / 2 ? best : best + 1; kDropIdx = kDropCol;
            }
        }

        bool KanbanKeyDown(KeyEventArgs e)
        {
            if (kdrag != KDragKind.None && e.KeyCode == Keys.Escape) { KanbanCancelDrag(); return true; }
            if (readOnly || caret.Block >= doc.Blocks.Count || doc.Blocks[caret.Block].Kind != BlockKind.Kanban) return false;
            if (e.KeyCode == Keys.Delete || e.KeyCode == Keys.Back)
            {
                var m = doc.Blocks[caret.Block].GetBoard();
                if (m != null && m.CardCount > 0 && !KanbanConfirm("Delete this board and its " + m.CardCount + " card" + (m.CardCount == 1 ? "" : "s") + "?")) return true;
                return false;   // the editor then removes the block like any atom
            }
            return false;
        }

        // ================= editing (each one undo step) =================

        /// <summary>Applies one change to board number bi as a single undo step.</summary>
        public void KanbanEdit(int bi, Action<KanbanModel> change)
        {
            if (readOnly || bi < 0 || bi >= doc.Blocks.Count) return;
            var b = doc.Blocks[bi]; var cur = b.GetBoard();
            if (cur == null) return;
            var m = cur.Clone(); change(m);
            Checkpoint(null);
            b.SetBoard(m);
            Edited(false);
        }

        /// <summary>The board of the block, for reading (tests).</summary>
        public KanbanModel Board(int bi) { return doc.Blocks[bi].GetBoard(); }

        public void KanbanMoveCard(int bi, int fromCol, int fromIdx, int toCol, int toIdx) { KanbanEdit(bi, m => m.MoveCard(fromCol, fromIdx, toCol, toIdx)); }
        public void KanbanMoveColumn(int bi, int from, int to) { KanbanEdit(bi, m => m.MoveColumn(from, to)); }
        public void KanbanAddColumn(int bi, string name) { KanbanEdit(bi, m => m.Cols.Add(new KColumn { Name = name })); }
        public void KanbanRenameColumn(int bi, int col, string name) { KanbanEdit(bi, m => { if (col >= 0 && col < m.Cols.Count) m.Cols[col].Name = name; }); }
        public void KanbanAddCard(int bi, int col, string title) { KanbanEdit(bi, m => { if (col >= 0 && col < m.Cols.Count) m.Cols[col].Cards.Add(new KCard { Title = title }); }); }
        public void KanbanSetCard(int bi, int col, int idx, KCard c) { KanbanEdit(bi, m => { m.Cols[col].Cards[idx] = c; }); }
        public void KanbanDeleteCard(int bi, int col, int idx) { KanbanEdit(bi, m => { m.Cols[col].Cards.RemoveAt(idx); }); }

        /// <summary>Deletes a column; asks first when it has cards. Returns false if the user said no.</summary>
        public bool KanbanDeleteColumn(int bi, int col)
        {
            var m = doc.Blocks[bi].GetBoard();
            if (m == null || col < 0 || col >= m.Cols.Count) return false;
            int n = m.Cols[col].Cards.Count;
            if (n > 0 && !KanbanConfirm("Delete the column \"" + m.Cols[col].Name + "\" and its " + n + " card" + (n == 1 ? "" : "s") + "?")) return false;
            KanbanEdit(bi, mm => mm.Cols.RemoveAt(col));
            return true;
        }

        void KanbanOpenCard(int bi, int ci, int k)
        {
            var m = doc.Blocks[bi].GetBoard();
            if (m == null || ci >= m.Cols.Count || k >= m.Cols[ci].Cards.Count) return;
            using (var dlg = new KanbanCardDialog(m.Cols[ci].Cards[k], m.Cols[ci].Name))
            {
                if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
                if (dlg.Deleted) KanbanDeleteCard(bi, ci, k);
                else if (dlg.Result != null) KanbanSetCard(bi, ci, k, dlg.Result);
            }
        }

        void KanbanColumnMenu(int bi, int ci)
        {
            var lay = L(bi).Kan; var o = KOrigin(bi);
            var mn = lay.Cols[ci].Menu;
            var menu = Theme.Menu();
            menu.Items.Add("Rename", null, delegate { KanbanBeginRename(bi, ci); });
            menu.Items.Add("Add card", null, delegate { KanbanBeginAddCard(bi, ci); });
            menu.Items.Add(new ToolStripSeparator());
            Theme.MarkDanger(menu.Items.Add("Delete column", null, delegate { KanbanDeleteColumn(bi, ci); }));
            menu.Show(this, new Point(o.X + mn.X, o.Y + mn.Bottom + 2));
        }

        // ================= inline editor =================

        int kbKeepCol = -1;       // column of an "add card" editor
        int kbKeepRename = -1;    // column being renamed, or -2 when adding a column

        void KanbanOpenEditor(Block b, string text, bool keep, Func<KanbanLayout, Rectangle> rectFn, Action<string> commit, Font font)
        {
            KanbanCloseEditor(true);
            kbBlock = b; kbRect = rectFn; kbCommit = commit; kbKeep = keep;
            kbEdit = new TextBox { Text = text, Font = font, BorderStyle = BorderStyle.FixedSingle, BackColor = PageDark ? Blend(TextColor, PageColor, 0.84f) : Color.White, ForeColor = TextColor };
            kbEdit.KeyDown += KbKeyDown;
            kbEdit.Leave += delegate { KanbanCloseEditor(true); };
            Controls.Add(kbEdit);
            KanbanSyncEditor();
            kbEdit.Focus(); kbEdit.SelectAll();
            Invalidate();
        }

        void KbKeyDown(object s, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { e.Handled = e.SuppressKeyPress = true; KanbanCloseEditor(false); Focus(); }
            else if (e.KeyCode == Keys.Enter)
            {
                e.Handled = e.SuppressKeyPress = true;
                string t = kbEdit.Text.Trim();
                var commit = kbCommit; bool keep = kbKeep;
                if (t.Length > 0 && commit != null)
                {
                    if (keep) { kbEdit.Text = ""; commit(t); KanbanSyncEditor(); }
                    else { KanbanCloseEditor(false); commit(t); Focus(); }
                }
                else if (!keep) { KanbanCloseEditor(false); Focus(); }
            }
        }

        /// <summary>Closes the inline editor; with commit, non-empty text is applied first.</summary>
        public void KanbanCloseEditor(bool commit)
        {
            var tb = kbEdit; if (tb == null || kbClosing) return;
            kbClosing = true;
            try
            {
                string t = tb.Text.Trim(); var cb = kbCommit;
                kbEdit = null; kbBlock = null; kbRect = null; kbCommit = null; kbKeepCol = -1; kbKeepRename = -1;
                Controls.Remove(tb); tb.Dispose();
                if (commit && t.Length > 0 && cb != null) cb(t);
            }
            finally { kbClosing = false; }
            Invalidate();
        }

        /// <summary>Keeps the editor over its slot as the layout changes; closes it if the board is gone.</summary>
        void KanbanSyncEditor()
        {
            if (kbEdit == null) return;
            int bi = kbBlock == null ? -1 : doc.Blocks.IndexOf(kbBlock);
            if (bi < 0 || kbBlock.GetBoard() == null) { KanbanCloseEditor(false); return; }
            var lay = L(bi).Kan; if (lay == null) { KanbanCloseEditor(false); return; }
            Rectangle r;
            try { r = kbRect(lay); } catch (ArgumentOutOfRangeException) { KanbanCloseEditor(false); return; }
            var o = KOrigin(bi);
            kbEdit.Bounds = new Rectangle(o.X + r.X, o.Y + r.Y + Math.Max(0, (r.Height - kbEdit.PreferredHeight) / 2), r.Width, kbEdit.PreferredHeight);
        }

        void KanbanBeginAddCard(int bi, int col)
        {
            var b = doc.Blocks[bi];
            KanbanOpenEditor(b, "", true, lay => { var a = lay.Cols[col].AddCard; return new Rectangle(a.X + lay.S(2), a.Y, a.Width - lay.S(4), a.Height); }, t => KanbanAddCard(bi, col, t), GetFont(Family, BaseSize * 0.95f, FontStyle.Regular));
            kbKeepCol = col; kbKeepRename = -1;
            Invalidate();
        }

        void KanbanBeginAddColumn(int bi)
        {
            var b = doc.Blocks[bi];
            KanbanOpenEditor(b, "", false, lay => { var a = lay.AddCol; return new Rectangle(a.X + lay.S(8), a.Y, a.Width - lay.S(16), a.Height); }, t => KanbanAddColumn(bi, t), GetFont(Family, BaseSize * 0.95f, FontStyle.Regular));
            kbKeepRename = -2;
            Invalidate();
        }

        void KanbanBeginRename(int bi, int col)
        {
            var b = doc.Blocks[bi]; var m = b.GetBoard();
            if (m == null || col >= m.Cols.Count) return;
            string old = m.Cols[col].Name;
            KanbanOpenEditor(b, old, false, lay => { var n = lay.Cols[col].Name; return new Rectangle(n.X - lay.S(4), n.Y + lay.S(4), n.Width, n.Height - lay.S(8)); }, t => { if (t != old) KanbanRenameColumn(bi, col, t); }, KBold);
            kbKeepRename = col;
            Invalidate();
        }

        // ================= inserting =================

        /// <summary>Adds a board (To do / Doing / Done) at the caret, in place of an empty line.</summary>
        public void InsertBoard()
        {
            if (readOnly) return;
            DeactivateDrawing(); KanbanCloseEditor(true);
            Checkpoint(null);
            DeleteSelection();
            var nb = Block.NewBoard(null);
            int at;
            if (Cur.Kind == BlockKind.Paragraph && Cur.Text.Length == 0) { at = caret.Block; doc.Blocks[at] = nb; }
            else { at = caret.Block + 1; doc.Blocks.Insert(at, nb); }
            if (at + 1 >= doc.Blocks.Count || doc.Blocks[at + 1].IsAtom) doc.Blocks.Insert(at + 1, Block.Of(BlockKind.Paragraph, ""));
            caret = anchor = new DocPos(at, 0); typing = null;
            Edited();
            Focus();
        }

        void DisposeKanban() { KanbanCloseEditor(false); }
    }
}
