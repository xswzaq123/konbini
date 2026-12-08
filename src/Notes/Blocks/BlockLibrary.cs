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

    /// <summary>The block gallery: every block type (and the user's own) drawn by the same renderer the note uses.</summary>
    public class BlockGallery : Form
    {
        public BlockData Chosen;
        /// <summary>Set when the user deletes one of "My blocks" (the name).</summary>
        public Action<string> DeleteMine;

        readonly FlowLayoutPanel flow;
        readonly RenderEnv env;
        readonly Color accent;
        readonly List<Bitmap> bitmaps = new List<Bitmap>();

        public BlockGallery(Color text, Color page, Color accent, string family, float size, Func<string, Bitmap> image,
            List<KeyValuePair<string, BlockData>> mine)
        {
            this.accent = accent;
            Text = "Insert a block"; StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; MinimizeBox = MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.Sizable; ClientSize = new Size(760, 600); MinimumSize = new Size(420, 360);
            float sc = Math.Max(1f, DeviceDpi / 96f);
            env = new RenderEnv { Family = family, BaseSize = size, Text = text, Page = page, Accent = accent, Scale = sc, Image = image };
            flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true, Padding = new Padding(12) };
            Controls.Add(flow);
            foreach (var t in BlockTypes.All) AddTile(t.Name, t.Desc, BlockData.New(t), null);
            if (mine != null && mine.Count > 0)
            {
                var hd = Theme.MutedLabel("My blocks (right-click to delete)"); hd.AutoSize = false; hd.Height = 26; hd.Width = 700; hd.Margin = new Padding(4, 14, 0, 2); hd.Font = Theme.Bold;
                flow.Controls.Add(hd); flow.SetFlowBreak(hd, true);
                foreach (var kv in mine) AddTile(kv.Key, kv.Value.T.Name, kv.Value, kv.Key);
            }
            Theme.Apply(this);
            BackColor = Theme.Bg;
            flow.BackColor = Theme.Bg;
            KeyPreview = true;
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
            Resize += delegate { foreach (Control c in flow.Controls) if (c is Label) c.Width = Math.Max(200, flow.ClientSize.Width - 30); };
        }

        void AddTile(string name, string desc, BlockData d, string mineName)
        {
            float sc = env.Scale;
            int w = (int)(340 * sc);
            Bitmap bmp = Render(d, w);
            bitmaps.Add(bmp);
            var tile = new Panel { Width = bmp.Width + 12, Height = bmp.Height + (int)(46 * sc), Margin = new Padding(6), Cursor = Cursors.Hand, Tag = "tile" };
            tile.Paint += delegate(object s, PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                bool hot = tile.ClientRectangle.Contains(tile.PointToClient(Cursor.Position));
                using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, tile.Width - 1, tile.Height - 1), 8))
                {
                    using (var br = new SolidBrush(env.Page)) g.FillPath(br, path);
                    using (var p = new Pen(hot ? Theme.Accent : Theme.Border, hot ? 2 : 1)) g.DrawPath(p, path);
                }
                g.DrawImage(bmp, 6, 6);
                TextRenderer.DrawText(g, name, Theme.Bold, new Rectangle(8, bmp.Height + 10, tile.Width - 16, (int)(20 * sc)), env.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, desc, Theme.Body, new Rectangle(8, bmp.Height + 10 + (int)(18 * sc), tile.Width - 16, (int)(18 * sc)), Color.FromArgb(150, env.Text), TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            };
            tile.MouseEnter += delegate { tile.Invalidate(); };
            tile.MouseLeave += delegate { tile.Invalidate(); };
            tile.MouseUp += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) { Chosen = d.Clone(); DialogResult = DialogResult.OK; Close(); }
                else if (e.Button == MouseButtons.Right && mineName != null)
                {
                    var m = Theme.Menu();
                    Theme.MarkDanger(m.Items.Add("Delete \"" + mineName + "\"", null, delegate
                    {
                        var h = DeleteMine; if (h != null) h(mineName);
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
            if (disposing) { foreach (var b in bitmaps) b.Dispose(); bitmaps.Clear(); env.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
