using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Konbini.Games;

namespace Konbini
{
    public class FreeGamesTool : ITool
    {
        public string Name { get { return "Free Games"; } }
        public string Category { get { return "Other"; } }
        public string Description { get { return "See which games are free to keep right now on Steam, Epic, GOG, Ubisoft, itch.io and more, with how long each offer lasts. Listings come from GamerPower; you claim the game on the store's own site."; } }
        public Control CreateView() { return new FreeGamesView(); }
    }

    /// <summary>Lists current giveaways from GamerPower as cover tiles. It only goes online when the page is first shown or on
    /// Refresh; clicking a tile opens the giveaway in the user's browser.</summary>
    public class FreeGamesView : UserControl, IBusy
    {
        static readonly string[] Shows = { "Full games", "DLC and in-game items", "Everything" };
        static readonly string[] Sorts = { "Ending soonest", "Newest", "Most valuable" };

        private readonly ComboBox store, show, sort;
        private readonly Button refresh;
        private readonly Label status;
        private readonly FlowLayoutPanel grid;
        private readonly ToolTip tip = new ToolTip { AutoPopDelay = 20000, InitialDelay = 400 };
        private readonly Dictionary<string, Bitmap> covers = new Dictionary<string, Bitmap>();
        private List<Giveaway> all = new List<Giveaway>();
        private bool loaded;
        private int job;

        public bool Busy { get { return false; } }   // reading the list is safe to abandon

        /// <summary>Test switch: don't download cover images.</summary>
        public static bool NoCovers;

        public FreeGamesView()
        {
            Dock = DockStyle.Fill; Font = Theme.Body; BackColor = Theme.Bg;
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);

            var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 4) };
            store = Combo(GamerPower.Stores.Select(s => s[0]).ToArray(), 170);
            show = Combo(Shows, 190);
            sort = Combo(Sorts, 150);
            refresh = Theme.SecondaryButton("Refresh");
            refresh.Margin = new Padding(4, 3, 0, 3);
            bar.Controls.Add(Lbl("Store:")); bar.Controls.Add(store);
            bar.Controls.Add(Lbl("Show:")); bar.Controls.Add(show);
            bar.Controls.Add(Lbl("Sort:")); bar.Controls.Add(sort);
            bar.Controls.Add(refresh);
            root.Controls.Add(bar, 0, 0);

            status = Theme.MutedLabel(""); status.UseMnemonic = false; status.Dock = DockStyle.Fill; status.Margin = new Padding(2, 0, 0, 8);
            root.Controls.Add(status, 0, 1);

            grid = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, Margin = Padding.Empty, Padding = new Padding(0, 0, 0, 8) };
            grid.AutoScroll = false; grid.HorizontalScroll.Maximum = 0; grid.HorizontalScroll.Visible = false; grid.HorizontalScroll.Enabled = false; grid.AutoScroll = true;
            root.Controls.Add(grid, 0, 2);

            store.SelectedIndex = 0; show.SelectedIndex = 0; sort.SelectedIndex = 0;
            store.SelectedIndexChanged += delegate { Fill(); };
            show.SelectedIndexChanged += delegate { Fill(); };
            sort.SelectedIndexChanged += delegate { Fill(); };
            refresh.Click += delegate { Load(); };
            grid.Resize += delegate { SizeTiles(); };
            VisibleChanged += delegate { if (Visible && !loaded && IsHandleCreated) Load(); };
            HandleCreated += delegate { if (Visible && !loaded) BeginInvoke((Action)delegate { if (!loaded) Load(); }); };
        }

        static ComboBox Combo(string[] items, int w)
        {
            var c = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = w, Margin = new Padding(0, 3, 14, 3) };
            c.Items.AddRange(items); return c;
        }
        static Label Lbl(string t) { var l = Ui.L(t); l.Margin = new Padding(0, 9, 6, 0); return l; }

        /// <summary>Downloads the list (off the UI thread) and shows it.</summary>
        public void Load()
        {
            loaded = true;
            int me = ++job;
            refresh.Enabled = false;
            status.Text = "Getting the latest free games…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Giveaway> list = null; string err = null;
                try { list = GamerPower.Fetch(); }
                catch (Exception ex) { err = ex.Message; }
                OnUi(delegate
                {
                    if (me != job) return;
                    refresh.Enabled = true;
                    if (err != null) { status.Text = err + (all.Count > 0 ? " Showing the earlier list." : ""); return; }
                    all = list;
                    Fill();
                });
            });
        }

        public List<Giveaway> Shown { get; private set; }

        /// <summary>Applies the filters and sort, and rebuilds the tiles.</summary>
        void Fill()
        {
            string match = GamerPower.Stores[Math.Max(0, store.SelectedIndex)][1];
            IEnumerable<Giveaway> q = all.Where(g => GamerPower.OnStore(g, match));
            if (show.SelectedIndex == 0) q = q.Where(GamerPower.IsGame);
            else if (show.SelectedIndex == 1) q = q.Where(g => !GamerPower.IsGame(g));
            if (sort.SelectedIndex == 0) q = q.OrderBy(g => g.Ends.HasValue ? 0 : 1).ThenBy(g => g.Ends ?? DateTime.MaxValue).ThenByDescending(g => g.Published);
            else if (sort.SelectedIndex == 1) q = q.OrderByDescending(g => g.Published);
            else q = q.OrderByDescending(g => g.WorthValue).ThenBy(g => g.Ends ?? DateTime.MaxValue);
            Shown = q.ToList();

            grid.SuspendLayout();
            foreach (Control c in grid.Controls.Cast<Control>().ToList()) { tip.SetToolTip(c, null); c.Dispose(); }
            grid.Controls.Clear();
            foreach (var g in Shown)
            {
                var t = new GameTile(g);
                Bitmap b; if (covers.TryGetValue(g.ThumbUrl, out b)) t.Cover = b;
                string more = g.Description + (g.Instructions.Length > 0 ? "\n\n" + g.Instructions.Replace("\r", "") : "");
                tip.SetToolTip(t, Wrap(more, 70));
                t.Click += delegate { Open(g); };
                grid.Controls.Add(t);
            }
            grid.ResumeLayout();
            SizeTiles();
            double worth = Shown.Where(GamerPower.IsGame).Sum(g => g.WorthValue);
            status.Text = Shown.Count == 0 ? (all.Count == 0 ? "No giveaways right now." : "Nothing free for this store right now. Try All stores.")
                : Shown.Count + (Shown.Count == 1 ? " giveaway" : " giveaways") + (worth >= 1 ? " · about $" + Math.Round(worth).ToString("N0") + " of games" : "")
                  + " · click one to open it in your browser and claim it on the store. Listings from GamerPower.";
            LoadCovers();
        }

        static string Wrap(string s, int width)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var para in s.Split('\n'))
            {
                int col = 0;
                foreach (var w in para.Split(' '))
                {
                    if (col > 0 && col + w.Length > width) { sb.Append('\n'); col = 0; }
                    else if (col > 0) { sb.Append(' '); col++; }
                    sb.Append(w); col += w.Length;
                }
                sb.Append('\n');
            }
            return sb.ToString().TrimEnd();
        }

        void SizeTiles()
        {
            int avail = grid.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2;
            if (avail < 100) return;
            const int gap = 12;
            int cols = Math.Max(1, (avail + gap) / (240 + gap));
            int w = (avail - gap * (cols - 1)) / cols;
            grid.SuspendLayout();
            int i = 0;
            foreach (Control c in grid.Controls)
            {
                c.Size = GameTile.SizeFor(w);
                c.Margin = new Padding(0, 0, (i % cols) == cols - 1 ? 0 : gap, gap);
                i++;
            }
            grid.ResumeLayout();
        }

        /// <summary>Cover images, 4 at a time, from GamerPower only; cached for the life of the page.</summary>
        void LoadCovers()
        {
            if (NoCovers) return;
            int me = job;
            var want = Shown.Select(g => g.ThumbUrl).Where(u => u.Length > 0 && !covers.ContainsKey(u)).Distinct().ToList();
            if (want.Count == 0) return;
            foreach (var u in want) covers[u] = null;   // claimed, so a refill doesn't fetch twice
            int next = -1;
            for (int k = 0; k < Math.Min(4, want.Count); k++)
                ThreadPool.QueueUserWorkItem(delegate
                {
                    int i;
                    while ((i = Interlocked.Increment(ref next)) < want.Count)
                    {
                        if (IsDisposed) return;
                        string url = want[i];
                        var raw = GamerPower.FetchImage(url);
                        Bitmap fit = raw == null ? null : GameTile.FitCover(raw);
                        if (raw != null) raw.Dispose();
                        if (fit == null) continue;
                        OnUi(delegate
                        {
                            Bitmap old; covers.TryGetValue(url, out old);
                            if (old != null) { fit.Dispose(); return; }
                            covers[url] = fit;
                            foreach (GameTile t in grid.Controls.OfType<GameTile>()) if (t.Game.ThumbUrl == url) { t.Cover = fit; t.Invalidate(); }
                        }, fit);
                    }
                });
        }

        static void Open(Giveaway g)
        {
            string url = GamerPower.SafeUrl(g.OpenUrl.Length > 0 ? g.OpenUrl : g.PageUrl);
            if (url.Length == 0) return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show("Couldn't open your browser: " + ex.Message, "Free Games", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        void OnUi(Action a, IDisposable orphan = null)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) { if (orphan != null) orphan.Dispose(); return; }
                BeginInvoke(a);
            }
            catch (InvalidOperationException) { if (orphan != null) orphan.Dispose(); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                job++;
                tip.Dispose();
                foreach (var b in covers.Values) if (b != null) b.Dispose();
                covers.Clear();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>A self-painted giveaway card: cover, title, store, price and end date.</summary>
    public class GameTile : Control
    {
        public readonly Giveaway Game;
        public Bitmap Cover;   // owned by the page's cache
        private bool hover;
        const float CoverAspect = 0.46f;   // GamerPower thumbnails are about 400x184

        public GameTile(Giveaway g)
        {
            Game = g;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            AccessibleName = g.Name;
            AccessibleRole = AccessibleRole.Link;
        }

        static int Line(Font f) { return TextRenderer.MeasureText("Ag", f).Height; }
        public static Size SizeFor(int w) { return new Size(w, (int)(w * CoverAspect) + 14 + Line(Theme.Bold) * 2 + Line(Theme.Body) * 2 + 18); }

        public static Bitmap FitCover(Bitmap src)
        {
            int w = 480, h = (int)(w * CoverAspect);
            var bmp = new Bitmap(w, h);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float s = Math.Max(w / (float)src.Width, h / (float)src.Height);
                float dw = src.Width * s, dh = src.Height * s;
                g.DrawImage(src, (w - dw) / 2, (h - dh) / 2, dw, dh);
            }
            return bmp;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        /// <summary>"Ends today", "Ends tomorrow", "Ends in 5 days", "Ends 14 Dec", or "No end date".</summary>
        public static string EndText(DateTime? end, DateTime now)
        {
            if (!end.HasValue) return "No end date";
            var days = (end.Value.Date - now.Date).Days;
            if (end.Value < now) return "Ending now";
            if (days == 0) return "Ends today";
            if (days == 1) return "Ends tomorrow";
            if (days < 8) return "Ends in " + days + " days";
            return "Ends " + end.Value.ToString("d MMM");
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Round(r, 10))
            {
                using (var b = new SolidBrush(hover ? Theme.Hover : Theme.Card)) g.FillPath(b, path);
                int ch = (int)(Width * CoverAspect);
                var coverRect = new Rectangle(0, 0, Width, ch);
                var state = g.Save();
                g.SetClip(path);
                if (Cover != null) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(Cover, coverRect); }
                else using (var b = new SolidBrush(Theme.Input)) g.FillRectangle(b, coverRect);
                g.Restore(state);
                using (var p = new Pen(hover ? Theme.Accent : Theme.Border)) g.DrawPath(p, path);

                int x = 12, y = ch + 10, w = Width - 24;
                int lb = Line(Theme.Bold), ln = Line(Theme.Body);
                TextRenderer.DrawText(g, Game.Name, Theme.Bold, new Rectangle(x, y, w, lb * 2), Theme.Text,
                    TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
                y += lb * 2 + 4;
                string where = Game.Platforms.Replace("PC, ", "");
                if (!GamerPower.IsGame(Game)) where = "DLC · " + where;
                else if (Game.Type.Length > 0 && !Game.Type.Equals("Game", StringComparison.OrdinalIgnoreCase)) where = Game.Type + " · " + where;
                TextRenderer.DrawText(g, where, Theme.Body, new Rectangle(x, y, w, ln), Theme.Muted, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                y += ln;
                string price = Game.WorthValue > 0 ? "Free · was " + Game.Worth : "Free";
                var green = Theme.IsDark ? Color.FromArgb(52, 211, 153) : Color.FromArgb(4, 120, 87);
                var pw = TextRenderer.MeasureText(g, price, Theme.Bold, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
                TextRenderer.DrawText(g, price, Theme.Bold, new Point(x, y), green, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                string end = EndText(Game.Ends, DateTime.Now);
                bool soon = Game.Ends.HasValue && (Game.Ends.Value - DateTime.Now).TotalHours < 48;
                var ec = soon ? Color.FromArgb(251, 146, 60) : Theme.Muted;
                TextRenderer.DrawText(g, end, Theme.Body, new Rectangle(x + pw + 8, y, Math.Max(0, w - pw - 8), ln), ec,
                    TextFormatFlags.Right | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }
        }

        static GraphicsPath Round(Rectangle r, int rad)
        {
            var p = new GraphicsPath(); int d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
    }
}
