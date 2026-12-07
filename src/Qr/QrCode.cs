using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Konbini.Qr
{
    public enum QrEcc { Low = 0, Medium = 1, Quartile = 2, High = 3 }

    /// <summary>A QR code (model 2, versions 1–40), written from the ISO/IEC 18004 spec; no libraries. The text is encoded as
    /// one numeric, alphanumeric or byte (UTF-8) segment, whichever is smallest. Modules[y, x] is true for dark.</summary>
    public sealed class QrCode
    {
        public readonly int Version, Size, Mask;
        public readonly QrEcc Ecc;
        private readonly bool[,] modules;
        private bool[,] isFunction;

        public bool this[int x, int y] { get { return x >= 0 && y >= 0 && x < Size && y < Size && modules[y, x]; } }

        // ---- encoding ----

        /// <summary>Encodes text at the smallest version that fits. The error correction is raised for free when it
        /// still fits the same version (unless <paramref name="boostEcc"/> is false). mask -1 picks the best one.</summary>
        public static QrCode Encode(string text, QrEcc ecc, bool boostEcc = true, int mask = -1)
        {
            var seg = Segment.Make(text ?? "");
            int version, used = 0;
            for (version = 1; ; version++)
            {
                used = seg.TotalBits(version);
                if (used >= 0 && used <= DataCodewords(version, ecc) * 8) break;
                if (version >= 40) throw new ArgumentException("That's too much for one QR code. Shorten the text (a QR code holds about 2,900 letters at most, fewer with stronger error correction).");
            }
            if (boostEcc)
                foreach (QrEcc e in new[] { QrEcc.Medium, QrEcc.Quartile, QrEcc.High })
                    if (e > ecc && used <= DataCodewords(version, e) * 8) ecc = e;

            var bb = new List<bool>();
            Append(bb, seg.ModeBits, 4);
            Append(bb, seg.Chars, seg.CountBits(version));
            bb.AddRange(seg.Data);
            int capacity = DataCodewords(version, ecc) * 8;
            Append(bb, 0, Math.Min(4, capacity - bb.Count));
            Append(bb, 0, (8 - bb.Count % 8) % 8);
            for (int pad = 0xEC; bb.Count < capacity; pad ^= 0xEC ^ 0x11) Append(bb, pad, 8);

            var data = new byte[bb.Count / 8];
            for (int i = 0; i < bb.Count; i++) if (bb[i]) data[i >> 3] |= (byte)(1 << (7 - (i & 7)));
            return new QrCode(version, ecc, data, mask);
        }

        static void Append(List<bool> bb, int val, int len) { for (int i = len - 1; i >= 0; i--) bb.Add(((val >> i) & 1) != 0); }

        private QrCode(int version, QrEcc ecc, byte[] data, int mask)
        {
            Version = version; Ecc = ecc; Size = version * 4 + 17;
            modules = new bool[Size, Size]; isFunction = new bool[Size, Size];
            DrawFunctionPatterns();
            DrawCodewords(AddEccAndInterleave(data));
            if (mask < 0)
            {
                int best = int.MaxValue;
                for (int i = 0; i < 8; i++)
                {
                    ApplyMask(i); DrawFormatBits(i);
                    int p = Penalty();
                    if (p < best) { mask = i; best = p; }
                    ApplyMask(i); // undo (XOR)
                }
            }
            Mask = mask;
            ApplyMask(mask); DrawFormatBits(mask);
            isFunction = null;
        }

        // ---- function patterns ----

        void DrawFunctionPatterns()
        {
            for (int i = 0; i < Size; i++) { SetF(6, i, i % 2 == 0); SetF(i, 6, i % 2 == 0); }
            DrawFinder(3, 3); DrawFinder(Size - 4, 3); DrawFinder(3, Size - 4);
            var pos = AlignmentPositions();
            int n = pos.Length;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    if (!(i == 0 && j == 0 || i == 0 && j == n - 1 || i == n - 1 && j == 0)) DrawAlignment(pos[i], pos[j]);
            DrawFormatBits(0);
            DrawVersion();
        }

        void DrawFormatBits(int mask)
        {
            int[] eccBits = { 1, 0, 3, 2 }; // L, M, Q, H
            int data = eccBits[(int)Ecc] << 3 | mask, rem = data;
            for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            int bits = (data << 10 | rem) ^ 0x5412;
            for (int i = 0; i <= 5; i++) SetF(8, i, Bit(bits, i));
            SetF(8, 7, Bit(bits, 6)); SetF(8, 8, Bit(bits, 7)); SetF(7, 8, Bit(bits, 8));
            for (int i = 9; i < 15; i++) SetF(14 - i, 8, Bit(bits, i));
            for (int i = 0; i < 8; i++) SetF(Size - 1 - i, 8, Bit(bits, i));
            for (int i = 8; i < 15; i++) SetF(8, Size - 15 + i, Bit(bits, i));
            SetF(8, Size - 8, true); // always dark
        }

        void DrawVersion()
        {
            if (Version < 7) return;
            int rem = Version;
            for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            int bits = Version << 12 | rem;
            for (int i = 0; i < 18; i++)
            {
                bool b = Bit(bits, i);
                int a = Size - 11 + i % 3, c = i / 3;
                SetF(a, c, b); SetF(c, a, b);
            }
        }

        void DrawFinder(int x, int y)
        {
            for (int dy = -4; dy <= 4; dy++)
                for (int dx = -4; dx <= 4; dx++)
                {
                    int dist = Math.Max(Math.Abs(dx), Math.Abs(dy)), xx = x + dx, yy = y + dy;
                    if (xx >= 0 && xx < Size && yy >= 0 && yy < Size) SetF(xx, yy, dist != 2 && dist != 4);
                }
        }

        void DrawAlignment(int x, int y)
        {
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++) SetF(x + dx, y + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
        }

        void SetF(int x, int y, bool dark) { modules[y, x] = dark; isFunction[y, x] = true; }

        /// <summary>True for the three finder squares (with their separators), which the renderer draws as whole shapes.</summary>
        public bool InFinder(int x, int y)
        {
            return x < 7 && y < 7 || x >= Size - 7 && y < 7 || x < 7 && y >= Size - 7;
        }

        int[] AlignmentPositions()
        {
            if (Version == 1) return new int[0];
            int num = Version / 7 + 2, step = (Version * 8 + num * 3 + 5) / (num * 4 - 4) * 2;
            var r = new int[num];
            r[0] = 6;
            for (int i = num - 1, pos = Size - 7; i >= 1; i--, pos -= step) r[i] = pos;
            return r;
        }

        // ---- codewords ----

        byte[] AddEccAndInterleave(byte[] data)
        {
            int numBlocks = EccBlocks[(int)Ecc][Version], eccLen = EccPerBlock[(int)Ecc][Version];
            int raw = RawDataModules(Version) / 8, numShort = numBlocks - raw % numBlocks, shortLen = raw / numBlocks;
            var div = RsDivisor(eccLen);
            var blocks = new byte[numBlocks][];
            for (int i = 0, k = 0; i < numBlocks; i++)
            {
                int len = shortLen - eccLen + (i < numShort ? 0 : 1);
                var dat = new byte[len]; Array.Copy(data, k, dat, 0, len); k += len;
                var ecc = RsRemainder(dat, div);
                var block = new byte[shortLen + 1];
                Array.Copy(dat, block, len);
                Array.Copy(ecc, 0, block, block.Length - eccLen, eccLen);
                blocks[i] = block;
            }
            var result = new byte[raw];
            for (int i = 0, k = 0; i < blocks[0].Length; i++)
                for (int j = 0; j < numBlocks; j++)
                    if (i != shortLen - eccLen || j >= numShort) result[k++] = blocks[j][i];
            return result;
        }

        void DrawCodewords(byte[] data)
        {
            int i = 0;
            for (int right = Size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int vert = 0; vert < Size; vert++)
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j;
                        bool upward = ((right + 1) & 2) == 0;
                        int y = upward ? Size - 1 - vert : vert;
                        if (!isFunction[y, x] && i < data.Length * 8) { modules[y, x] = Bit(data[i >> 3], 7 - (i & 7)); i++; }
                    }
            }
        }

        void ApplyMask(int mask)
        {
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    bool inv;
                    switch (mask)
                    {
                        case 0: inv = (x + y) % 2 == 0; break;
                        case 1: inv = y % 2 == 0; break;
                        case 2: inv = x % 3 == 0; break;
                        case 3: inv = (x + y) % 3 == 0; break;
                        case 4: inv = (x / 3 + y / 2) % 2 == 0; break;
                        case 5: inv = x * y % 2 + x * y % 3 == 0; break;
                        case 6: inv = (x * y % 2 + x * y % 3) % 2 == 0; break;
                        default: inv = ((x + y) % 2 + x * y % 3) % 2 == 0; break;
                    }
                    if (inv && !isFunction[y, x]) modules[y, x] = !modules[y, x];
                }
        }

        // ---- mask penalty (spec section 7.8.3) ----

        int Penalty()
        {
            int result = 0;
            for (int pass = 0; pass < 2; pass++)
                for (int a = 0; a < Size; a++)
                {
                    bool runColor = false; int run = 0; var hist = new int[7];
                    for (int b = 0; b < Size; b++)
                    {
                        bool m = pass == 0 ? modules[a, b] : modules[b, a];
                        if (m == runColor)
                        {
                            run++;
                            if (run == 5) result += 3; else if (run > 5) result++;
                        }
                        else
                        {
                            AddHistory(run, hist);
                            if (!runColor) result += CountPatterns(hist) * 40;
                            runColor = m; run = 1;
                        }
                    }
                    result += TerminateAndCount(runColor, run, hist) * 40;
                }
            for (int y = 0; y < Size - 1; y++)
                for (int x = 0; x < Size - 1; x++)
                {
                    bool c = modules[y, x];
                    if (c == modules[y, x + 1] && c == modules[y + 1, x] && c == modules[y + 1, x + 1]) result += 3;
                }
            int dark = 0;
            foreach (bool m in modules) if (m) dark++;
            int total = Size * Size;
            int k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
            return result + k * 10;
        }

        int CountPatterns(int[] h)
        {
            int n = h[1];
            bool core = n > 0 && h[2] == n && h[3] == n * 3 && h[4] == n && h[5] == n;
            return (core && h[0] >= n * 4 && h[6] >= n ? 1 : 0) + (core && h[6] >= n * 4 && h[0] >= n ? 1 : 0);
        }

        int TerminateAndCount(bool color, int run, int[] h)
        {
            if (color) { AddHistory(run, h); run = 0; }
            run += Size;
            AddHistory(run, h);
            return CountPatterns(h);
        }

        void AddHistory(int run, int[] h)
        {
            if (h[0] == 0) run += Size; // light border before the first run
            Array.Copy(h, 0, h, 1, h.Length - 1);
            h[0] = run;
        }

        // ---- Reed–Solomon over GF(2^8), polynomial 0x11D ----

        static byte[] RsDivisor(int degree)
        {
            var r = new byte[degree];
            r[degree - 1] = 1;
            int root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < degree; j++)
                {
                    r[j] = Mul(r[j], root);
                    if (j + 1 < degree) r[j] ^= r[j + 1];
                }
                root = Mul(root, 0x02);
            }
            return r;
        }

        static byte[] RsRemainder(byte[] data, byte[] div)
        {
            var r = new byte[div.Length];
            foreach (byte b in data)
            {
                int factor = b ^ r[0];
                Array.Copy(r, 1, r, 0, r.Length - 1);
                r[r.Length - 1] = 0;
                for (int i = 0; i < r.Length; i++) r[i] ^= Mul(div[i], factor);
            }
            return r;
        }

        static byte Mul(int x, int y)
        {
            int z = 0;
            for (int i = 7; i >= 0; i--)
            {
                z = (z << 1) ^ ((z >> 7) * 0x11D);
                z ^= ((y >> i) & 1) * x;
            }
            return (byte)z;
        }

        // ---- capacity tables ----

        static int RawDataModules(int ver)
        {
            int r = (16 * ver + 128) * ver + 64;
            if (ver >= 2)
            {
                int num = ver / 7 + 2;
                r -= (25 * num - 10) * num - 55;
                if (ver >= 7) r -= 36;
            }
            return r;
        }

        public static int DataCodewords(int ver, QrEcc ecc) { return RawDataModules(ver) / 8 - EccPerBlock[(int)ecc][ver] * EccBlocks[(int)ecc][ver]; }

        static bool Bit(int x, int i) { return ((x >> i) & 1) != 0; }

        static readonly int[][] EccPerBlock =
        {
            new[] { -1, 7, 10, 15, 20, 26, 18, 20, 24, 30, 18, 20, 24, 26, 30, 22, 24, 28, 30, 28, 28, 28, 28, 30, 30, 26, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 },
            new[] { -1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28 },
            new[] { -1, 13, 22, 18, 26, 18, 24, 18, 22, 20, 24, 28, 26, 24, 20, 30, 24, 28, 28, 26, 30, 28, 30, 30, 30, 30, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 },
            new[] { -1, 17, 28, 22, 16, 22, 28, 26, 26, 24, 28, 24, 28, 22, 24, 24, 30, 28, 28, 26, 28, 30, 24, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 },
        };
        static readonly int[][] EccBlocks =
        {
            new[] { -1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 4, 4, 4, 4, 4, 6, 6, 6, 6, 7, 8, 8, 9, 9, 10, 12, 12, 12, 13, 14, 15, 16, 17, 18, 19, 19, 20, 21, 22, 24, 25 },
            new[] { -1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49 },
            new[] { -1, 1, 1, 2, 2, 4, 4, 6, 6, 8, 8, 8, 10, 12, 16, 12, 17, 16, 18, 21, 20, 23, 23, 25, 27, 29, 34, 34, 35, 38, 40, 43, 45, 48, 51, 53, 56, 59, 62, 65, 68 },
            new[] { -1, 1, 1, 2, 4, 4, 4, 5, 6, 8, 8, 11, 11, 16, 16, 18, 16, 19, 21, 25, 25, 25, 34, 30, 32, 35, 37, 40, 42, 45, 48, 51, 54, 57, 60, 63, 66, 70, 74, 77, 81 },
        };

        // ---- one data segment ----

        sealed class Segment
        {
            public int ModeBits, Chars;
            public int[] CountBitTable;
            public List<bool> Data = new List<bool>();
            const string Alnum = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";

            public int CountBits(int ver) { return CountBitTable[(ver + 7) / 17]; }

            /// <summary>Bits needed at this version, or -1 if the character count doesn't fit its field.</summary>
            public int TotalBits(int ver)
            {
                int cc = CountBits(ver);
                return Chars >= (1 << cc) ? -1 : 4 + cc + Data.Count;
            }

            public static Segment Make(string text)
            {
                var s = new Segment();
                if (text.Length > 0 && text.All(c => c >= '0' && c <= '9'))
                {
                    s.ModeBits = 1; s.CountBitTable = new[] { 10, 12, 14 }; s.Chars = text.Length;
                    for (int i = 0; i < text.Length; i += 3)
                    {
                        int n = Math.Min(3, text.Length - i);
                        Append(s.Data, int.Parse(text.Substring(i, n)), n * 3 + 1);
                    }
                }
                else if (text.Length > 0 && text.All(c => Alnum.IndexOf(c) >= 0))
                {
                    s.ModeBits = 2; s.CountBitTable = new[] { 9, 11, 13 }; s.Chars = text.Length;
                    int i;
                    for (i = 0; i + 1 < text.Length; i += 2) Append(s.Data, Alnum.IndexOf(text[i]) * 45 + Alnum.IndexOf(text[i + 1]), 11);
                    if (i < text.Length) Append(s.Data, Alnum.IndexOf(text[i]), 6);
                }
                else
                {
                    var bytes = Encoding.UTF8.GetBytes(text);
                    s.ModeBits = 4; s.CountBitTable = new[] { 8, 16, 16 }; s.Chars = bytes.Length;
                    foreach (byte b in bytes) Append(s.Data, b, 8);
                }
                return s;
            }
        }
    }
}
