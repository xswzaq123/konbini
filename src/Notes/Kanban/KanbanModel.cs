using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Konbini.Notes
{
    public class KCheck
    {
        public string Text = ""; public bool Done;
        public KCheck Clone() { return (KCheck)MemberwiseClone(); }
    }

    /// <summary>One card. Label is a name from <see cref="KanbanModel.Labels"/> or "". Due is "yyyy-mm-dd" or "".</summary>
    public class KCard
    {
        public string Title = "", Notes = "", Label = "", Due = "";
        public bool Done;
        public List<KCheck> Items = new List<KCheck>();

        public KCard Clone()
        {
            var c = (KCard)MemberwiseClone();
            c.Items = Items.Select(i => i.Clone()).ToList();
            return c;
        }

        public DateTime? DueDate
        {
            get
            {
                DateTime d;
                return Due.Length > 0 && DateTime.TryParseExact(Due, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? (DateTime?)d : null;
            }
        }

        /// <summary>Past its due date and not done.</summary>
        public bool IsOverdue(DateTime today) { var d = DueDate; return !Done && d.HasValue && d.Value.Date < today.Date; }

        public int ChecksDone { get { return Items.Count(i => i.Done); } }

        /// <summary>The first non-empty line of the notes (shown muted on the card).</summary>
        public string NotesPreview
        {
            get { foreach (var l in Notes.Split('\n')) if (l.Trim().Length > 0) return l.Trim(); return ""; }
        }
    }

    public class KColumn
    {
        public string Name = "";
        public List<KCard> Cards = new List<KCard>();
        public KColumn Clone() { return new KColumn { Name = Name, Cards = Cards.Select(c => c.Clone()).ToList() }; }
    }

    /// <summary>A kanban board. Stored as readable Markdown inside a konbini-kanban fence:
    /// "## Column" lines, "- [ ] Title #label @yyyy-mm-dd" cards, indented notes lines and indented "- [x]" checklist items.</summary>
    public class KanbanModel
    {
        public static readonly string[] Labels = { "red", "orange", "yellow", "green", "teal", "blue", "purple", "pink", "grey" };
        public static readonly Color[] LabelColours =
        {
            Color.FromArgb(220, 38, 38), Color.FromArgb(234, 88, 12), Color.FromArgb(202, 138, 4), Color.FromArgb(22, 163, 74), Color.FromArgb(13, 148, 136),
            Color.FromArgb(37, 99, 235), Color.FromArgb(124, 58, 237), Color.FromArgb(219, 39, 119), Color.FromArgb(107, 114, 128)
        };

        /// <summary>Test switch: the date that counts as today.</summary>
        public static DateTime? TodayOverride;
        public static DateTime Today { get { return TodayOverride ?? DateTime.Today; } }

        public static Color LabelColour(string label)
        {
            int i = Array.IndexOf(Labels, label);
            return i < 0 ? Color.Empty : LabelColours[i];
        }

        public List<KColumn> Cols = new List<KColumn>();

        public KanbanModel Clone() { return new KanbanModel { Cols = Cols.Select(c => c.Clone()).ToList() }; }

        public int CardCount { get { return Cols.Sum(c => c.Cards.Count); } }

        public static KanbanModel Default()
        {
            var m = new KanbanModel();
            foreach (var n in new[] { "To do", "Doing", "Done" }) m.Cols.Add(new KColumn { Name = n });
            return m;
        }

        // ================= reading =================

        static readonly Regex ColRx = new Regex(@"^#{1,6}\s+(.*?)(?:\s+#+)?\s*$");
        static readonly Regex CardRx = new Regex(@"^[-*+]\s+(?:\[( |x|X)\]\s*)?(.*)$");
        static readonly Regex LabelTail = new Regex(@"(^|\s)#(red|orange|yellow|green|teal|blue|purple|pink|grey|gray)$", RegexOptions.IgnoreCase);
        static readonly Regex DateTail = new Regex(@"(^|\s)@(\d{4}-\d{2}-\d{2})$");

        /// <summary>Reads a board. Blank lines are ignored; a card's indented lines are its notes, or checklist items when they start with "- [ ]".
        /// Returns null if the text isn't a board (so the caller keeps it as it is).</summary>
        public static KanbanModel Parse(string body)
        {
            var m = new KanbanModel();
            KColumn col = null; KCard card = null;
            foreach (var raw in (body ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.TrimEnd();
                if (line.Trim().Length == 0) continue;
                bool indented = line[0] == ' ' || line[0] == '\t';
                if (!indented)
                {
                    var cm = ColRx.Match(line);
                    if (cm.Success && Regex.IsMatch(line, @"^#{1,6}\s")) { col = new KColumn { Name = cm.Groups[1].Value }; m.Cols.Add(col); card = null; continue; }
                    if (col == null) return null;
                    var km = CardRx.Match(line);
                    if (km.Success)
                    {
                        card = ReadCard(km.Groups[2].Value);
                        card.Done = km.Groups[1].Success && km.Groups[1].Value != " ";
                        col.Cards.Add(card);
                        continue;
                    }
                    if (card == null) return null;
                    AddNote(card, line.Trim());
                    continue;
                }
                if (card == null) return null;
                string t = line.Trim();
                var ck = CardRx.Match(t);
                if (ck.Success && ck.Groups[1].Success) card.Items.Add(new KCheck { Text = ck.Groups[2].Value, Done = ck.Groups[1].Value != " " });
                else AddNote(card, line.StartsWith("  ") ? line.Substring(2).TrimEnd() : t);
            }
            return m;
        }

        static void AddNote(KCard c, string line) { c.Notes = c.Notes.Length == 0 ? line : c.Notes + "\n" + line; }

        static KCard ReadCard(string text)
        {
            var c = new KCard();
            string t = text.Trim();
            for (int n = 0; n < 2; n++)
            {
                var dm = DateTail.Match(t);
                DateTime d;
                if (c.Due.Length == 0 && dm.Success && DateTime.TryParseExact(dm.Groups[2].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                { c.Due = dm.Groups[2].Value; t = t.Substring(0, dm.Index).TrimEnd(); continue; }
                var lm = LabelTail.Match(t);
                if (c.Label.Length == 0 && lm.Success)
                {
                    string l = lm.Groups[2].Value.ToLowerInvariant(); c.Label = l == "gray" ? "grey" : l;
                    t = t.Substring(0, lm.Index).TrimEnd(); continue;
                }
                break;
            }
            c.Title = t;
            return c;
        }

        // ================= writing =================

        public string ToText()
        {
            var sb = new StringBuilder();
            foreach (var col in Cols)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("## ").Append(col.Name);
                foreach (var c in col.Cards)
                {
                    sb.Append("\n- [").Append(c.Done ? "x" : " ").Append("] ").Append(OneLine(c.Title));
                    if (c.Label.Length > 0) sb.Append(" #").Append(c.Label);
                    if (c.Due.Length > 0) sb.Append(" @").Append(c.Due);
                    if (c.Notes.Length > 0) foreach (var l in c.Notes.Split('\n')) sb.Append("\n  ").Append(l.TrimEnd());
                    foreach (var i in c.Items) sb.Append("\n  - [").Append(i.Done ? "x" : " ").Append("] ").Append(OneLine(i.Text));
                }
            }
            return sb.ToString();
        }

        static string OneLine(string s) { return (s ?? "").Replace("\r", "").Replace('\n', ' ').Trim(); }

        // ================= editing helpers (used inside one undo step) =================

        public void MoveCard(int fromCol, int fromIdx, int toCol, int toIdx)
        {
            if (fromCol < 0 || fromCol >= Cols.Count || toCol < 0 || toCol >= Cols.Count) return;
            var src = Cols[fromCol].Cards;
            if (fromIdx < 0 || fromIdx >= src.Count) return;
            var card = src[fromIdx]; src.RemoveAt(fromIdx);
            var dst = Cols[toCol].Cards;
            if (fromCol == toCol && toIdx > fromIdx) toIdx--;
            dst.Insert(Math.Max(0, Math.Min(dst.Count, toIdx)), card);
        }

        /// <summary>Moves a column so it ends up before the column that was at <paramref name="toIdx"/> (Cols.Count = the end).</summary>
        public void MoveColumn(int from, int toIdx)
        {
            if (from < 0 || from >= Cols.Count) return;
            var c = Cols[from]; Cols.RemoveAt(from);
            if (toIdx > from) toIdx--;
            Cols.Insert(Math.Max(0, Math.Min(Cols.Count, toIdx)), c);
        }
    }
}
