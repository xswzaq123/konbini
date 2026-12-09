using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Konbini
{
    // User preferences, stored as key=value lines in %APPDATA%\Konbini\settings.ini.
    public static class Settings
    {
        public const string ThemeSystem = "System", ThemeLight = "Light", ThemeDark = "Dark";
        public const string ViewList = "List", ViewThumbnails = "Thumbnails";
        public const string SizeLarge = "Large", SizeMedium = "Medium", SizeMaximized = "Maximized", SizeRemember = "Remember";

        public static string ThemeMode = ThemeSystem;
        public static string DefaultView = ViewList;
        public static string WindowSize = SizeLarge;
        /// <summary>Text size in percent: 100, 115, 130 or 150. Read at start-up (fonts are built from it), so a change needs a restart.</summary>
        public static int TextScale = 100;
        /// <summary>The size chosen in Settings (saved); equals TextScale until the user picks another, which applies after a restart.</summary>
        public static int TextScaleNext = 100;
        public static readonly int[] TextScales = { 100, 115, 130, 150 };
        public static string BgModel = "";   // "" = use the model recommended for this PC
        /// <summary>Notes workspace: the vault folder ("" = none picked yet) and the workspace shown last ("tools" or "notes").</summary>
        public static string NotesVault = "", LastWorkspace = "tools";
        /// <summary>Width of the Notes inspector (blocks gallery / properties) at 100% text size; the page scales it.</summary>
        public static int NotesInspectorWidth = 300;
        /// <summary>Name used to turn the Notes workspace on or off (it starts off, like a DefaultOff tool).</summary>
        public const string NotesName = "Notes workspace";
        public static Rectangle LastBounds = Rectangle.Empty;   // restored size/position, for SizeRemember
        public static bool LastMaximized;
        /// <summary>Tools the user turned off, by name. They're hidden, never built, and their page is freed.</summary>
        public static readonly HashSet<string> DisabledTools = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Favourite tools by name, in the order the user arranged them. Shown in their own sidebar group.</summary>
        public static readonly List<string> FavoriteTools = new List<string>();
        /// <summary>Stores picked in Free Games (labels from GamerPower.Stores); empty = all stores.</summary>
        public static readonly HashSet<string> FreeGameStores = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Tools that start turned off; the user turns them on in Settings -> Tools (saved in EnabledTools).</summary>
        public static readonly HashSet<string> DefaultOff = new HashSet<string>(StringComparer.Ordinal) { "Free Games", NotesName };
        /// <summary>Default-off tools the user turned on.</summary>
        public static readonly HashSet<string> EnabledTools = new HashSet<string>(StringComparer.Ordinal);

        public static bool IsEnabled(ITool t) { return t is HomeTool || IsEnabled(t.Name); }
        public static bool IsEnabled(string name) { return DefaultOff.Contains(name) ? EnabledTools.Contains(name) : !DisabledTools.Contains(name); }
        public static void SetEnabled(string name, bool on)
        {
            if (DefaultOff.Contains(name)) { if (on) EnabledTools.Add(name); else EnabledTools.Remove(name); }
            else if (on) DisabledTools.Remove(name); else DisabledTools.Add(name);
        }

        public static event EventHandler Changed;

        public static readonly string FilePath = AppInfo.Portable ? Path.Combine(AppInfo.PortableDataDir, "settings.ini") : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Konbini", "settings.ini");

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    try   // a bad line must not stop the ones after it
                    {
                    string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                    if (k == "theme" && (v == ThemeSystem || v == ThemeLight || v == ThemeDark)) ThemeMode = v;
                    else if (k == "defaultView" && (v == ViewList || v == ViewThumbnails)) DefaultView = v;
                    else if (k == "bgModel" && System.Text.RegularExpressions.Regex.IsMatch(v, "^[a-z]{1,16}$")) BgModel = v;
                    else if (k == "notesVault") NotesVault = v;
                    else if (k == "notesInspectorWidth") { int iw; if (int.TryParse(v, out iw) && iw >= 240 && iw <= 480) NotesInspectorWidth = iw; }
                    else if (k == "lastWorkspace" && (v == "tools" || v == "notes")) LastWorkspace = v;
                    else if (k == "windowSize" && (v == SizeLarge || v == SizeMedium || v == SizeMaximized || v == SizeRemember)) WindowSize = v;
                    else if (k == "textScale") { int ts; if (int.TryParse(v, out ts) && Array.IndexOf(TextScales, ts) >= 0) TextScale = TextScaleNext = ts; }
                    else if (k == "lastMaximized") LastMaximized = v == "1";
                    else if (k == "freeGameStores") { FreeGameStores.Clear(); foreach (var n in v.Split('|')) if (n.Trim().Length > 0) FreeGameStores.Add(n.Trim()); }
                    else if (k == "favoriteTools") { FavoriteTools.Clear(); foreach (var n in v.Split('|')) { var t = n.Trim(); if (t.Length > 0 && !FavoriteTools.Contains(t)) FavoriteTools.Add(t); } }
                    else if (k == "enabledTools") { EnabledTools.Clear(); foreach (var n in v.Split('|')) if (n.Trim().Length > 0) EnabledTools.Add(n.Trim()); }
                    else if (k == "disabledTools") { DisabledTools.Clear(); foreach (var n in v.Split('|')) if (n.Trim().Length > 0) DisabledTools.Add(n.Trim()); }
                    else if (k == "lastBounds")
                    {
                        var n = v.Split(','); int x, y, w, h;
                        if (n.Length == 4 && int.TryParse(n[0], out x) && int.TryParse(n[1], out y) && int.TryParse(n[2], out w) && int.TryParse(n[3], out h) && w > 0 && h > 0)
                            LastBounds = new Rectangle(x, y, w, h);
                    }
                    }
                    catch (Exception) { }
                }
            }
            catch { } // a broken settings file must never stop the app from starting
        }

        public static void Save()
        {
            SaveQuietly();
            Theme.Refresh();
            var h = Changed; if (h != null) h(null, EventArgs.Empty);
        }

        /// <summary>Writes the file without raising Changed (for small page-level choices that don't affect other pages).</summary>
        public static void SaveQuietly()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var tmp = FilePath + ".tmp";
                File.WriteAllLines(tmp, new[] { "theme=" + ThemeMode, "defaultView=" + DefaultView, "windowSize=" + WindowSize, "textScale=" + TextScaleNext, "bgModel=" + BgModel, "notesVault=" + NotesVault, "notesInspectorWidth=" + NotesInspectorWidth, "lastWorkspace=" + LastWorkspace,
                    "lastBounds=" + LastBounds.X + "," + LastBounds.Y + "," + LastBounds.Width + "," + LastBounds.Height,
                    "lastMaximized=" + (LastMaximized ? "1" : "0"), "disabledTools=" + string.Join("|", DisabledTools.OrderBy(n => n).ToArray()), "enabledTools=" + string.Join("|", EnabledTools.OrderBy(n => n).ToArray()),
                    "favoriteTools=" + string.Join("|", FavoriteTools.ToArray()), "freeGameStores=" + string.Join("|", FreeGameStores.OrderBy(n => n).ToArray()) });
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);   // atomic: a crash never leaves half a settings file
            }
            catch { }
        }
    }

}
