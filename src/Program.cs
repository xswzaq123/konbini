using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Konbini
{
    static class Program
    {
        // One Konbini per Windows user session. A second launch asks the first window to come forward and exits.
        static readonly string InstanceName = @"Local\Konbini-single-instance";
        internal static readonly int ShowMessage = RegisterWindowMessage("Konbini-show-window");

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int RegisterWindowMessage(string name);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);

        [STAThread]
        static void Main(string[] args)
        {
            // After "Restart now" the new copy waits for the old one to release the lock instead of treating it as a second instance.
            bool restarted = Array.IndexOf(args, "--restarted") >= 0, first;
            using (var instance = new System.Threading.Mutex(false, InstanceName))
            {
                try { first = instance.WaitOne(restarted ? 15000 : 0); } catch (System.Threading.AbandonedMutexException) { first = true; }
                if (!first)
                {
                    PostMessage((IntPtr)0xFFFF, ShowMessage, IntPtr.Zero, IntPtr.Zero);   // HWND_BROADCAST
                    return;
                }
                try { Run(); } finally { instance.ReleaseMutex(); }
            }
        }

        static void Run()
        {
            Settings.Load();
            Theme.Refresh();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    public class MainForm : ThemedForm
    {
        private readonly List<ITool> tools = ToolRegistry.All();
        private readonly HomeTool home = new HomeTool();
        private readonly Panel content;
        private readonly ListBox nav;
        private readonly TextBox search;
        private readonly Button settingsBtn;
        private readonly Panel settingsRule;
        private readonly Dictionary<ITool, Control> views = new Dictionary<ITool, Control>();
        private Control settingsView;
        private Panel sidebar, searchBox;
        private WorkspaceSwitch wsSwitch;
        private Notes.NotesWorkspace notes;
        private Control[] toolSide;
        private bool inNotes;
        private ITool toolBeforeNotes;

        public MainForm()
        {
            Text = "Konbini — Tool Library";
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            MinimumSize = new Size(860, 560);
            ApplyStartSize();
            Font = Theme.Body;

            sidebar = new Panel { Dock = DockStyle.Left, Width = 232 + (Theme.Px(232) - 232) * 2 / 3, Padding = new Padding(14, 16, 14, 12), Tag = Theme.SidebarTag };
            var brand = new Label { Text = "◆ Konbini", Dock = DockStyle.Top, Height = Theme.Px(46), ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", Theme.Pt(14f)), Padding = new Padding(2, 0, 0, 0), Cursor = Cursors.Hand };
            brand.Click += delegate { if (inNotes) SwitchWorkspace(false); else GoHome(); };
            HomeTool.Tools = tools.Where(Settings.IsEnabled).ToList();
            HomeTool.Open = OpenToolWith;
            HomeTool.PanelFor = PanelFor;
            // Borderless search field inside a padded "pill" so it doesn't get the harsh system border.
            searchBox = new Panel { Dock = DockStyle.Top, Height = Theme.Px(34), Padding = new Padding(10, 8, 10, 6) };
            search = new TextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, Font = Theme.Body };
            searchBox.Controls.Add(search);
            searchBox.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var p = Theme.RoundRect(new RectangleF(0, 0, searchBox.Width - 1, searchBox.Height - 1), 8))
                using (var b = new SolidBrush(Theme.SidebarInput)) e.Graphics.FillPath(b, p);
            };
            SetCue(search, "Search tools…");
            var gap = new Panel { Dock = DockStyle.Top, Height = 14 };
            nav = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
                DrawMode = DrawMode.OwnerDrawVariable, ItemHeight = Theme.Px(34), IntegralHeight = false };
            // Group headers get their own taller rows: room above for a divider, the heading sitting just over its tools.
            nav.MeasureItem += (s, e) =>
            {
                bool header = e.Index >= 0 && e.Index < nav.Items.Count && nav.Items[e.Index] is string;
                e.ItemHeight = !header ? Theme.Px(34) : e.Index > 0 && !(nav.Items[e.Index - 1] is HomeTool) ? HeaderRow : HeaderRow - 14;
            };
            nav.DrawItem += DrawNavItem;
            HookFavorites();
            // With many tools the list scrolls: the slim themed scrollbar replaces the native one.
            Theme.SlimScroll(nav);
            nav.SelectedIndexChanged += delegate
            {
                if (reverting) return;
                var t = nav.SelectedItem as ITool;
                if (t == null || t == currentTool) return;
                if (BlockedByRun()) { reverting = true; try { nav.SelectedItem = currentTool; if (nav.SelectedItem != currentTool) nav.ClearSelected(); } finally { reverting = false; } return; }
                ShowTool(t);
            };
            settingsBtn = new Button { Text = "⚙   Settings", Dock = DockStyle.Bottom, Height = Theme.Px(38), FlatStyle = FlatStyle.Flat,
                TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0), Cursor = Cursors.Hand };
            settingsBtn.FlatAppearance.BorderSize = 0;
            settingsBtn.Click += delegate { if (content.Controls.Count == 0 || content.Controls[0] != settingsView) { if (!BlockedByRun()) ShowSettings(); } };
            sidebar.Controls.Add(nav); sidebar.Controls.Add(gap); sidebar.Controls.Add(search); SlimScrolling.AttachNow(nav);
            toolSide = new Control[] { nav, gap, search };
            // Tools | Notes, under the brand (docked controls added later sit higher). Hidden while Notes is off.
            wsSwitch = new WorkspaceSwitch { Dock = DockStyle.Top, Height = Theme.Px(44), Visible = Settings.IsEnabled(Settings.NotesName) };
            wsSwitch.Picked += delegate { SwitchWorkspace(wsSwitch.NotesSelected); };
            sidebar.Controls.Add(wsSwitch);
            sidebar.Controls.Add(brand);
            // A divider and some space so Settings doesn't read as one more tool in the list
            settingsRule = new Panel { Dock = DockStyle.Bottom, Height = 1 };
            sidebar.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 6, BackColor = Color.Transparent });
            sidebar.Controls.Add(settingsRule);
            sidebar.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 8, BackColor = Color.Transparent });
            sidebar.Controls.Add(settingsBtn);

            content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 18, 24, 18) };
            Controls.Add(content);
            Controls.Add(sidebar);

            search.TextChanged += delegate { Populate(); };
            // Esc clears the search; Enter opens the first match.
            search.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape && search.TextLength > 0) { search.Clear(); e.Handled = e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Enter && search.TextLength > 0)
                {
                    foreach (var it in nav.Items) if (it is ITool && !(it is HomeTool)) { nav.SelectedItem = it; break; }
                    e.Handled = e.SuppressKeyPress = true;
                }
            };
            Populate();
            GoHome();

            ApplyTheme();
            Settings.Changed += OnSettingsChanged;
            if (Settings.LastWorkspace == "notes" && Settings.IsEnabled(Settings.NotesName)) SwitchWorkspace(true);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.K)) { ShowPalette(); return true; }
            if (inNotes && notes != null && content.Controls.Count > 0 && content.Controls[0] == notes.View && notes.HandleKey(keyData)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>Ctrl+K: tools, Settings and actions in one searchable list.</summary>
        private void ShowPalette()
        {
            var items = new List<PaletteItem>();
            Action<ITool> add = t => items.Add(new PaletteItem("Tool", t.Name, t.Category, () => { if (inNotes) SwitchWorkspace(false); ShowTool(t); }));
            add(home);
            foreach (var t in tools.Where(Settings.IsEnabled)) add(t);
            items.Add(new PaletteItem("Action", "Open Settings", "Action", () => { if (inNotes) SwitchWorkspace(false); ShowSettings(); }));
            items.Add(new PaletteItem("Action", "Toggle dark / light theme", "Action", () => { Settings.ThemeMode = Theme.IsDark ? Settings.ThemeLight : Settings.ThemeDark; Settings.Save(); }));
            items.Add(new PaletteItem("Action", "Open settings folder", "Action", () => { try { Shell.OpenFolder(System.IO.Path.GetDirectoryName(Settings.FilePath)); } catch (Exception ex) { Theme.Message(this, "Couldn't open the folder: " + ex.Message, "Konbini", MessageBoxButtons.OK, MessageBoxIcon.Warning); } }));
            if (Settings.IsEnabled(Settings.NotesName))
            {
                items.Add(new PaletteItem("Action", inNotes ? "Switch to Tools" : "Switch to Notes", "Workspace", () => SwitchWorkspace(!inNotes)));
                items.Add(new PaletteItem("Action", "New note", "Notes", () => { if (!inNotes) SwitchWorkspace(true); if (notes != null) notes.CmdNewNote(); }));
                items.Add(new PaletteItem("Action", "New board", "Notes", () => { if (!inNotes) SwitchWorkspace(true); if (notes != null) notes.CmdNewBoard(); }));
            }
            using (var p = new CommandPalette(items))
            {
                Theme.Apply(p);
                p.Location = new Point(Left + (Width - p.Width) / 2, Top + Theme.Px(110));
                if (p.ShowDialog(this) == DialogResult.OK && p.Chosen != null) { var run = p.Chosen.Run; BeginInvoke((Action)(() => run())); }
            }
        }

        private void UpdateTitle()
        {
            string cur = inNotes && notes != null ? notes.CurrentRel : null;
            Text = cur != null ? System.IO.Path.GetFileNameWithoutExtension(cur) + " — Konbini" : "Konbini — Tool Library";
        }

        /// <summary>Swaps the sidebar between Tools and Notes. Each keeps its own page: Tools returns to the last tool.</summary>
        private void SwitchWorkspace(bool toNotes)
        {
            FreezeForm();
            try { SwitchWorkspaceCore(toNotes); } finally { ThawForm(); }
        }

        private void SwitchWorkspaceCore(bool toNotes)
        {
            if (toNotes == inNotes) { if (toNotes && notes != null) ShowPage(notes.View); wsSwitch.NotesSelected = inNotes; return; }
            if (toNotes && !Settings.IsEnabled(Settings.NotesName)) { wsSwitch.NotesSelected = false; return; }
            if (toNotes && BlockedByRun()) { wsSwitch.NotesSelected = false; return; }
            sidebar.SuspendLayout();
            if (toNotes)
            {
                if (notes == null)
                {
                    notes = new Notes.NotesWorkspace();
                    notes.NoteOpened += delegate { UpdateTitle(); if (inNotes && (content.Controls.Count == 0 || content.Controls[0] != notes.View)) { settingsBtn.BackColor = Theme.Sidebar; ShowPage(notes.View); } };
                    sidebar.Controls.Add(notes.Sidebar);
                    sidebar.Controls.SetChildIndex(notes.Sidebar, 0);   // docked last, so it fills what's left
                    Theme.Apply(notes.View); notes.ApplyTheme();
                }
                toolBeforeNotes = currentTool;
                foreach (var c in toolSide) c.Visible = false;
                notes.Sidebar.Visible = true;
                inNotes = true;
                currentTool = null;
                reverting = true; try { nav.ClearSelected(); } finally { reverting = false; }
                settingsBtn.BackColor = Theme.Sidebar;
                ShowPage(notes.View);
            }
            else
            {
                notes.Flush();
                notes.Sidebar.Visible = false;
                foreach (var c in toolSide) c.Visible = true;
                inNotes = false;
                var t = toolBeforeNotes != null && Settings.IsEnabled(toolBeforeNotes) ? toolBeforeNotes : home;
                SelectInNav(t);
            }
            sidebar.ResumeLayout(true);
            wsSwitch.NotesSelected = inNotes;
            UpdateTitle();
            Settings.LastWorkspace = inNotes ? "notes" : "tools"; Settings.SaveQuietly();
        }

        /// <summary>Notes turned off in Settings: back to Tools, and the workspace is saved and freed.</summary>
        private void ApplyWorkspaceSettings()
        {
            bool on = Settings.IsEnabled(Settings.NotesName);
            wsSwitch.Visible = on;
            if (on || notes == null) return;
            if (inNotes) SwitchWorkspace(false);
            sidebar.Controls.Remove(notes.Sidebar);
            notes.Dispose(); notes = null;
            BeginInvoke((Action)Memory.CompactInBackground);
        }

        private bool? appliedDark;   // the theme the window was last coloured for
        private void OnSettingsChanged(object s, EventArgs e)
        {
            // Recolouring every page is expensive; only do it when the theme itself changed (tool toggles, favourites etc. also raise Changed).
            if (appliedDark != Theme.IsDark) ApplyTheme();
            ApplyToolSettings(); ApplyWorkspaceSettings();
        }

        /// <summary>Turned-off tools leave the sidebar and Home, and a page already built for one is disposed, so it
        /// holds no memory, thumbnails or workers. Turning one back on builds it fresh the next time it's opened.</summary>
        private void ApplyToolSettings()
        {
            HomeTool.Tools = tools.Where(Settings.IsEnabled).ToList();
            bool freed = false;
            foreach (var t in views.Keys.Where(t => !Settings.IsEnabled(t)).ToList())
            {
                var view = views[t];
                if (view.Parent != null) continue; // on screen (can't happen from Settings, but never pull a page from under the user)
                if (Descendants(view).OfType<BatchImagePanel>().Any(p => p.Busy) || Descendants(view).OfType<IBusy>().Any(b => b.Busy)) continue;
                views.Remove(t);
                view.Dispose();
                freed = true;
            }
            Populate();
            if (freed) BeginInvoke((Action)Memory.CompactInBackground);
        }

        private void ApplyTheme()
        {
            appliedDark = Theme.IsDark;
            SuspendLayout();
            BackColor = Theme.Bg;
            sidebar.BackColor = nav.BackColor = searchBox.BackColor = Theme.Sidebar;
            search.BackColor = Theme.SidebarInput; search.ForeColor = Theme.SidebarText;
            nav.ForeColor = Theme.SidebarText;
            settingsBtn.ForeColor = Theme.SidebarText;
            settingsBtn.BackColor = settingsView != null && settingsView.Parent != null ? Theme.SidebarSel : Theme.Sidebar;
            settingsBtn.FlatAppearance.MouseOverBackColor = Theme.SidebarSel;
            settingsRule.BackColor = Theme.SidebarSel;
            nav.Invalidate(); searchBox.Invalidate();
            wsSwitch.Invalidate();
            if (notes != null) { notes.ApplyTheme(); if (notes.View.Parent == null) Theme.Apply(notes.View); }
            Theme.Apply(content);
            // Cached pages that aren't on screen right now need recolouring too.
            foreach (var v in views.Values) if (v.Parent == null) Theme.Apply(v);
            if (settingsView != null && settingsView.Parent == null) Theme.Apply(settingsView);
            Theme.TitleBar(this);
            ResumeLayout();
            Invalidate(true);
        }

        // Items are category header strings followed by tools.
        private void Populate()
        {
            string q = search.Text.Trim();
            var sel = nav.SelectedItem;
            nav.BeginUpdate();
            nav.Items.Clear();
            if (q == "" || "home".IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) nav.Items.Add(home);
            Func<ITool, bool> match = t => Settings.IsEnabled(t) && (q == "" || (t.Name + " " + t.Category + " " + t.Description)
                         .IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            // Favourites first, in the user's order; they're moved out of their category so each tool is listed once.
            var favs = Settings.FavoriteTools.Select(n => tools.FirstOrDefault(t => t.Name == n)).Where(t => t != null && match(t)).ToList();
            if (favs.Count > 0) { nav.Items.Add(FavHeader); foreach (var t in favs) nav.Items.Add(t); }
            foreach (var g in tools.Where(t => match(t) && !favs.Contains(t)).GroupBy(t => t.Category).OrderBy(g => g.Key))
            {
                nav.Items.Add(g.Key.ToUpperInvariant());
                foreach (var t in g.OrderBy(t => t.Name)) nav.Items.Add(t);
            }
            nav.EndUpdate();
            if (sel != null && nav.Items.Contains(sel)) nav.SelectedItem = sel;
        }

        private static readonly int HeaderRow = 34 + Theme.Px(14); // divider gap + heading

        private const string FavHeader = "★  FAVOURITES";

        // One soft colour per category, used sparingly: the group's dot and header tint, and the selected tool's bar.
        // The sidebar is dark in both themes, so these are picked for a dark background.
        private static readonly Color FavColour = Color.FromArgb(251, 191, 36);
        private static Color CategoryColour(string category)
        {
            switch ((category ?? "").ToUpperInvariant())
            {
                case "AUDIO": return Color.FromArgb(245, 165, 36);   // amber
                case "FILES": return Color.FromArgb(148, 163, 184);  // slate
                case "IMAGES": return Color.FromArgb(52, 211, 153);  // green
                case "OTHER": return Color.FromArgb(56, 189, 248);   // sky
                case "PDF": return Color.FromArgb(248, 113, 113);    // red
                case "VIDEO": return Color.FromArgb(167, 139, 250);  // violet
                default: return Theme.Accent;
            }
        }

        private static Color Blend(Color a, Color b, double t)
        {
            return Color.FromArgb((int)(a.R * t + b.R * (1 - t)), (int)(a.G * t + b.G * (1 - t)), (int)(a.B * t + b.B * (1 - t)));
        }

        private static bool IsFavorite(ITool t) { return t != null && Settings.FavoriteTools.Contains(t.Name); }

        private void SetFavorite(ITool t, bool on)
        {
            if (t == null || t is HomeTool || IsFavorite(t) == on) return;
            if (on) Settings.FavoriteTools.Add(t.Name); else Settings.FavoriteTools.Remove(t.Name);
            Settings.Save(); // Changed -> Populate
        }

        /// <summary>Moves a favourite to another place among the favourites (index in the saved list).</summary>
        private void MoveFavorite(ITool t, int to)
        {
            int from = Settings.FavoriteTools.IndexOf(t.Name);
            if (from < 0) return;
            to = Math.Max(0, Math.Min(Settings.FavoriteTools.Count - 1, to));
            if (to == from) return;
            Settings.FavoriteTools.RemoveAt(from);
            Settings.FavoriteTools.Insert(to, t.Name);
            Settings.Save();
        }

        // Right-click: favourite on/off and moving; Alt+Up/Down moves the selected favourite; drag reorders favourites.
        private void HookFavorites()
        {
            var menu = Theme.Menu(true);
            ITool target = null;
            var add = new ToolStripMenuItem("Add to favourites");
            var remove = new ToolStripMenuItem("Remove from favourites");
            var up = new ToolStripMenuItem("Move up") { ShortcutKeyDisplayString = "Alt+Up" };
            var down = new ToolStripMenuItem("Move down") { ShortcutKeyDisplayString = "Alt+Down" };
            var sep = new ToolStripSeparator();
            menu.Items.AddRange(new ToolStripItem[] { add, remove, sep, up, down });
            add.Click += delegate { SetFavorite(target, true); };
            remove.Click += delegate { SetFavorite(target, false); };
            up.Click += delegate { MoveFavorite(target, Settings.FavoriteTools.IndexOf(target.Name) - 1); };
            down.Click += delegate { MoveFavorite(target, Settings.FavoriteTools.IndexOf(target.Name) + 1); };
            nav.MouseUp += (s, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                int i = nav.IndexFromPoint(e.Location);
                target = i >= 0 && i < nav.Items.Count ? nav.Items[i] as ITool : null;
                if (target == null || target is HomeTool) return;
                bool fav = IsFavorite(target);
                int at = Settings.FavoriteTools.IndexOf(target.Name);
                add.Visible = !fav; remove.Visible = sep.Visible = up.Visible = down.Visible = fav;
                up.Enabled = at > 0; down.Enabled = fav && at < Settings.FavoriteTools.Count - 1;
                menu.Show(nav, e.Location);
            };
            nav.KeyDown += (s, e) =>
            {
                var t = nav.SelectedItem as ITool;
                if (!e.Alt || !IsFavorite(t) || (e.KeyCode != Keys.Up && e.KeyCode != Keys.Down)) return;
                e.Handled = e.SuppressKeyPress = true;
                MoveFavorite(t, Settings.FavoriteTools.IndexOf(t.Name) + (e.KeyCode == Keys.Up ? -1 : 1));
            };

            // Drag a favourite up or down to reorder. DoDragDrop captures the mouse, so the list doesn't switch pages mid-drag.
            nav.AllowDrop = true;
            Point downAt = Point.Empty; ITool dragging = null;
            nav.MouseDown += (s, e) =>
            {
                int i = e.Button == MouseButtons.Left ? nav.IndexFromPoint(e.Location) : -1;
                dragging = i >= 0 && IsFavorite(nav.Items[i] as ITool) ? (ITool)nav.Items[i] : null;
                downAt = e.Location;
            };
            nav.MouseMove += (s, e) =>
            {
                if (dragging == null || e.Button != MouseButtons.Left) return;
                if (Math.Abs(e.Y - downAt.Y) < SystemInformation.DragSize.Height) return;
                var t = dragging; dragging = null;
                nav.DoDragDrop(t, DragDropEffects.Move);
                dropLine = -1; nav.Invalidate();
            };
            nav.DragOver += (s, e) =>
            {
                var t = e.Data.GetData(typeof(ITool).FullName) as ITool ?? DraggedTool(e.Data);
                int slot = t == null ? -1 : FavSlot(nav.PointToClient(new Point(e.X, e.Y)));
                e.Effect = slot >= 0 ? DragDropEffects.Move : DragDropEffects.None;
                if (slot != dropLine) { dropLine = slot; nav.Invalidate(); }
            };
            nav.DragLeave += delegate { dropLine = -1; nav.Invalidate(); };
            nav.DragDrop += (s, e) =>
            {
                var t = DraggedTool(e.Data);
                int slot = FavSlot(nav.PointToClient(new Point(e.X, e.Y)));
                dropLine = -1; nav.Invalidate();
                if (t == null || slot < 0) return;
                int from = Settings.FavoriteTools.IndexOf(t.Name);
                MoveFavorite(t, slot > from ? slot - 1 : slot);
            };
        }

        private int dropLine = -1; // insertion slot among the shown favourites while dragging, or -1

        private static ITool DraggedTool(IDataObject d)
        {
            foreach (var f in d.GetFormats()) { var t = d.GetData(f) as ITool; if (t != null) return t; }
            return null;
        }

        /// <summary>The insertion slot (0..count, in saved-list positions) for a point over the favourites group, or -1.</summary>
        private int FavSlot(Point p)
        {
            int head = nav.Items.IndexOf(FavHeader);
            if (head < 0) return -1;
            int last = head;
            while (last + 1 < nav.Items.Count && IsFavorite(nav.Items[last + 1] as ITool)) last++;
            if (last == head) return -1;
            int top = nav.GetItemRectangle(head + 1).Top, bottom = nav.GetItemRectangle(last).Bottom;
            if (p.Y < top - nav.ItemHeight / 2 || p.Y > bottom + nav.ItemHeight / 2) return -1;
            int row = Math.Max(head + 1, Math.Min(last + 1, head + 1 + (int)Math.Round((p.Y - top) / (double)nav.ItemHeight)));
            // Map the visible row to the saved list (search can hide some favourites)
            return row > last ? Settings.FavoriteTools.IndexOf(((ITool)nav.Items[last]).Name) + 1 : Settings.FavoriteTools.IndexOf(((ITool)nav.Items[row]).Name);
        }

        private int FirstToolIndex()
        {
            for (int i = 0; i < nav.Items.Count; i++) if (nav.Items[i] is ITool) return i;
            return -1;
        }

        private static readonly Font HeaderFont = new Font("Segoe UI Semibold", Theme.Pt(8f));

        private void DrawNavItem(object s, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            object item = nav.Items[e.Index];
            var tool = item as ITool;
            bool selected = tool != null && (e.State & DrawItemState.Selected) != 0;
            using (var bg = new SolidBrush(Theme.Sidebar)) e.Graphics.FillRectangle(bg, e.Bounds);
            if (selected)
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var pill = Theme.RoundRect(new RectangleF(e.Bounds.X, e.Bounds.Y + 2, e.Bounds.Width - 1, e.Bounds.Height - 4), 7))
                using (var b = new SolidBrush(Theme.SidebarSel)) e.Graphics.FillPath(b, pill);
            }
            if (tool == null)
            {
                string head = (string)item;
                bool fav = head == FavHeader;
                Color cat = fav ? FavColour : CategoryColour(head);
                // A faint divider above every group but the first keeps the groups apart without boxes
                if (e.Index > 0 && !(nav.Items[e.Index - 1] is HomeTool))
                    using (var line = new Pen(Theme.SidebarSel)) e.Graphics.DrawLine(line, e.Bounds.X + 4, e.Bounds.Y + 10, e.Bounds.Right - 8, e.Bounds.Y + 10);
                int textY = e.Bounds.Bottom - 6 - HeaderFont.Height;
                var text = new Rectangle(e.Bounds.X + 4, textY, e.Bounds.Width, HeaderFont.Height + 4);
                if (!fav)
                {
                    e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (var dot = new SolidBrush(cat)) e.Graphics.FillEllipse(dot, e.Bounds.X + 5, textY + (HeaderFont.Height - 6) / 2, 6, 6);
                    text.X += 12;
                }
                TextRenderer.DrawText(e.Graphics, head, HeaderFont, text, Blend(cat, Theme.SidebarMuted, fav ? 0.75 : 0.5), TextFormatFlags.Left);
            }
            else
            {
                Color cat = tool == home ? Theme.Accent : CategoryColour(tool.Category);
                if (selected) using (var a = new SolidBrush(cat)) e.Graphics.FillRectangle(a, e.Bounds.X, e.Bounds.Y + 6, 3, e.Bounds.Height - 12);
                TextRenderer.DrawText(e.Graphics, tool == home ? "⌂  Home" : tool.Name, tool == home ? Theme.Bold : Theme.Body,
                    new Rectangle(e.Bounds.X + 14, e.Bounds.Y, e.Bounds.Width - 14, e.Bounds.Height),
                    selected ? Color.White : Theme.SidebarText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            }
            if (dropLine >= 0 && tool != null && IsFavorite(tool))
            {
                int at = Settings.FavoriteTools.IndexOf(tool.Name);
                bool lastShown = e.Index + 1 >= nav.Items.Count || !IsFavorite(nav.Items[e.Index + 1] as ITool);
                int y = at == dropLine ? e.Bounds.Top : lastShown && dropLine > at ? e.Bounds.Bottom - 2 : -1;
                if (y >= 0) using (var a = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(a, e.Bounds.X + 8, y, e.Bounds.Width - 16, 2);
            }
        }

        private static TableLayoutPanel Page(string title, string description, Control body)
        {
            var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); // never wider than the window
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.Controls.Add(new Label { Text = title, Font = Theme.Title, AutoSize = true }, 0, 0);
            var d = Theme.MutedLabel(description); d.Margin = new Padding(3, 2, 3, 14);
            page.Controls.Add(d, 0, 1);
            body.Dock = DockStyle.Fill;
            page.Controls.Add(body, 0, 2);
            return page;
        }

        private void ShowTool(ITool tool)
        {
            if (!Settings.IsEnabled(tool)) return;
            Control view;
            if (!views.TryGetValue(tool, out view))
            {
                views[tool] = view = Page(tool.Name, tool.Description, tool.CreateView());
                Theme.Apply(view);
            }
            settingsBtn.BackColor = Theme.Sidebar;
            currentTool = tool;
            ShowPage(view);
        }

        private ITool currentTool;
        private bool reverting;

        /// <summary>Shows the Home page (startup, the sidebar's Home item and the logo).</summary>
        private void GoHome()
        {
            if (currentTool == home) return;
            if (currentTool != null && BlockedByRun()) return;
            SelectInNav(home);
        }

        // Selecting in the list fires SelectedIndexChanged, which shows the page; if the item is filtered out, show it directly.
        private void SelectInNav(ITool t)
        {
            if (nav.Items.Contains(t)) nav.SelectedItem = t;
            if (currentTool != t) { reverting = true; try { nav.ClearSelected(); } finally { reverting = false; } ShowTool(t); }
        }

        /// <summary>A tool's batch panel, building its page off-screen if it hasn't been shown yet. Home borrows it to
        /// run simple actions in place, so they use exactly the tool's own processing and current settings.</summary>
        private BatchImagePanel PanelFor(ITool tool)
        {
            if (!Settings.IsEnabled(tool)) return null;
            Control view;
            if (!views.TryGetValue(tool, out view))
            {
                views[tool] = view = Page(tool.Name, tool.Description, tool.CreateView());
                Theme.Apply(view);
            }
            var panel = Descendants(view).OfType<BatchImagePanel>().FirstOrDefault();
            if (panel != null && !panel.IsHandleCreated) { var h = panel.Handle; }   // progress is marshalled through its handle
            return panel;
        }

        /// <summary>From the Home page: open a tool with the dropped files already in its batch.</summary>
        private void OpenToolWith(ITool tool, IList<string> files)
        {
            if (!Settings.IsEnabled(tool)) return;
            if (currentTool != tool && currentTool != null && currentTool != home && BlockedByRun()) return;
            SelectInNav(tool);
            Control view;
            if (files.Count == 0 || !views.TryGetValue(tool, out view)) return;
            var panel = Descendants(view).OfType<BatchImagePanel>().FirstOrDefault();
            if (panel != null) panel.AddFiles(files);
            else { var acc = Descendants(view).OfType<IAcceptFiles>().FirstOrDefault(); if (acc != null) acc.AddFiles(files); }
        }

        // A running batch keeps its page: switching away would hide its progress and (below) clear its list.
        private bool BlockedByRun()
        {
            if (content.Controls.Count == 0) return false;
            var page = Descendants(content.Controls[0]).ToList();
            if (!page.OfType<BatchImagePanel>().Any(p => p.Busy) && !page.OfType<HomeView>().Any(h => h.Busy) && !page.OfType<IBusy>().Any(b => b.Busy)) return false;
            Theme.Message(this, "A task is running. Wait for it to finish before switching tools.", "Konbini",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }

        // Starting size from Settings → Window size.
        private void ApplyStartSize()
        {
            var work = Screen.FromPoint(Cursor.Position).WorkingArea;
            StartPosition = FormStartPosition.CenterScreen;
            switch (Settings.WindowSize)
            {
                case Settings.SizeMedium: Size = new Size(Math.Min(work.Width, 1100), Math.Min(work.Height, 720)); break;
                case Settings.SizeMaximized: WindowState = FormWindowState.Maximized; goto default;
                case Settings.SizeRemember:
                    var b = Settings.LastBounds;
                    // Only reuse the old position if it's still mostly on a connected screen.
                    if (!b.IsEmpty && Screen.AllScreens.Any(s => { var r = Rectangle.Intersect(s.WorkingArea, b); return r.Width * r.Height > b.Width * b.Height / 2; }))
                    {
                        StartPosition = FormStartPosition.Manual; Bounds = b;
                        if (Settings.LastMaximized) WindowState = FormWindowState.Maximized;
                        break;
                    }
                    goto default;
                default: // Large: ~85% of the screen's usable area, at least 1100×720, never larger than the screen
                    Size = new Size(Math.Min(work.Width, Math.Max(1100, work.Width * 85 / 100)),
                                    Math.Min(work.Height, Math.Max(720, work.Height * 85 / 100)));
                    break;
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Settings.Changed -= OnSettingsChanged;
            if (notes != null) notes.Flush();
            // Remember where the window was, for the "Remember last size" option.
            Settings.LastBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            Settings.LastMaximized = WindowState == FormWindowState.Maximized;
            Settings.Save();
            base.OnFormClosed(e);
        }

        // Closing mid-run: ask, then let in-flight files finish (so none is left half-written) and close when done.
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            var busy = views.Values.SelectMany(v => Descendants(v)).OfType<BatchImagePanel>().Where(p => p.Busy).ToList();
            if (busy.Count > 0 && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (Theme.Message(this, "Files are still being processed. Stop after the files in progress and quit?", "Konbini",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    foreach (var p in busy) p.RequestCancel();
                    // Work may have finished while the question was open; then nothing else will close the window.
                    if (!busy.Any(p => p.Busy)) BeginInvoke((Action)Close);
                }
            }
            base.OnFormClosing(e);
        }

        private static IEnumerable<Control> Descendants(Control c)
        {
            foreach (Control x in c.Controls) { yield return x; foreach (var y in Descendants(x)) yield return y; }
        }

        // Whole-form freeze (nestable): sidebar and content change together and are painted once at the end.
        private int freezeDepth;
        private void FreezeForm()
        {
            if (freezeDepth++ == 0 && IsHandleCreated) SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
        }
        private void ThawForm()
        {
            if (--freezeDepth != 0 || !IsHandleCreated) return;
            SendMessage(Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, RDW_ERASE | RDW_FRAME | RDW_INVALIDATE | RDW_ALLCHILDREN | RDW_UPDATENOW);
        }

        private void ShowSettings()
        {
            FreezeForm();
            try { ShowSettingsCore(); } finally { ThawForm(); }
        }

        private void ShowSettingsCore()
        {
            if (settingsView == null) { settingsView = Page("Settings", "Saved automatically.", new SettingsView()); Theme.Apply(settingsView); }
            currentTool = null;
            reverting = true; try { nav.ClearSelected(); } finally { reverting = false; }
            settingsBtn.BackColor = Theme.SidebarSel;
            ShowPage(settingsView);
        }

        private void ShowPage(Control view)
        {
            if (content.Controls.Count > 0 && content.Controls[0] == view) return;
            // Leaving a tool empties its batch (files, thumbnails, queued work); its options are kept.
            bool cleared = false;
            if (content.Controls.Count > 0)
                foreach (var p in Descendants(content.Controls[0]).OfType<BatchImagePanel>().ToList())
                    if (!p.Busy && p.Files.Length > 0) { p.ClearFiles(); cleared = true; }
            // Freeze painting of the content area while pages swap and lay out, then paint the finished page once.
            // Without this, every child control repaints step by step and the switch visibly flickers.
            FreezeForm();
            try
            {
                content.SuspendLayout();
                content.Controls.Clear();
                content.Controls.Add(view);
                content.ResumeLayout(true);
                PerformLayout();
            }
            finally { ThawForm(); }
            // Free the cleared thumbnails after the new page has painted, so it doesn't delay the switch.
            if (cleared) BeginInvoke((Action)Memory.CompactInBackground);
        }

        // Another launch of Konbini asked this window to come forward (see Program.Main).
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Program.ShowMessage && m.Msg != 0)
            {
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                Show(); Activate();
                bool top = TopMost; TopMost = true; TopMost = top;   // Windows won't always let a background app take focus
                return;
            }
            base.WndProc(ref m);
        }

        private const int WM_SETREDRAW = 0x000B;
        private const uint RDW_INVALIDATE = 0x1, RDW_ERASE = 0x4, RDW_ALLCHILDREN = 0x80, RDW_UPDATENOW = 0x100, RDW_FRAME = 0x400;
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr h, IntPtr rect, IntPtr rgn, uint flags);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
        private static void SetCue(TextBox tb, string cue)
        {
            tb.HandleCreated += delegate { SendMessage(tb.Handle, 0x1501, (IntPtr)1, cue); };
        }
    }

    public class SettingsView : UserControl
    {
        public SettingsView()
        {
            Font = Theme.Body;
            var stack = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
            // Vertical scrolling only (no sideways bar when the vertical one takes some width)
            stack.AutoScroll = false; stack.HorizontalScroll.Maximum = 0; stack.HorizontalScroll.Visible = false; stack.HorizontalScroll.Enabled = false; stack.AutoScroll = true;
            Controls.Add(stack);

            var appearance = Group("Appearance", "Theme",
                new[] { Settings.ThemeSystem, Settings.ThemeLight, Settings.ThemeDark },
                new[] { "Match Windows", "Light", "Dark" },
                Settings.ThemeMode, v => Settings.ThemeMode = v);
            AddTextSize(appearance);
            stack.Controls.Add(appearance);

            stack.Controls.Add(Group("Batches", "Default view for image lists",
                new[] { Settings.ViewList, Settings.ViewThumbnails },
                new[] { "☰  List", "▦  Thumbnails" },
                Settings.DefaultView, v => Settings.DefaultView = v));

            stack.Controls.Add(Group("Window", "Size when Konbini opens",
                new[] { Settings.SizeLarge, Settings.SizeMedium, Settings.SizeMaximized, Settings.SizeRemember },
                new[] { "Large", "Medium", "Maximized", "Remember last size" },
                Settings.WindowSize, v => Settings.WindowSize = v));

            stack.Controls.Add(WorkspacesCard());
            stack.Controls.Add(ToolsCard());
            stack.Controls.Add(Components());

            var path = Theme.MutedLabel("Konbini " + AppInfo.Version + (AppInfo.Portable ? " (portable — data is kept next to Konbini.exe)" : ""));
            path.Margin = new Padding(0, 6, 14, 0);
            var about = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Margin = new Padding(3, 12, 3, 3) };
            var openSettings = Theme.SecondaryButton("Open settings folder"); openSettings.Name = "openSettingsFolder";
            openSettings.Click += delegate { OpenFolder(System.IO.Path.GetDirectoryName(Settings.FilePath)); };
            about.Controls.Add(path); about.Controls.Add(openSettings);
            stack.Controls.Add(about);
        }

        // Opens a folder in Explorer (created first if it's missing). Folder paths are never shown as text.
        /// <summary>Runs slow component work (hashing big files) on a worker thread, with the button and cursor busy, then refreshes on the UI thread.</summary>
        private void RunDepWork(Control btn, Action work, Action done)
        {
            btn.Enabled = false; Cursor = Cursors.WaitCursor;
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                Exception err = null;
                try { work(); } catch (Exception ex) { err = ex; }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        btn.Enabled = true; Cursor = Cursors.Default;
                        if (err != null) Theme.Message(this, err.Message, "Konbini", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        done();
                    }));
                }
                catch (InvalidOperationException) { }
            });
        }

        internal static void OpenFolder(string dir)
        {
            try
            {
                System.IO.Directory.CreateDirectory(dir);
                Shell.OpenFolder(dir);
            }
            catch (Exception ex) { Theme.Message("Couldn't open the folder: " + ex.Message, "Konbini", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        // Text size: fonts are built at start-up from the saved value, so a change shows after a restart.
        private void AddTextSize(Card appearance)
        {
            var flow = appearance.Controls.OfType<FlowLayoutPanel>().First();
            flow.Controls.Add(new Label { Text = "Text size", AutoSize = true, Font = Theme.Bold, Margin = new Padding(0, 10, 0, 4) });
            var row = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = true };
            var combo = new FlatCombo { Width = 160, Name = "textScale", Margin = new Padding(0, 0, 12, 0) };
            foreach (int s in Settings.TextScales) combo.Items.Add(s + "%" + (s == 100 ? " (default)" : ""));
            combo.SelectedIndex = Math.Max(0, Array.IndexOf(Settings.TextScales, Settings.TextScaleNext));
            var restart = Theme.PrimaryButton("Restart now"); restart.Name = "restartNow"; restart.Margin = new Padding(0, 0, 12, 0);
            var hint = Theme.MutedLabel("Restart Konbini to apply"); hint.Margin = new Padding(0, 6, 0, 0); hint.Name = "restartHint";
            Action pending = delegate { bool p = Settings.TextScaleNext != Settings.TextScale; restart.Visible = hint.Visible = p; };
            combo.SelectedIndexChanged += delegate
            {
                if (combo.SelectedIndex < 0) return;
                Settings.TextScaleNext = Settings.TextScales[combo.SelectedIndex];
                Settings.SaveQuietly();
                pending();
            };
            restart.Click += delegate
            {
                var form = FindForm();
                Settings.SaveQuietly();
                if (form == null) return;
                form.Close();                     // flushes Notes; stays open if a tool is busy
                if (!form.IsDisposed) return;
                // The new copy waits for this one's single-instance lock before it starts.
                try { System.Diagnostics.Process.Start(Application.ExecutablePath, "--restarted"); } catch { }
            };
            row.Controls.Add(combo); row.Controls.Add(restart); row.Controls.Add(hint);
            flow.Controls.Add(row);
            pending();
        }

        // Workspaces beside Tools. Each one is off until turned on here; off means it isn't built and uses nothing.
        private static Card WorkspacesCard()
        {
            var box = new Card { Title = "Workspaces", AutoSize = true, Margin = new Padding(0, 0, 0, 14), MinimumSize = new Size(460, 0) };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            var note = Theme.MutedLabel("A workspace is a separate area with its own sidebar, switched at the top of the sidebar. Turned off, it's hidden and uses no memory.");
            note.MaximumSize = new Size(560, 0); note.Margin = new Padding(0, 2, 0, 6);
            flow.Controls.Add(note);
            var cb = new CheckBox { Text = "Notes: Markdown notes in a folder you choose, with colours, highlights and links", AutoSize = true,
                Checked = Settings.IsEnabled(Settings.NotesName), Margin = new Padding(0, 1, 0, 1), Name = "workspace:notes" };
            cb.CheckedChanged += delegate { Settings.SetEnabled(Settings.NotesName, cb.Checked); Settings.Save(); };
            flow.Controls.Add(cb);
            box.Controls.Add(flow);
            return box;
        }

        // One checkbox per tool, grouped like the sidebar. Saved at once.
        private static Card ToolsCard()
        {
            var box = new Card { Title = "Tools", AutoSize = true, Margin = new Padding(0, 0, 0, 14), MinimumSize = new Size(460, 0) };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            var note = Theme.MutedLabel("Turned-off tools are hidden from the sidebar and Home, and use no memory or CPU: their page isn't built, or is freed. Right-click a tool in the sidebar to add it to Favourites at the top; drag favourites (or use Alt+Up/Down) to arrange them.");
            note.MaximumSize = new Size(560, 0); note.Margin = new Padding(0, 2, 0, 6);
            flow.Controls.Add(note);
            var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            int col = 0, row = 0;
            foreach (var g in ToolRegistry.All().GroupBy(t => t.Category).OrderBy(g => g.Key))
            {
                var group = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 4, 28, 8) };
                var head = new CheckBox { Text = g.Key, AutoSize = true, Font = Theme.Bold, Margin = new Padding(0, 0, 0, 2), Name = "group:" + g.Key };
                group.Controls.Add(head);
                var members = new List<CheckBox>();
                bool syncing = false;
                Action syncHead = delegate
                {
                    int on = members.Count(m => m.Checked);
                    syncing = true;
                    head.CheckState = on == 0 ? CheckState.Unchecked : on == members.Count ? CheckState.Checked : CheckState.Indeterminate;
                    syncing = false;
                };
                foreach (var t in g.OrderBy(t => t.Name))
                {
                    string name = t.Name;
                    var cb = new CheckBox { Text = name, AutoSize = true, Checked = Settings.IsEnabled(name), Margin = new Padding(0, 1, 0, 1), Name = "tool:" + name };
                    cb.CheckedChanged += delegate
                    {
                        if (syncing) return;
                        Settings.SetEnabled(name, cb.Checked);
                        Settings.Save();
                        syncHead();
                    };
                    members.Add(cb);
                    group.Controls.Add(cb);
                }
                syncHead();
                // Clicking the heading turns the whole group on (or off, when everything is already on), then saves once.
                head.Click += delegate
                {
                    bool turnOn = members.Any(m => !m.Checked);
                    syncing = true;
                    foreach (var m in members) { m.Checked = turnOn; Settings.SetEnabled(m.Name.Substring(5), turnOn); }
                    syncing = false;
                    Settings.Save();
                    syncHead();
                };
                grid.Controls.Add(group, col, row);
                if (++col == 2) { col = 0; row++; }
            }
            flow.Controls.Add(grid);
            box.Controls.Add(flow);
            return box;
        }

        // Dependencies: small ones are built in; large ones are downloaded on first use (or here).
        private Card Components()
        {
            var box = new Card { Title = "Components", AutoSize = true, Margin = new Padding(0, 0, 0, 14), MinimumSize = new Size(460, 0) };
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var refreshers = new List<Action>();
            int r = 0;
            foreach (var dep in Konbini.Deps.Registry.All)
            {
                var d = dep;
                var name = new Label { Text = d.DisplayName, AutoSize = true, Margin = new Padding(0, 8, 16, 4) };
                var state = Theme.MutedLabel(""); state.Margin = new Padding(0, 8, 16, 4);
                var buttons = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
                grid.Controls.Add(name, 0, r); grid.Controls.Add(state, 1, r); grid.Controls.Add(buttons, 2, r); r++;
                if (d.Source == Konbini.Deps.DepSource.Embedded) { state.Text = "Built in · " + ImageUtil.FormatBytes(d.Size); continue; }
                var main = Theme.SecondaryButton("Download"); main.Margin = new Padding(0, 2, 6, 2);
                var fromFile = Theme.SecondaryButton("From file…"); fromFile.Margin = new Padding(0, 2, 0, 2);
                buttons.Controls.AddRange(new Control[] { main, fromFile });
                Action refresh = () =>
                {
                    var st = Konbini.Deps.DepManager.Status(d);
                    state.Text = st == Konbini.Deps.DepStatus.Installed ? "Installed · " + ImageUtil.FormatBytes(d.Size)
                        : st == Konbini.Deps.DepStatus.Damaged ? "Damaged — needs repair" : "Not installed · " + ImageUtil.FormatBytes(d.DownloadSize) + " download";
                    main.Text = st == Konbini.Deps.DepStatus.Installed ? "Remove" : st == Konbini.Deps.DepStatus.Damaged ? "Repair" : "Download";
                    fromFile.Visible = st != Konbini.Deps.DepStatus.Installed;
                };
                refreshers.Add(refresh);
                main.Click += delegate
                {
                    if (Konbini.Deps.DepManager.IsInstalled(d))
                    {
                        if (Theme.Message(this, "Remove " + d.DisplayName + "? Konbini will ask to download it again when it's needed.", "Konbini",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                        RunDepWork(main, () => Konbini.Deps.DepManager.Uninstall(d), refresh);
                        return;
                    }
                    else Konbini.Deps.DepPrompt.Ensure(FindForm(), d);
                    refresh();
                };
                fromFile.Click += delegate
                {
                    using (var dlg = new OpenFileDialog { Title = "Choose " + d.DisplayName + " (" + System.IO.Path.GetFileName(new Uri(d.Url).LocalPath) + " or " + d.FileName + ")" })
                    {
                        if (dlg.ShowDialog(this) != DialogResult.OK) return;
                        var chosen = dlg.FileName;
                        RunDepWork(fromFile, () => Konbini.Deps.DepManager.InstallFromFile(d, chosen), refresh);
                    }
                };
            }
            var note = Theme.MutedLabel("Large components download securely from their official releases the first time a tool needs them, and are checked against a fixed fingerprint before use.");
            note.MaximumSize = new Size(560, 0); note.Margin = new Padding(0, 10, 0, 2);
            grid.Controls.Add(note, 0, r); grid.SetColumnSpan(note, 3); r++;
            var openComp = Theme.SecondaryButton("Open components folder"); openComp.Name = "openComponentsFolder"; openComp.Margin = new Padding(0, 4, 0, 2);
            openComp.Click += delegate { OpenFolder(Konbini.Deps.DepManager.Root); };
            grid.Controls.Add(openComp, 0, r); grid.SetColumnSpan(openComp, 3);
            box.Controls.Add(grid);
            // Status is checked (hashing large files) off the UI thread whenever the page is shown or a component changes.
            Action refreshAll = () => System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                foreach (var dep in Konbini.Deps.Registry.All) if (dep.Source == Konbini.Deps.DepSource.Download) Konbini.Deps.DepManager.Status(dep);
                try { BeginInvoke((Action)(() => { foreach (var f in refreshers) f(); })); } catch (InvalidOperationException) { }
            });
            Action<Konbini.Deps.Dependency> changed = _ => refreshAll();
            Konbini.Deps.DepManager.StatusChanged += changed;
            Disposed += delegate { Konbini.Deps.DepManager.StatusChanged -= changed; };
            VisibleChanged += delegate { if (Visible && IsHandleCreated) refreshAll(); };
            HandleCreated += delegate { refreshAll(); };
            return box;
        }

        private static Card Group(string title, string label, string[] values, string[] texts, string current, Action<string> set)
        {
            var box = new Card { Title = title, AutoSize = true, Margin = new Padding(0, 0, 0, 14), MinimumSize = new Size(460, 0) };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            flow.Controls.Add(new Label { Text = label, AutoSize = true, Font = Theme.Bold, Margin = new Padding(0, 4, 0, 4) });
            var row = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
            for (int i = 0; i < values.Length; i++)
            {
                string v = values[i];
                var rb = new RadioButton { Text = texts[i], AutoSize = true, Checked = v == current, Margin = new Padding(0, 0, 18, 0), Name = v };
                rb.CheckedChanged += delegate { if (rb.Checked) { set(v); Settings.Save(); } };
                row.Controls.Add(rb);
            }
            flow.Controls.Add(row);
            box.Controls.Add(flow);
            return box;
        }
    }
}
