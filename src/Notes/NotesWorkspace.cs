using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Konbini.Notes
{
    /// <summary>The Notes workspace: a sidebar (vault, search, file tree) and a page (toolbar, editor, backlinks).
    /// It's built only when the user first switches to Notes, and disposed when Notes is turned off.</summary>
    public class NotesWorkspace : IDisposable
    {
        public readonly Panel Sidebar;
        public readonly Control View;
        /// <summary>Fired when a note is opened from the sidebar, so the shell can bring the Notes page back from Settings.</summary>
        public event EventHandler NoteOpened;

        Vault vault;
        readonly Label vaultLbl;
        readonly TextBox search;
        readonly Panel searchWrap;
        readonly NoteTree tree;
        readonly ListBox hits;
        readonly RoundButton newBtn;
        readonly DocView editor;
        readonly Label titleLbl, emptyLbl, savedLbl;
        readonly FlowLayoutPanel toolbar, backlinks;
        readonly FlatCombo kindBox;
        readonly RoundButton boardBtn;
        readonly BlockPane pane;
        readonly InspectorPanel inspector;
        readonly InspectorSplitter splitter;
        readonly Panel page;
        bool insertOrigin, fitting, overlayMode;   // insertOrigin: the user opened Insert, so deselecting a block returns there
        string exportTemp;
        readonly Label wordLbl;
        readonly System.Windows.Forms.Timer wordTimer = new System.Windows.Forms.Timer { Interval = 300 };
        readonly System.Windows.Forms.Timer saveTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly System.Windows.Forms.Timer treeTimer = new System.Windows.Forms.Timer { Interval = 400 };
        readonly System.Windows.Forms.Timer searchTimer = new System.Windows.Forms.Timer { Interval = 250 };
        string current;          // relative path of the open note
        bool dirty, syncingKind;
        int searchGen;

        static readonly string[] KindNames = { "Text", "Heading 1", "Heading 2", "Heading 3", "Bullet list", "Numbered list", "To-do list", "Quote", "Code" };
        static readonly BlockKind[] Kinds = { BlockKind.Paragraph, BlockKind.Heading1, BlockKind.Heading2, BlockKind.Heading3, BlockKind.Bullet, BlockKind.Numbered, BlockKind.Todo, BlockKind.Quote, BlockKind.Code };
        static readonly Color[] TextColours =
        {
            Color.FromArgb(220, 38, 38), Color.FromArgb(234, 88, 12), Color.FromArgb(202, 138, 4), Color.FromArgb(101, 163, 13), Color.FromArgb(22, 163, 74), Color.FromArgb(13, 148, 136), Color.FromArgb(14, 165, 233), Color.FromArgb(37, 99, 235),
            Color.FromArgb(79, 70, 229), Color.FromArgb(124, 58, 237), Color.FromArgb(192, 38, 211), Color.FromArgb(219, 39, 119), Color.FromArgb(153, 27, 27), Color.FromArgb(146, 64, 14), Color.FromArgb(107, 114, 128), Color.FromArgb(71, 85, 105), Color.FromArgb(17, 24, 39)
        };
        static readonly string[] TextColourNames = { "Red", "Orange", "Amber", "Lime", "Green", "Teal", "Sky", "Blue", "Indigo", "Purple", "Fuchsia", "Pink", "Dark red", "Brown", "Grey", "Slate", "Black" };
        static readonly Color[] Highlights =
        {
            Color.FromArgb(255, 235, 59), Color.FromArgb(187, 247, 208), Color.FromArgb(191, 219, 254), Color.FromArgb(251, 207, 232), Color.FromArgb(254, 215, 170),
            Color.FromArgb(221, 214, 254), Color.FromArgb(153, 246, 228), Color.FromArgb(254, 202, 202), Color.FromArgb(229, 231, 235), Color.FromArgb(217, 249, 157)
        };
        static readonly string[] HighlightNames = { "Yellow", "Green", "Blue", "Pink", "Orange", "Purple", "Teal", "Red", "Grey", "Lime" };
        static readonly List<Color> recentColours = new List<Color>();   // custom colours picked this session (newest first)
        static readonly string[] Fonts = { "Segoe UI", "Calibri", "Georgia", "Cambria", "Verdana", "Consolas" };

        public NotesWorkspace()
        {
            // ---------- sidebar ----------
            Sidebar = new Panel { Dock = DockStyle.Fill, Tag = Theme.SidebarTag };
            vaultLbl = new Label { Dock = DockStyle.Top, Height = Theme.Px(34), TextAlign = ContentAlignment.MiddleLeft, Cursor = Cursors.Hand, AutoEllipsis = true, Padding = new Padding(4, 0, 0, 0) };
            Theme.Tip().SetToolTip(vaultLbl, "Switch vault, or open it in File Explorer");
            vaultLbl.Click += delegate { VaultMenu().Show(vaultLbl, new Point(0, vaultLbl.Height)); };
            search = new TextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None };
            searchWrap = new Panel { Dock = DockStyle.Top, Height = Theme.Px(30), Padding = new Padding(8, 7, 8, 4) };
            searchWrap.Controls.Add(search);
            Ui.Cue(search, "Search notes…");
            // The native cue banner doesn't show with our themed borderless box, so draw our own placeholder.
            var cue = new Label { Text = "Search notes…", AutoSize = true, Location = new Point(1, 0), Tag = "muted", Cursor = Cursors.IBeam };
            cue.Click += delegate { search.Focus(); };
            search.Controls.Add(cue);
            search.TextChanged += delegate { cue.Visible = search.TextLength == 0; };
            search.SizeChanged += delegate { cue.Top = Math.Max(0, (search.ClientSize.Height - cue.Height) / 2); };
            newBtn = new RoundButton { Text = "+  New note", Kind = ButtonKind.Ghost, AutoSize = false, Dock = DockStyle.Top, Height = Theme.ControlHeight, TextAlign = ContentAlignment.MiddleLeft };
            newBtn.FlatAppearance.BorderSize = 0;
            newBtn.Click += delegate { NewNote(SelectedFolder()); };
            boardBtn = new RoundButton { Text = "+  New board", Kind = ButtonKind.Ghost, AutoSize = false, Dock = DockStyle.Top, Height = Theme.ControlHeight, TextAlign = ContentAlignment.MiddleLeft };
            boardBtn.FlatAppearance.BorderSize = 0;
            boardBtn.Click += delegate { NewBoard(SelectedFolder()); };
            // Owner-drawn end to end (row, selection pill, hover, chevron, text): no native theme, so Windows paints no selection of its own.
            tree = new NoteTree { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, HideSelection = false, ShowLines = false, ShowRootLines = false, ShowPlusMinus = false, FullRowSelect = true, ItemHeight = Theme.Px(28), AllowDrop = true, LabelEdit = false, DrawMode = TreeViewDrawMode.OwnerDrawAll, Indent = 16 };
            hits = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, Visible = false, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Theme.Px(40) };
            // The wrapper paints the faint border shown while a drop would land in the vault root.
            treeWrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(2) };
            treeWrap.Paint += (s, e) =>
            {
                e.Graphics.Clear(Theme.Sidebar);
                if (!dropRoot) return;
                var a = Theme.Accent;
                using (var pen = new Pen(Color.FromArgb(120, a.R, a.G, a.B), 2f))
                    e.Graphics.DrawRectangle(pen, 1, 1, treeWrap.Width - 3, treeWrap.Height - 3);
            };
            tree.Dock = DockStyle.Fill; treeWrap.Controls.Add(tree);
            Sidebar.Controls.Add(treeWrap); Sidebar.Controls.Add(hits); SlimScrolling.AttachNow(tree); SlimScrolling.AttachNow(hits);
            Sidebar.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
            Sidebar.Controls.Add(boardBtn);
            Sidebar.Controls.Add(newBtn);
            Sidebar.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
            Sidebar.Controls.Add(searchWrap);
            Sidebar.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
            Sidebar.Controls.Add(vaultLbl);
            tree.NodeMouseClick += (s, e) => { tree.SelectedNode = e.Node; if (e.Button == MouseButtons.Right) NodeMenu(e.Node).Show(tree, e.Location); };
            tree.AfterSelect += (s, e) => { var rel = e.Node.Tag as string; if (rel != null && !IsDir(e.Node)) Open(rel); };
            tree.MouseUp += (s, e) => { if (e.Button == MouseButtons.Right && tree.GetNodeAt(e.Location) == null) NodeMenu(null).Show(tree, e.Location); };
            tree.KeyDown += (s, e) =>
            {
                if (tree.SelectedNode == null) return;
                if (e.KeyCode == Keys.F2) { RenameNode(tree.SelectedNode); e.Handled = true; }
                else if (e.KeyCode == Keys.Delete) { TrashNode(tree.SelectedNode); e.Handled = true; }
            };
            tree.ItemDrag += (s, e) => tree.DoDragDrop(e.Item, DragDropEffects.Move);
            dropTimer.Tick += delegate { dropTimer.Stop(); if (dropNode != null && !dropNode.IsExpanded && dropNode.Nodes.Count > 0) { dropNode.Expand(); tree.Invalidate(); } };
            tree.DragOver += (s, e) =>
            {
                var node = e.Data.GetData(typeof(TreeNode)) as TreeNode;
                if (node == null) { e.Effect = DragDropEffects.None; SetDrop(null, false); return; }
                var pt = tree.PointToClient(new Point(e.X, e.Y));
                bool root; var f = DropFolder(pt, node, out root);
                bool ok = root || f != null;
                e.Effect = ok ? DragDropEffects.Move : DragDropEffects.None;
                SetDrop(ok ? f : null, ok && root);
                if (pt.Y < 24) tree.ScrollLines(false); else if (pt.Y > tree.ClientSize.Height - 24) tree.ScrollLines(true);
            };
            tree.DragLeave += delegate { SetDrop(null, false); };
            tree.DragDrop += (s, e) =>
            {
                SetDrop(null, false);
                var node = e.Data.GetData(typeof(TreeNode)) as TreeNode;
                if (node == null) return;
                bool root; var f = DropFolder(tree.PointToClient(new Point(e.X, e.Y)), node, out root);
                if (!root && f == null) return;
                string folder = root ? "" : Rel(f);
                var oldRel = Rel(node);
                if (string.Equals(Path.GetDirectoryName(oldRel) ?? "", folder, StringComparison.OrdinalIgnoreCase)) return;   // already there
                if (current != null && (current.Equals(oldRel, StringComparison.OrdinalIgnoreCase) || current.StartsWith(oldRel + "\\", StringComparison.OrdinalIgnoreCase)) && !FlushOrWarn()) return;
                Try(() =>
                {
                    var moved = vault.Move(oldRel, folder);
                    if (current != null && (current.Equals(oldRel, StringComparison.OrdinalIgnoreCase) || current.StartsWith(oldRel + "\\", StringComparison.OrdinalIgnoreCase)))
                    { current = moved + current.Substring(oldRel.Length); titleLbl.Text = Path.GetFileNameWithoutExtension(current); }
                    RefreshTree();
                });
            };
            tree.DrawNode += DrawTreeNode;
            tree.AfterSelect += delegate { tree.Invalidate(); };
            tree.AfterExpand += delegate { tree.Invalidate(); };
            tree.AfterCollapse += delegate { tree.Invalidate(); };
            tree.MouseMove += (s, e) => SetHover(tree.GetNodeAt(e.X, e.Y));
            tree.MouseLeave += delegate { SetHover(null); };
            tree.MouseDown += (s, e) =>
            {   // the chevron toggles a folder (the native buttons are off)
                var n = tree.GetNodeAt(e.X, e.Y);
                if (e.Button == MouseButtons.Left && n != null && IsDir(n) && n.Nodes.Count > 0 && e.X < ChevronX(n) + 10) { n.Toggle(); }
            };
            hits.DrawItem += DrawHit;
            hits.Click += delegate { var h = hits.SelectedItem as Vault.Hit; if (h != null) Open(h.Note); };
            search.TextChanged += delegate { searchTimer.Stop(); searchTimer.Start(); };
            // Esc clears the search and goes back to the tree; Enter opens the first match.
            search.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape && search.TextLength > 0) { search.Clear(); tree.Focus(); e.Handled = e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Enter && hits.Visible && hits.Items.Count > 0)
                {
                    var h = hits.Items[0] as Vault.Hit; if (h != null) Open(h.Note);
                    e.Handled = e.SuppressKeyPress = true;
                }
            };
            searchTimer.Tick += delegate { searchTimer.Stop(); RunSearch(); };
            treeTimer.Tick += delegate { treeTimer.Stop(); RefreshTreeAsync(); };

            // ---------- page ----------
            page = new Panel { Dock = DockStyle.Fill };
            View = page;
            editor = new DocView { Dock = DockStyle.Fill, Visible = false };
            toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, 6) };
            titleLbl = new Label { Dock = DockStyle.Top, Height = Theme.Px(40), Font = Theme.Title, AutoEllipsis = true, Tag = "" };
            savedLbl = Theme.MutedLabel(""); savedLbl.Dock = DockStyle.Top; savedLbl.AutoSize = false; savedLbl.Height = Theme.Px(20);
            backlinks = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, 6, 0, 0) };
            emptyLbl = Theme.MutedLabel(""); emptyLbl.Dock = DockStyle.Fill; emptyLbl.AutoSize = false; emptyLbl.TextAlign = ContentAlignment.MiddleCenter;
            pane = new BlockPane();
            inspector = new InspectorPanel(pane);
            splitter = new InspectorSplitter { MinSize = Theme.Px(InspectorPanel.MinWidth), MinExtra = Theme.Px(220) };
            wordLbl = Theme.MutedLabel(""); wordLbl.Dock = DockStyle.Bottom; wordLbl.AutoSize = false; wordLbl.Height = Theme.Px(22); wordLbl.TextAlign = ContentAlignment.MiddleRight;
            wordTimer.Tick += delegate { wordTimer.Stop(); UpdateWords(); };
            page.Controls.Add(editor); page.Controls.Add(splitter); page.Controls.Add(inspector); page.Controls.Add(emptyLbl); page.Controls.Add(backlinks); page.Controls.Add(wordLbl); page.Controls.Add(toolbar); page.Controls.Add(savedLbl); page.Controls.Add(titleLbl);

            kindBox = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = Theme.Px(130), Margin = new Padding(0, 3, 8, 2) };
            kindBox.Items.AddRange(KindNames); kindBox.SelectedIndex = 0;
            kindBox.SelectedIndexChanged += delegate { if (!syncingKind && kindBox.SelectedIndex >= 0) { editor.SetBlockKind(Kinds[kindBox.SelectedIndex]); editor.Focus(); } };
            toolbar.Controls.Add(kindBox);
            boldBtn = Tool("B", "Bold (Ctrl+B)", editor.ToggleBold, FontStyle.Bold);
            italicBtn = Tool("I", "Italic (Ctrl+I)", editor.ToggleItalic, FontStyle.Italic);
            strikeBtn = Tool("S", "Strikethrough (Ctrl+Shift+X)", editor.ToggleStrike, FontStyle.Strikeout);
            codeBtn = Tool("</>", "Inline code (Ctrl+E)", editor.ToggleCode, FontStyle.Regular);
            var colourBtn = colourBtn0 = Tool("A ▾", "Text colour", null, FontStyle.Bold);
            colourBtn.Click += delegate { ShowColourGrid(false, colourBtn); };
            var markBtn = markBtn0 = Tool("Highlight ▾", "Highlight (Ctrl+Shift+H)", null, FontStyle.Regular);
            markBtn.Click += delegate { ShowColourGrid(true, markBtn); };
            Tool("Drawing", "Insert a drawing (or type / on an empty line)", editor.InsertDrawing, FontStyle.Regular);
            Tool("Board", "Insert a kanban board (or type / on an empty line)", editor.InsertBoard, FontStyle.Regular);
            Tool("Blocks", "Insert a ready-made block: banner, callout, cards, pricing… (or type / on an empty line)", OpenInsert, FontStyle.Regular);
            Tool("Link", "Link to a web page or another note", AskLink, FontStyle.Regular);
            Tool("Clear", "Remove formatting from the selection", editor.ClearFormatting, FontStyle.Regular);
            var styleBtn = Tool("Note style ▾", "Font, size and colours of the whole note", null, FontStyle.Regular);
            styleBtn.Click += delegate { StyleMenu().Show(styleBtn, new Point(0, styleBtn.Height)); };
            var exportBtn = Tool("Export ▾", "Save this note as a web page, or open it in your browser", null, FontStyle.Regular);
            exportBtn.Click += delegate { ExportMenu().Show(exportBtn, new Point(0, exportBtn.Height)); };

            editor.Changed += delegate { wordTimer.Stop(); wordTimer.Start(); dirty = true; savedLbl.Text = "Editing…"; saveTimer.Stop(); saveTimer.Start(); };
            editor.SelectionChanged += delegate { SyncKind(); SyncFormatButtons(); SyncInspector(); };
            editor.ImagePath = delegate(string rel) { try { return vault == null ? null : vault.Full(rel); } catch (Exception) { return null; } };
            editor.MyBlocks = delegate { return BlockLibrary.List(vault); };
            editor.BlockGalleryRequested += OpenInsert;
            editor.KeyDown += delegate(object s, KeyEventArgs e)
            {   // Esc closes the inspector when the editor has nothing selected (a drawing or a text selection takes Esc first)
                if (e.KeyCode == Keys.Escape && inspector.Visible && !editor.HasSelection && editor.ActiveDrawing == null) { CloseInspector(); e.Handled = true; }
            };
            inspector.CloseClicked += delegate { CloseInspector(); };
            inspector.Gallery.Chosen += InsertBlock;
            inspector.Gallery.DeleteMine = delegate(string n) { if (vault != null) BlockLibrary.Delete(vault, n); };
            page.SizeChanged += delegate { FitInspector(); };
            editor.SizeChanged += delegate { FitInspector(); };
            editor.LocationChanged += delegate { FitInspector(); };
            splitter.SplitterMoved += delegate { if (!overlayMode) SaveInspectorWidth(); };
            pane.PickColour = PickColour;
            pane.ImportImage = ImportImage;
            pane.Changed += delegate(BlockData d, string key) { int i = editor.SelectedHtmlIndex; if (i >= 0) editor.UpdateHtml(i, d, key); };
            pane.Duplicate += delegate { int i = editor.SelectedHtmlIndex; if (i >= 0) editor.DuplicateBlock(i); };
            pane.Delete += delegate { int i = editor.SelectedHtmlIndex; if (i >= 0) editor.DeleteBlock(i); editor.Focus(); };
            pane.SaveAsMine += SaveMine;
            editor.LinkClicked += OpenLink;
            saveTimer.Tick += delegate { saveTimer.Stop(); Flush(); };

            SetVault(Settings.NotesVault);
        }

        Button boldBtn, italicBtn, strikeBtn, codeBtn, colourBtn0, markBtn0;

        /// <summary>The state of each format button (what the selection, or the caret's typing style, has). Public for tests.</summary>
        public bool FormatActive(string which)
        {
            var b = which == "bold" ? boldBtn : which == "italic" ? italicBtn : which == "strike" ? strikeBtn : which == "code" ? codeBtn : which == "colour" ? colourBtn0 : markBtn0;
            return b != null && (b.Tag as string) == Theme.ToggleOn;
        }

        void SyncFormatButtons()
        {
            SetOn(boldBtn, editor.StyleActive(s => s.Bold));
            SetOn(italicBtn, editor.StyleActive(s => s.Italic));
            SetOn(strikeBtn, editor.StyleActive(s => s.Strike));
            SetOn(codeBtn, editor.StyleActive(s => s.Code));
            SetOn(colourBtn0, editor.StyleActive(s => s.Fore.HasValue));
            SetOn(markBtn0, editor.StyleActive(s => s.Back.HasValue));
        }

        static void SetOn(Button b, bool on)
        {
            if (b == null) return;
            string t = on ? Theme.ToggleOn : Theme.ToggleOff;
            if ((b.Tag as string) == t) return;
            b.Tag = t; Theme.Apply(b);
        }

        static readonly Dictionary<string, Font> toolFonts = new Dictionary<string, Font>();
        static Font ToolFont(FontStyle fs)
        {
            float pt = Theme.Pt(9.5f); string key = fs + "|" + pt;
            Font f;
            if (!toolFonts.TryGetValue(key, out f)) toolFonts[key] = f = new Font("Segoe UI", pt, fs);
            return f;
        }

        RoundButton Tool(string text, string tip, Action act, FontStyle fs)
        {
            var b = Theme.SecondaryButton(text);
            b.Font = ToolFont(fs); b.Margin = new Padding(0, 2, 4, 2);
            b.Kind = ButtonKind.Toolbar; b.Margin = new Padding(0, 2, Theme.Space(1), 2);
            b.AutoSize = false; b.Padding = Padding.Empty; b.Height = Theme.CompactHeight;
            b.Width = Math.Max(32, TextRenderer.MeasureText(text, b.Font).Width + 18);
            if (act != null) b.Click += delegate { act(); editor.Focus(); };
            Theme.Tip().SetToolTip(b, tip);
            toolbar.Controls.Add(b);
            return b;
        }

        // ================= theme =================

        public void ApplyTheme()
        {
            Sidebar.BackColor = tree.BackColor = hits.BackColor = Theme.Sidebar;
            tree.ForeColor = vaultLbl.ForeColor = newBtn.ForeColor = boardBtn.ForeColor = Theme.SidebarText;
            foreach (Control c in Sidebar.Controls) if (c is Panel) c.BackColor = Theme.Sidebar;
            searchWrap.BackColor = Theme.SidebarInput;
            vaultLbl.Font = Theme.Bold;
            search.BackColor = Theme.SidebarInput; search.ForeColor = Theme.SidebarText;
            newBtn.BackColor = Theme.Sidebar; newBtn.SurfaceText = Theme.SidebarText; newBtn.SurfaceHover = Theme.SidebarSel;
            boardBtn.BackColor = Theme.Sidebar; boardBtn.SurfaceText = Theme.SidebarText; boardBtn.SurfaceHover = Theme.SidebarSel;
            newBtn.Invalidate(); boardBtn.Invalidate();
            Theme.NativeTheme(tree, "");
            Theme.SlimScroll(tree); Theme.SlimScroll(hits);
            hits.Invalidate();
            editor.Invalidate();
        }

        // ================= vault =================

        void SetVault(string root)
        {
            if (!FlushOrWarn()) return;
            if (vault != null) { vault.Dispose(); vault = null; }
            current = null; editor.Visible = false; HideInspector();
            if (!string.IsNullOrEmpty(root) && Directory.Exists(root))
            {
                try { vault = new Vault(root); vault.ChangedOutside += OnChangedOutside; vault.Watch(); }
                catch (Exception ex) { vault = null; Theme.Message(Sidebar.FindForm(), "That folder can't be used as a vault: " + ex.Message, "Notes", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
            vaultLbl.Text = vault == null ? "Choose a vault folder  ▾" : Path.GetFileName(vault.Root.TrimEnd('\\')) + "  ▾";
            newBtn.Enabled = boardBtn.Enabled = search.Enabled = vault != null;
            RefreshTree();
            ShowEmpty();
            if (vault != null)
            {
                string last = ReadLastNote();
                var first = last ?? vault.Notes().OrderBy(n => n.Contains("\\") ? 1 : 0).ThenBy(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (first != null) Open(first);
            }
        }

        ContextMenuStrip VaultMenu()
        {
            var m = Theme.Menu();
            m.Items.Add("Choose a folder…", null, delegate { ChooseVault(null); });
            foreach (var kv in Vault.CloudFolders())
            {
                var path = kv.Value;
                m.Items.Add("Choose a folder in " + kv.Key + "…", null, delegate { ChooseVault(path); });
            }
            if (vault != null)
            {
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add("Show vault in File Explorer", null, delegate { Explore(vault.Root); });
                m.Items.Add("Open trash folder", null, delegate { Directory.CreateDirectory(vault.TrashDir); Explore(vault.TrashDir); });
            }
            return m;
        }

        void ChooseVault(string start)
        {
            using (var d = new FolderBrowserDialog { Description = "Choose the folder to keep your notes in. Notes are plain .md files, so other apps (and Dropbox, Google Drive or OneDrive) can use them too.", ShowNewFolderButton = true })
            {
                if (start != null && Directory.Exists(start)) d.SelectedPath = start;
                else if (vault != null) d.SelectedPath = vault.Root;
                if (d.ShowDialog(Sidebar.FindForm()) != DialogResult.OK) return;
                var root = d.SelectedPath;
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (Path.GetPathRoot(root) == root || root.StartsWith(win, StringComparison.OrdinalIgnoreCase))
                { Theme.Message(Sidebar.FindForm(), "Choose a folder of your own, not a whole drive or the Windows folder.", "Notes", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                Settings.NotesVault = root; Settings.SaveQuietly();
                SetVault(root);
            }
        }

        static void Explore(string path) { try { Shell.OpenFolder(path); } catch { } }

        void OnChangedOutside(string full)
        {
            if (Sidebar.IsDisposed || !Sidebar.IsHandleCreated) return;
            try
            {
              Sidebar.BeginInvoke((Action)delegate
              {
                var v = vault;
                if (v == null) return;
                treeTimer.Stop(); treeTimer.Start();
                string rel = null;
                try { if (full != null) rel = v.Rel(full); } catch (Exception) { }
                if (rel == null || current == null || !rel.Equals(current, StringComparison.OrdinalIgnoreCase)) return;
                if (!File.Exists(vault.Full(current))) { savedLbl.Text = "This note was moved or deleted outside Konbini."; return; }
                string text; try { text = vault.Read(current); } catch (IOException) { return; }
                if (text == MarkdownIO.Write(editor.Document)) return;
                if (dirty)
                {
                    var r = Theme.Message(Sidebar.FindForm(), "\"" + Path.GetFileNameWithoutExtension(current) + "\" was changed by another app while you were editing it.\n\nYes: keep your version (it replaces theirs).\nNo: load their version (your unsaved changes are lost).", "Notes", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (r == DialogResult.Yes) { Flush(); return; }
                }
                dirty = false; saveTimer.Stop();
                editor.Document = MarkdownIO.Parse(text);
                savedLbl.Text = "Reloaded: changed by another app.";
              });
            }
            catch (InvalidOperationException) { }
        }

        // ================= tree =================

        static bool IsDir(TreeNode n) { return n.Name == "dir"; }
        static string Rel(TreeNode n) { return n.Tag as string ?? ""; }
        string SelectedFolder()
        {
            var n = tree.SelectedNode;
            if (n == null) return "";
            return IsDir(n) ? Rel(n) : Path.GetDirectoryName(Rel(n)) ?? "";
        }

        readonly HashSet<string> boards = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static bool LooksLikeBoard(Vault vault, string rel)
        {
            try
            {
                using (var r = new StreamReader(vault.Full(rel)))
                {
                    var buf = new char[400]; int k = r.Read(buf, 0, buf.Length);
                    return new string(buf, 0, Math.Max(0, k)).TrimStart().StartsWith("```konbini-kanban");
                }
            }
            catch (Exception) { return false; }
        }

        /// <summary>The vault walk and the board sniffing (file reads), safe to run on any thread.</summary>
        static void GatherTree(Vault v, out List<string> folders, out List<string> notes, out HashSet<string> boardSet)
        {
            folders = v.Folders(); notes = v.Notes();
            boardSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var note in notes) if (LooksLikeBoard(v, note)) boardSet.Add(note);
        }

        int treeGen;

        /// <summary>The tree refresh for outside changes: the folder walk runs on a worker, the nodes are built on the UI thread.</summary>
        void RefreshTreeAsync()
        {
            var v = vault;
            if (v == null) { RefreshTree(); return; }
            int gen = ++treeGen;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<string> folders = null, notes = null; HashSet<string> boardSet = null; string error = null;
                try { GatherTree(v, out folders, out notes, out boardSet); }
                catch (Exception ex) { error = ex.Message; }
                if (Sidebar.IsDisposed) return;
                try
                {
                    Sidebar.BeginInvoke((Action)delegate
                    {
                        if (gen != treeGen || v != vault) return;
                        BuildTree(folders, notes, boardSet, error);
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        void RefreshTree()
        {
            treeGen++;
            List<string> folders = null, notes = null; HashSet<string> boardSet = null; string error = null;
            if (vault != null)
            {
                try { GatherTree(vault, out folders, out notes, out boardSet); }
                catch (Exception ex) { error = ex.Message; }
            }
            BuildTree(folders, notes, boardSet, error);
        }

        void BuildTree(List<string> folders, List<string> notes, HashSet<string> boardSet, string error)
        {
            boards.Clear();
            var open = new HashSet<string>(AllNodes(tree.Nodes).Where(n => IsDir(n) && n.IsExpanded).Select(Rel), StringComparer.OrdinalIgnoreCase);
            tree.BeginUpdate();
            try
            {
                tree.Nodes.Clear();
                if (vault == null) return;
                var dirs = new Dictionary<string, TreeNodeCollection>(StringComparer.OrdinalIgnoreCase) { { "", tree.Nodes } };
                if (error != null) { tree.Nodes.Add(new TreeNode("Can't read the vault: " + error)); return; }
                foreach (var f in folders.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    var parent = Path.GetDirectoryName(f) ?? "";
                    TreeNodeCollection coll; if (!dirs.TryGetValue(parent, out coll)) coll = tree.Nodes;
                    var n = new TreeNode(Path.GetFileName(f)) { Name = "dir", Tag = f };
                    coll.Add(n); dirs[f] = n.Nodes;
                    if (open.Contains(f)) n.Expand();
                }
                foreach (var note in notes.OrderBy(n => Path.GetFileName(n), StringComparer.OrdinalIgnoreCase))
                {
                    TreeNodeCollection coll; if (!dirs.TryGetValue(Path.GetDirectoryName(note) ?? "", out coll)) coll = tree.Nodes;
                    var n = new TreeNode(Path.GetFileNameWithoutExtension(note)) { Name = "note", Tag = note };
                    if (boardSet.Contains(note)) boards.Add(note);
                    coll.Add(n);
                }
            }
            finally { tree.EndUpdate(); }
            SelectCurrent();
        }
        bool selecting;
        TreeNode hoverNode;
        TreeNode dropNode; bool dropRoot; Panel treeWrap;
        readonly System.Windows.Forms.Timer dropTimer = new System.Windows.Forms.Timer { Interval = 700 };

        // The folder a dragged node would land in: the folder under the cursor, a note's parent, or the vault root (root = true).
        // Returns null with root = false when the drop is not allowed (into itself or its children).
        TreeNode DropFolder(Point pt, TreeNode dragged, out bool root)
        {
            var target = tree.GetNodeAt(pt);
            var f = target == null ? null : IsDir(target) ? target : target.Parent;
            root = f == null;
            if (f != null && IsDir(dragged))
                for (var p = f; p != null; p = p.Parent) if (p == dragged) { root = false; return null; }
            return f;
        }

        void SetDrop(TreeNode f, bool root)
        {
            if (f == dropNode && root == dropRoot) return;
            dropNode = f; dropRoot = root;
            dropTimer.Stop();
            if (f != null && !f.IsExpanded && f.Nodes.Count > 0) dropTimer.Start();
            tree.Invalidate(); if (treeWrap != null) treeWrap.Invalidate();
        }

        /// <summary>Keeps the tree's selected row on the open note (also scrolls it into view). Public for tests.</summary>
        public void SelectCurrent()
        {
            if (current != null)
            {
                var node = AllNodes(tree.Nodes).FirstOrDefault(x => !IsDir(x) && Rel(x).Equals(current, StringComparison.OrdinalIgnoreCase));
                if (node != null)
                {
                    if (tree.SelectedNode != node) { selecting = true; try { tree.SelectedNode = node; } finally { selecting = false; } }
                    node.EnsureVisible();
                }
            }
            tree.Invalidate();
        }

        /// <summary>The note path the tree has selected (tests).</summary>
        public string SelectedRel { get { return tree.SelectedNode == null ? null : Rel(tree.SelectedNode); } }
        public string CurrentRel { get { return current; } }

        void SetHover(TreeNode n)
        {
            if (n == hoverNode) return;
            var old = hoverNode; hoverNode = n;
            foreach (var x in new[] { old, n }) if (x != null && x.Bounds.Height > 0) tree.Invalidate(new Rectangle(0, x.Bounds.Y, tree.ClientSize.Width, tree.ItemHeight));
        }

        int ChevronX(TreeNode n) { return 12 + n.Level * tree.Indent; }

        static System.Drawing.Drawing2D.GraphicsPath RoundRect(Rectangle r, int d)
        {
            var p = new System.Drawing.Drawing2D.GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }

        void DrawTreeNode(object sender, DrawTreeNodeEventArgs e)
        {
            var n = e.Node;
            if (n.Bounds.Height <= 0) return;
            bool dir = IsDir(n), sel = n == tree.SelectedNode, hot = n == hoverNode && !sel;
            int y = n.Bounds.Y, h = tree.ItemHeight, w = tree.ClientSize.Width;
            var g = e.Graphics;
            using (var b = new SolidBrush(Theme.Sidebar)) g.FillRectangle(b, 0, y, w, h);
            if (n == dropNode)
            {
                var oldMode = g.SmoothingMode; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var ac = Theme.Accent;
                using (var path = RoundRect(new Rectangle(6, y + 1, Math.Max(8, w - 12), h - 2), 8))
                using (var b = new SolidBrush(Color.FromArgb(70, ac.R, ac.G, ac.B)))
                using (var pen = new Pen(ac, 1.5f)) { g.FillPath(b, path); g.DrawPath(pen, path); }
                g.SmoothingMode = oldMode;
            }
            else if (sel || hot)
            {
                var oldMode = g.SmoothingMode; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                Color a = Theme.Sidebar, s2 = Theme.SidebarSel;
                Color fill = sel ? s2 : Color.FromArgb((a.R + s2.R) / 2, (a.G + s2.G) / 2, (a.B + s2.B) / 2);
                using (var path = RoundRect(new Rectangle(6, y + 1, Math.Max(8, w - 12), h - 2), 8)) using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                g.SmoothingMode = oldMode;
            }
            int cx = ChevronX(n);
            if (dir && n.Nodes.Count > 0)
            {
                var oldMode = g.SmoothingMode; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                float my = y + h / 2f; bool open = n.IsExpanded;
                using (var pen = new Pen(Theme.SidebarMuted, 1.6f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round, LineJoin = System.Drawing.Drawing2D.LineJoin.Round })
                {
                    if (open) g.DrawLines(pen, new[] { new PointF(cx - 3.5f, my - 2f), new PointF(cx, my + 2f), new PointF(cx + 3.5f, my - 2f) });
                    else g.DrawLines(pen, new[] { new PointF(cx - 2f, my - 3.5f), new PointF(cx + 2f, my), new PointF(cx - 2f, my + 3.5f) });
                }
                g.SmoothingMode = oldMode;
            }
            int gs = Math.Max(12, (int)Math.Round(14 * g.DpiX / 96f));
            DrawGlyph(g, new Rectangle(cx + 10, y + (h - gs) / 2, gs, gs), dir ? (n.IsExpanded ? 1 : 0) : boards.Contains(Rel(n)) ? 3 : 2, sel);
            int tx = cx + 10 + gs + 6;
            var tr = new Rectangle(tx, y, Math.Max(1, w - tx - 12), h);
            TextRenderer.DrawText(g, n.Text, dir ? Theme.Bold : Theme.Body, tr, sel ? Color.White : dir ? Theme.SidebarMuted : Theme.SidebarText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        // kind: 0 folder, 1 open folder, 2 note, 3 board
        static void DrawGlyph(Graphics g, Rectangle r, int kind, bool sel)
        {
            var old = g.SmoothingMode; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Color c = sel ? Color.White : kind <= 1 ? Color.FromArgb(222, 175, 90) : Theme.SidebarMuted;
            float x = r.X + 1, y = r.Y + 1, w = r.Width - 2, h = r.Height - 2, pw = Math.Max(1.2f, r.Width / 11f);
            using (var pen = new Pen(c, pw) { LineJoin = System.Drawing.Drawing2D.LineJoin.Round })
            using (var br = new SolidBrush(Color.FromArgb(70, c)))
            using (var p = new System.Drawing.Drawing2D.GraphicsPath())
            {
                if (kind <= 1)
                {
                    float t = h * 0.22f, top = y + h * 0.15f;
                    if (kind == 0) p.AddLines(new[] { new PointF(x, top + h * 0.7f), new PointF(x, top), new PointF(x + w * 0.4f, top), new PointF(x + w * 0.5f, top + t), new PointF(x + w, top + t), new PointF(x + w, top + h * 0.7f) });
                    else p.AddLines(new[] { new PointF(x, top + h * 0.7f), new PointF(x, top), new PointF(x + w * 0.4f, top), new PointF(x + w * 0.5f, top + t), new PointF(x + w * 0.85f, top + t), new PointF(x + w * 0.85f, top + h * 0.7f), new PointF(x + w * 0.2f, top + h * 0.7f) });
                    p.CloseFigure(); g.FillPath(br, p); g.DrawPath(pen, p);
                    if (kind == 1) g.DrawLines(pen, new[] { new PointF(x + w * 0.2f, top + h * 0.7f), new PointF(x + w * 0.4f, top + t + h * 0.12f), new PointF(x + w, top + t + h * 0.12f), new PointF(x + w * 0.85f, top + h * 0.7f) });
                }
                else if (kind == 2)
                {
                    float fx = x + w * 0.15f, fw = w * 0.7f, f = fw * 0.35f;
                    p.AddLines(new[] { new PointF(fx, y), new PointF(fx + fw - f, y), new PointF(fx + fw, y + f), new PointF(fx + fw, y + h), new PointF(fx, y + h) });
                    p.CloseFigure(); g.DrawPath(pen, p);
                    g.DrawLine(pen, fx + fw * 0.2f, y + h * 0.5f, fx + fw * 0.8f, y + h * 0.5f);
                    g.DrawLine(pen, fx + fw * 0.2f, y + h * 0.72f, fx + fw * 0.65f, y + h * 0.72f);
                }
                else
                {
                    g.DrawRectangle(pen, x, y + h * 0.1f, w, h * 0.8f);
                    g.DrawLine(pen, x + w / 3f, y + h * 0.1f, x + w / 3f, y + h * 0.9f);
                    g.DrawLine(pen, x + w * 2 / 3f, y + h * 0.1f, x + w * 2 / 3f, y + h * 0.9f);
                    g.FillRectangle(br, x + w / 3f, y + h * 0.1f, w / 3f, h * 0.45f);
                }
            }
            g.SmoothingMode = old;
        }

        static IEnumerable<TreeNode> AllNodes(TreeNodeCollection c)
        {
            foreach (TreeNode n in c) { yield return n; foreach (var x in AllNodes(n.Nodes)) yield return x; }
        }

        ContextMenuStrip NodeMenu(TreeNode n)
        {
            var m = Theme.Menu();
            string folder = n == null ? "" : IsDir(n) ? Rel(n) : Path.GetDirectoryName(Rel(n)) ?? "";
            m.Items.Add("New note", null, delegate { NewNote(folder); });
            m.Items.Add("New board", null, delegate { NewBoard(folder); });
            m.Items.Add("New folder", null, delegate { var name = Prompt.Ask(Sidebar.FindForm(), "New folder", "Folder name:", "New folder"); if (name != null) Try(() => { vault.CreateFolder(folder, name); RefreshTree(); }); });
            if (n != null)
            {
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add("Rename…", null, delegate { RenameNode(n); });
                Theme.MarkDanger(m.Items.Add("Move to trash", null, delegate { TrashNode(n); }));
                m.Items.Add("Show in File Explorer", null, delegate { var p = vault.Full(Rel(n)); try { if (IsDir(n)) Shell.OpenFolder(p); else Shell.Reveal(p); } catch { } });
            }
            return m;
        }

        public void CmdNewNote() { NewNote(SelectedFolder()); }
        public void CmdNewBoard() { NewBoard(SelectedFolder()); }

        void NewNote(string folder)
        {
            if (vault == null) { ChooseVault(null); if (vault == null) return; }
            Try(() =>
            {
                var rel = vault.Create(folder, "Untitled");
                RefreshTree(); Open(rel);
                RenameNode(AllNodes(tree.Nodes).FirstOrDefault(x => Rel(x) == rel));
            });
        }

        void NewBoard(string folder)
        {
            if (vault == null) { ChooseVault(null); if (vault == null) return; }
            Try(() =>
            {
                var rel = vault.Create(folder, "New board");
                var d = new NoteDoc(); d.Blocks.Clear(); d.Blocks.Add(Block.NewBoard(null));
                vault.Write(rel, MarkdownIO.Write(d));
                RefreshTree(); Open(rel);
                RenameNode(AllNodes(tree.Nodes).FirstOrDefault(x => Rel(x) == rel));
            });
        }

        void RenameNode(TreeNode n)
        {
            if (n == null) return;
            var old = Rel(n);
            var name = Prompt.Ask(Sidebar.FindForm(), "Rename", "Name:", IsDir(n) ? Path.GetFileName(old) : Path.GetFileNameWithoutExtension(old));
            if (name == null) return;
            if (!IsDir(n) && old == current) Flush();
            Try(() =>
            {
                var moved = vault.Rename(old, name);
                if (current != null && (current == old || current.StartsWith(old + "\\", StringComparison.OrdinalIgnoreCase))) { current = moved + current.Substring(old.Length); titleLbl.Text = Path.GetFileNameWithoutExtension(current); }
                RefreshTree();
            });
        }

        void TrashNode(TreeNode n)
        {
            var rel = Rel(n);
            if (Theme.Message(Sidebar.FindForm(), "Move \"" + Path.GetFileNameWithoutExtension(rel) + "\" to the vault's trash folder?\n\nIt isn't deleted: you can bring it back from .konbini\\trash.", "Notes", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            bool wasOpen = current != null && (current == rel || current.StartsWith(rel + "\\", StringComparison.OrdinalIgnoreCase));
            if (wasOpen) { Flush(); current = null; editor.Visible = false; ShowEmpty(); }
            Try(() => { vault.Trash(rel); RefreshTree(); });
        }

        void Try(Action a)
        {
            try { a(); }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)) throw; Theme.Message(Sidebar.FindForm(), ex.Message, "Notes", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        // ================= search =================

        void RunSearch()
        {
            string q = search.Text.Trim();
            if (q.Length == 0 || vault == null) { hits.Visible = false; treeWrap.Visible = true; return; }
            int gen = ++searchGen; var v = vault;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Vault.Hit> found;
                try { found = v.Search(q, 200, () => gen != searchGen || Sidebar.IsDisposed); } catch (Exception) { found = new List<Vault.Hit>(); }
                if (Sidebar.IsDisposed) return;
                try
                {
                    Sidebar.BeginInvoke((Action)delegate
                    {
                        if (gen != searchGen) return;
                        hits.BeginUpdate(); hits.Items.Clear();
                        foreach (var h in found) hits.Items.Add(h);
                        hits.EndUpdate();
                        treeWrap.Visible = false; hits.Visible = true;
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        void DrawHit(object s, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var h = (Vault.Hit)hits.Items[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(sel ? Theme.SidebarSel : Theme.Sidebar)) e.Graphics.FillRectangle(b, e.Bounds);
            var r = e.Bounds; r.Inflate(-6, -3);
            TextRenderer.DrawText(e.Graphics, Path.GetFileNameWithoutExtension(h.Note), Theme.Bold, new Rectangle(r.X, r.Y, r.Width, 18), Theme.SidebarText, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, h.Text, Theme.Body, new Rectangle(r.X, r.Y + 18, r.Width, 18), Theme.SidebarMuted, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        // ================= open and save =================

        void ShowEmpty()
        {
            bool none = current == null;
            emptyLbl.Visible = none; editor.Visible = !none; toolbar.Visible = !none;
            titleLbl.Text = none ? "Notes" : Path.GetFileNameWithoutExtension(current);
            emptyLbl.Text = vault == null ? "Choose a folder to keep your notes in: click \"Choose a vault folder\" at the top of the sidebar.\nNotes are plain Markdown files, so they also open in Obsidian and other apps."
                : "Pick a note in the sidebar, or click New note.";
            if (none) { savedLbl.Text = ""; backlinks.Controls.Clear(); HideInspector(); }
        }

        public void Open(string rel)
        {
            if (vault == null || selecting) return;
            if (current != null && current.Equals(rel, StringComparison.OrdinalIgnoreCase)) { SelectCurrent(); Raise(); return; }
            if (!FlushOrWarn()) return;
            string text;
            try { text = vault.Read(rel); }
            catch (Exception ex)
            { if (!(ex is IOException || ex is UnauthorizedAccessException)) throw; Theme.Message(Sidebar.FindForm(), "Can't open this note: " + ex.Message, "Notes", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            current = rel;
            editor.Document = MarkdownIO.Parse(text);
            dirty = false;
            WriteLastNote(rel);
            UpdateWords();
            ShowEmpty();
            savedLbl.Text = "";
            SelectCurrent();
            LoadBacklinks();
            SyncKind();
            SyncInspector();
            Raise();
            editor.Focus();
        }

        string StatePath() { return Path.Combine(vault.Root, ".konbini", "state.txt"); }

        string ReadLastNote()
        {
            try
            {
                var p = StatePath();
                if (!File.Exists(p)) return null;
                var rel = File.ReadAllText(p).Trim();
                if (rel.Length == 0) return null;
                return vault.Notes().FirstOrDefault(n => n.Equals(rel, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception) { return null; }
        }

        void WriteLastNote(string rel)
        {
            try { var p = StatePath(); Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllText(p, rel); }
            catch (Exception) { }
        }

        /// <summary>Word and character count of the open note, e.g. "12 words · 70 characters".</summary>
        public string WordCountText { get { return wordLbl.Text; } }

        void UpdateWords()
        {
            if (current == null) { wordLbl.Text = ""; return; }
            var t = editor.Document.PlainText();
            int words = 0; bool inWord = false;
            foreach (char c in t) { if (char.IsWhiteSpace(c)) inWord = false; else if (!inWord) { inWord = true; words++; } }
            int chars = t.Replace("\n", "").Length;
            wordLbl.Text = words + (words == 1 ? " word" : " words") + " · " + chars + (chars == 1 ? " character" : " characters");
        }

        /// <summary>Notes shortcuts (Ctrl+N, Ctrl+Shift+N, Ctrl+F, Ctrl+S, Ctrl+O); the shell calls this only while the Notes page is shown.</summary>
        public bool HandleKey(Keys k)
        {
            if (vault == null) return false;
            switch (k)
            {
                case Keys.Control | Keys.N: NewNote(SelectedFolder()); return true;
                case Keys.Control | Keys.Shift | Keys.N: NewBoard(SelectedFolder()); return true;
                case Keys.Control | Keys.F: search.Focus(); search.SelectAll(); return true;
                case Keys.Control | Keys.S: Flush(); return true;
                case Keys.Control | Keys.O: ShowSwitcher(); return true;
            }
            return false;
        }

        public void ShowSwitcher()
        {
            if (vault == null) return;
            var owner = Sidebar.FindForm();
            using (var q = new QuickSwitcher(vault.Notes()))
            {
                Theme.Apply(q);
                if (owner != null) q.Location = new Point(owner.Left + (owner.Width - q.Width) / 2, owner.Top + 110);
                if (q.ShowDialog(owner) == DialogResult.OK && q.Chosen != null) Open(q.Chosen);
            }
        }

        void Raise() { var h = NoteOpened; if (h != null) h(this, EventArgs.Empty); }

        /// <summary>Saves the open note now if it has unsaved changes (autosave, switching notes or workspaces, closing).</summary>
        public bool Flush()
        {
            saveTimer.Stop();
            if (!dirty || current == null || vault == null) return true;
            try
            {
                DrawAssets.Sync(editor.Document, current, vault);
                vault.Write(current, MarkdownIO.Write(editor.Document));
                dirty = false;
                savedLbl.Text = "Saved " + DateTime.Now.ToString("t");
                return true;
            }
            catch (Exception ex)
            {
                savedLbl.Text = "Not saved: " + ex.Message;
                return false;
            }
        }

        /// <summary>Flush before leaving the open note; on failure tells the user and returns false so the caller keeps the note open.</summary>
        bool FlushOrWarn()
        {
            if (Flush()) return true;
            Theme.Message(Sidebar.FindForm(), "The open note couldn't be saved, so it stays open. " + savedLbl.Text, "Notes", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        int backlinkGen;

        void LoadBacklinks()
        {
            backlinks.Controls.Clear();
            var v = vault; var rel = current; int myGen = ++backlinkGen;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<string> links; try { links = v.Backlinks(rel, () => myGen != backlinkGen); } catch (Exception) { return; }
                if (View.IsDisposed) return;
                try
                {
                    View.BeginInvoke((Action)delegate
                    {
                        if (rel != current) return;
                        backlinks.Controls.Clear();
                        if (links.Count == 0) return;
                        backlinks.Controls.Add(new Label { Text = "Linked from:", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 3, 6, 0) });
                        foreach (var l in links.Take(30))
                        {
                            var target = l;
                            var ll = new LinkLabel { Text = Path.GetFileNameWithoutExtension(l), AutoSize = true, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentHover, Margin = new Padding(0, 3, 10, 0) };
                            ll.LinkClicked += delegate { Open(target); };
                            backlinks.Controls.Add(ll);
                        }
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        void OpenLink(string link)
        {
            if (link.StartsWith("[[") && link.EndsWith("]]"))
            {
                string name = link.Substring(2, link.Length - 4);
                var rel = vault == null ? null : vault.Resolve(name);
                if (rel != null) { Open(rel); return; }
                if (vault != null && Theme.Message(Sidebar.FindForm(), "There's no note called \"" + name + "\" yet. Create it?", "Notes", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    Try(() => { var created = vault.Create(Path.GetDirectoryName(current ?? "") ?? "", Path.GetFileName(name.Replace('/', '\\'))); RefreshTree(); Open(created); });
                return;
            }
            // Only web links open, in the browser. Nothing else is ever run.
            Uri u;
            if (Uri.TryCreate(link, UriKind.Absolute, out u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeMailto))
                try { Shell.Open(u.AbsoluteUri); } catch { }
        }

        void AskLink()
        {
            var cur = editor.LinkAtCaret ?? "";
            var v = Prompt.Ask(Sidebar.FindForm(), "Link", "A web address (https://…) or another note as [[Note name]]. Leave empty to remove the link.", cur);
            if (v == null) return;
            v = v.Trim();
            if (v.Length > 0 && !v.StartsWith("[[") && !v.Contains("://") && !v.StartsWith("mailto:"))
                v = vault != null && vault.Resolve(v) != null ? "[[" + v + "]]" : "https://" + v;
            editor.SetLink(v);
            editor.Focus();
        }

        void SyncKind()
        {
            int i = Array.IndexOf(Kinds, editor.CurrentKind);
            syncingKind = true; try { kindBox.SelectedIndex = i; } finally { syncingKind = false; }
        }

        // ================= colour and style menus =================

        static Bitmap Swatch(Color c)
        {
            var b = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(b)) { g.Clear(c); using (var p = new Pen(Color.FromArgb(80, 0, 0, 0))) g.DrawRectangle(p, 0, 0, 15, 15); }
            return b;
        }

        static List<Color> RecentColours()
        {
            var l = new List<Color>(recentColours);
            try { foreach (var c in Konbini.Colours.ColourDialog.RecentColours()) if (!l.Exists(x => (x.ToArgb() & 0xFFFFFF) == (c.ToArgb() & 0xFFFFFF))) l.Add(c); }
            catch (Exception ex) { if (!(ex is IOException || ex is UnauthorizedAccessException)) throw; }
            if (l.Count > 6) l.RemoveRange(6, l.Count - 6);
            return l;
        }

        static void RememberColour(Color c)
        {
            recentColours.RemoveAll(x => (x.ToArgb() & 0xFFFFFF) == (c.ToArgb() & 0xFFFFFF));
            recentColours.Insert(0, c);
            if (recentColours.Count > 6) recentColours.RemoveRange(6, recentColours.Count - 6);
        }

        void ApplyColour(bool highlight, Color? c)
        {
            if (highlight) editor.SetHighlight(c); else editor.SetForeColor(c);
        }

        /// <summary>The colour chooser for the text colour (or the highlight): a grid of squares applied to the editor's selection.
        /// Not yet in a window; <see cref="ShowColourGrid"/> pops it up. Public for tests.</summary>
        public ColourGrid BuildColourGrid(bool highlight)
        {
            var g = new ColourGrid(highlight ? "None" : "Default", highlight ? Highlights : TextColours, highlight ? HighlightNames : TextColourNames, highlight ? 6 : 9, RecentColours());
            var st = editor.CurrentStyle;
            g.Current = highlight ? st.Back : st.Fore;
            g.Picked += delegate(Color? c) { ApplyColour(highlight, c); };
            g.MoreRequested += delegate
            {
                var start = g.Current;
                ColourPopup.Dismiss(g);
                var c = PickColour(start); if (!c.HasValue) return;
                RememberColour(c.Value); ApplyColour(highlight, c); editor.Focus();
            };
            return g;
        }

        void ShowColourGrid(bool highlight, Control anchor)
        {
            ColourPopup.Show(anchor, new Point(0, anchor.Height), BuildColourGrid(highlight), delegate { editor.Focus(); });
        }

        Color? PickColour(Color? start)
        {
            return Konbini.Colours.ColourDialog.Pick(Sidebar.FindForm(), start);
        }

        ContextMenuStrip StyleMenu()
        {
            var st = editor.Document.Style;
            var m = Theme.Menu();
            var font = new ToolStripMenuItem("Font");
            foreach (var f in Fonts)
            {
                var name = f;
                var it = new ToolStripMenuItem(f) { Checked = (st.Font == "" ? "Segoe UI" : st.Font) == f };
                it.Click += delegate { st.Font = name == "Segoe UI" ? "" : name; editor.DocStyleChanged(); };
                font.DropDownItems.Add(it);
            }
            m.Items.Add(font);
            var size = new ToolStripMenuItem("Text size");
            foreach (var sz in new[] { 10f, 11f, 12f, 13f, 14f, 16f })
            {
                var v = sz;
                var it = new ToolStripMenuItem(sz + " pt") { Checked = (st.Size > 0 ? st.Size : 11f) == sz };
                it.Click += delegate { st.Size = v == 11f ? 0 : v; editor.DocStyleChanged(); };
                size.DropDownItems.Add(it);
            }
            m.Items.Add(size);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Text colour…", st.Text.HasValue ? Swatch(st.Text.Value) : null, delegate { var c = PickColour(st.Text); if (c.HasValue) { st.Text = c; editor.DocStyleChanged(); } });
            m.Items.Add("Page colour…", st.Background.HasValue ? Swatch(st.Background.Value) : null, delegate { var c = PickColour(st.Background); if (c.HasValue) { st.Background = c; editor.DocStyleChanged(); } });
            m.Items.Add("Accent colour (links, quotes, to-dos)…", st.Accent.HasValue ? Swatch(st.Accent.Value) : null, delegate { var c = PickColour(st.Accent); if (c.HasValue) { st.Accent = c; editor.DocStyleChanged(); } });
            m.Items.Add(new ToolStripSeparator());
            var reset = m.Items.Add("Reset to the app's look", null, delegate { st.Font = ""; st.Size = 0; st.Text = st.Background = st.Accent = null; editor.DocStyleChanged(); });
            reset.Enabled = !st.IsEmpty;
            return m;
        }

        // ================= blocks and export =================

        string ImportImage(string path)
        {
            if (vault == null) return null;
            string err; var rel = BlockLibrary.ImportImage(vault, path, out err);
            if (rel == null) Theme.Message(Sidebar.FindForm(), err ?? "Couldn't add that picture.", "Notes", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return rel;
        }

        // ================= inspector (insert a block / block properties) =================

        /// <summary>The right-hand inspector. Public for tests.</summary>
        public InspectorPanel Inspector { get { return inspector; } }
        /// <summary>True while the inspector overlays the editor (a narrow page) instead of squeezing it. For tests.</summary>
        public bool InspectorOverlays { get { return overlayMode; } }

        /// <summary>Opens the inspector on the block gallery (the Blocks button and the / menu).</summary>
        public void OpenInsert()
        {
            if (vault == null || current == null) return;
            insertOrigin = true;
            inspector.SetMode(InspectorMode.Insert);
            ShowInspector();
            RefreshGallery();
        }

        void RefreshGallery()
        {
            if (vault == null) return;
            inspector.Gallery.Setup(editor.NoteText, editor.NotePage, editor.BlockAccent, editor.NoteFont, editor.NoteSize, editor.BlockImage, BlockLibrary.List(vault));
        }

        void InsertBlock(BlockData d)
        {
            if (vault == null || current == null || d == null) return;
            editor.InsertHtml(d);      // leaves the new block selected and gives the editor focus
            SyncInspector();
        }

        void ShowInspector()
        {
            if (!inspector.Visible) inspector.Visible = true;
            FitInspector();
            page.PerformLayout();
        }

        void HideInspector()
        {
            insertOrigin = false;
            inspector.Visible = false; splitter.Visible = false;
        }

        void CloseInspector()
        {
            HideInspector();
            editor.Focus();
        }

        /// <summary>Follows the editor's selection: a selected block opens Properties; with nothing selected, Properties closes
        /// (or goes back to Insert if the user opened Insert).</summary>
        void SyncInspector()
        {
            var d = current == null ? null : editor.SelectedHtmlData;
            if (d != null)
            {
                if (!inspector.Visible) ShowInspector();
                if (inspector.Mode != InspectorMode.Properties) inspector.SetMode(InspectorMode.Properties);
                pane.Sync(d);
                inspector.SetMode(InspectorMode.Properties);
                return;
            }
            pane.Sync(null);
            if (inspector.Visible && inspector.Mode == InspectorMode.Properties)
            {
                if (insertOrigin && current != null) OpenInsert(); else HideInspector();
            }
        }

        /// <summary>Docks the inspector (with its splitter) at the right, or lays it over the editor's right side when the page is narrow.</summary>
        void FitInspector()
        {
            if (fitting || page == null || inspector == null) return;
            fitting = true;
            try
            {
                // The editor may sit inside a slim-scrollbar host; position whatever is the page's direct child.
                Control ed = editor;
                while (ed != null && ed.Parent != page) ed = ed.Parent;
                if (ed == null || inspector.Parent != page || splitter.Parent != page) return;
                bool show = inspector.Visible;
                bool overlay = page.ClientSize.Width < Theme.Px(720);
                int w = InspectorPanel.ScaledWidth(Settings.NotesInspectorWidth);
                splitter.Visible = show && !overlay;
                if (overlay)
                {
                    w = Math.Max(Theme.Px(200), Math.Min(w, page.ClientSize.Width - Theme.Px(40)));
                    if (inspector.Dock != DockStyle.None) inspector.Dock = DockStyle.None;
                    if (show) inspector.Bounds = new Rectangle(ed.Right - w, ed.Top, w, Math.Max(10, ed.Height));
                    if (page.Controls.GetChildIndex(inspector) != 0) inspector.BringToFront();
                    overlayMode = true;
                }
                else
                {
                    if (overlayMode || inspector.Dock != DockStyle.Right)
                    {
                        inspector.Dock = DockStyle.Right;
                        page.Controls.SetChildIndex(ed, 0); page.Controls.SetChildIndex(splitter, 1); page.Controls.SetChildIndex(inspector, 2);
                        overlayMode = false;
                    }
                    if (inspector.Width != w) inspector.Width = w;
                }
            }
            finally { fitting = false; }
        }

        void SaveInspectorWidth()
        {
            int w = Math.Max(Theme.Px(InspectorPanel.MinWidth), Math.Min(Theme.Px(InspectorPanel.MaxWidth), inspector.Width));
            if (w != inspector.Width) inspector.Width = w;
            Settings.NotesInspectorWidth = InspectorPanel.UnscaledWidth(w);
            Settings.SaveQuietly();
        }

        void SaveMine()
        {
            var d = editor.SelectedHtmlData; if (d == null || vault == null) return;
            var name = Prompt.Ask(Sidebar.FindForm(), "Save as my block", "Name:", d.T.Name);
            if (name == null) return;
            try { var n = BlockLibrary.Save(vault, name, d); savedLbl.Text = "Saved \"" + n + "\" in My blocks."; if (inspector.Visible && inspector.Mode == InspectorMode.Insert) RefreshGallery(); }
            catch (Exception ex) { if (!(ex is IOException || ex is UnauthorizedAccessException)) throw; Theme.Message(Sidebar.FindForm(), "Couldn't save the block: " + ex.Message, "Notes", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        ContextMenuStrip ExportMenu()
        {
            var m = Theme.Menu();
            m.Items.Add("Export HTML…", null, delegate { ExportHtml(); });
            m.Items.Add("Open in browser", null, delegate { OpenInBrowser(); });
            return m;
        }

        /// <summary>The open note as a self-contained HTML page.</summary>
        public string BuildHtml()
        {
            Func<string, string> img = delegate(string rel) { try { return vault.Full(rel); } catch (Exception) { return null; } };
            Func<string, string> link = delegate(string name)
            {
                var r = vault.Resolve(name);
                return r == null ? null : Uri.EscapeDataString(Path.GetFileNameWithoutExtension(r)) + ".html";
            };
            return HtmlExport.Build(editor.Document, Path.GetFileNameWithoutExtension(current), img, link);
        }

        void ExportHtml()
        {
            if (vault == null || current == null) return;
            using (var d = new SaveFileDialog { Filter = "Web page (*.html)|*.html", FileName = HtmlExport.FileName(current), OverwritePrompt = true, Title = "Export as HTML" })
            {
                if (d.ShowDialog(Sidebar.FindForm()) != DialogResult.OK) return;
                try { File.WriteAllText(d.FileName, BuildHtml(), new System.Text.UTF8Encoding(false)); savedLbl.Text = "Exported " + Path.GetFileName(d.FileName); }
                catch (Exception ex) { if (!(ex is IOException || ex is UnauthorizedAccessException)) throw; Theme.Message(Sidebar.FindForm(), "Couldn't write that file: " + ex.Message, "Notes", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        /// <summary>Writes the page into a Konbini temp folder (removed on exit) and returns its path.</summary>
        public string WriteTempHtml()
        {
            if (exportTemp == null)
            {
                exportTemp = Path.Combine(Path.GetTempPath(), "Konbini-notes-" + Process.GetCurrentProcess().Id);
                exitHandler = delegate { CleanTemp(); }; AppDomain.CurrentDomain.ProcessExit += exitHandler;
            }
            Directory.CreateDirectory(exportTemp);
            var file = Path.Combine(exportTemp, HtmlExport.FileName(current));
            File.WriteAllText(file, BuildHtml(), new System.Text.UTF8Encoding(false));
            return file;
        }

        EventHandler exitHandler;
        void CleanTemp() { try { if (exportTemp != null && Directory.Exists(exportTemp)) Directory.Delete(exportTemp, true); } catch (Exception) { } }

        void OpenInBrowser()
        {
            if (vault == null || current == null) return;
            try { Shell.Open(WriteTempHtml()); }
            catch (Exception ex) { if (!(ex is IOException || ex is UnauthorizedAccessException || ex is System.ComponentModel.Win32Exception)) throw; Theme.Message(Sidebar.FindForm(), "Couldn't open the page: " + ex.Message, "Notes", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        public void Dispose()
        {
            Flush(); CleanTemp();
            if (exitHandler != null) { AppDomain.CurrentDomain.ProcessExit -= exitHandler; exitHandler = null; }
            wordTimer.Dispose(); saveTimer.Dispose(); treeTimer.Dispose(); dropTimer.Dispose(); searchTimer.Dispose();
            if (vault != null) { vault.Dispose(); vault = null; }
            View.Dispose(); Sidebar.Dispose();
        }
    }

    /// <summary>A small themed text prompt (WinForms has none).</summary>
    public static class Prompt
    {
        /// <summary>Test switch: answers every prompt with this function's result (null = cancel) instead of showing the dialog.</summary>
        public static Func<string, string> AutoAnswer;

        public static string Ask(IWin32Window owner, string title, string label, string value)
        {
            if (AutoAnswer != null) return AutoAnswer(value);
            using (var f = new ThemedForm { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Font = Theme.Body, Padding = new Padding(14) })
            {
                var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
                var lbl = new Label { Text = label, AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 6) };
                var box = new TextBox { Text = value ?? "", Width = 420 };
                var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Width = 420, Margin = new Padding(0, 12, 0, 0) };
                var ok = Theme.PrimaryButton("OK"); ok.DialogResult = DialogResult.OK;
                var cancel = Theme.SecondaryButton("Cancel"); cancel.DialogResult = DialogResult.Cancel;
                buttons.Controls.Add(ok); buttons.Controls.Add(cancel);
                flow.Controls.Add(lbl); flow.Controls.Add(box); flow.Controls.Add(buttons);
                f.Controls.Add(flow);
                f.AcceptButton = ok; f.CancelButton = cancel;
                Ui.FrameBoxes(f);
                Theme.Apply(f);
                f.BackColor = Theme.Bg;
                f.Shown += delegate { box.SelectAll(); box.Focus(); };
                return f.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
            }
        }
    }

    /// <summary>The notes tree: double-buffered so hover and selection repaints don't flicker.</summary>
    public class NoteTree : TreeView
    {
        public NoteTree() { DoubleBuffered = true; }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SendMessage(Handle, 0x112C /*TVM_SETEXTENDEDSTYLE*/, (IntPtr)0x4 /*TVS_EX_DOUBLEBUFFER*/, (IntPtr)0x4); }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        public void ScrollLines(bool down) { SendMessage(Handle, 0x115 /*WM_VSCROLL*/, (IntPtr)(down ? 1 : 0), IntPtr.Zero); }
    }
}
