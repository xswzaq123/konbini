using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Konbini.Notes
{
    /// <summary>A caret position: block index and character offset in that block's text.</summary>
    public struct DocPos : IComparable<DocPos>
    {
        public int Block, Offset;
        public DocPos(int b, int o) { Block = b; Offset = o; }
        public int CompareTo(DocPos o) { return Block != o.Block ? Block.CompareTo(o.Block) : Offset.CompareTo(o.Offset); }
        public static bool operator ==(DocPos a, DocPos b) { return a.Block == b.Block && a.Offset == b.Offset; }
        public static bool operator !=(DocPos a, DocPos b) { return !(a == b); }
        public override bool Equals(object o) { return o is DocPos && (DocPos)o == this; }
        public override int GetHashCode() { return Block * 100003 + Offset; }
    }

    /// <summary>The note editor: one self-drawn control that shows the note formatted (no raw Markdown) and edits it in
    /// place. Markdown typed at the start of a line or around words turns into formatting, Obsidian-style. Text is drawn
    /// with GDI (TextRenderer), which is crisp. Only blocks in view are painted; each block's layout is cached until it
    /// changes. Undo keeps whole-document snapshots (notes are small), with typing grouped into one step.</summary>
    public partial class DocView : ScrollableControl
    {
        NoteDoc doc = new NoteDoc { Blocks = { Block.Of(BlockKind.Paragraph, "") } };
        DocPos caret, anchor;
        int stickyX = -1;                 // the x up/down movement tries to keep
        TextStyle typing;                 // style for the next typed text when toggled with no selection
        bool caretOn = true, readOnly;
        readonly Timer blink = new Timer { Interval = 530 };
        readonly Dictionary<Block, BlockLayout> layouts = new Dictionary<Block, BlockLayout>();
        int layoutWidth = -1;
        readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();

        // undo
        class Snap
        {
            public NoteDoc Doc; public DocPos Caret, Anchor;
            long chars = -1;
            /// <summary>Total text held by this snapshot (blocks' text and data), the measure for the undo memory cap.</summary>
            public long Chars { get { if (chars < 0) { long n = 0; foreach (var b in Doc.Blocks) { n += b.Text == null ? 0 : b.Text.Length; n += b.Data == null ? 0 : b.Data.Length; } chars = n + 1; } return chars; } }
        }
        const long MaxUndoChars = 20 * 1000 * 1000;   // across all snapshots: a huge note can't hold 300 copies of itself

        void TrimUndo()
        {
            if (undo.Count > MaxUndo) undo.RemoveAt(0);
            long total = 0; foreach (var sn in undo) total += sn.Chars;
            while (undo.Count > 1 && total > MaxUndoChars) { total -= undo[0].Chars; undo.RemoveAt(0); }
        }
        readonly List<Snap> undo = new List<Snap>(), redo = new List<Snap>();
        string lastEditKind; DateTime lastEditAt;
        const int MaxUndo = 300;

        public event EventHandler Changed, SelectionChanged;
        /// <summary>A link was opened (Ctrl+click, or click on a wiki link): "[[Note]]" or a URL.</summary>
        public event Action<string> LinkClicked;

        const int PadX = 48, PadTop = 28, PadBottom = 120, MaxText = 780;

        public DocView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            AutoScroll = true;
            Cursor = Cursors.IBeam;
            blink.Tick += delegate { caretOn = !caretOn; InvalidateCaret(); };
            TabStop = true;
        }

        // ================= document =================

        public NoteDoc Document
        {
            get { return doc; }
            set
            {
                doc = value ?? new NoteDoc();
                if (doc.Blocks.Count == 0) doc.Blocks.Add(Block.Of(BlockKind.Paragraph, ""));
                canvas = null; KanbanCloseEditor(false); KanbanCancelDrag();
                layouts.Clear(); undo.Clear(); redo.Clear(); lastEditKind = null; BlocksReset();
                caret = anchor = new DocPos(0, 0); typing = null;
                ClearFonts(); spaceW.Clear();
                Relayout(); AutoScrollPosition = Point.Empty;
                Invalidate(); FireSelection();
            }
        }

        public bool ReadOnly { get { return readOnly; } set { readOnly = value; } }
        public DocPos Caret { get { return caret; } }
        public bool HasSelection { get { return caret != anchor; } }
        DocPos SelStart { get { return caret.CompareTo(anchor) < 0 ? caret : anchor; } }
        DocPos SelEnd { get { return caret.CompareTo(anchor) < 0 ? anchor : caret; } }
        Block Cur { get { return doc.Blocks[caret.Block]; } }

        /// <summary>The kind of the block with the caret.</summary>
        public BlockKind CurrentKind { get { return Cur.Kind; } }

        /// <summary>The style at the caret (or of the selection's first character), for the toolbar.</summary>
        public TextStyle CurrentStyle
        {
            get
            {
                if (typing != null && !HasSelection) return typing;   // a selection shows its own style
                var b = doc.Blocks[SelStart.Block];
                if (!b.IsText || b.Styles.Count == 0) return TextStyle.Plain;
                int i = HasSelection ? SelStart.Offset : Math.Max(0, caret.Offset - 1);
                return b.Styles[Math.Min(i, b.Styles.Count - 1)];
            }
        }

        // ================= fonts and layout =================

        Color TextColor { get { return doc.Style.Text ?? Theme.Text; } }
        Color PageColor { get { return doc.Style.Background ?? Theme.Card; } }
        Color AccentColor { get { return doc.Style.Accent ?? Theme.Accent; } }
        float BaseSize { get { return doc.Style.Size > 0 ? doc.Style.Size : Theme.Pt(11f); } }
        string Family { get { return doc.Style.Font != "" ? doc.Style.Font : "Segoe UI"; } }

        void ClearFonts() { foreach (var f in fonts.Values) f.Dispose(); fonts.Clear(); }

        Font GetFont(string family, float size, FontStyle fs)
        {
            string key = family + "|" + size + "|" + (int)fs;
            Font f;
            if (!fonts.TryGetValue(key, out f))
            {
                try { f = new Font(family, size, fs); } catch (ArgumentException) { f = new Font("Segoe UI", size, fs); }
                fonts[key] = f;
            }
            return f;
        }

        float SizeFor(BlockKind k)
        {
            switch (k)
            {
                case BlockKind.Heading1: return BaseSize * 2.0f;
                case BlockKind.Heading2: return BaseSize * 1.6f;
                case BlockKind.Heading3: return BaseSize * 1.3f;
                default: return BaseSize;
            }
        }

        Font FontFor(Block b, TextStyle st)
        {
            if (b.Kind == BlockKind.Code || b.Kind == BlockKind.Raw) return GetFont("Consolas", BaseSize * 0.95f, FontStyle.Regular);
            if (st.Code) return GetFont("Consolas", SizeFor(b.Kind) * 0.92f, FontStyle.Regular);
            var fs = FontStyle.Regular;
            bool heading = b.Kind == BlockKind.Heading1 || b.Kind == BlockKind.Heading2 || b.Kind == BlockKind.Heading3;
            if (st.Bold || heading) fs |= FontStyle.Bold;
            if (st.Italic) fs |= FontStyle.Italic;
            if (st.Strike || (b.Kind == BlockKind.Todo && b.Checked)) fs |= FontStyle.Strikeout;
            if (st.Link != null) fs |= FontStyle.Underline;
            return GetFont(heading && !st.Bold ? Family : Family, SizeFor(b.Kind), fs);
        }

        const TextFormatFlags MeasureFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping;

        // Measuring without a device context adds ~9 px of padding even with NoPadding, so measure on a bitmap's DC.
        static readonly Bitmap measureBmp = new Bitmap(1, 1);
        static readonly Graphics mg = Graphics.FromImage(measureBmp);

        int Measure(string s, Font f)
        {
            if (s.Length == 0) return 0;
            // trailing spaces aren't measured by GDI; measure them through a stand-in
            int trail = s.Length - s.TrimEnd(' ').Length;
            int w = s.Length > trail ? TextRenderer.MeasureText(mg, s.Substring(0, s.Length - trail), f, new Size(int.MaxValue, int.MaxValue), MeasureFlags).Width : 0;
            if (trail > 0) w += trail * SpaceWidth(f);
            return w;
        }

        readonly Dictionary<Font, int> spaceW = new Dictionary<Font, int>();
        int SpaceWidth(Font f)
        {
            int w;
            if (!spaceW.TryGetValue(f, out w))
                spaceW[f] = w = Math.Max(1, TextRenderer.MeasureText(mg, "a a", f, Size.Empty, MeasureFlags).Width - TextRenderer.MeasureText(mg, "aa", f, Size.Empty, MeasureFlags).Width);
            return w;
        }

        class Piece { public int Start, End, X, W; public Font Font; public TextStyle Style; }
        class Line { public int Start, End, Y, H, Ascent; public List<Piece> Pieces = new List<Piece>(); }
        class BlockLayout { public KanbanLayout Kan; public int Version, Width, Height, Top, TextX, SpaceAbove; public List<Line> Lines = new List<Line>(); public Block Block; }

        bool SoleBoard { get { return doc != null && doc.Blocks.Count == 1 && doc.Blocks[0].Kind == BlockKind.Kanban; } }
        int TextWidth { get { return SoleBoard ? Math.Max(120, ClientSize.Width - 24) : Math.Max(120, Math.Min(MaxText, ClientSize.Width - PadX * 2)); } }
        int Left0 { get { return SoleBoard ? 12 : Math.Max(PadX, (ClientSize.Width - TextWidth) / 2); } }

        int IndentPx(Block b)
        {
            int marker = b.IsList ? 26 : b.Kind == BlockKind.Quote ? 18 : b.Kind == BlockKind.Code || b.Kind == BlockKind.Raw ? 14 : 0;
            return b.Indent * 24 + marker;
        }

        int SpaceAboveFor(Block b, int index)
        {
            if (index == 0) return 0;
            var prev = doc.Blocks[index - 1];
            if (b.Kind == BlockKind.Heading1) return (int)(BaseSize * 1.9);
            if (b.Kind == BlockKind.Heading2) return (int)(BaseSize * 1.6);
            if (b.Kind == BlockKind.Heading3) return (int)(BaseSize * 1.3);
            if (b.IsList && prev.IsList) return (int)(BaseSize * 0.35);
            return (int)(BaseSize * 0.85);
        }

        int Ascent(Font f)
        {
            var ff = f.FontFamily;
            return (int)Math.Round(f.Size * ff.GetCellAscent(f.Style) / ff.GetEmHeight(f.Style) * 96f / 72f);
        }

        BlockLayout LayoutBlock(Block b, int index)
        {
            BlockLayout L;
            int width = TextWidth;
            if (layouts.TryGetValue(b, out L) && L.Version == b.Version && L.Width == width && L.Block == b) { L.SpaceAbove = SpaceAboveFor(b, index); return L; }
            L = new BlockLayout { Version = b.Version, Width = width, Block = b, TextX = IndentPx(b), SpaceAbove = SpaceAboveFor(b, index) };
            int avail = Math.Max(40, width - L.TextX - (b.Kind == BlockKind.Code || b.Kind == BlockKind.Raw ? 14 : 0));
            if (b.Kind == BlockKind.Drawing)
            {
                var dm = b.GetModel(); int dh = dm != null ? dm.Height : 96;
                L.Lines.Add(new Line { Start = 0, End = 0, Y = 0, H = dh, Ascent = 0 });
                L.Height = dh;
            }
            else if (b.Kind == BlockKind.Kanban)
            {
                L.Kan = BuildKanban(b, width);
                L.Lines.Add(new Line { Start = 0, End = 0, Y = 0, H = L.Kan.Height, Ascent = 0 });
                L.Height = L.Kan.Height;
            }
            else if (b.Kind == BlockKind.Html)
            {
                int hh = HtmlLay(b, width).Height;
                L.Lines.Add(new Line { Start = 0, End = 0, Y = 0, H = hh, Ascent = 0 });
                L.Height = hh;
            }
            else if (b.Kind == BlockKind.Divider)
            {
                L.Lines.Add(new Line { Start = 0, End = 0, Y = 0, H = (int)(BaseSize * 2.2), Ascent = 0 });
                L.Height = L.Lines[0].H;
            }
            else
            {
                // segments: split at style changes, after spaces, and at line breaks
                var segs = new List<Piece>();
                string t = b.Text;
                int i = 0;
                while (i < t.Length)
                {
                    var st = b.IsText && i < b.Styles.Count ? b.Styles[i] : TextStyle.Plain;
                    if (t[i] == '\n') { segs.Add(new Piece { Start = i, End = i + 1, Style = st, Font = FontFor(b, st) }); i++; continue; }
                    int j = i;
                    while (j < t.Length && t[j] != '\n' && (b.IsText && j < b.Styles.Count ? b.Styles[j] : TextStyle.Plain).Equals(st) && !(j > i && t[j - 1] == ' ' && t[j] != ' ')) j++;
                    segs.Add(new Piece { Start = i, End = j, Style = st, Font = FontFor(b, st) });
                    i = j;
                }
                var line = new Line { Start = 0 };
                int x = 0;
                Action<int> close = end =>
                {
                    line.End = end;
                    var f0 = FontFor(b, TextStyle.Plain);
                    int asc = Ascent(f0), h = f0.Height;
                    foreach (var p in line.Pieces) { asc = Math.Max(asc, Ascent(p.Font)); h = Math.Max(h, p.Font.Height); }
                    line.Ascent = asc;
                    bool heading = b.Kind == BlockKind.Heading1 || b.Kind == BlockKind.Heading2 || b.Kind == BlockKind.Heading3;
                    line.H = (int)Math.Ceiling(h * (b.Kind == BlockKind.Code || b.Kind == BlockKind.Raw ? 1.2 : heading ? 1.2 : 1.45));
                    L.Lines.Add(line);
                };
                foreach (var sg in segs)
                {
                    if (t[sg.Start] == '\n')
                    {
                        close(sg.Start); line = new Line { Start = sg.End }; x = 0; continue;
                    }
                    int w = Measure(t.Substring(sg.Start, sg.End - sg.Start), sg.Font);
                    string visible = t.Substring(sg.Start, sg.End - sg.Start).TrimEnd(' ');
                    int wVisible = visible.Length == sg.End - sg.Start ? w : Measure(visible, sg.Font);
                    if (x + wVisible > avail && line.Pieces.Count > 0)
                    {
                        // break before this segment, at the last space boundary on the line
                        int k = line.Pieces.Count;
                        while (k > 0 && t[line.Pieces[k - 1].End - 1] != ' ') k--;
                        if (k > 0)
                        {
                            var carry = line.Pieces.GetRange(k, line.Pieces.Count - k);
                            line.Pieces.RemoveRange(k, line.Pieces.Count - k);
                            close(line.Pieces[k - 1].End);
                            line = new Line { Start = carry.Count > 0 ? carry[0].Start : sg.Start }; x = 0;
                            foreach (var c in carry) { c.X = x; line.Pieces.Add(c); x += c.W; }
                        }
                    }
                    if (wVisible > avail && x == 0)
                    {
                        // a single word wider than the line: split it by characters
                        int s = sg.Start;
                        while (s < sg.End)
                        {
                            int e = s + 1;
                            while (e < sg.End && Measure(t.Substring(s, e - s + 1), sg.Font) <= avail - x) e++;
                            var p = new Piece { Start = s, End = e, Style = sg.Style, Font = sg.Font, X = x, W = Measure(t.Substring(s, e - s), sg.Font) };
                            line.Pieces.Add(p); x += p.W;
                            if (e < sg.End) { close(e); line = new Line { Start = e }; x = 0; }
                            s = e;
                        }
                        continue;
                    }
                    sg.X = x; sg.W = w; line.Pieces.Add(sg); x += w;
                }
                close(t.Length);
                int y = 0;
                foreach (var ln in L.Lines) { ln.Y = y; y += ln.H; }
                L.Height = y + (b.Kind == BlockKind.Code || b.Kind == BlockKind.Raw ? 20 : 0);
                if (b.Kind == BlockKind.Code || b.Kind == BlockKind.Raw) foreach (var ln in L.Lines) ln.Y += 10;
            }
            layouts[b] = L;
            return L;
        }

        int totalHeight;

        /// <summary>Lays out every block (cheap for unchanged ones) and sets the scroll size.</summary>
        void Relayout()
        {
            if (TextWidth != layoutWidth) { layoutWidth = TextWidth; }
            int y = PadTop;
            for (int i = 0; i < doc.Blocks.Count; i++)
            {
                var L = LayoutBlock(doc.Blocks[i], i);
                y += L.SpaceAbove; L.Top = y; y += L.Height;
            }
            // Every block has exactly one layout unless some block was removed: only then look for stale entries (this runs on every paint).
            if (layouts.Count != doc.Blocks.Count)
            {
                var live = new HashSet<Block>(doc.Blocks);
                foreach (var dead in layouts.Keys.Where(k => !live.Contains(k)).ToList()) layouts.Remove(dead);
            }
            totalHeight = y + PadBottom;
            var want = new Size(0, totalHeight);
            if (AutoScrollMinSize != want) AutoScrollMinSize = want;
        }

        BlockLayout L(int i) { return LayoutBlock(doc.Blocks[i], i); }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); Invalidate(); }

        // x of a character offset inside a laid-out line (relative to the block's text x)
        int XAt(Block b, Line ln, int offset)
        {
            foreach (var p in ln.Pieces)
                if (offset >= p.Start && offset <= p.End)
                    return p.X + Measure(b.Text.Substring(p.Start, offset - p.Start), p.Font);
            return ln.Pieces.Count > 0 ? ln.Pieces[ln.Pieces.Count - 1].X + ln.Pieces[ln.Pieces.Count - 1].W : 0;
        }

        int LineIndexOf(BlockLayout L, int offset)
        {
            for (int i = 0; i < L.Lines.Count; i++)
            {
                var ln = L.Lines[i];
                if (offset < ln.End || (offset == ln.End && (i == L.Lines.Count - 1 || L.Lines[i + 1].Start > offset))) return i;
                if (offset == ln.End && i + 1 < L.Lines.Count && L.Lines[i + 1].Start == offset) return i + 1;
            }
            return L.Lines.Count - 1;
        }

        int OffsetAtX(Block b, Line ln, int x)
        {
            int best = ln.Start, bestD = int.MaxValue;
            for (int o = ln.Start; o <= ln.End; o++)
            {
                if (o < b.Text.Length && o == ln.End && b.Text[o - (o > 0 ? 1 : 0)] == '\n') { }
                int d = Math.Abs(XAt(b, ln, o) - x);
                if (d < bestD) { bestD = d; best = o; }
                else if (d > bestD) break;
            }
            // don't land after a soft line break's newline
            if (best > ln.Start && best <= b.Text.Length && best == ln.End && best - 1 < b.Text.Length && best > 0 && b.Text[best - 1] == '\n') best--;
            return best;
        }

        Point ScrollPos { get { return AutoScrollPosition; } }

        /// <summary>Caret rectangle in client coordinates.</summary>
        Rectangle CaretRect(DocPos p)
        {
            var b = doc.Blocks[p.Block]; var bl = L(p.Block);
            int li = LineIndexOf(bl, p.Offset); var ln = bl.Lines[li];
            int x = Left0 + bl.TextX + XAt(b, ln, p.Offset) + (b.Kind == BlockKind.Code || b.Kind == BlockKind.Raw ? 10 : 0);
            int y = bl.Top + ln.Y + ScrollPos.Y;
            var f = FontFor(b, TextStyle.Plain);
            int h = Math.Min(ln.H, f.Height + 4);
            return new Rectangle(x, y + ln.Ascent - Ascent(f) + (ln.H - ln.Ascent > 0 ? 0 : 0) + (ln.H - h) / 2 - (ln.H - h) / 2, 2, h);
        }

        DocPos HitTest(Point client)
        {
            int y = client.Y - ScrollPos.Y;
            int bi = doc.Blocks.Count - 1;
            for (int i = 0; i < doc.Blocks.Count; i++)
            {
                var bl = L(i);
                if (y < bl.Top + bl.Height + (i + 1 < doc.Blocks.Count ? L(i + 1).SpaceAbove / 2 : 1000)) { bi = i; break; }
            }
            var b = doc.Blocks[bi]; var lay = L(bi);
            int ly = y - lay.Top;
            var line = lay.Lines.LastOrDefault(l => ly >= l.Y) ?? lay.Lines[0];
            int x = client.X - Left0 - lay.TextX - (b.Kind == BlockKind.Code || b.Kind == BlockKind.Raw ? 10 : 0);
            return new DocPos(bi, OffsetAtX(b, line, x));
        }

        // ================= painting =================

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(PageColor);
            Relayout();
            KanbanSyncEditor();
            int sy = ScrollPos.Y, x0 = Left0;
            int number = 0;
            var sel0 = SelStart; var sel1 = SelEnd;
            Color selColor = Theme.IsDark ? Color.FromArgb(60, 100, 170) : Color.FromArgb(185, 210, 250);
            for (int i = 0; i < doc.Blocks.Count; i++)
            {
                var b = doc.Blocks[i]; var bl = L(i);
                number = b.Kind == BlockKind.Numbered ? (i > 0 && doc.Blocks[i - 1].Kind == BlockKind.Numbered && doc.Blocks[i - 1].Indent == b.Indent ? number + 1 : 1) : (b.Kind == BlockKind.Numbered ? 1 : 0);
                int top = bl.Top + sy;
                if (top > ClientSize.Height || top + bl.Height < -40) continue;
                int tx = x0 + bl.TextX;
                if (b.Kind == BlockKind.Kanban)
                {
                    PaintKanban(g, b, bl, new Point(x0, top));
                    if (HasSelection && i >= sel0.Block && i <= sel1.Block && !(i == sel1.Block && sel1.Offset == 0 && sel0.Block != sel1.Block))
                        using (var sb = new SolidBrush(Color.FromArgb(70, selColor))) g.FillRectangle(sb, x0, top, TextWidth, bl.Height);
                    continue;
                }
                if (b.Kind == BlockKind.Drawing)
                {
                    PaintDrawing(g, b, new Rectangle(x0, top, TextWidth, bl.Height));
                    if (HasSelection && i >= sel0.Block && i <= sel1.Block && !(i == sel1.Block && sel1.Offset == 0 && sel0.Block != sel1.Block))
                        using (var sb = new SolidBrush(Color.FromArgb(70, selColor))) g.FillRectangle(sb, x0, top, TextWidth, bl.Height);
                    continue;
                }
                if (b.Kind == BlockKind.Html)
                {
                    PaintHtml(g, b, new Rectangle(x0, top, TextWidth, bl.Height), i == caret.Block && !HasSelection);
                    if (HasSelection && i >= sel0.Block && i <= sel1.Block && !(i == sel1.Block && sel1.Offset == 0 && sel0.Block != sel1.Block))
                        using (var sb = new SolidBrush(Color.FromArgb(70, selColor))) g.FillRectangle(sb, x0, top, TextWidth, bl.Height);
                    continue;
                }
                // block decorations
                if (b.Kind == BlockKind.Divider)
                {
                    using (var p = new Pen(Blend(TextColor, PageColor, 0.8f))) g.DrawLine(p, x0, top + bl.Height / 2, x0 + TextWidth, top + bl.Height / 2);
                    if (HasSelection && i >= sel0.Block && i <= sel1.Block && !(i == sel1.Block && sel1.Offset == 0 && sel0.Block != sel1.Block))
                        using (var sb = new SolidBrush(Color.FromArgb(90, selColor))) g.FillRectangle(sb, x0, top, TextWidth, bl.Height);
                    continue;
                }
                if (b.Kind == BlockKind.Code || b.Kind == BlockKind.Raw)
                {
                    var r = new Rectangle(x0 + b.Indent * 24, top, TextWidth - b.Indent * 24, bl.Height);
                    using (var path = Theme.RoundRect(r, 6))
                    {
                        using (var br = new SolidBrush(Blend(TextColor, PageColor, 0.93f))) g.FillPath(br, path);
                        if (b.Kind == BlockKind.Raw) using (var p = new Pen(Blend(TextColor, PageColor, 0.8f)) { DashStyle = DashStyle.Dash }) g.DrawPath(p, path);
                    }
                    string tag = b.Kind == BlockKind.Raw ? (b.Lang.Length > 0 ? b.Lang : "markdown") : b.Lang;
                    if (tag.Length > 0) TextRenderer.DrawText(g, tag, Theme.Small, new Point(r.Right - 8 - TextRenderer.MeasureText(tag, Theme.Small).Width, top + 4), Blend(TextColor, PageColor, 0.5f), TextFormatFlags.NoPrefix);
                    tx += 10;
                }
                if (b.Kind == BlockKind.Quote)
                    using (var br = new SolidBrush(AccentColor)) g.FillRectangle(br, x0 + b.Indent * 24 + 2, top + 2, 3, bl.Height - 4);
                if (b.IsList && bl.Lines.Count > 0)
                {
                    var ln0 = bl.Lines[0]; var f0 = FontFor(b, TextStyle.Plain);
                    int mx = x0 + b.Indent * 24, my = top + ln0.Y + (ln0.H - LineContentHeight(ln0)) / 2;
                    if (b.Kind == BlockKind.Bullet)
                    {
                        int d = Math.Max(5, (int)(BaseSize * 0.5)), cy = my + ln0.Ascent - (int)(Ascent(f0) * 0.35);
                        using (var br = new SolidBrush(Blend(TextColor, PageColor, 0.25f))) { g.SmoothingMode = SmoothingMode.AntiAlias; if (b.Indent % 2 == 0) g.FillEllipse(br, mx + 8, cy - d / 2, d, d); else using (var p = new Pen(br, 1.4f)) g.DrawEllipse(p, mx + 8, cy - d / 2, d, d); g.SmoothingMode = SmoothingMode.Default; }
                    }
                    else if (b.Kind == BlockKind.Numbered)
                    {
                        string n = number + ".";
                        TextRenderer.DrawText(g, n, f0, new Point(mx + 22 - Measure(n, f0), my + ln0.Ascent - Ascent(f0)), Blend(TextColor, PageColor, 0.25f), MeasureFlags);
                    }
                    else
                    {
                        int s = (int)(BaseSize * 1.3), cy = my + ln0.Ascent - (int)(Ascent(f0) * 0.4);
                        var box = new Rectangle(mx + 3, cy - s / 2, s, s);
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        using (var path = Theme.RoundRect(box, 4))
                        {
                            if (b.Checked) using (var br = new SolidBrush(AccentColor)) g.FillPath(br, path);
                            else using (var p = new Pen(Blend(TextColor, PageColor, 0.45f), 1.4f)) g.DrawPath(p, path);
                        }
                        if (b.Checked) using (var p = new Pen(Color.White, 1.8f)) g.DrawLines(p, new[] { new PointF(box.X + s * 0.22f, box.Y + s * 0.52f), new PointF(box.X + s * 0.42f, box.Y + s * 0.72f), new PointF(box.X + s * 0.78f, box.Y + s * 0.3f) });
                        g.SmoothingMode = SmoothingMode.Default;
                    }
                }
                // text, line by line
                foreach (var ln in bl.Lines)
                {
                    int ly = top + ln.Y;
                    if (ly > ClientSize.Height || ly + ln.H < 0) continue;
                    // selection behind the text
                    if (HasSelection && i >= sel0.Block && i <= sel1.Block)
                    {
                        int a = i == sel0.Block ? Math.Max(sel0.Offset, ln.Start) : ln.Start;
                        int z = i == sel1.Block ? Math.Min(sel1.Offset, ln.End) : ln.End;
                        bool toEnd = i < sel1.Block && ln == bl.Lines[bl.Lines.Count - 1];
                        if (z > a || toEnd)
                        {
                            int xa = tx + XAt(b, ln, a), xz = tx + XAt(b, ln, Math.Max(a, z)) + (toEnd ? SpaceWidth(FontFor(b, TextStyle.Plain)) : 0);
                            using (var br = new SolidBrush(selColor)) g.FillRectangle(br, xa, ly, Math.Max(2, xz - xa), ln.H);
                        }
                    }
                    foreach (var p in ln.Pieces)
                    {
                        string s = b.Text.Substring(p.Start, p.End - p.Start);
                        int py = ly + ln.Ascent - Ascent(p.Font) + (ln.H - ln.Ascent - (p.Font.Height - Ascent(p.Font))) / 2 - (ln.H - ln.Ascent - (p.Font.Height - Ascent(p.Font))) / 2;
                        py = ly + ln.Ascent - Ascent(p.Font) + (ln.H - p.Font.Height) / 2 - (ln.Ascent - Ascent(p.Font)) / 2 * 0;
                        py = ly + (ln.H - LineContentHeight(ln)) / 2 + ln.Ascent - Ascent(p.Font);
                        var st = p.Style;
                        if (st.Back.HasValue || st.Code)
                        {
                            var bg = st.Back ?? Blend(TextColor, PageColor, 0.9f);
                            int w = Measure(s.TrimEnd(' '), p.Font);
                            using (var br = new SolidBrush(st.Back.HasValue && Theme.IsDark && !doc.Style.Background.HasValue ? Color.FromArgb(200, bg) : bg))
                                g.FillRectangle(br, tx + p.X - (st.Code ? 2 : 1), py, w + (st.Code ? 4 : 2), p.Font.Height);
                        }
                        Color fc = st.Fore ?? (st.Link != null ? AccentColor : (b.Kind == BlockKind.Todo && b.Checked ? Blend(TextColor, PageColor, 0.5f) : TextColor));
                        if (st.Back.HasValue && !st.Fore.HasValue) fc = Contrast(st.Back.Value);   // stay readable on a highlight
                        TextRenderer.DrawText(g, s, p.Font, new Point(tx + p.X, py), fc, MeasureFlags);
                    }
                }
                // empty first line placeholder
                if (b.Text.Length == 0 && i == caret.Block && doc.Blocks.Count == 1 && Focused)
                    TextRenderer.DrawText(g, "Start writing… type # for a heading, - for a list, [] for a to-do", FontFor(b, TextStyle.Plain), new Point(tx, top + bl.Lines[0].Y + (bl.Lines[0].H - FontFor(b, TextStyle.Plain).Height) / 2), Blend(TextColor, PageColor, 0.6f), MeasureFlags);
            }
            if (Focused && caretOn && !HasSelection && !readOnly && !Cur.IsAtom)
            {
                var r = CaretRect(caret);
                using (var br = new SolidBrush(TextColor)) g.FillRectangle(br, r);
            }
            else if (Focused && caretOn && Cur.Kind == BlockKind.Divider)
            {
                var bl = L(caret.Block);
                using (var p = new Pen(AccentColor, 2)) g.DrawLine(p, x0, bl.Top + sy + bl.Height / 2 + 3, x0 + 40, bl.Top + sy + bl.Height / 2 + 3);
            }
            PaintBlockExtras(g);
        }

        int LineContentHeight(Line ln)
        {
            int h = 0; foreach (var p in ln.Pieces) h = Math.Max(h, p.Font.Height);
            return h == 0 ? ln.H : Math.Min(ln.H, h);
        }

        static Color Blend(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        static Color Contrast(Color bg)
        {
            double l = 0.2126 * bg.R + 0.7152 * bg.G + 0.0722 * bg.B;
            return l > 140 ? Color.FromArgb(17, 24, 39) : Color.White;
        }

        void InvalidateCaret()
        {
            if (doc.Blocks.Count == 0) return;
            var r = CaretRect(caret); r.Inflate(4, 4);
            Invalidate(r);
        }

        void ResetBlink() { caretOn = true; blink.Stop(); if (Focused) blink.Start(); }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); ResetBlink(); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); blink.Stop(); Invalidate(); }

        void EnsureCaretVisible()
        {
            var r = CaretRect(caret);
            int top = -ScrollPos.Y;
            if (r.Top < 8) AutoScrollPosition = new Point(0, Math.Max(0, top + r.Top - 40));
            else if (r.Bottom > ClientSize.Height - 8) AutoScrollPosition = new Point(0, top + r.Bottom - ClientSize.Height + 60);
        }

        // ================= undo =================

        void Checkpoint(string kind)
        {
            bool group = kind != null && kind == lastEditKind && (DateTime.Now - lastEditAt).TotalMilliseconds < 1200 && !HasSelection;
            lastEditKind = kind; lastEditAt = DateTime.Now;
            if (group) return;
            undo.Add(new Snap { Doc = doc.Clone(), Caret = caret, Anchor = anchor });
            TrimUndo();
            redo.Clear();
        }

        public bool CanUndo { get { return undo.Count > 0; } }
        public bool CanRedo { get { return redo.Count > 0; } }

        public void Undo() { Swap(undo, redo); }
        public void Redo() { Swap(redo, undo); }

        void Swap(List<Snap> from, List<Snap> to)
        {
            if (from.Count == 0) return;
            to.Add(new Snap { Doc = doc.Clone(), Caret = caret, Anchor = anchor });
            var s = from[from.Count - 1]; from.RemoveAt(from.Count - 1);
            canvas = null; KanbanCloseEditor(false); KanbanCancelDrag();
            doc = s.Doc; caret = Clamp(s.Caret); anchor = Clamp(s.Anchor);
            lastEditKind = null; layouts.Clear(); typing = null;
            Edited(false);
        }

        DocPos Clamp(DocPos p)
        {
            int b = Math.Max(0, Math.Min(doc.Blocks.Count - 1, p.Block));
            return new DocPos(b, Math.Max(0, Math.Min(doc.Blocks[b].Text.Length, p.Offset)));
        }

        void Edited(bool scroll = true)
        {
            Relayout();
            if (scroll) EnsureCaretVisible();
            ResetBlink();
            Invalidate();
            var h = Changed; if (h != null) h(this, EventArgs.Empty);
            FireSelection();
        }

        void FireSelection() { var h = SelectionChanged; if (h != null) h(this, EventArgs.Empty); }

        // ================= editing primitives =================

        /// <summary>Deletes the selection, leaving the caret where it was. False if there was none.</summary>
        bool DeleteSelection()
        {
            if (!HasSelection) return false;
            var a = SelStart; var z = SelEnd;
            var first = doc.Blocks[a.Block];
            if (a.Block == z.Block) first.Remove(a.Offset, z.Offset - a.Offset);
            else
            {
                var last = doc.Blocks[z.Block];
                if (first.IsAtom) { first = ConvertDivider(a.Block); }
                first.Remove(a.Offset, first.Text.Length - a.Offset);
                if (!last.IsAtom) AppendFrom(first, last, z.Offset);
                doc.Blocks.RemoveRange(a.Block + 1, z.Block - a.Block);
            }
            caret = anchor = a;
            return true;
        }

        Block ConvertDivider(int i)
        {
            var nb = Block.Of(BlockKind.Paragraph, "");
            doc.Blocks[i] = nb; return nb;
        }

        // appends the tail of src (from offset) to dst, keeping styles when both are text blocks
        static void AppendFrom(Block dst, Block src, int offset)
        {
            string tail = src.Text.Substring(Math.Min(offset, src.Text.Length));
            int at = dst.Text.Length;
            dst.Text += tail;
            if (dst.IsText)
                for (int k = 0; k < tail.Length; k++)
                    dst.Styles.Insert(at + k, src.IsText && offset + k < src.Styles.Count ? src.Styles[offset + k] : TextStyle.Plain);
            dst.Touch();
        }

        TextStyle StyleForInsert()
        {
            if (typing != null) return typing;
            var b = Cur;
            if (!b.IsText || b.Styles.Count == 0) return TextStyle.Plain;
            int i = caret.Offset > 0 ? caret.Offset - 1 : 0;
            var s = b.Styles[Math.Min(i, b.Styles.Count - 1)];
            // links and inline code don't stretch when typing at their end
            if (caret.Offset > 0 && (s.Link != null || s.Code) && (caret.Offset >= b.Styles.Count || !b.Styles[caret.Offset].Equals(s))) s = s.WithLink(null).WithCode(false);
            return s;
        }

        /// <summary>Types text at the caret, replacing any selection.</summary>
        public void InsertText(string s)
        {
            if (readOnly || string.IsNullOrEmpty(s)) return;
            DeactivateDrawing();
            Checkpoint(s.Length == 1 && s != " " ? "type" : s == " " ? "type" : "paste");
            DeleteSelection();
            if (Cur.IsAtom)
            {   // typing on a divider starts a paragraph after it
                doc.Blocks.Insert(caret.Block + 1, Block.Of(BlockKind.Paragraph, ""));
                caret = anchor = new DocPos(caret.Block + 1, 0);
            }
            var st = StyleForInsert();
            Cur.Insert(caret.Offset, s, st);
            caret = anchor = new DocPos(caret.Block, caret.Offset + s.Length);
            if (s.Length == 1) AutoFormat(s[0]);
            stickyX = -1;
            Edited();
        }

        static readonly Regex[] InlineRules =
        {
            new Regex(@"\*\*([^*\s](?:[^*]*[^*\s])?)\*\*$"), new Regex(@"(?<![*\w])\*([^*\s](?:[^*]*[^*\s])?)\*$"),
            new Regex(@"(?<![_\w])_([^_\s](?:[^_]*[^_\s])?)_$"), new Regex(@"~~([^~\s](?:[^~]*[^~\s])?)~~$"),
            new Regex(@"==([^=\s](?:[^=]*[^=\s])?)==$"), new Regex(@"`([^`]+)`$")
        };

        /// <summary>Markdown typed in the editor becomes formatting: line starts on space, inline markers when closed.</summary>
        void AutoFormat(char typed)
        {
            var b = Cur;
            if (!b.IsText) return;
            string before = b.Text.Substring(0, caret.Offset);
            if (typed == ' ' && (b.Kind == BlockKind.Paragraph || b.Kind == BlockKind.Bullet))
            {
                string m = before.TrimEnd(' ');
                if (before == m + " " && caret.Offset == m.Length + 1)
                {
                    BlockKind? k = null; bool check = false;
                    if (b.Kind == BlockKind.Paragraph)
                    {
                        if (m == "#") k = BlockKind.Heading1; else if (m == "##") k = BlockKind.Heading2; else if (m == "###") k = BlockKind.Heading3;
                        else if (m == "-" || m == "*" || m == "+") k = BlockKind.Bullet;
                        else if (Regex.IsMatch(m, @"^\d{1,3}[.)]$")) k = BlockKind.Numbered;
                        else if (m == "[]" || m == "[ ]") k = BlockKind.Todo;
                        else if (m == "[x]") { k = BlockKind.Todo; check = true; }
                        else if (m == ">") k = BlockKind.Quote;
                    }
                    else if (m == "[]" || m == "[ ]") k = BlockKind.Todo;
                    if (k.HasValue)
                    {
                        b.Remove(0, caret.Offset);
                        b.Kind = k.Value; b.Checked = check; b.Touch();
                        caret = anchor = new DocPos(caret.Block, 0);
                        return;
                    }
                }
            }
            if ("*_~=`".IndexOf(typed) < 0) return;
            for (int r = 0; r < InlineRules.Length; r++)
            {
                var m = InlineRules[r].Match(before);
                if (!m.Success) continue;
                int start = m.Index, innerLen = m.Groups[1].Length, markLen = (m.Length - innerLen) / 2;
                int innerStart = start + markLen;
                // markers must be plain text the user just typed, not already-formatted characters
                b.Restyle(innerStart, innerStart + innerLen, s =>
                    r == 0 ? s.WithBold(true) : r <= 2 ? s.WithItalic(true) : r == 3 ? s.WithStrike(true) : r == 4 ? s.WithBack(MarkdownIO.DefaultHighlight) : s.WithCode(true));
                b.Remove(innerStart + innerLen, markLen);
                b.Remove(start, markLen);
                caret = anchor = new DocPos(caret.Block, start + innerLen);
                typing = null;
                // keep typing plain after the formatted word
                typing = r == 5 ? CurrentStyleAt(b, caret.Offset - 1).WithCode(false) : null;
                if (r != 5) { var s0 = CurrentStyleAt(b, caret.Offset - 1); typing = r == 0 ? s0.WithBold(false) : r <= 2 ? s0.WithItalic(false) : r == 3 ? s0.WithStrike(false) : s0.WithBack(null); }
                return;
            }
        }

        static TextStyle CurrentStyleAt(Block b, int i)
        {
            if (!b.IsText || b.Styles.Count == 0 || i < 0) return TextStyle.Plain;
            return b.Styles[Math.Min(i, b.Styles.Count - 1)];
        }

        void EnterKey(bool soft)
        {
            if (readOnly) return;
            DeactivateDrawing();
            Checkpoint("enter");
            DeleteSelection();
            var b = Cur;
            if (b.IsAtom)
            {
                doc.Blocks.Insert(caret.Block + 1, Block.Of(BlockKind.Paragraph, ""));
                caret = anchor = new DocPos(caret.Block + 1, 0); Edited(); return;
            }
            if (b.Kind == BlockKind.Code || b.Kind == BlockKind.Raw)
            {
                // Enter on an empty last line leaves the code block
                if (!soft && caret.Offset == b.Text.Length && b.Text.EndsWith("\n"))
                {
                    b.Remove(b.Text.Length - 1, 1);
                    doc.Blocks.Insert(caret.Block + 1, Block.Of(BlockKind.Paragraph, ""));
                    caret = anchor = new DocPos(caret.Block + 1, 0); Edited(); return;
                }
                b.Insert(caret.Offset, "\n", TextStyle.Plain);
                caret = anchor = new DocPos(caret.Block, caret.Offset + 1); Edited(); return;
            }
            if (soft) { b.Insert(caret.Offset, "\n", StyleForInsert()); caret = anchor = new DocPos(caret.Block, caret.Offset + 1); Edited(); return; }
            // ``` + Enter makes a code block, --- + Enter a divider
            if (b.Kind == BlockKind.Paragraph && caret.Offset == b.Text.Length)
            {
                var fm = Regex.Match(b.Text, @"^```(\w*)$");
                if (fm.Success) { b.Kind = BlockKind.Code; b.Lang = fm.Groups[1].Value; b.Remove(0, b.Text.Length); b.Styles.Clear(); caret = anchor = new DocPos(caret.Block, 0); Edited(); return; }
                if (b.Text == "---" || b.Text == "***")
                {
                    doc.Blocks[caret.Block] = new Block { Kind = BlockKind.Divider };
                    doc.Blocks.Insert(caret.Block + 1, Block.Of(BlockKind.Paragraph, ""));
                    caret = anchor = new DocPos(caret.Block + 1, 0); Edited(); return;
                }
            }
            // Enter on an empty list item or quote ends the list
            if ((b.IsList || b.Kind == BlockKind.Quote) && b.Text.Length == 0)
            {
                if (b.Indent > 0) b.Indent--; else b.Kind = BlockKind.Paragraph;
                b.Touch(); Edited(); return;
            }
            var nb = new Block { Kind = b.IsList || b.Kind == BlockKind.Quote ? b.Kind : BlockKind.Paragraph, Indent = b.IsList ? b.Indent : 0 };
            // splitting at the very start of a heading pushes it down instead of carrying it on
            if (caret.Offset == 0 && b.Text.Length > 0 && !b.IsList) { doc.Blocks.Insert(caret.Block, Block.Of(BlockKind.Paragraph, "")); caret = anchor = new DocPos(caret.Block + 1, 0); Edited(); return; }
            AppendFrom(nb, b, caret.Offset);
            b.Remove(caret.Offset, b.Text.Length - caret.Offset);
            nb.Touch();
            doc.Blocks.Insert(caret.Block + 1, nb);
            caret = anchor = new DocPos(caret.Block + 1, 0);
            Edited();
        }

        void Backspace(bool word)
        {
            if (readOnly) return;
            if (HasSelection) { Checkpoint("delete"); DeleteSelection(); Edited(); return; }
            var b = Cur;
            if (caret.Offset > 0 && !b.IsAtom)
            {
                Checkpoint("backspace");
                int n = word ? caret.Offset - WordLeft(b.Text, caret.Offset) : 1;
                if (n == 1 && caret.Offset >= 2 && char.IsLowSurrogate(b.Text[caret.Offset - 1])) n = 2;
                b.Remove(caret.Offset - n, n);
                caret = anchor = new DocPos(caret.Block, caret.Offset - n);
                Edited(); return;
            }
            Checkpoint("join");
            // at the start: a formatted block becomes a paragraph first, then joins the one above
            if (b.IsAtom) { doc.Blocks.RemoveAt(caret.Block); if (doc.Blocks.Count == 0) doc.Blocks.Add(Block.Of(BlockKind.Paragraph, "")); caret = anchor = Clamp(new DocPos(caret.Block - 1, int.MaxValue)); Edited(); return; }
            if (b.IsList && b.Indent > 0) { b.Indent--; b.Touch(); Edited(); return; }
            if (b.Kind != BlockKind.Paragraph) { if (b.Kind == BlockKind.Code || b.Kind == BlockKind.Raw) { var nb = Block.Of(BlockKind.Paragraph, b.Text); doc.Blocks[caret.Block] = nb; } else { b.Kind = BlockKind.Paragraph; b.Touch(); } Edited(); return; }
            if (caret.Block == 0) { Edited(); return; }
            var prev = doc.Blocks[caret.Block - 1];
            if (prev.IsAtom) { doc.Blocks.RemoveAt(caret.Block - 1); caret = anchor = new DocPos(caret.Block - 1, 0); Edited(); return; }
            int at = prev.Text.Length;
            AppendFrom(prev, b, 0);
            doc.Blocks.RemoveAt(caret.Block);
            caret = anchor = new DocPos(caret.Block - 1, at);
            Edited();
        }

        void Delete(bool word)
        {
            if (readOnly) return;
            if (HasSelection) { Checkpoint("delete"); DeleteSelection(); Edited(); return; }
            var b = Cur;
            if (b.IsAtom) { Checkpoint("delete"); doc.Blocks.RemoveAt(caret.Block); if (doc.Blocks.Count == 0) doc.Blocks.Add(Block.Of(BlockKind.Paragraph, "")); caret = anchor = Clamp(new DocPos(caret.Block, 0)); Edited(); return; }
            if (caret.Offset < b.Text.Length)
            {
                Checkpoint("deletefwd");
                int n = word ? WordRight(b.Text, caret.Offset) - caret.Offset : 1;
                if (n == 1 && char.IsHighSurrogate(b.Text[caret.Offset]) && caret.Offset + 1 < b.Text.Length) n = 2;
                b.Remove(caret.Offset, n); Edited(); return;
            }
            if (caret.Block + 1 >= doc.Blocks.Count) return;
            Checkpoint("join");
            var next = doc.Blocks[caret.Block + 1];
            if (!next.IsAtom) AppendFrom(b, next, 0);
            doc.Blocks.RemoveAt(caret.Block + 1);
            Edited();
        }

        static int WordLeft(string t, int o)
        {
            int i = o;
            while (i > 0 && char.IsWhiteSpace(t[i - 1])) i--;
            bool w = i > 0 && char.IsLetterOrDigit(t[i - 1]);
            while (i > 0 && !char.IsWhiteSpace(t[i - 1]) && char.IsLetterOrDigit(t[i - 1]) == w) i--;
            return i;
        }

        static int WordRight(string t, int o)
        {
            int i = o;
            bool w = i < t.Length && char.IsLetterOrDigit(t[i]);
            while (i < t.Length && !char.IsWhiteSpace(t[i]) && char.IsLetterOrDigit(t[i]) == w) i++;
            while (i < t.Length && char.IsWhiteSpace(t[i]) && t[i] != '\n') i++;
            return i;
        }

        void Indent(bool outdent)
        {
            if (readOnly) return;
            Checkpoint("indent");
            for (int i = SelStart.Block; i <= SelEnd.Block; i++)
            {
                var b = doc.Blocks[i];
                if (!b.IsList) continue;
                b.Indent = Math.Max(0, Math.Min(6, b.Indent + (outdent ? -1 : 1))); b.Touch();
            }
            Edited();
        }

        // ================= formatting commands (toolbar and shortcuts) =================

        /// <summary>Applies a change to the selected text, or to the next typed text when nothing is selected.</summary>
        void Format(Func<TextStyle, TextStyle> f)
        {
            if (readOnly) return;
            if (!HasSelection) { typing = f(CurrentStyle); FireSelection(); return; }
            Checkpoint("format");
            var a = SelStart; var z = SelEnd;
            for (int i = a.Block; i <= z.Block; i++)
                doc.Blocks[i].Restyle(i == a.Block ? a.Offset : 0, i == z.Block ? z.Offset : doc.Blocks[i].Text.Length, f);
            Edited(false);
        }

        bool AllSelected(Func<TextStyle, bool> test)
        {
            if (!HasSelection) return test(CurrentStyle);
            var a = SelStart; var z = SelEnd; bool any = false;
            for (int i = a.Block; i <= z.Block; i++)
            {
                var b = doc.Blocks[i]; if (!b.IsText) continue;
                for (int o = i == a.Block ? a.Offset : 0; o < (i == z.Block ? z.Offset : b.Text.Length); o++) { any = true; if (!test(b.Styles[o])) return false; }
            }
            return any;
        }

        /// <summary>True when the whole selection (or, with no selection, the typing style) has the format. Drives the toolbar's active look.</summary>
        public bool StyleActive(Func<TextStyle, bool> test) { return AllSelected(test); }

        public void ToggleBold() { bool on = !AllSelected(s => s.Bold); Format(s => s.WithBold(on)); }
        public void ToggleItalic() { bool on = !AllSelected(s => s.Italic); Format(s => s.WithItalic(on)); }
        public void ToggleStrike() { bool on = !AllSelected(s => s.Strike); Format(s => s.WithStrike(on)); }
        public void ToggleCode() { bool on = !AllSelected(s => s.Code); Format(s => s.WithCode(on)); }
        public void SetForeColor(Color? c) { Format(s => s.WithFore(c)); }
        public void SetHighlight(Color? c) { Format(s => s.WithBack(c)); }
        public void SetLink(string link) { Format(s => s.WithLink(string.IsNullOrWhiteSpace(link) ? null : link.Trim())); }
        public void ClearFormatting() { Format(s => TextStyle.Plain); }

        /// <summary>Turns the blocks with the selection into another kind (heading, list, quote, code…).</summary>
        public void SetBlockKind(BlockKind k)
        {
            if (readOnly) return;
            Checkpoint("kind");
            for (int i = SelStart.Block; i <= SelEnd.Block; i++)
            {
                var b = doc.Blocks[i];
                if (b.Kind == k) continue;
                if (k == BlockKind.Code || b.Kind == BlockKind.Code || b.Kind == BlockKind.Raw)
                {
                    // switching to or from code keeps the text but not inline styles
                    var nb = k == BlockKind.Code ? new Block { Kind = k, Text = b.Text } : Block.Of(k, b.Text);
                    nb.Touch(); doc.Blocks[i] = nb;
                }
                else if (k == BlockKind.Divider) continue;
                else { b.Kind = k; if (!b.IsList) b.Indent = 0; b.Touch(); }
            }
            caret = Clamp(caret); anchor = Clamp(anchor);
            Edited(false);
        }

        public void ToggleTodo(int blockIndex)
        {
            if (readOnly) return;
            var b = doc.Blocks[blockIndex]; if (b.Kind != BlockKind.Todo) return;
            Checkpoint("check"); b.Checked = !b.Checked; b.Touch(); Edited(false);
        }

        /// <summary>The whole note's look changed (font, size, colours): relayout everything.</summary>
        public void DocStyleChanged()
        {
            doc.StyleTouched = true;
            ClearFonts(); spaceW.Clear(); layouts.Clear();
            Edited(false);
        }

        public void SelectAll() { typing = null; anchor = new DocPos(0, 0); var last = doc.Blocks.Count - 1; caret = new DocPos(last, doc.Blocks[last].Text.Length); Invalidate(); FireSelection(); }

        /// <summary>The link under the caret (or selection start), if any.</summary>
        public string LinkAtCaret
        {
            get
            {
                var b = doc.Blocks[SelStart.Block]; int o = SelStart.Offset;
                if (!b.IsText || b.Styles.Count == 0) return null;
                if (o < b.Styles.Count && b.Styles[o].Link != null) return b.Styles[o].Link;
                if (o > 0 && b.Styles[o - 1].Link != null) return b.Styles[o - 1].Link;
                return null;
            }
        }

        /// <summary>The selected text as plain text.</summary>
        public string SelectedText
        {
            get
            {
                if (!HasSelection) return "";
                var a = SelStart; var z = SelEnd; var sb = new StringBuilder();
                for (int i = a.Block; i <= z.Block; i++)
                {
                    var t = doc.Blocks[i].Text;
                    int s = i == a.Block ? a.Offset : 0, e = i == z.Block ? z.Offset : t.Length;
                    sb.Append(t, s, Math.Max(0, e - s));
                    if (i < z.Block) sb.Append('\n');
                }
                return sb.ToString();
            }
        }

        // ================= clipboard =================

        const string MdFormat = "Konbini.Markdown";

        NoteDoc SelectionDoc()
        {
            var a = SelStart; var z = SelEnd;
            var d = new NoteDoc { Style = new DocStyle() };
            for (int i = a.Block; i <= z.Block; i++)
            {
                var b = doc.Blocks[i].Clone(); b.Touch();
                int s = i == a.Block ? a.Offset : 0, e = i == z.Block ? z.Offset : b.Text.Length;
                if (e < b.Text.Length) b.Remove(e, b.Text.Length - e);
                if (s > 0) b.Remove(0, s);
                d.Blocks.Add(b);
            }
            return d;
        }

        public void Copy()
        {
            if (!HasSelection) return;
            var md = MarkdownIO.Write(SelectionDoc()).TrimEnd('\n');
            var data = new DataObject();
            data.SetData(DataFormats.UnicodeText, SelectedText);
            data.SetData(MdFormat, md);
            try { Clipboard.SetDataObject(data, true, 5, 50); } catch (ExternalException) { }
        }

        public void Cut() { if (!HasSelection || readOnly) return; Copy(); Checkpoint("cut"); DeleteSelection(); Edited(); }

        public void Paste()
        {
            if (readOnly) return;
            string md = null;
            try
            {
                var data = Clipboard.GetDataObject();
                if (data != null && data.GetDataPresent(MdFormat)) md = data.GetData(MdFormat) as string;
                if (md == null && Clipboard.ContainsText()) md = Clipboard.GetText();
            }
            catch (ExternalException) { return; }
            if (string.IsNullOrEmpty(md)) return;
            PasteMarkdown(md);
        }

        /// <summary>Inserts Markdown at the caret: one line goes inline, several become blocks.</summary>
        public void PasteMarkdown(string md)
        {
            md = md.Replace("\r\n", "\n").Replace('\r', '\n');
            if (Cur.Kind == BlockKind.Code || Cur.Kind == BlockKind.Raw) { InsertText(md); return; }
            var frag = MarkdownIO.Parse(md);
            Checkpoint("paste");
            DeleteSelection();
            if (Cur.IsAtom) { doc.Blocks.Insert(caret.Block + 1, Block.Of(BlockKind.Paragraph, "")); caret = anchor = new DocPos(caret.Block + 1, 0); }
            var blocks = frag.Blocks.Select(x => { var c = x.Clone(); c.Touch(); return c; }).ToList();
            var cur = Cur;
            if (blocks.Count == 1 && blocks[0].Kind == BlockKind.Paragraph && !md.Contains("\n\n"))
            {
                var p = blocks[0];
                cur.Text = cur.Text.Insert(caret.Offset, p.Text); cur.Styles.InsertRange(caret.Offset, p.Styles);   // one insert, not one per character
                cur.Touch();
                caret = anchor = new DocPos(caret.Block, caret.Offset + p.Text.Length);
                Edited(); return;
            }
            // split the current block, put the pasted blocks between
            var tail = new Block { Kind = cur.Kind, Indent = cur.Indent };
            AppendFrom(tail, cur, caret.Offset);
            cur.Remove(caret.Offset, cur.Text.Length - caret.Offset);
            int at = caret.Block + 1;
            if (blocks.Count > 0 && blocks[0].IsText && cur.IsText && (blocks[0].Kind == BlockKind.Paragraph || cur.Text.Length == 0))
            {
                if (cur.Text.Length == 0) cur.Kind = blocks[0].Kind;
                AppendFrom(cur, blocks[0], 0); cur.Checked = blocks[0].Checked; blocks.RemoveAt(0);
            }
            doc.Blocks.InsertRange(at, blocks);
            int end = at + blocks.Count - 1;
            if (tail.Text.Length > 0 || blocks.Count == 0)
            {
                if (blocks.Count > 0 && blocks[blocks.Count - 1].IsText)
                {
                    var last = blocks[blocks.Count - 1]; int o = last.Text.Length;
                    AppendFrom(last, tail, 0);
                    caret = anchor = new DocPos(end, o);
                }
                else if (blocks.Count == 0) { int o = cur.Text.Length; AppendFrom(cur, tail, 0); caret = anchor = new DocPos(at - 1, o); }
                else { tail.Touch(); doc.Blocks.Insert(end + 1, tail); caret = anchor = new DocPos(end + 1, 0); }
            }
            else caret = anchor = blocks.Count > 0 ? new DocPos(end, doc.Blocks[end].Text.Length) : new DocPos(at - 1, cur.Text.Length);
            if (cur.Text.Length == 0 && cur.Kind == BlockKind.Paragraph && at - 1 != caret.Block && doc.Blocks.Count > 1) { doc.Blocks.RemoveAt(at - 1); caret = anchor = Clamp(new DocPos(caret.Block - 1, caret.Offset)); }
            Edited();
        }

        // ================= keyboard =================

        protected override bool IsInputKey(Keys k)
        {
            var key = k & Keys.KeyCode;
            if (key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right || key == Keys.Tab || key == Keys.Home || key == Keys.End || key == Keys.PageUp || key == Keys.PageDown || key == Keys.Enter) return true;
            return base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (DrawKeyDown(e) || KanbanKeyDown(e) || BlocksKeyDown(e)) { e.Handled = true; e.SuppressKeyPress = true; return; }
            bool ctrl = e.Control, shift = e.Shift;
            bool handled = true;
            switch (e.KeyCode)
            {
                case Keys.Left: MoveH(-1, ctrl, shift); break;
                case Keys.Right: MoveH(1, ctrl, shift); break;
                case Keys.Up: MoveV(-1, shift); break;
                case Keys.Down: MoveV(1, shift); break;
                case Keys.Home: MoveTo(ctrl ? new DocPos(0, 0) : LineEdge(false), shift); break;
                case Keys.End: MoveTo(ctrl ? new DocPos(doc.Blocks.Count - 1, doc.Blocks[doc.Blocks.Count - 1].Text.Length) : LineEdge(true), shift); break;
                case Keys.PageUp: for (int i = 0; i < Math.Max(3, ClientSize.Height / 28); i++) MoveV(-1, shift); break;
                case Keys.PageDown: for (int i = 0; i < Math.Max(3, ClientSize.Height / 28); i++) MoveV(1, shift); break;
                case Keys.Back: Backspace(ctrl); break;
                case Keys.Delete: if (shift && !ctrl) Cut(); else Delete(ctrl); break;
                case Keys.Enter: EnterKey(shift); break;
                case Keys.Tab:
                    if (Cur.IsList || (HasSelection && SelStart.Block != SelEnd.Block)) Indent(shift);
                    else if (Cur.Kind == BlockKind.Code) InsertText("    ");
                    else handled = false;
                    break;
                case Keys.Escape: if (HasSelection) { anchor = caret; Invalidate(); FireSelection(); } else handled = false; break;
                default: handled = false; break;
            }
            if (!handled && ctrl)
            {
                handled = true;
                switch (e.KeyCode)
                {
                    case Keys.A: SelectAll(); break;
                    case Keys.C: Copy(); break;
                    case Keys.X: Cut(); break;
                    case Keys.V: Paste(); break;
                    case Keys.Insert: Copy(); break;
                    case Keys.Z: if (shift) Redo(); else Undo(); break;
                    case Keys.Y: Redo(); break;
                    case Keys.B: ToggleBold(); break;
                    case Keys.I: ToggleItalic(); break;
                    case Keys.E: ToggleCode(); break;
                    case Keys.D1: SetBlockKind(BlockKind.Heading1); break;
                    case Keys.D2: SetBlockKind(BlockKind.Heading2); break;
                    case Keys.D3: SetBlockKind(BlockKind.Heading3); break;
                    case Keys.D0: SetBlockKind(BlockKind.Paragraph); break;
                    case Keys.Enter: if (Cur.Kind == BlockKind.Todo) ToggleTodo(caret.Block); else handled = false; break;
                    default:
                        if (shift && e.KeyCode == Keys.X) ToggleStrike();
                        else if (shift && e.KeyCode == Keys.H) SetHighlight(AllSelected(s => s.Back.HasValue) ? (Color?)null : MarkdownIO.DefaultHighlight);
                        else handled = false;
                        break;
                }
                if (e.KeyCode == Keys.X && shift) { ToggleStrike(); handled = true; }
            }
            else if (!handled && shift && e.KeyCode == Keys.Insert) { Paste(); handled = true; }
            if (handled) { e.Handled = true; e.SuppressKeyPress = true; }
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (e.Handled) return;
            char c = e.KeyChar;
            if (c < ' ' || c == 127) return;   // control characters are handled in KeyDown
            if (ModifierKeys == Keys.Control) return;
            if (canvas != null && canvas.KeyPress(c)) { e.Handled = true; return; }
            InsertText(c.ToString());
            if (c == '/') MaybeSlashMenu();
            e.Handled = true;
        }

        void MoveTo(DocPos p, bool extend)
        {
            caret = Clamp(p); if (!extend) anchor = caret;
            if (canvas != null && doc.Blocks[caret.Block] != canvas.Block) DeactivateDrawing();
            typing = null; stickyX = -1;
            EnsureCaretVisible(); ResetBlink(); Invalidate(); FireSelection();
        }

        void MoveH(int dir, bool word, bool extend)
        {
            if (!extend && HasSelection && !word) { MoveTo(dir < 0 ? SelStart : SelEnd, false); return; }
            var b = Cur; int o = caret.Offset;
            if (dir < 0)
            {
                if (o > 0) { o = word ? WordLeft(b.Text, o) : o - (o >= 2 && char.IsLowSurrogate(b.Text[o - 1]) ? 2 : 1); MoveTo(new DocPos(caret.Block, o), extend); }
                else if (caret.Block > 0) MoveTo(new DocPos(caret.Block - 1, doc.Blocks[caret.Block - 1].Text.Length), extend);
            }
            else
            {
                if (o < b.Text.Length) { o = word ? WordRight(b.Text, o) : o + (char.IsHighSurrogate(b.Text[o]) && o + 1 < b.Text.Length ? 2 : 1); MoveTo(new DocPos(caret.Block, o), extend); }
                else if (caret.Block + 1 < doc.Blocks.Count) MoveTo(new DocPos(caret.Block + 1, 0), extend);
            }
        }

        void MoveV(int dir, bool extend)
        {
            var r = CaretRect(caret);
            int x = stickyX >= 0 ? stickyX : r.X;
            var bl = L(caret.Block); int li = LineIndexOf(bl, caret.Offset);
            DocPos target;
            if (dir < 0 && li > 0) target = new DocPos(caret.Block, OffsetAtX(Cur, bl.Lines[li - 1], x - Left0 - bl.TextX - CodePad(Cur)));
            else if (dir > 0 && li < bl.Lines.Count - 1) target = new DocPos(caret.Block, OffsetAtX(Cur, bl.Lines[li + 1], x - Left0 - bl.TextX - CodePad(Cur)));
            else
            {
                int nb = caret.Block + dir;
                if (nb < 0) target = new DocPos(0, 0);
                else if (nb >= doc.Blocks.Count) target = new DocPos(doc.Blocks.Count - 1, doc.Blocks[doc.Blocks.Count - 1].Text.Length);
                else
                {
                    var b2 = doc.Blocks[nb]; var l2 = L(nb);
                    var line = dir < 0 ? l2.Lines[l2.Lines.Count - 1] : l2.Lines[0];
                    target = new DocPos(nb, OffsetAtX(b2, line, x - Left0 - l2.TextX - CodePad(b2)));
                }
            }
            MoveTo(target, extend);
            stickyX = x;
        }

        static int CodePad(Block b) { return b.Kind == BlockKind.Code || b.Kind == BlockKind.Raw ? 10 : 0; }

        DocPos LineEdge(bool end)
        {
            var bl = L(caret.Block); var ln = bl.Lines[LineIndexOf(bl, caret.Offset)];
            int o = end ? ln.End : ln.Start;
            if (end && o > ln.Start && o <= Cur.Text.Length && o > 0 && o - 1 < Cur.Text.Length && Cur.Text[o - 1] == ' ' && ln != bl.Lines[bl.Lines.Count - 1]) o--;
            return new DocPos(caret.Block, o);
        }

        // ================= mouse =================

        bool dragging;
        DateTime lastClick; Point lastClickPt; int clicks;

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button != MouseButtons.Left) return;
            if (DrawMouseDown(e) || KanbanMouseDown(e) || BlocksMouseDown(e)) return;
            // to-do box
            int bi = BlockAtY(e.Y);
            if (bi >= 0 && doc.Blocks[bi].Kind == BlockKind.Todo)
            {
                var b = doc.Blocks[bi]; var bl = L(bi);
                int mx = Left0 + b.Indent * 24;
                if (e.X >= mx && e.X < mx + 26 && e.Y - ScrollPos.Y < bl.Top + bl.Lines[0].H) { ToggleTodo(bi); return; }
            }
            var p = HitTest(e.Location);
            // links: wiki links open on a plain click, web links with Ctrl
            var link = LinkAt(p, e.Location);
            if (link != null && (ModifierKeys == Keys.Control || link.StartsWith("[[")) && !HasSelection)
            { var h = LinkClicked; if (h != null) h(link); return; }
            bool dbl = (DateTime.Now - lastClick).TotalMilliseconds < SystemInformation.DoubleClickTime && Math.Abs(e.X - lastClickPt.X) < 5 && Math.Abs(e.Y - lastClickPt.Y) < 5;
            clicks = dbl ? clicks + 1 : 1; lastClick = DateTime.Now; lastClickPt = e.Location;
            var t = doc.Blocks[p.Block].Text;
            if (clicks == 2) { anchor = new DocPos(p.Block, WordLeft(t, Math.Min(t.Length, p.Offset + (p.Offset < t.Length && char.IsLetterOrDigit(t[p.Offset]) ? 1 : 0)))); caret = new DocPos(p.Block, WordRight(t, p.Offset)); }
            else if (clicks >= 3) { anchor = new DocPos(p.Block, 0); caret = new DocPos(p.Block, t.Length); }
            else { caret = p; if (ModifierKeys != Keys.Shift) anchor = p; }
            typing = null; stickyX = -1;
            dragging = clicks == 1;
            ResetBlink(); Invalidate(); FireSelection();
        }

        int BlockAtY(int clientY)
        {
            int y = clientY - ScrollPos.Y;
            int lo = 0, hi = doc.Blocks.Count - 1;   // block tops grow with the index: binary search
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2; var bl = L(mid);
                if (y < bl.Top) hi = mid - 1;
                else if (y >= bl.Top + bl.Height) lo = mid + 1;
                else return mid;
            }
            return -1;
        }

        string LinkAt(DocPos p, Point pt)
        {
            var b = doc.Blocks[p.Block];
            if (!b.IsText || b.Styles.Count == 0) return null;
            int o = Math.Min(p.Offset, b.Styles.Count - 1);
            // the click must be on the link's text, not just near it
            var r = CaretRect(p);
            if (Math.Abs(pt.Y - (r.Y + r.Height / 2)) > r.Height) return null;
            if (p.Offset < b.Styles.Count && b.Styles[p.Offset].Link != null) return b.Styles[p.Offset].Link;
            if (p.Offset > 0 && b.Styles[p.Offset - 1].Link != null && p.Offset == b.Text.Length) return b.Styles[p.Offset - 1].Link;
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (DrawMouseMove(e) || KanbanMouseMove(e) || BlocksMouseMove(e)) return;
            if (dragging && e.Button == MouseButtons.Left)
            {
                var p = HitTest(e.Location);
                if (p != caret) { caret = p; Invalidate(); FireSelection(); }
                if (e.Y < 0) AutoScrollPosition = new Point(0, -ScrollPos.Y - 20); else if (e.Y > ClientSize.Height) AutoScrollPosition = new Point(0, -ScrollPos.Y + 20);
                return;
            }
            var hp = HitTest(e.Location);
            var link = LinkAt(hp, e.Location);
            int bi = BlockAtY(e.Y);
            bool box = bi >= 0 && doc.Blocks[bi].Kind == BlockKind.Todo && e.X >= Left0 + doc.Blocks[bi].Indent * 24 && e.X < Left0 + doc.Blocks[bi].Indent * 24 + 26;
            Cursor = box || (link != null && (link.StartsWith("[[") || ModifierKeys == Keys.Control)) ? Cursors.Hand : Cursors.IBeam;
        }

        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragging = false; DrawMouseUp(e); KanbanMouseUp(e); BlocksMouseUp(e); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); BlocksMouseLeave(); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Invalidate();
        }

        protected override void OnScroll(ScrollEventArgs se) { base.OnScroll(se); Invalidate(); }

        // ================= IME (put the composition window at the caret) =================

        [StructLayout(LayoutKind.Sequential)] struct COMPOSITIONFORM { public int dwStyle; public Point ptCurrentPos; public Rectangle rcArea; }
        [DllImport("imm32.dll")] static extern IntPtr ImmGetContext(IntPtr h);
        [DllImport("imm32.dll")] static extern bool ImmReleaseContext(IntPtr h, IntPtr c);
        [DllImport("imm32.dll")] static extern bool ImmSetCompositionWindow(IntPtr c, ref COMPOSITIONFORM f);

        protected override void WndProc(ref Message m)
        {
            const int WM_IME_STARTCOMPOSITION = 0x010D;
            if (m.Msg == WM_IME_STARTCOMPOSITION)
            {
                var ctx = ImmGetContext(Handle);
                if (ctx != IntPtr.Zero)
                {
                    var r = CaretRect(caret);
                    var cf = new COMPOSITIONFORM { dwStyle = 2, ptCurrentPos = new Point(r.X, r.Y) };   // CFS_POINT
                    ImmSetCompositionWindow(ctx, ref cf);
                    ImmReleaseContext(Handle, ctx);
                }
            }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { blink.Dispose(); ClearFonts(); DisposeDrawing(); DisposeKanban(); DisposeBlocks(); }
            base.Dispose(disposing);
        }
    }
}
