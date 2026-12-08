using System;
using System.IO;
using System.Linq;

namespace Konbini.Notes
{
    /// <summary>Writes each edited drawing's SVG picture into the vault's assets folder, and records the image line that goes after
    /// its fence, so other Markdown apps (Obsidian) show the drawing as a picture.</summary>
    public static class DrawAssets
    {
        public const string Folder = "assets";

        static string Enc(string name) { return name.Replace("%", "%25").Replace(" ", "%20").Replace("(", "%28").Replace(")", "%29"); }

        public static string FileFor(string noteRel, DrawModel m)
        {
            return Vault.SafeName(Path.GetFileNameWithoutExtension(noteRel ?? "note")) + "-drawing-" + m.Id + ".svg";
        }

        /// <summary>Call before writing the note. Only drawings edited since they were read are touched, so notes made elsewhere stay as they were.
        /// Old pictures are never deleted. A picture that can't be written just leaves the note without its image line.</summary>
        public static void Sync(NoteDoc doc, string noteRel, Vault vault)
        {
            var used = new System.Collections.Generic.HashSet<string>();
            foreach (var b in doc.Blocks)
            {
                if (b.Kind != BlockKind.Drawing) continue;
                var m = b.GetModel(); if (m == null) continue;
                if (!used.Add(m.Id)) { m.Id = Guid.NewGuid().ToString("N").Substring(0, 8); used.Add(m.Id); b.SetModel(m); }   // a pasted copy gets its own picture
                if (b.Source != null) continue;
                if (m.Items.Count == 0) { b.Image = null; continue; }
                string file = FileFor(noteRel, m), rel = Folder + "\\" + file;
                try
                {
                    string svg = m.ToSvg(), old = null;
                    try { old = vault.Read(rel); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    if (old != svg) vault.Write(rel, svg);
                    b.Image = "![](" + Folder + "/" + Enc(file) + ")";
                }
                catch (IOException) { b.Image = null; }
                catch (UnauthorizedAccessException) { b.Image = null; }
            }
        }
    }
}
