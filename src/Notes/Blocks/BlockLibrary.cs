using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Konbini.Notes
{
    /// <summary>The user's saved blocks (type plus properties) in &lt;vault&gt;\.konbini\blocks\, and copying pictures into the vault.</summary>
    public static class BlockLibrary
    {
        public const string Folder = ".konbini\\blocks";
        public const long MaxImageBytes = 25L * 1024 * 1024;
        static readonly string[] ImageExt = { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg" };

        /// <summary>The saved blocks, by name. A file that can't be read is skipped.</summary>
        public static List<KeyValuePair<string, BlockData>> List(Vault v)
        {
            var res = new List<KeyValuePair<string, BlockData>>();
            if (v == null) return res;
            try
            {
                var dir = v.Full(Folder);
                if (!Directory.Exists(dir)) return res;
                foreach (var f in Directory.GetFiles(dir, "*.json").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        var d = BlockData.Parse(File.ReadAllText(f, System.Text.Encoding.UTF8));
                        if (d != null) res.Add(new KeyValuePair<string, BlockData>(Path.GetFileNameWithoutExtension(f), d));
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return res;
        }

        /// <summary>Saves a block under a name ("name 2" if taken). Returns the name used.</summary>
        public static string Save(Vault v, string name, BlockData d)
        {
            string baseName = Vault.SafeName(name), n = baseName;
            for (int i = 2; File.Exists(v.Full(Folder + "\\" + n + ".json")); i++) n = baseName + " " + i;
            v.Write(Folder + "\\" + n + ".json", d.ToJson());
            return n;
        }

        public static void Delete(Vault v, string name)
        {
            try { var p = v.Full(Folder + "\\" + Vault.SafeName(name) + ".json"); if (File.Exists(p)) File.Delete(p); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>Copies a picture into the vault's assets folder under a unique name. Returns the vault-relative path
        /// ("assets/name.png"), or null with <paramref name="error"/> set.</summary>
        public static string ImportImage(Vault v, string source, out string error)
        {
            error = null;
            try
            {
                string ext = Path.GetExtension(source).ToLowerInvariant();
                if (Array.IndexOf(ImageExt, ext) < 0) { error = "That isn't a picture Konbini can use (png, jpg, gif, webp, bmp or svg)."; return null; }
                var fi = new FileInfo(source);
                if (!fi.Exists) { error = "That file doesn't exist."; return null; }
                if (fi.Length > MaxImageBytes) { error = "That picture is over 25 MB. Please pick a smaller one."; return null; }
                string dir = v.Full(DrawAssets.Folder);
                Directory.CreateDirectory(dir);
                string stem = Vault.SafeName(Path.GetFileNameWithoutExtension(source)), name = stem + ext, dest = Path.Combine(dir, name);
                for (int i = 2; File.Exists(dest); i++) { name = stem + " " + i + ext; dest = Path.Combine(dir, name); }
                File.Copy(source, dest, false);
                return DrawAssets.Folder + "/" + name;
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
                error = "Couldn't copy the picture: " + ex.Message; return null;
            }
        }
    }

    /// <summary>The block gallery as a control (it lives in the Notes inspector): every block type, and the user's own, drawn by the same
    /// renderer the note uses, in a wrapping grid that never scrolls sideways. Clicking a preview raises <see cref="Chosen"/>.</summary>
    public class BlockGalleryView : Panel
    {
        /// <summary>The user picked a block (a copy of its data).</summary>
        public event Action<BlockData> Chosen;
        /// <summary>Set when the user deletes one of "My blocks" (the name).</summary>
        public Action<string> DeleteMine;

        readonly FlowLayoutPanel flow;
        readonly List<Bitmap> bitmaps = new List<Bitmap>();
        readonly System.Windows.Forms.Timer refit = new System.Windows.Forms.Timer { Interval = 120 };
        RenderEnv env;
        Color accent;
        List<KeyValuePair<string, BlockData>> mine;
        int builtAvail;

        public BlockGalleryView()
        {
            Dock = DockStyle.Fill; Tag = "gallery";
            flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(Theme.Px(6), Theme.Px(4), Theme.Px(2), Theme.Px(8)) };
            Controls.Add(flow);
            SlimScrolling.Attach(flow, true);
            flow.ClientSizeChanged += delegate { refit.Stop(); refit.Start(); };
            refit.Tick += delegate { refit.Stop(); if (env != null && Math.Abs(Avail() - builtAvail) > 6) Rebuild(); };
        }

        /// <summary>Gives the gallery the note's look (so previews match what lands in the note) and the user's own blocks, and redraws it.</summary>
        public void Setup(Color text, Color page, Color accent, string family, float size, Func<string, Bitmap> image, List<KeyValuePair<string, BlockData>> mine)
        {
            this.accent = accent; this.mine = mine;
            if (env != null) env.Dispose();
            env = new RenderEnv { Family = family, BaseSize = size, Text = text, Page = page, Accent = accent, Scale = Math.Max(1f, DeviceDpi / 96f) * Settings.TextScale / 100f, Image = image };
            BackColor = Theme.Bg; flow.BackColor = Theme.Bg;
            Rebuild();
        }

        /// <summary>Number of preview tiles shown (block types plus My blocks). For tests.</summary>
        public int TileCount { get { int n = 0; foreach (Control c in flow.Controls) if (c.Tag as string == "tile") n++; return n; } }

        /// <summary>Raises <see cref="Chosen"/> for the tile at this index, as a click would. For tests.</summary>
        public void ChooseTile(int index)
        {
            int n = 0;
            foreach (Control c in flow.Controls)
                if (c.Tag as string == "tile") { if (n++ == index) { var td = c as GalleryTile; if (td != null) Raise(td.Data); return; } }
        }

        void Raise(BlockData d) { var h = Chosen; if (h != null) h(d.Clone()); }

        int Avail() { return flow.ClientSize.Width - flow.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - Theme.Px(4); }

        sealed class GalleryTile : Panel
        {
            public BlockData Data; public Action Activate;
            public GalleryTile() { SetStyle(ControlStyles.Selectable, true); TabStop = true; }
            protected override bool IsInputKey(Keys k) { return k == Keys.Enter || k == Keys.Space || base.IsInputKey(k); }
            protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) && Activate != null) { e.Handled = true; Activate(); } }
            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        }

        void Rebuild()
        {
            if (env == null) return;
            int avail = Avail();
            if (avail < Theme.Px(120)) return;            // not laid out yet; the resize timer calls back
            builtAvail = avail;
            flow.SuspendLayout();
            var old = new List<Control>(); foreach (Control c in flow.Controls) old.Add(c);
            flow.Controls.Clear();
            foreach (var c in old) c.Dispose();
            foreach (var b in bitmaps) b.Dispose();
            bitmaps.Clear();
            int margin = Theme.Px(5), minTile = Theme.Px(210);
            int cols = Math.Max(1, avail / (minTile + margin * 2));
            int tileW = avail / cols - margin * 2;
            foreach (var t in BlockTypes.All) AddTile(t.Name, t.Desc, BlockData.New(t), null, tileW, margin);
            if (mine != null && mine.Count > 0)
            {
                var hd = Theme.MutedLabel("My blocks (right-click to delete)"); hd.AutoSize = false; hd.Height = Theme.Px(26); hd.Width = avail; hd.Margin = new Padding(margin, Theme.Px(12), 0, 2); hd.Font = Theme.Bold;
                flow.Controls.Add(hd); flow.SetFlowBreak(hd, true);
                foreach (var kv in mine) AddTile(kv.Key, kv.Value.T.Name, kv.Value, kv.Key, tileW, margin);
            }
            Theme.Apply(flow);
            flow.BackColor = Theme.Bg;
            flow.ResumeLayout();
        }

        void AddTile(string name, string desc, BlockData d, string mineName, int tileW, int margin)
        {
            float sc = env.Scale;
            int pad = Theme.Px(6);
            Bitmap bmp = Render(d, Math.Max(40, tileW - pad * 2));
            bitmaps.Add(bmp);
            int textH = Theme.Px(40);
            var tile = new GalleryTile { Data = d, Width = bmp.Width + pad * 2, Height = bmp.Height + pad * 2 + textH, Margin = new Padding(margin), Cursor = Cursors.Hand, Tag = "tile" };
            tile.Paint += delegate(object s, PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                bool hot = tile.Focused || tile.ClientRectangle.Contains(tile.PointToClient(Cursor.Position));
                using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, tile.Width - 1, tile.Height - 1), 8))
                {
                    using (var br = new SolidBrush(env.Page)) g.FillPath(br, path);
                    using (var p = new Pen(hot ? Theme.Accent : Theme.Border, hot ? 2 : 1)) g.DrawPath(p, path);
                }
                g.DrawImage(bmp, pad, pad);
                int ty = bmp.Height + pad + Theme.Px(4);
                TextRenderer.DrawText(g, name, Theme.Bold, new Rectangle(pad + 2, ty, tile.Width - pad * 2 - 4, Theme.Px(18)), env.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, desc, Theme.Body, new Rectangle(pad + 2, ty + Theme.Px(17), tile.Width - pad * 2 - 4, Theme.Px(18)), Color.FromArgb(150, env.Text), TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            };
            tile.Activate = delegate { Raise(d); };
            tile.MouseEnter += delegate { tile.Invalidate(); };
            tile.MouseLeave += delegate { tile.Invalidate(); };
            tile.MouseUp += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) Raise(d);
                else if (e.Button == MouseButtons.Right && mineName != null)
                {
                    var m = Theme.Menu();
                    Theme.MarkDanger(m.Items.Add("Delete \"" + mineName + "\"", null, delegate
                    {
                        var h = DeleteMine; if (h != null) h(mineName);
                        if (mine != null) mine.RemoveAll(kv => kv.Key == mineName);
                        flow.Controls.Remove(tile); tile.Dispose();
                    }));
                    m.Show(tile, e.Location);
                }
            };
            flow.Controls.Add(tile);
        }

        Bitmap Render(BlockData d, int width)
        {
            var root = d.T.Build(d, new RCtx { Accent = accent });
            int h = BlockPaint.Layout(root, width, env);
            h = Math.Min(h, (int)(210 * env.Scale));
            var bmp = new Bitmap(width, Math.Max(1, h));
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(env.Page); g.SmoothingMode = SmoothingMode.AntiAlias;
                BlockPaint.Paint(g, root, 0, 0, env.Page, env);
            }
            return bmp;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { refit.Dispose(); foreach (var b in bitmaps) b.Dispose(); bitmaps.Clear(); if (env != null) env.Dispose(); env = null; }
            base.Dispose(disposing);
        }
    }
}
