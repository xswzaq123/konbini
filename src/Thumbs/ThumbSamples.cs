using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Konbini.Thumbs
{
    /// <summary>A made-up video card for the feed view: a drawn thumbnail plus title, channel and stats.</summary>
    public class ThumbSample : IDisposable
    {
        public Bitmap Image;
        public string Title, Channel, Meta, Length;
        public Color AvatarColour;
        public void Dispose() { if (Image != null) { Image.Dispose(); Image = null; } }
    }

    /// <summary>Draws varied, invented thumbnails to surround the user's one in a mock feed. Everything is
    /// generated here (no downloads, no real channels' work), and the same seed always gives the same feed.</summary>
    public static class ThumbSamples
    {
        const int W = 640, H = 360;

        static readonly string[] Words = { "I QUIT", "24 HOURS", "$1 vs $1000", "DON'T DO THIS", "IT'S OVER", "NEW SETUP", "FINALLY", "WORTH IT?", "100 DAYS", "TOO EASY", "BIG MISTAKE", "NO WAY", "SECRET TRICK", "BEFORE / AFTER", "RANKED", "HOW?!" };
        static readonly string[] Titles =
        {
            "I tried living on $10 a day for a whole week", "The easiest bread recipe you'll ever make", "Building my dream desk setup on a budget",
            "Why nobody talks about this camera setting", "We hiked 40 km in one day (bad idea)", "Ranking every fast food burger so you don't have to",
            "This tiny change doubled my productivity", "Restoring a rusty old bike back to life", "Beginner guitar: learn 4 chords in 10 minutes",
            "Is the cheapest laptop actually any good?", "My honest review after 6 months", "Cooking a 3-course dinner in 30 minutes",
            "The plant that survives anything", "I built a game in 48 hours", "Testing viral life hacks so you don't have to", "Night drive through the city in the rain"
        };
        static readonly string[] Channels = { "Pixel Kitchen", "Trail Notes", "ByteSized", "Moss & Maple", "GearLab", "Ana Codes", "Rook Studio", "Night Drive", "Fix It Friday", "Loud Lemon" };
        static readonly string[] Ages = { "2 hours ago", "1 day ago", "3 days ago", "1 week ago", "2 weeks ago", "1 month ago", "5 months ago", "1 year ago" };
        static readonly Color[] Vivid =
        {
            Color.FromArgb(230, 57, 70), Color.FromArgb(255, 183, 3), Color.FromArgb(33, 158, 188), Color.FromArgb(42, 157, 143), Color.FromArgb(131, 56, 236),
            Color.FromArgb(255, 0, 110), Color.FromArgb(58, 134, 255), Color.FromArgb(251, 86, 7), Color.FromArgb(6, 214, 160), Color.FromArgb(20, 33, 61)
        };
        static readonly Color[] Skin = { Color.FromArgb(241, 194, 160), Color.FromArgb(224, 172, 105), Color.FromArgb(198, 134, 66), Color.FromArgb(141, 85, 36), Color.FromArgb(255, 219, 172) };

        public static List<ThumbSample> Make(int seed, int count)
        {
            var rnd = new Random(seed);
            var list = new List<ThumbSample>();
            var titles = Shuffled(Titles, rnd); var channels = Shuffled(Channels, rnd);
            int styleStart = rnd.Next(6);
            try
            {
                for (int i = 0; i < count; i++)
                {
                    var s = new ThumbSample
                    {
                        Title = titles[i % titles.Length], Channel = channels[i % channels.Length],
                        AvatarColour = Vivid[rnd.Next(Vivid.Length)],
                        Meta = Views(rnd) + " views · " + Ages[rnd.Next(Ages.Length)],
                        Length = rnd.Next(1, 40) + ":" + rnd.Next(60).ToString("00")
                    };
                    list.Add(s);
                    s.Image = Draw((styleStart + i) % 6, rnd);
                }
            }
            catch { foreach (var s in list) s.Dispose(); throw; }
            return list;
        }

        static string[] Shuffled(string[] a, Random rnd)
        {
            var c = (string[])a.Clone();
            for (int i = c.Length - 1; i > 0; i--) { int j = rnd.Next(i + 1); var t = c[i]; c[i] = c[j]; c[j] = t; }
            return c;
        }

        static string Views(Random rnd)
        {
            int k = rnd.Next(4);
            if (k == 0) return rnd.Next(200, 999).ToString();
            if (k == 1) return rnd.Next(1, 99) + "K";
            if (k == 2) return rnd.Next(100, 999) + "K";
            return rnd.Next(1, 9) + "." + rnd.Next(10) + "M";
        }

        static Bitmap Draw(int style, Random rnd)
        {
            var bmp = new Bitmap(W, H, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color a = Vivid[rnd.Next(Vivid.Length)], b = Vivid[rnd.Next(Vivid.Length)];
                string word = Words[rnd.Next(Words.Length)];
                switch (style)
                {
                    case 0: // reaction face with big text
                        Gradient(g, a, Dark(b), rnd.Next(360));
                        Person(g, rnd.Next(2) == 0 ? 470 : 170, 70, 1.15f, rnd);
                        BigText(g, word, new RectangleF(rnd.Next(2) == 0 ? 20 : 330, 40, 290, 280), rnd.Next(2) == 0 ? Color.Yellow : Color.White);
                        break;
                    case 1: // versus split
                        g.Clear(a);
                        using (var br = new SolidBrush(b)) g.FillPolygon(br, new[] { new PointF(W * 0.55f, 0), new PointF(W, 0), new PointF(W, H), new PointF(W * 0.45f, H) });
                        Thing(g, 160, 180, 110, Color.White, rnd); Thing(g, 480, 180, 110, Color.FromArgb(30, 30, 30), rnd);
                        BigText(g, "VS", new RectangleF(250, 120, 140, 120), Color.Yellow);
                        break;
                    case 2: // dark, one glowing object
                        g.Clear(Color.FromArgb(12, 12, 18));
                        using (var path = new GraphicsPath())
                        {
                            path.AddEllipse(150, 0, 340, 340);
                            using (var pg = new PathGradientBrush(path) { CenterColor = Color.FromArgb(160, a), SurroundColors = new[] { Color.FromArgb(0, a) } }) g.FillPath(pg, path);
                        }
                        Thing(g, 320, 175, 120, Light(a), rnd);
                        if (rnd.Next(2) == 0) BigText(g, word, new RectangleF(20, 270, 600, 80), Color.White);
                        break;
                    case 3: // bright and clean, no text
                        Gradient(g, Light(Light(a)), Color.White, 90);
                        Thing(g, rnd.Next(220, 420), 180, 150, a, rnd);
                        Person(g, 40, 120, 0.8f, rnd);
                        break;
                    case 4: // busy collage with lots of words
                        for (int i = 0; i < 8; i++)
                            using (var br = new SolidBrush(Vivid[rnd.Next(Vivid.Length)])) g.FillRectangle(br, i * 80, 0, 80, H);
                        using (var br = new SolidBrush(Color.FromArgb(120, 0, 0, 0))) g.FillRectangle(br, 0, 0, W, H);
                        BigText(g, word + " " + Words[rnd.Next(Words.Length)], new RectangleF(20, 30, 600, 300), Color.White);
                        break;
                    default: // tutorial: a screen with an arrow
                        Gradient(g, Color.FromArgb(40, 44, 52), Dark(a), 45);
                        using (var br = new SolidBrush(Color.FromArgb(236, 236, 236))) g.FillRectangle(br, 70, 60, 420, 250);
                        using (var br = new SolidBrush(Color.FromArgb(200, 200, 205))) g.FillRectangle(br, 70, 60, 420, 22);
                        for (int i = 0; i < 6; i++) using (var br = new SolidBrush(Color.FromArgb(190, 190, 195))) g.FillRectangle(br, 95, 105 + i * 30, 150 + rnd.Next(200), 12);
                        using (var pen = new Pen(Color.Red, 9) { EndCap = LineCap.ArrowAnchor }) g.DrawLine(pen, 600, 40, 420, 180);
                        using (var pen = new Pen(Color.Red, 6)) g.DrawEllipse(pen, 330, 170, 150, 70);
                        break;
                }
            }
            return bmp;
        }

        static Color Dark(Color c) { return Color.FromArgb(c.R / 3, c.G / 3, c.B / 3); }
        static Color Light(Color c) { return Color.FromArgb((c.R + 255) / 2, (c.G + 255) / 2, (c.B + 255) / 2); }

        static void Gradient(Graphics g, Color a, Color b, float angle)
        {
            using (var br = new LinearGradientBrush(new Rectangle(0, 0, W, H), a, b, angle)) g.FillRectangle(br, 0, 0, W, H);
        }

        // A simple head-and-shoulders figure.
        static void Person(Graphics g, float x, float y, float scale, Random rnd)
        {
            using (var shirt = new SolidBrush(Vivid[rnd.Next(Vivid.Length)])) g.FillEllipse(shirt, x - 20 * scale, y + 150 * scale, 200 * scale, 240 * scale);
            using (var skin = new SolidBrush(Skin[rnd.Next(Skin.Length)])) g.FillEllipse(skin, x + 25 * scale, y, 110 * scale, 140 * scale);
            using (var hair = new SolidBrush(Color.FromArgb(40 + rnd.Next(60), 25 + rnd.Next(30), 15))) g.FillPie(hair, x + 20 * scale, y - 8 * scale, 120 * scale, 80 * scale, 180, 180);
            using (var eye = new SolidBrush(Color.FromArgb(30, 30, 30)))
            {
                g.FillEllipse(eye, x + 55 * scale, y + 60 * scale, 12 * scale, 16 * scale);
                g.FillEllipse(eye, x + 93 * scale, y + 60 * scale, 12 * scale, 16 * scale);
                g.FillEllipse(eye, x + 68 * scale, y + 100 * scale, 24 * scale, 22 * scale); // surprised mouth
            }
        }

        // A product-ish object: a rounded box, a disc or a gem.
        static void Thing(Graphics g, float cx, float cy, float r, Color c, Random rnd)
        {
            using (var br = new SolidBrush(c))
            using (var pen = new Pen(Color.FromArgb(90, 0, 0, 0), 4))
            {
                int k = rnd.Next(3);
                if (k == 0) { g.FillEllipse(br, cx - r, cy - r, 2 * r, 2 * r); g.DrawEllipse(pen, cx - r, cy - r, 2 * r, 2 * r); }
                else if (k == 1) { using (var p = Theme.RoundRect(new RectangleF(cx - r * 0.7f, cy - r, r * 1.4f, r * 2), r * 0.2f)) { g.FillPath(br, p); g.DrawPath(pen, p); } }
                else { var pts = new[] { new PointF(cx, cy - r), new PointF(cx + r, cy - r * 0.2f), new PointF(cx, cy + r), new PointF(cx - r, cy - r * 0.2f) }; g.FillPolygon(br, pts); g.DrawPolygon(pen, pts); }
            }
        }

        // Bold outlined text, shrunk until it fits the box (up to two lines).
        static void BigText(Graphics g, string text, RectangleF box, Color fill)
        {
            // Laid out without a box (a box would clip or break words), then centred in it.
            var options = new List<string> { text };
            int mid = text.IndexOf(' ', text.Length / 2); if (mid < 0) mid = text.LastIndexOf(' ');
            if (mid > 0) options.Add(text.Substring(0, mid) + "\n" + text.Substring(mid + 1));
            using (var family = new FontFamily("Arial Black"))
            using (var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                for (float size = box.Height * 0.7f; size > 10; size *= 0.9f)
                    foreach (var t in options)
                        using (var path = new GraphicsPath())
                        {
                            path.AddString(t, family, (int)FontStyle.Bold, size, PointF.Empty, sf);
                            var bounds = path.GetBounds();
                            if (bounds.Width > box.Width || bounds.Height > box.Height) continue;
                            using (var m = new Matrix())
                            {
                                m.Translate(box.X + (box.Width - bounds.Width) / 2 - bounds.X, box.Y + (box.Height - bounds.Height) / 2 - bounds.Y);
                                path.Transform(m);
                            }
                            using (var pen = new Pen(Color.Black, size * 0.16f) { LineJoin = LineJoin.Round }) g.DrawPath(pen, path);
                            using (var br = new SolidBrush(fill)) g.FillPath(br, path);
                            return;
                        }
            }
        }
    }
}
