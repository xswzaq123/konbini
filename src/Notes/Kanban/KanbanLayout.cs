using System;
using System.Collections.Generic;
using System.Drawing;

namespace Konbini.Notes
{
    public class KCardLay
    {
        public Rectangle Rect;                 // relative to the board's top-left
        public int Strip, TitleH, MetaH, NotesH;
    }

    public class KColLay
    {
        public Rectangle Rect, Header, Name, Menu, AddCard;
        public List<KCardLay> Cards = new List<KCardLay>();
    }

    /// <summary>Where everything on a board goes, for a given width. Columns have equal width (at least 220 px, scaled) and wrap
    /// onto further rows when the width is short, so a board never scrolls sideways. All rectangles are relative to the board.</summary>
    public class KanbanLayout
    {
        public int Width, Height, ColW, PerRow;
        public float Scale;
        public List<KColLay> Cols = new List<KColLay>();
        public Rectangle AddCol;

        public int S(int v) { return (int)Math.Round(v * Scale); }

        /// <param name="measure">card, inner width → heights of the title, the meta row (chips) and the notes line (0 when absent).</param>
        public static KanbanLayout Build(KanbanModel m, int width, float scale, Func<KCard, int, int[]> measure)
        {
            var L = new KanbanLayout { Width = width, Scale = scale };
            int gap = L.S(12), minW = L.S(220), pad = L.S(8), cardGap = L.S(8), hdr = L.S(38), addH = L.S(32), cpad = L.S(10), strip = L.S(5);
            int slots = m.Cols.Count + 1;
            int per = Math.Max(1, Math.Min(slots, (width + gap) / (minW + gap)));
            int colW = Math.Max(L.S(120), (width - gap * (per - 1)) / per);
            L.PerRow = per; L.ColW = colW;
            int y = 0;
            for (int r = 0; r < slots; r += per)
            {
                int rowH = 0;
                var row = new List<KColLay>();
                for (int k = 0; k < per && r + k < slots; k++)
                {
                    int idx = r + k, x = k * (colW + gap);
                    if (idx == m.Cols.Count) { L.AddCol = new Rectangle(x, y, colW, L.S(40)); rowH = Math.Max(rowH, L.AddCol.Height); continue; }
                    var col = m.Cols[idx];
                    var cl = new KColLay();
                    cl.Header = new Rectangle(x, y, colW, hdr);
                    cl.Menu = new Rectangle(x + colW - L.S(30), y + (hdr - L.S(24)) / 2, L.S(24), L.S(24));
                    cl.Name = new Rectangle(x + pad + L.S(2), y, colW - pad - L.S(34) - L.S(2), hdr);
                    int cy = y + hdr, inner = colW - 2 * pad - 2 * cpad;
                    foreach (var c in col.Cards)
                    {
                        var h = measure(c, inner);
                        var cd = new KCardLay { TitleH = h[0], MetaH = h[1], NotesH = h[2], Strip = c.Label.Length > 0 ? strip : 0 };
                        int ch = cd.Strip + cpad + cd.TitleH + (cd.MetaH > 0 ? L.S(6) + cd.MetaH : 0) + (cd.NotesH > 0 ? L.S(4) + cd.NotesH : 0) + cpad;
                        cd.Rect = new Rectangle(x + pad, cy, colW - 2 * pad, ch);
                        cl.Cards.Add(cd);
                        cy += ch + cardGap;
                    }
                    cl.AddCard = new Rectangle(x + pad, cy, colW - 2 * pad, addH);
                    cl.Rect = new Rectangle(x, y, colW, cy + addH + pad - y);
                    rowH = Math.Max(rowH, cl.Rect.Height);
                    row.Add(cl); L.Cols.Add(cl);
                }
                foreach (var cl in row) cl.Rect = new Rectangle(cl.Rect.X, cl.Rect.Y, cl.Rect.Width, rowH);
                y += rowH + gap;
            }
            L.Height = Math.Max(L.S(60), y - gap);
            return L;
        }
    }
}
