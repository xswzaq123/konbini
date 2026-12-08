using System;
using System.Drawing;
using System.Windows.Forms;

namespace Konbini.Notes
{
    // Drawing blocks and the "/" menu. A drawing is an atom block (like a divider): the caret sits beside it. Clicking it opens
    // it for editing with a DrawCanvas; every edit goes through Checkpoint (undo) and Edited (autosave).
    public partial class DocView
    {
        DrawCanvas canvas;
        ToolTip drawTip;
        DateTime drawClickAt; Point drawClickPt;

        /// <summary>The drawing open for editing, or null.</summary>
        public DrawCanvas ActiveDrawing { get { return canvas; } }

        DrawLook Look { get { return new DrawLook(TextColor, PageColor, AccentColor); } }

        Rectangle DrawArea(Block b)
        {
            int i = doc.Blocks.IndexOf(b); if (i < 0) return Rectangle.Empty;
            var bl = L(i);
            return new Rectangle(Left0, bl.Top + ScrollPos.Y, TextWidth, bl.Height);
        }

        void PaintDrawing(Graphics g, Block b, Rectangle area)
        {
            var m = b.GetModel();
            var look = Look;
            if (m == null)
            {
                using (var path = Theme.RoundRect(new RectangleF(area.X + 0.5f, area.Y + 0.5f, area.Width - 1, area.Height - 1), 6))
                using (var p = new Pen(look.Mix(0.7f)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash }) g.DrawPath(p, path);
                TextRenderer.DrawText(g, "This drawing can't be read (its data isn't valid), so it's kept exactly as it is.", Theme.Body, area, look.Mix(0.45f), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            bool active = canvas != null && canvas.Block == b;
            if (active) canvas.Paint(g, area, look); else DrawPainter.PaintStatic(g, area, m, look);
            if (!active && m.Items.Count == 0)
                TextRenderer.DrawText(g, "Empty drawing: click to draw", Theme.Body, area, look.Mix(0.5f), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        // ================= opening and closing =================

        public void ActivateDrawing(int bi, DrawTool? tool = null)
        {
            if (readOnly || bi < 0 || bi >= doc.Blocks.Count) return;
            var b = doc.Blocks[bi]; var m = b.GetModel();
            if (m == null) return;
            if (canvas != null && canvas.Block == b) { if (tool.HasValue) canvas.Tool = tool.Value; return; }
            DeactivateDrawing();
            var c = new DrawCanvas(b, m);
            c.Tool = tool ?? (m.Items.Count == 0 ? DrawTool.Pen : DrawTool.Select);
            c.BeginEdit = delegate(string kind) { Checkpoint(kind); };
            c.Commit = delegate { if (canvas == null) return; canvas.Block.SetModel(canvas.M); Edited(false); };
            c.Redraw = delegate { Invalidate(); };
            c.Resized = delegate { if (canvas == null) return; canvas.Block.Version++; Relayout(); Invalidate(); };
            c.ShowMenu = delegate(ContextMenuStrip menu, Point at) { menu.Show(this, at); };
            c.ShowGrid = delegate(ColourGrid grid, Point at) { ColourPopup.Show(this, at, grid, delegate { Focus(); }); };
            c.PickColour = delegate
            {
                return Konbini.Colours.ColourDialog.Pick(FindForm(), null);
            };
            c.Tip = delegate(string t) { if (drawTip == null) drawTip = new ToolTip(); drawTip.SetToolTip(this, t); };
            canvas = c;
            caret = anchor = new DocPos(bi, 0); typing = null;
            Invalidate(); FireSelection();
        }

        void DeactivateDrawing()
        {
            var c = canvas; if (c == null) return;
            c.FinishText();
            canvas = null;
            if (drawTip != null) drawTip.SetToolTip(this, "");
            Invalidate();
        }

        void DisposeDrawing() { if (drawTip != null) { drawTip.Dispose(); drawTip = null; } }

        // ================= input =================

        bool DrawMouseDown(MouseEventArgs e)
        {
            if (readOnly) return false;
            bool dbl = (DateTime.Now - drawClickAt).TotalMilliseconds < SystemInformation.DoubleClickTime && Math.Abs(e.X - drawClickPt.X) < 5 && Math.Abs(e.Y - drawClickPt.Y) < 5;
            drawClickAt = DateTime.Now; drawClickPt = e.Location;
            if (canvas != null)
            {
                var area = DrawArea(canvas.Block);
                if (area.Contains(e.Location)) { canvas.Area = area; canvas.MouseDown(e.Location, ModifierKeys, dbl); Invalidate(); return true; }
                DeactivateDrawing();
            }
            int bi = BlockAtY(e.Y);
            if (bi >= 0 && doc.Blocks[bi].Kind == BlockKind.Drawing && DrawArea(doc.Blocks[bi]).Contains(e.Location))
            {
                caret = anchor = new DocPos(bi, 0); typing = null; stickyX = -1;
                ActivateDrawing(bi);
                ResetBlink(); Invalidate(); FireSelection();
                return true;
            }
            return false;
        }

        bool DrawMouseMove(MouseEventArgs e)
        {
            if (canvas == null) return false;
            var area = DrawArea(canvas.Block); canvas.Area = area;
            if (canvas.Gesturing) { canvas.MouseMove(e.Location, e.Button, ModifierKeys); Cursor = canvas.CursorAt(e.Location); return true; }
            if (area.Contains(e.Location)) { canvas.Hover(e.Location); Cursor = canvas.CursorAt(e.Location); return true; }
            return false;
        }

        void DrawMouseUp(MouseEventArgs e)
        {
            if (canvas == null || !canvas.Gesturing) return;
            canvas.Area = DrawArea(canvas.Block);
            canvas.MouseUp(e.Location, ModifierKeys);
        }

        bool DrawKeyDown(KeyEventArgs e)
        {
            if (canvas == null) return false;
            if (canvas.KeyDown(e)) return true;
            if (e.KeyCode == Keys.Escape && !e.Control) { DeactivateDrawing(); return true; }
            return false;
        }

        // ================= inserting =================

        /// <summary>Adds an empty drawing at the caret (in place of an empty line) and opens it with the pen.</summary>
        public void InsertDrawing()
        {
            if (readOnly) return;
            DeactivateDrawing();
            Checkpoint(null);
            DeleteSelection();
            var nb = Block.NewDrawing();
            int at;
            if (Cur.Kind == BlockKind.Paragraph && Cur.Text.Length == 0) { at = caret.Block; doc.Blocks[at] = nb; }
            else { at = caret.Block + 1; doc.Blocks.Insert(at, nb); }
            if (at + 1 >= doc.Blocks.Count || doc.Blocks[at + 1].IsAtom) doc.Blocks.Insert(at + 1, Block.Of(BlockKind.Paragraph, ""));
            caret = anchor = new DocPos(at, 0); typing = null;
            Edited();
            ActivateDrawing(at, DrawTool.Pen);
            Focus();
        }

        // ================= the "/" menu =================

        void MaybeSlashMenu()
        {
            if (readOnly || Cur.Kind != BlockKind.Paragraph || Cur.Text != "/" || caret.Offset != 1) return;
            var r = CaretRect(caret);
            var m = Theme.Menu();
            Action<string, Action> add = (t, a) => m.Items.Add(t, null, delegate { SlashDo(a); });
            add("Heading 1", () => SetBlockKind(BlockKind.Heading1));
            add("Heading 2", () => SetBlockKind(BlockKind.Heading2));
            add("Heading 3", () => SetBlockKind(BlockKind.Heading3));
            add("Bullet list", () => SetBlockKind(BlockKind.Bullet));
            add("Numbered list", () => SetBlockKind(BlockKind.Numbered));
            add("To-do list", () => SetBlockKind(BlockKind.Todo));
            add("Quote", () => SetBlockKind(BlockKind.Quote));
            add("Code block", () => SetBlockKind(BlockKind.Code));
            add("Divider", MakeDivider);
            add("Drawing", InsertDrawing);
            add("Board", InsertBoard);
            AddBlockSlashItems(m, SlashDo);
            m.Show(this, new Point(r.X, r.Bottom + 6));
        }

        void SlashDo(Action a)
        {
            // the "/" that opened the menu goes away first
            if (Cur.Kind == BlockKind.Paragraph && Cur.Text == "/") { Cur.Remove(0, 1); caret = anchor = new DocPos(caret.Block, 0); }
            a();
            Focus();
        }

        void MakeDivider()
        {
            Checkpoint(null);
            doc.Blocks[caret.Block] = new Block { Kind = BlockKind.Divider };
            doc.Blocks.Insert(caret.Block + 1, Block.Of(BlockKind.Paragraph, ""));
            caret = anchor = new DocPos(caret.Block + 1, 0);
            Edited();
        }
    }
}
