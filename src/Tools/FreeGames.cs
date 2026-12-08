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

        private readonly ComboBox show, sort;
        private readonly Button storeBtn;
        private readonly Button paidTab, freeTab, upTab;
        private int tab;   // 0 free to keep (was paid), 1 free releases, 2 upcoming
        private List<Giveaway> upcoming = new List<Giveaway>();
        private readonly CheckBox showEnded;
        private readonly ContextMenuStrip storeMenu;
        private readonly Button refresh;
        private readonly Label status;
        private readonly FlowLayoutPanel grid;
        private readonly ToolTip tip = Theme.Tip();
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
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);

            // tabs: paid games that are free for a while, and games that are free anyway (playtests, betas, free-to-play)
            var tabs = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 6) };
            paidTab = Theme.SecondaryButton("Free to keep"); freeTab = Theme.SecondaryButton("Free releases");
            upTab = Theme.SecondaryButton("Upcoming");
            paidTab.Margin = freeTab.Margin = new Padding(0, 0, 6, 0); upTab.Margin = Padding.Empty;
            tabs.Controls.Add(paidTab); tabs.Controls.Add(freeTab); tabs.Controls.Add(upTab);
            root.Controls.Add(tabs, 0, 0);
            paidTab.Click += delegate { ShowTab(0); }; freeTab.Click += delegate { ShowTab(1); }; upTab.Click += delegate { ShowTab(2); };
            ShowTab(0, false);

            var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 4) };
            storeBtn = Theme.SecondaryButton(""); storeBtn.Margin = new Padding(0, 3, 14, 3); storeBtn.AutoSize = true; storeBtn.MinimumSize = new Size(170, 0);
            storeMenu = StoreMenu();
            storeBtn.Click += delegate { storeMenu.Show(storeBtn, new Point(0, storeBtn.Height)); };
            ShowPicked();
            show = Combo(Shows, 190);
            sort = Combo(Sorts, 150);
            refresh = Theme.SecondaryButton("Refresh");
            refresh.Margin = new Padding(4, 3, 0, 3);
            bar.Controls.Add(Lbl("Stores:")); bar.Controls.Add(storeBtn);
            bar.Controls.Add(Lbl("Show:")); bar.Controls.Add(show);
            bar.Controls.Add(Lbl("Sort:")); bar.Controls.Add(sort);
            showEnded = new CheckBox { Text = "Show ended", AutoSize = true, Checked = true, Margin = new Padding(10, 8, 0, 0) };
            showEnded.CheckedChanged += delegate { Fill(); };
            bar.Controls.Add(refresh);
            bar.Controls.Add(showEnded);
            root.Controls.Add(bar, 0, 1);

            status = Theme.MutedLabel(""); status.UseMnemonic = false; status.Dock = DockStyle.Fill; status.Margin = new Padding(2, 0, 0, 8);
            root.Controls.Add(status, 0, 2);

            grid = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, Margin = Padding.Empty, Padding = new Padding(0, 0, 0, 8) };
            grid.AutoScroll = false; grid.HorizontalScroll.Maximum = 0; grid.HorizontalScroll.Visible = false; grid.HorizontalScroll.Enabled = false; grid.AutoScroll = true;
            root.Controls.Add(grid, 0, 3);

            show.SelectedIndex = 0; sort.SelectedIndex = 0;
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
        /// <summary>A checklist of stores that stays open while ticking. None ticked = all stores. Remembered in settings.</summary>
        ContextMenuStrip StoreMenu()
        {
            var m = Theme.Menu(true);
            m.ShowCheckMargin = true;
            var allItem = new ToolStripMenuItem("All stores");
            allItem.Click += delegate { Settings.FreeGameStores.Clear(); StoresChanged(m); };
            m.Items.Add(allItem);
            m.Items.Add(new ToolStripSeparator());
            foreach (var s in GamerPower.Stores)
            {
                string label = s[0];
                var it = new ToolStripMenuItem(label) { Tag = label };
                it.Click += delegate
                {
                    if (!Settings.FreeGameStores.Remove(label)) Settings.FreeGameStores.Add(label);
                    StoresChanged(m);
                };
                m.Items.Add(it);
            }
            // keep the menu open while picking several; it closes on a click outside or Esc
            m.Closing += (s, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true; };
            m.Opening += delegate { Tick(m); };
            return m;
        }

        void Tick(ContextMenuStrip m)
        {
            foreach (ToolStripItem i in m.Items)
            {
                var mi = i as ToolStripMenuItem; if (mi == null) continue;
                mi.Checked = mi.Tag == null ? Settings.FreeGameStores.Count == 0 : Settings.FreeGameStores.Contains((string)mi.Tag);
            }
        }

        void StoresChanged(ContextMenuStrip m)
        {
            // ticking every store is the same as all stores
            if (Settings.FreeGameStores.Count == GamerPower.Stores.Length) Settings.FreeGameStores.Clear();
            Tick(m); ShowPicked(); Settings.SaveQuietly(); Fill();
        }

        /// <summary>The button reads "All stores", "Steam", "Steam, GOG" or "Steam +3".</summary>
        void ShowPicked()
        {
            var picked = GamerPower.Stores.Select(s => s[0]).Where(Settings.FreeGameStores.Contains).ToList();
            string t = picked.Count == 0 ? "All stores" : picked.Count <= 2 ? string.Join(", ", picked) : picked[0] + " +" + (picked.Count - 1);
            storeBtn.Text = t + "  ▾";
        }

        /// <summary>Test hook: pick these stores (labels) as if ticked in the menu.</summary>
        public void PickStores(params string[] labels)
        {
            Settings.FreeGameStores.Clear();
            foreach (var l in labels) Settings.FreeGameStores.Add(l);
            if (Settings.FreeGameStores.Count == GamerPower.Stores.Length) Settings.FreeGameStores.Clear();
            ShowPicked(); Fill();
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
                try { list = GamerPower.WithHistory(GamerPower.Fetch(), DateTime.Now); }
                catch (Exception ex) { err = ex.Message; }
                var up = EpicFree.FetchUpcoming(DateTime.UtcNow);   // extra; never fails the load
                OnUi(delegate
                {
                    if (me != job) return;
                    refresh.Enabled = true;
                    upcoming = up;
                    if (err != null) { Fill(); status.Text = err + (all.Count > 0 ? " Showing the earlier list." : ""); return; }
                    all = list;
                    Fill();
                });
            });
        }

        /// <summary>Test hook kept from before: paid games made free (true) or free releases (false).</summary>
        public void SetTab(bool paid, bool refill = true) { ShowTab(paid ? 0 : 1, refill); }

        /// <summary>0 free to keep (was paid), 1 free releases, 2 upcoming.</summary>
        public void ShowTab(int which, bool refill = true)
        {
            tab = which;
            var all3 = new[] { paidTab, freeTab, upTab };
            for (int i = 0; i < 3; i++) { all3[i].Tag = i == which ? Theme.ToggleOn : Theme.ToggleOff; Theme.Apply(all3[i]); }
            if (showEnded != null) showEnded.Visible = which != 2;   // upcoming games never end before they start
            if (refill) Fill();
        }

        public List<Giveaway> Shown { get; private set; }

        /// <summary>Applies the filters and sort, and rebuilds the tiles.</summary>
        void Fill()
        {
            IEnumerable<Giveaway> q = all.Where(g => GamerPower.OnAny(g, Settings.FreeGameStores));
            if (show.SelectedIndex == 0) q = q.Where(GamerPower.IsGame);
            else if (show.SelectedIndex == 1) q = q.Where(g => !GamerPower.IsGame(g));
            var inStores = q.ToList();
            var liveOnly = inStores.Where(g => !g.Ended).ToList();
            int paidCount = liveOnly.Count(GamerPower.WasPaid), freeCount = liveOnly.Count - paidCount;
            if (!showEnded.Checked) inStores = liveOnly;
            var ups = upcoming.Where(g => GamerPower.OnAny(g, Settings.FreeGameStores) && (show.SelectedIndex == 2 || GamerPower.IsGame(g) == (show.SelectedIndex == 0))).ToList();
            paidTab.Text = "Free to keep  " + paidCount; freeTab.Text = "Free releases  " + freeCount;
            upTab.Text = "Upcoming  " + ups.Count;
            if (tab == 2) q = ups.OrderBy(g => g.StartsAt);
            else q = inStores.Where(g => GamerPower.WasPaid(g) == (tab == 0));
            if (tab == 2) { }
            else if (sort.SelectedIndex == 0) q = q.OrderBy(g => g.Ends.HasValue ? 0 : 1).ThenBy(g => g.Ends ?? DateTime.MaxValue).ThenByDescending(g => g.Published);
            else if (sort.SelectedIndex == 1) q = q.OrderByDescending(g => g.Published);
            else q = q.OrderByDescending(g => g.WorthValue).ThenBy(g => g.Ends ?? DateTime.MaxValue);
            // live first in the chosen order, then finished ones, most recently ended first
            var sorted = q.ToList();
            Shown = sorted.Where(g => !g.Ended).Concat(sorted.Where(g => g.Ended).OrderByDescending(g => g.EndedAt)).ToList();
            var live = Shown.Where(g => !g.Ended).ToList(); int endedCount = Shown.Count - live.Count;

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
            double worth = live.Where(GamerPower.IsGame).Sum(g => g.WorthValue);
            status.Text = Shown.Count == 0 ? (all.Count == 0 ? "No giveaways right now. Press Refresh to check again." : (tab == 0 ? "No paid games are free on the picked stores right now." : tab == 1 ? "No free releases on the picked stores right now." : "No upcoming free games announced for the picked stores. Epic usually announces next week's games each Thursday.") + (Settings.FreeGameStores.Count > 0 ? " Try All stores." : ""))
                : live.Count + (live.Count == 1 ? " giveaway" : " giveaways") + (endedCount > 0 ? " (+" + endedCount + " ended)" : "") + (worth >= 1 ? " · about $" + Math.Round(worth).ToString("N0") + " of games" : "")
                  + " · click one to open it in your browser and claim it on the store. Listings from GamerPower.";
            if (tab == 2 && Shown.Count > 0)
                status.Text = Shown.Count + " upcoming · not free yet; come back when it starts. Announced by Epic; GamerPower doesn't list games before they start.";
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
            try { Shell.Open(url); }
            catch (Exception ex) { Theme.Message("Couldn't open your browser: " + ex.Message, "Free Games", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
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
            Cursor = Cursors.Hand; TabStop = true;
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

        protected override bool IsInputKey(Keys k) { return k == Keys.Enter || k == Keys.Space || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { e.Handled = true; OnClick(EventArgs.Empty); } }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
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
                if (Game.Ended) using (var b = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) g.FillRectangle(b, coverRect);
                g.Restore(state);
                using (var p = new Pen(hover || Focused ? Theme.Accent : Theme.Border, Focused ? 2f : 1f)) g.DrawPath(p, path);
                DrawBadges(g, GamerPower.StoresOf(Game));
                if (Game.Ended) DrawEnded(g);

                int x = 12, y = ch + 10, w = Width - 24;
                int lb = Line(Theme.Bold), ln = Line(Theme.Body);
                TextRenderer.DrawText(g, Game.Name, Theme.Bold, new Rectangle(x, y, w, lb * 2), Game.Ended ? Theme.Muted : Theme.Text,
                    TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
                y += lb * 2 + 4;
                string where = Game.Via != null ? Game.Via.Replace(" Arena", "") + (Game.Platforms.IndexOf("Steam", StringComparison.OrdinalIgnoreCase) >= 0 ? " · Steam key" : "") : Game.Platforms.Replace("PC, ", "");
                if (!GamerPower.IsGame(Game)) where = "DLC · " + where;
                else if (Game.Type.Length > 0 && !Game.Type.Equals("Game", StringComparison.OrdinalIgnoreCase)) where = Game.Type + " · " + where;
                TextRenderer.DrawText(g, where, Theme.Body, new Rectangle(x, y, w, ln), Theme.Muted, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                y += ln;
                string price = Game.WorthValue > 0 ? "Free · was " + Game.Worth : "Free";
                var green = Theme.IsDark ? Color.FromArgb(52, 211, 153) : Color.FromArgb(4, 120, 87);
                if (Game.Ended) { green = Theme.Muted; price = Game.WorthValue > 0 ? "Was free · " + Game.Worth : "Was free"; }
                if (Game.Upcoming) { green = Theme.Accent; price = "Free from " + Game.StartsAt.Value.ToString("ddd d MMM"); }
                var pw = TextRenderer.MeasureText(g, price, Theme.Bold, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
                TextRenderer.DrawText(g, price, Theme.Bold, new Point(x, y), green, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                string end = Game.Ended ? "Ended " + Game.EndedAt.Value.ToString("d MMM")
                    : Game.Upcoming ? (Game.Ends.HasValue ? "until " + Game.Ends.Value.ToString("d MMM") : "")
                    : EndText(Game.Ends, DateTime.Now);
                bool soon = !Game.Ended && !Game.Upcoming && Game.Ends.HasValue && (Game.Ends.Value - DateTime.Now).TotalHours < 48;
                var ec = soon ? Color.FromArgb(251, 146, 60) : Theme.Muted;
                TextRenderer.DrawText(g, end, Theme.Body, new Rectangle(x + pw + 8, y, Math.Max(0, w - pw - 8), ln), ec,
                    TextFormatFlags.Right | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }
        }

        /// <summary>An "ENDED" pill in the cover's top-right corner.</summary>
        void DrawEnded(Graphics g)
        {
            const TextFormatFlags f = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            int lh = Line(Theme.Small), tw = TextRenderer.MeasureText(g, "ENDED", Theme.Small, Size.Empty, f).Width;
            var r = new Rectangle(Width - 8 - (tw + 14), 8, tw + 14, lh + 6);
            using (var path = Round(r, r.Height / 2))
            {
                using (var b = new SolidBrush(Color.FromArgb(240, 220, 38, 38))) g.FillPath(b, path);
                using (var p = new Pen(Color.FromArgb(90, 255, 255, 255))) g.DrawPath(p, path);
            }
            TextRenderer.DrawText(g, "ENDED", Theme.Small, new Point(r.X + 7, r.Y + 3), Color.White, f);
        }

        /// <summary>Store badges in the cover's top-left corner: the store's name on its brand colour, up to 3.</summary>
        void DrawBadges(Graphics g, List<int> stores)
        {
            int x = 8, y = 8, lh = Line(Theme.Small);
            const TextFormatFlags f = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            foreach (int i in stores.Take(3))
            {
                string text = GamerPower.Stores[i][2];
                var c = ColorTranslator.FromHtml(GamerPower.Stores[i][3]);
                int tw = TextRenderer.MeasureText(g, text, Theme.Small, Size.Empty, f).Width;
                var logo = GamerPower.Logo(i);
                int lw = logo == null ? 0 : (int)Math.Round(logo.Width * (lh / (float)logo.Height)) + 5;   // official logo, if built in, before the name
                var r = new Rectangle(x, y, tw + 14 + lw, lh + 6);
                if (r.Right > Width - (Game.Ended ? 84 : 8)) break;   // leave room for ENDED
                using (var path = Round(r, r.Height / 2))
                {
                    using (var b = new SolidBrush(Color.FromArgb(235, c))) g.FillPath(b, path);
                    using (var p = new Pen(Color.FromArgb(90, 255, 255, 255))) g.DrawPath(p, path);
                }
                // light brand colours (Android green) get dark text
                var fore = c.GetBrightness() > 0.6f && c.G > 180 ? Color.FromArgb(17, 24, 39) : Color.White;
                if (logo != null)
                    // the logo is a white mark: tint it to the text colour
                    using (var ia = new System.Drawing.Imaging.ImageAttributes())
                    {
                        ia.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix(new[] {
                            new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 },
                            new float[] { 0, 0, 0, 1, 0 }, new float[] { fore.R / 255f, fore.G / 255f, fore.B / 255f, 0, 1 } }));
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(logo, new Rectangle(r.X + 7, r.Y + 3, lw - 5, lh), 0, 0, logo.Width, logo.Height, GraphicsUnit.Pixel, ia);
                    }
                TextRenderer.DrawText(g, text, Theme.Small, new Point(r.X + 7 + lw, r.Y + 3), fore, f);
                x = r.Right + 6;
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
