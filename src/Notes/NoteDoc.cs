using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;

namespace Konbini.Notes
{
    /// <summary>Inline formatting for one character. Immutable and shared, so a block's per-character style list stays cheap.</summary>
    public sealed class TextStyle
    {
        public readonly bool Bold, Italic, Strike, Code;
        public readonly string Link;          // url, or "[[Note]]" for a wiki link; null = none
        public readonly Color? Fore, Back;    // text colour and highlight; null = default

        public static readonly TextStyle Plain = new TextStyle(false, false, false, false, null, null, null);

        public TextStyle(bool bold, bool italic, bool strike, bool code, string link, Color? fore, Color? back)
        { Bold = bold; Italic = italic; Strike = strike; Code = code; Link = link; Fore = fore; Back = back; }

        public TextStyle WithBold(bool v) { return new TextStyle(v, Italic, Strike, Code, Link, Fore, Back); }
        public TextStyle WithItalic(bool v) { return new TextStyle(Bold, v, Strike, Code, Link, Fore, Back); }
        public TextStyle WithStrike(bool v) { return new TextStyle(Bold, Italic, v, Code, Link, Fore, Back); }
        public TextStyle WithCode(bool v) { return new TextStyle(Bold, Italic, Strike, v, Link, Fore, Back); }
        public TextStyle WithLink(string v) { return new TextStyle(Bold, Italic, Strike, Code, v, Fore, Back); }
        public TextStyle WithFore(Color? v) { return new TextStyle(Bold, Italic, Strike, Code, Link, v, Back); }
        public TextStyle WithBack(Color? v) { return new TextStyle(Bold, Italic, Strike, Code, Link, Fore, v); }

        public bool IsPlain { get { return Equals(Plain); } }

        public override bool Equals(object o)
        {
            var s = o as TextStyle;
            return s != null && s.Bold == Bold && s.Italic == Italic && s.Strike == Strike && s.Code == Code && s.Link == Link
                && Nullable.Equals(s.Fore, Fore) && Nullable.Equals(s.Back, Back);
        }
        public override int GetHashCode()
        {
            return (Bold ? 1 : 0) | (Italic ? 2 : 0) | (Strike ? 4 : 0) | (Code ? 8 : 0) ^ (Link ?? "").GetHashCode()
                ^ (Fore.HasValue ? Fore.Value.ToArgb() * 7 : 0) ^ (Back.HasValue ? Back.Value.ToArgb() * 13 : 0);
        }
    }

    public enum BlockKind { Paragraph, Heading1, Heading2, Heading3, Bullet, Numbered, Todo, Quote, Code, Divider, Raw, Drawing, Kanban, Html }

    /// <summary>One block of a note. Text blocks keep one style per character; Code and Raw keep plain text.
    /// <see cref="Source"/> is the block's original Markdown (with the blank lines after it). It's written back unchanged
    /// until the block is edited, so notes made elsewhere aren't reformatted just by opening them.</summary>
    public class Block
    {
        public BlockKind Kind;
        public string Text = "";
        public List<TextStyle> Styles = new List<TextStyle>();   // one per character of Text (text blocks only)
        public bool Checked;          // to-do
        public int Indent;            // list nesting, 0-based
        public string Lang = "";      // code fence language; for Raw, the fence info (e.g. "konbini-kanban") or "" for other raw markdown
        public string Source;         // original markdown, or null once edited
        public string Data;           // Drawing: the JSON in its konbini-drawing fence (Text stays empty)
        public string Image;          // Drawing: the "![](assets/….svg)" line that follows the fence, or null
        /// <summary>Bumped on every change, so the editor knows when its cached layout of this block is stale.</summary>
        public int Version;

        public bool IsText { get { return Kind != BlockKind.Code && Kind != BlockKind.Raw && Kind != BlockKind.Divider && Kind != BlockKind.Drawing && Kind != BlockKind.Kanban && Kind != BlockKind.Html; } }
        /// <summary>Blocks with no text of their own (divider, drawing): the caret sits beside them, never inside.</summary>
        public bool IsAtom { get { return Kind == BlockKind.Divider || Kind == BlockKind.Drawing || Kind == BlockKind.Kanban || Kind == BlockKind.Html; } }

        /// <summary>Html: the generated HTML between the block's comment markers (what Obsidian shows). Data holds the block's JSON.</summary>
        public string HtmlText;
        BlockData blk; string blkData; bool blkTried;
        /// <summary>The parsed building block (cached while Data is unchanged); null if it can't be read.</summary>
        public BlockData GetHtml()
        {
            if (Kind != BlockKind.Html) return null;
            if (!blkTried || blkData != Data) { blk = BlockData.Parse(Data); blkData = Data; blkTried = true; }
            return blk;
        }

        /// <summary>Stores the block's data and the HTML generated from it.</summary>
        public void SetHtml(BlockData d, string html) { Data = d.ToJson(); HtmlText = html; blk = d.Clone(); blkData = Data; blkTried = true; Touch(); }

        public static Block NewHtml(BlockData d, string html)
        {
            var b = new Block { Kind = BlockKind.Html, Lang = "konbini-block" };
            b.SetHtml(d, html);
            return b;
        }

        DrawModel model; string modelData; bool modelTried;
        /// <summary>The parsed drawing (cached while Data is unchanged); null if the JSON can't be read.</summary>
        public DrawModel GetModel()
        {
            if (Kind != BlockKind.Drawing) return null;
            if (!modelTried || modelData != Data) { model = DrawModel.Parse(Data); modelData = Data; modelTried = true; }
            return model;
        }

        /// <summary>Stores the (mutated) model back as the block's JSON.</summary>
        public void SetModel(DrawModel m) { Data = m.ToJson(); model = m; modelData = Data; modelTried = true; Touch(); }

        public static Block NewDrawing()
        {
            var b = new Block { Kind = BlockKind.Drawing, Lang = "konbini-drawing" };
            b.SetModel(new DrawModel());
            return b;
        }
        KanbanModel board; string boardData; bool boardTried;
        /// <summary>The parsed board (cached while Data is unchanged); null if the block isn't a readable board.</summary>
        public KanbanModel GetBoard()
        {
            if (Kind != BlockKind.Kanban) return null;
            if (!boardTried || boardData != Data) { board = KanbanModel.Parse(Data); boardData = Data; boardTried = true; }
            return board;
        }

        /// <summary>Stores the (new) board back as the block's Markdown body.</summary>
        public void SetBoard(KanbanModel m) { Data = m.ToText(); board = m; boardData = Data; boardTried = true; Touch(); }

        public static Block NewBoard(KanbanModel m)
        {
            var b = new Block { Kind = BlockKind.Kanban, Lang = "konbini-kanban" };
            b.SetBoard(m ?? KanbanModel.Default());
            return b;
        }

        public bool IsList { get { return Kind == BlockKind.Bullet || Kind == BlockKind.Numbered || Kind == BlockKind.Todo; } }

        public static Block Of(BlockKind k, string text)
        {
            var b = new Block { Kind = k, Text = text ?? "" };
            for (int i = 0; i < b.Text.Length; i++) b.Styles.Add(TextStyle.Plain);
            return b;
        }

        public Block Clone()
        {
            return new Block { Kind = Kind, Text = Text, Styles = new List<TextStyle>(Styles), Checked = Checked, Indent = Indent, Lang = Lang, Source = Source, Data = Data, Image = Image, HtmlText = HtmlText };
        }

        /// <summary>Marks the block edited, so it's written fresh from the model.</summary>
        public void Touch() { Source = null; Version++; }

        public void Insert(int at, string s, TextStyle st)
        {
            Text = Text.Insert(at, s);
            if (IsText) for (int i = 0; i < s.Length; i++) Styles.Insert(at + i, st);
            Touch();
        }

        public void Remove(int at, int count)
        {
            if (count <= 0) return;
            Text = Text.Remove(at, count);
            if (IsText) Styles.RemoveRange(at, Math.Min(count, Styles.Count - at));
            Touch();
        }

        public void Restyle(int from, int to, Func<TextStyle, TextStyle> f)
        {
            if (!IsText) return;
            for (int i = Math.Max(0, from); i < Math.Min(to, Styles.Count); i++) Styles[i] = f(Styles[i]);
            Touch();
        }

        /// <summary>Consecutive characters with the same style.</summary>
        public IEnumerable<KeyValuePair<string, TextStyle>> Runs()
        {
            int i = 0;
            while (i < Text.Length)
            {
                var st = IsText && i < Styles.Count ? Styles[i] : TextStyle.Plain;
                int j = i + 1;
                while (j < Text.Length && (IsText && j < Styles.Count ? Styles[j] : TextStyle.Plain).Equals(st)) j++;
                yield return new KeyValuePair<string, TextStyle>(Text.Substring(i, j - i), st);
                i = j;
            }
        }
    }

    /// <summary>Whole-note look, kept in the note's front matter so it travels with the file.</summary>
    public class DocStyle
    {
        public string Font = "";      // "" = Segoe UI
        public float Size;            // 0 = default (11)
        public Color? Text, Background, Accent;
        public bool IsEmpty { get { return Font == "" && Size == 0 && !Text.HasValue && !Background.HasValue && !Accent.HasValue; } }
        public DocStyle Clone() { return (DocStyle)MemberwiseClone(); }
    }

    public class NoteDoc
    {
        public List<Block> Blocks = new List<Block>();
        public DocStyle Style = new DocStyle();
        /// <summary>Front-matter lines that aren't ours (Obsidian tags, aliases…), kept as they were.</summary>
        public List<string> OtherFrontMatter = new List<string>();
        /// <summary>The original front-matter text, written back unchanged while neither part changed.</summary>
        public string FrontSource;
        public bool StyleTouched;

        public NoteDoc Clone()
        {
            return new NoteDoc { Blocks = Blocks.Select(b => b.Clone()).ToList(), Style = Style.Clone(), OtherFrontMatter = new List<string>(OtherFrontMatter), FrontSource = FrontSource, StyleTouched = StyleTouched };
        }

        public string PlainText() { return string.Join("\n", Blocks.Select(b => b.Text)); }
    }
}
