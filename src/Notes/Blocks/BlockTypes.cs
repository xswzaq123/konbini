using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace Konbini.Notes
{
    /// <summary>The one registry of block types. Each has a property schema (what the side pane edits) and a builder that turns
    /// the values into a picture (<see cref="RNode"/>) for both the editor and the HTML.</summary>
    public static class BlockTypes
    {
        public static readonly List<BlockType> All = new List<BlockType>();

        public static BlockType Find(string id)
        {
            foreach (var t in All) if (t.Id == id) return t;
            return null;
        }

        /// <summary>The symbols a feature box can show (all in Segoe UI Symbol).</summary>
        public static readonly string[] Icons =
        {
            "★", "✓", "✦", "⚡", "♥", "☀", "✿", "➜",
            "⚙", "✉", "☎", "⌂", "♪", "⚑", "✎", "☁"
        };

        static readonly Color Blue = Color.FromArgb(59, 130, 246), Green = Color.FromArgb(34, 197, 94), Amber = Color.FromArgb(245, 158, 11), Red = Color.FromArgb(239, 68, 68);
        static readonly Color[] Cycle = { Color.FromArgb(37, 99, 235), Color.FromArgb(22, 163, 74), Color.FromArgb(217, 119, 6), Color.FromArgb(220, 38, 38), Color.FromArgb(124, 58, 237), Color.FromArgb(219, 39, 119) };

        static void Add(string id, string name, string desc, BuildFn build, params PropDef[] props)
        {
            All.Add(new BlockType { Id = id, Name = name, Desc = desc, Build = build, Props = props.ToList() });
        }

        // ----- little builders -----
        static RNode Box() { return new RNode(); }
        static RNode Txt(string text, float size, bool bold, Color? fg, string align, float fade)
        {
            return new RNode { K = "text", Text = text ?? "", Size = size, Bold = bold, Fg = fg, Align = align, Fade = fade };
        }
        static RNode Txt(string text) { return Txt(text, 1f, false, null, "left", 1f); }
        static Color Col(BlockData d, string key, Color def) { return Pal.Parse(d.Str(key), def); }
        static Color Col(Dictionary<string, object> it, string key, Color def) { return Pal.Parse(BlockData.S(it, key), def); }
        static RNode Card(string title, string text, Color? accent, int pad)
        {
            var c = new RNode { Border = Pal.Neutral(90), BorderW = 1, Bg = Pal.Neutral(18), Radius = 10, PadX = pad, PadY = pad, Gap = 6 };
            if (title.Length > 0) c.Add(Txt(title, 1.1f, true, accent, "left", 1f));
            if (text.Length > 0) c.Add(Txt(text, 1f, false, null, "left", 0.85f));
            return c;
        }
        static RNode Button(string text, string href, Color fill, bool outline, float size, string self)
        {
            var b = new RNode { Fit = true, Self = self, Radius = 8, PadX = 20, PadY = 9, Href = href.Length > 0 ? href : null };
            if (outline) { b.Border = fill; b.BorderW = 2; b.Add(Txt(text, size, true, fill, "center", 1f)); }
            else { b.Bg = fill; b.Add(Txt(text, size, true, Pal.Contrast(fill), "center", 1f)); }
            return b;
        }
        static RNode Grid(int cols, int minW, int gap) { return new RNode { Cols = cols, MinColW = minW, Gap = gap }; }

        static BlockTypes()
        {
            // ---------- Banner ----------
            Add("banner", "Banner", "A big headline with a short line and a button.", (d, c) =>
            {
                var bg = Col(d, "bg", c.Accent); var fg = Pal.Contrast(bg);
                string al = d.Str("align"), h = d.Str("height");
                int pad = h == "small" ? 24 : h == "large" ? 64 : 42;
                var b = new RNode { Bg = bg, Radius = 12, PadX = 32, PadY = pad, Gap = 10 };
                if (d.Str("style") == "gradient") b.Bg2 = Pal.Darken(bg, 0.38f);
                b.Add(Txt(d.Str("title"), 2f, true, fg, al, 1f));
                if (d.Str("subtitle").Length > 0) b.Add(Txt(d.Str("subtitle"), 1.1f, false, fg, al, 0.9f));
                if (d.Str("button").Length > 0)
                {
                    var btn = new RNode { Fit = true, Self = al, Radius = 8, PadX = 20, PadY = 9, Bg = fg, Href = d.Str("link").Length > 0 ? d.Str("link") : null };
                    btn.Add(Txt(d.Str("button"), 1f, true, bg, "center", 1f));
                    b.Add(btn);
                }
                return b;
            },
            PropDef.T("title", "Title", "Welcome"), PropDef.T("subtitle", "Subtitle", "A short line that says what this is about."),
            PropDef.T("button", "Button text", "Get started"), PropDef.T("link", "Button link", ""),
            PropDef.C("bg", "Colour"), PropDef.Ch("style", "Look", "gradient", "gradient", "solid"),
            PropDef.Ch("align", "Align", "center", "left", "center"), PropDef.Ch("height", "Height", "medium", "small", "medium", "large"));

            // ---------- Callout ----------
            Add("callout", "Callout", "A highlighted note: info, tip, warning or danger.", (d, c) =>
            {
                string k = d.Str("kind");
                var col = k == "tip" ? Green : k == "warning" ? Amber : k == "danger" ? Red : Blue;
                var b = new RNode { Bg = Pal.A(col, 36), Bar = col, BarW = 4, Radius = 6, PadX = 16, PadY = 12, Gap = 4 };
                if (d.Str("title").Length > 0) b.Add(Txt(d.Str("title"), 1f, true, col, "left", 1f));
                if (d.Str("text").Length > 0) b.Add(Txt(d.Str("text")));
                return b;
            },
            PropDef.Ch("kind", "Kind", "info", "info", "tip", "warning", "danger"), PropDef.T("title", "Title", "Good to know"),
            PropDef.M("text", "Text", "Put the important thing here so it doesn't get missed."));

            // ---------- Card ----------
            Add("card", "Card", "A box with a title, text and an optional picture and link.", (d, c) =>
            {
                var acc = Col(d, "accent", c.Accent);
                var b = Card("", "", null, 18);
                string img = d.Str("image");
                if (img.Length > 0) b.Add(new RNode { K = "img", Src = img, Alt = d.Str("title"), Radius = 6, WidthPct = 100 });
                if (d.Str("title").Length > 0) b.Add(Txt(d.Str("title"), 1.2f, true, acc, "left", 1f));
                if (d.Str("text").Length > 0) b.Add(Txt(d.Str("text"), 1f, false, null, "left", 0.85f));
                if (d.Str("linkText").Length > 0) b.Add(new RNode { K = "text", Text = d.Str("linkText"), Fg = acc, Bold = true, Href = d.Str("link").Length > 0 ? d.Str("link") : null, Size = 0.95f });
                return b;
            },
            PropDef.T("title", "Title", "A card title"), PropDef.M("text", "Text", "A few words that describe it."),
            PropDef.Im("image", "Picture"), PropDef.T("linkText", "Link text", ""), PropDef.T("link", "Link address", ""), PropDef.C("accent", "Title colour"));

            // ---------- Card grid ----------
            Add("cardgrid", "Card grid", "Cards side by side (they stack when it's narrow).", (d, c) =>
            {
                var acc = Col(d, "accent", c.Accent);
                var g = Grid(d.Int("cols"), 190, 14);
                foreach (var it in d.Items("items")) g.Add(Card(BlockData.S(it, "title"), BlockData.S(it, "text"), acc, 16));
                return g;
            },
            PropDef.N("cols", "Columns", 3, 2, 4), PropDef.C("accent", "Title colour"),
            PropDef.L("items", "Cards", "card", 1, 12, new[] { PropDef.T("title", "Title", ""), PropDef.M("text", "Text", "") },
                new[] { "First", "What the first one is about." }, new[] { "Second", "What the second one is about." }, new[] { "Third", "What the third one is about." }));

            // ---------- Columns ----------
            Add("columns", "Columns", "Two or three columns of text, each with a heading.", (d, c) =>
            {
                var g = Grid(d.Int("cols"), 200, 28);
                foreach (var it in d.Items("items"))
                {
                    var col = new RNode { Gap = 6 };
                    if (BlockData.S(it, "heading").Length > 0) col.Add(Txt(BlockData.S(it, "heading"), 1.2f, true, null, "left", 1f));
                    if (BlockData.S(it, "text").Length > 0) col.Add(Txt(BlockData.S(it, "text")));
                    g.Add(col);
                }
                return g;
            },
            PropDef.N("cols", "Columns", 2, 2, 3),
            PropDef.L("items", "Columns", "column", 2, 6, new[] { PropDef.T("heading", "Heading", ""), PropDef.M("text", "Text", "") },
                new[] { "Left", "Text for the first column." }, new[] { "Right", "Text for the second column." }));

            // ---------- Button ----------
            Add("button", "Button", "A button that links to a web page.", (d, c) =>
            {
                var fill = Col(d, "colour", c.Accent);
                float sz = d.Str("size") == "small" ? 0.9f : d.Str("size") == "large" ? 1.25f : 1f;
                var root = new RNode();
                root.Add(Button(d.Str("text"), d.Str("link"), fill, d.Str("style") == "outline", sz, d.Str("align")));
                return root;
            },
            PropDef.T("text", "Text", "Click here"), PropDef.T("link", "Link address", "https://"), PropDef.C("colour", "Colour"),
            PropDef.Ch("style", "Look", "solid", "solid", "outline"), PropDef.Ch("size", "Size", "medium", "small", "medium", "large"),
            PropDef.Ch("align", "Align", "left", "left", "center", "right"));

            // ---------- Quote card ----------
            Add("quote", "Quote card", "A big quote with who said it.", (d, c) =>
            {
                var acc = Col(d, "accent", c.Accent);
                var b = new RNode { Bar = acc, BarW = 4, PadX = 22, PadY = 10, Gap = 8, Bg = Pal.A(acc, 20) };
                b.Add(new RNode { K = "text", Text = d.Str("text"), Size = 1.3f, Italic = true });
                if (d.Str("author").Length > 0) b.Add(Txt("— " + d.Str("author"), 0.9f, true, acc, "left", 1f));
                return b;
            },
            PropDef.M("text", "Quote", "The best way to predict the future is to make it."), PropDef.T("author", "Who said it", "Someone wise"), PropDef.C("accent", "Colour"));

            // ---------- Timeline ----------
            Add("timeline", "Timeline", "Steps or dates one under the other.", (d, c) =>
            {
                var acc = Col(d, "accent", c.Accent);
                var b = new RNode { Gap = 6 };
                foreach (var it in d.Items("items"))
                {
                    var s = new RNode { Bar = acc, BarW = 3, PadX = 16, PadY = 4, Gap = 2 };
                    if (BlockData.S(it, "when").Length > 0) s.Add(Txt(BlockData.S(it, "when"), 0.85f, true, acc, "left", 1f));
                    if (BlockData.S(it, "title").Length > 0) s.Add(Txt(BlockData.S(it, "title"), 1.05f, true, null, "left", 1f));
                    if (BlockData.S(it, "text").Length > 0) s.Add(Txt(BlockData.S(it, "text"), 1f, false, null, "left", 0.85f));
                    b.Add(s);
                }
                return b;
            },
            PropDef.C("accent", "Colour"),
            PropDef.L("items", "Steps", "step", 1, 14, new[] { PropDef.T("when", "When", ""), PropDef.T("title", "Title", ""), PropDef.M("text", "Text", "") },
                new[] { "January", "Plan", "Decide what to do." }, new[] { "March", "Build", "Make the first version." }, new[] { "June", "Launch", "Tell everyone about it." }));

            // ---------- Table ----------
            var cells = new[] { PropDef.T("c1", "Cell 1", ""), PropDef.T("c2", "Cell 2", ""), PropDef.T("c3", "Cell 3", ""), PropDef.T("c4", "Cell 4", ""), PropDef.T("c5", "Cell 5", ""), PropDef.T("c6", "Cell 6", "") };
            Add("table", "Table", "Rows and columns of text.", (d, c) =>
            {
                int cols = d.Int("cols");
                var t = Grid(cols, 64, 0); t.Border = Pal.Neutral(110); t.BorderW = 1; t.Sides = "lt"; t.Radius = 0;
                int r = 0;
                foreach (var it in d.Items("rows"))
                {
                    bool head = d.Bool("header") && r == 0;
                    for (int i = 0; i < cols; i++)
                    {
                        var cell = new RNode { PadX = 10, PadY = 7, Border = Pal.Neutral(110), BorderW = 1, Sides = "rb" };
                        if (head) cell.Bg = Pal.Neutral(46); else if (d.Bool("striped") && r % 2 == 0) cell.Bg = Pal.Neutral(16);
                        cell.Add(Txt(BlockData.S(it, "c" + (i + 1)), 1f, head, null, "left", 1f));
                        t.Add(cell);
                    }
                    r++;
                }
                return t;
            },
            PropDef.N("cols", "Columns", 3, 1, 6), PropDef.B("header", "First row is a header", true), PropDef.B("striped", "Striped rows", true),
            PropDef.L("rows", "Rows", "row", 1, 24, cells,
                new[] { "Name", "Role", "Where" }, new[] { "Ada", "Engineer", "London" }, new[] { "Grace", "Admiral", "New York" }));

            // ---------- Pricing ----------
            Add("pricing", "Pricing boxes", "Plans side by side with a price and a feature list.", (d, c) =>
            {
                var acc = Col(d, "accent", c.Accent);
                var items = d.Items("items");
                var g = Grid(Math.Max(1, Math.Min(4, items.Count)), 200, 16);
                foreach (var it in items)
                {
                    bool star = BlockData.Bo(it, "featured");
                    var b = new RNode { Border = star ? acc : Pal.Neutral(90), BorderW = star ? 2 : 1, Bg = star ? Pal.A(acc, 22) : Pal.Neutral(14), Radius = 12, PadX = 20, PadY = 20, Gap = 8 };
                    b.Add(Txt(BlockData.S(it, "name"), 1.1f, true, star ? (Color?)acc : null, "left", 1f));
                    b.Add(Txt(BlockData.S(it, "price"), 2.2f, true, null, "left", 1f));
                    if (BlockData.S(it, "period").Length > 0) b.Add(Txt(BlockData.S(it, "period"), 0.85f, false, null, "left", 0.65f));
                    string feats = string.Join("\n", BlockData.S(it, "features").Split('\n').Where(l => l.Trim().Length > 0).Select(l => "✓  " + l.Trim()));
                    if (feats.Length > 0) b.Add(Txt(feats, 0.95f, false, null, "left", 0.9f));
                    if (BlockData.S(it, "button").Length > 0) b.Add(Button(BlockData.S(it, "button"), BlockData.S(it, "link"), acc, !star, 0.95f, "left"));
                    g.Add(b);
                }
                return g;
            },
            PropDef.C("accent", "Colour"),
            PropDef.L("items", "Plans", "plan", 1, 4,
                new[] { PropDef.T("name", "Name", ""), PropDef.T("price", "Price", ""), PropDef.T("period", "Per", ""), PropDef.M("features", "Features (one per line)", ""), PropDef.T("button", "Button text", ""), PropDef.T("link", "Button link", ""), PropDef.B("featured", "Highlight this plan", false) },
                new[] { "Free", "$0", "per month", "1 project\nCommunity help", "Start free", "", "false" },
                new[] { "Pro", "$12", "per month", "Unlimited projects\nPriority help\nExtra storage", "Choose Pro", "", "true" },
                new[] { "Team", "$29", "per month", "Everything in Pro\nShared spaces", "Contact us", "", "false" }));

            // ---------- Feature boxes ----------
            Add("features", "Feature boxes", "Icon, title and a line of text, side by side.", (d, c) =>
            {
                var acc = Col(d, "accent", c.Accent);
                var g = Grid(d.Int("cols"), 190, 20);
                foreach (var it in d.Items("items"))
                {
                    var b = new RNode { Gap = 4 };
                    b.Add(new RNode { K = "text", Text = BlockData.S(it, "icon"), Size = 1.9f, Fg = acc, Symbol = true });
                    b.Add(Txt(BlockData.S(it, "title"), 1.1f, true, null, "left", 1f));
                    if (BlockData.S(it, "text").Length > 0) b.Add(Txt(BlockData.S(it, "text"), 1f, false, null, "left", 0.85f));
                    g.Add(b);
                }
                return g;
            },
            PropDef.N("cols", "Columns", 3, 2, 4), PropDef.C("accent", "Icon colour"),
            PropDef.L("items", "Features", "feature", 1, 12,
                new[] { new PropDef { Key = "icon", Label = "Icon", Kind = PropKind.Choice, Def = Icons[0], Choices = Icons }, PropDef.T("title", "Title", ""), PropDef.M("text", "Text", "") },
                new[] { Icons[0], "Simple", "Easy to start with." }, new[] { Icons[3], "Fast", "Quick every time." }, new[] { Icons[7], "Yours", "Works the way you do." }));

            // ---------- Image ----------
            Add("image", "Image with caption", "A picture from your computer, with a caption.", (d, c) =>
            {
                string sz = d.Str("size"), al = d.Str("align");
                var b = new RNode { Gap = 6 };
                var im = new RNode { K = "img", Src = d.Str("src").Length > 0 ? d.Str("src") : null, Alt = d.Str("alt").Length > 0 ? d.Str("alt") : d.Str("caption"), Radius = 8, WidthPct = sz == "small" ? 35 : sz == "medium" ? 65 : 100, Self = al };
                b.Add(im);
                if (d.Str("caption").Length > 0) b.Add(Txt(d.Str("caption"), 0.88f, false, null, al, 0.7f));
                return b;
            },
            PropDef.Im("src", "Picture"), PropDef.T("caption", "Caption", "A caption for the picture"), PropDef.T("alt", "Description (for screen readers)", ""),
            PropDef.Ch("size", "Size", "medium", "small", "medium", "full"), PropDef.Ch("align", "Align", "center", "left", "center", "right"));

            // ---------- Divider ----------
            Add("divider", "Divider styles", "A fancier line to separate parts.", (d, c) =>
            {
                var col = d.Str("colour").Length > 0 ? Col(d, "colour", c.Accent) : Pal.Neutral(120);
                var b = new RNode { PadY = 8 };
                if (d.Str("style") == "dots") b.Add(new RNode { K = "text", Text = "•   •   •", Size = 1.2f, Align = "center", Fg = col });
                else b.Add(new RNode { K = "rule", Style = d.Str("style"), Border = col });
                return b;
            },
            PropDef.Ch("style", "Style", "gradient", "line", "dashed", "dotted", "thick", "gradient", "dots"), PropDef.C("colour", "Colour"));

            // ---------- Progress ----------
            Add("progress", "Progress bar", "How far along something is.", (d, c) =>
            {
                var col = Col(d, "colour", c.Accent);
                var b = new RNode { Gap = 6 };
                var row = new RNode { Flow = true, Justify = "between", Gap = 8 };
                row.Add(Txt(d.Str("label"), 1f, true, null, "left", 1f));
                if (d.Bool("showValue")) row.Add(Txt(d.Int("value") + "%", 0.95f, false, null, "right", 0.75f));
                b.Add(row);
                b.Add(new RNode { K = "bar", Pct = d.Int("value"), Bg = Pal.Neutral(60), Fill = col });
                return b;
            },
            PropDef.T("label", "Label", "Progress"), PropDef.N("value", "Percent", 60, 0, 100), PropDef.B("showValue", "Show the number", true), PropDef.C("colour", "Colour"));

            // ---------- Badges ----------
            Add("badges", "Badges and tags", "Small coloured labels.", (d, c) =>
            {
                var b = new RNode { Flow = true, Gap = 8 };
                string style = d.Str("style"); int i = 0;
                foreach (var it in d.Items("items"))
                {
                    var col = Col(it, "colour", Cycle[i % Cycle.Length]); i++;
                    var p = new RNode { Fit = true, Radius = 999, PadX = 12, PadY = 3 };
                    Color fg;
                    if (style == "outline") { p.Border = col; p.BorderW = 1; fg = col; }
                    else if (style == "soft") { p.Bg = Pal.A(col, 40); fg = col; }
                    else { p.Bg = col; fg = Pal.Contrast(col); }
                    p.Add(Txt(BlockData.S(it, "text"), 0.85f, true, fg, "center", 1f));
                    b.Add(p);
                }
                return b;
            },
            PropDef.Ch("style", "Look", "soft", "filled", "soft", "outline"),
            PropDef.L("items", "Badges", "badge", 1, 16, new[] { PropDef.T("text", "Text", ""), PropDef.C("colour", "Colour") },
                new[] { "New", "" }, new[] { "Popular", "" }, new[] { "Beta", "" }));
        }
    }
}
