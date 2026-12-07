using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;

namespace Konbini.Qr
{
    public enum QrStyle { Square, Rounded, Dots }

    public class QrLook
    {
        public QrStyle Style = QrStyle.Square;
        public Color Fore = Color.Black, Back = Color.White;
        public bool Transparent;
        public Bitmap Logo;          // optional, drawn in the middle on a padded plate
        public const int Quiet = 4;  // light border, in modules (the spec's minimum)
    }

    /// <summary>Draws a QrCode as a bitmap or SVG. The three finder squares are drawn as whole shapes in every style so
    /// scanners always lock on; only the data modules change shape.</summary>
    public static class QrRender
    {
        /// <summary>Fraction of the width the logo plate takes. With High error correction (30%) this hides well under the
        /// recoverable amount.</summary>
        public const float LogoShare = 0.22f;

        public static Bitmap Render(QrCode q, int px, QrLook look)
        {
            var bmp = new Bitmap(px, px, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(look.Transparent ? Color.Transparent : look.Back);
                float n = q.Size + QrLook.Quiet * 2, m = px / n, o = QrLook.Quiet * m;
                Rectangle plate = LogoPlate(q, px, look);
                using (var fore = new SolidBrush(look.Fore))
                {
                    if (look.Style == QrStyle.Square)
                    {
                        // Integer cell edges, so neighbouring modules meet with no hairline seams
                        g.SmoothingMode = SmoothingMode.None;
                        for (int y = 0; y < q.Size; y++)
                        {
                            int y0 = (int)Math.Round(o + y * m), y1 = (int)Math.Round(o + (y + 1) * m);
                            for (int x = 0; x < q.Size; x++)
                            {
                                if (!q[x, y]) continue;
                                int x0 = (int)Math.Round(o + x * m), x1 = (int)Math.Round(o + (x + 1) * m);
                                if (Hidden(plate, x0, y0, x1, y1)) continue;
                                g.FillRectangle(fore, x0, y0, x1 - x0, y1 - y0);
                            }
                        }
                    }
                    else
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        for (int y = 0; y < q.Size; y++)
                            for (int x = 0; x < q.Size; x++)
                            {
                                if (!q[x, y] || q.InFinder(x, y)) continue;
                                float x0 = o + x * m, y0 = o + y * m;
                                if (Hidden(plate, (int)x0, (int)y0, (int)(x0 + m), (int)(y0 + m))) continue;
                                if (look.Style == QrStyle.Dots) g.FillEllipse(fore, x0 + m * 0.08f, y0 + m * 0.08f, m * 0.84f, m * 0.84f);
                                else using (var p = Theme.RoundRect(new RectangleF(x0 + m * 0.04f, y0 + m * 0.04f, m * 0.92f, m * 0.92f), m * 0.32f)) g.FillPath(fore, p);
                            }
                        foreach (var f in Finders(q))
                        {
                            float fx = o + f.X * m, fy = o + f.Y * m;
                            float radius = look.Style == QrStyle.Dots ? 2.2f : 1.6f;
                            using (var ring = new GraphicsPath())
                            {
                                ring.AddPath(Theme.RoundRect(new RectangleF(fx, fy, 7 * m, 7 * m), radius * m), false);
                                ring.AddPath(Theme.RoundRect(new RectangleF(fx + m, fy + m, 5 * m, 5 * m), (radius - 0.6f) * m), false);
                                ring.FillMode = FillMode.Alternate;
                                g.FillPath(fore, ring);
                            }
                            using (var eye = Theme.RoundRect(new RectangleF(fx + 2 * m, fy + 2 * m, 3 * m, 3 * m), (radius - 0.9f) * m)) g.FillPath(fore, eye);
                        }
                    }
                }
                if (look.Logo != null) DrawLogo(g, plate, look);
            }
            return bmp;
        }

        static Point[] Finders(QrCode q) { return new[] { new Point(0, 0), new Point(q.Size - 7, 0), new Point(0, q.Size - 7) }; }

        static bool Hidden(Rectangle plate, int x0, int y0, int x1, int y1)
        {
            return !plate.IsEmpty && x1 > plate.Left && x0 < plate.Right && y1 > plate.Top && y0 < plate.Bottom;
        }

        /// <summary>The square in the middle cleared for the logo (whole modules), or empty without a logo.</summary>
        static Rectangle LogoPlate(QrCode q, int px, QrLook look)
        {
            if (look.Logo == null) return Rectangle.Empty;
            float n = q.Size + QrLook.Quiet * 2, m = px / n;
            int cells = Math.Max(3, (int)Math.Round(q.Size * LogoShare));
            if (cells % 2 != q.Size % 2) cells++; // centred on whole modules
            int start = (q.Size - cells) / 2;
            int a = (int)Math.Round((QrLook.Quiet + start) * m), b = (int)Math.Round((QrLook.Quiet + start + cells) * m);
            return new Rectangle(a, a, b - a, b - a);
        }

        static void DrawLogo(Graphics g, Rectangle plate, QrLook look)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var r = Rectangle.Inflate(plate, -Math.Max(1, plate.Width / 14), -Math.Max(1, plate.Width / 14));
            using (var p = Theme.RoundRect(r, r.Width * 0.18f))
            using (var b = new SolidBrush(look.Transparent ? Color.White : look.Back)) g.FillPath(b, p);
            var inner = Rectangle.Inflate(r, -r.Width / 10, -r.Width / 10);
            double s = Math.Min(inner.Width / (double)look.Logo.Width, inner.Height / (double)look.Logo.Height);
            int w = Math.Max(1, (int)(look.Logo.Width * s)), h = Math.Max(1, (int)(look.Logo.Height * s));
            g.DrawImage(look.Logo, inner.X + (inner.Width - w) / 2, inner.Y + (inner.Height - h) / 2, w, h);
        }

        /// <summary>A scalable SVG (one unit per module). The logo, if any, is embedded as a PNG.</summary>
        public static string Svg(QrCode q, QrLook look)
        {
            var inv = CultureInfo.InvariantCulture;
            int n = q.Size + QrLook.Quiet * 2, o = QrLook.Quiet;
            var sb = new StringBuilder();
            sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 ").Append(n).Append(' ').Append(n)
              .Append("\" width=\"").Append(n * 10).Append("\" height=\"").Append(n * 10).Append("\" shape-rendering=\"")
              .Append(look.Style == QrStyle.Square ? "crispEdges" : "geometricPrecision").Append("\">\n");
            if (!look.Transparent) sb.Append("<rect width=\"100%\" height=\"100%\" fill=\"").Append(Hex(look.Back)).Append("\"/>\n");
            int cells = 0, start = 0;
            if (look.Logo != null)
            {
                cells = Math.Max(3, (int)Math.Round(q.Size * LogoShare));
                if (cells % 2 != q.Size % 2) cells++;
                start = (q.Size - cells) / 2;
            }
            Func<int, int, bool> hidden = (x, y) => cells > 0 && x >= start && x < start + cells && y >= start && y < start + cells;
            sb.Append("<g fill=\"").Append(Hex(look.Fore)).Append("\">\n");
            if (look.Style == QrStyle.Square)
            {
                sb.Append("<path d=\"");
                for (int y = 0; y < q.Size; y++)
                    for (int x = 0; x < q.Size; x++)
                    {
                        if (!q[x, y] || hidden(x, y)) continue;
                        int run = 1; // merge horizontal runs into one rectangle
                        while (x + run < q.Size && q[x + run, y] && !hidden(x + run, y)) run++;
                        sb.Append('M').Append(x + o).Append(' ').Append(y + o).Append('h').Append(run).Append("v1h-").Append(run).Append('z');
                        x += run - 1;
                    }
                sb.Append("\"/>\n");
            }
            else
            {
                for (int y = 0; y < q.Size; y++)
                    for (int x = 0; x < q.Size; x++)
                    {
                        if (!q[x, y] || q.InFinder(x, y) || hidden(x, y)) continue;
                        if (look.Style == QrStyle.Dots) sb.AppendFormat(inv, "<circle cx=\"{0}\" cy=\"{1}\" r=\"0.42\"/>", x + o + 0.5, y + o + 0.5);
                        else sb.AppendFormat(inv, "<rect x=\"{0}\" y=\"{1}\" width=\"0.92\" height=\"0.92\" rx=\"0.3\"/>", x + o + 0.04, y + o + 0.04);
                    }
                sb.Append('\n');
                double rr = look.Style == QrStyle.Dots ? 2.2 : 1.6;
                foreach (var f in Finders(q))
                {
                    int fx = f.X + o, fy = f.Y + o;
                    sb.AppendFormat(inv, "<path fill-rule=\"evenodd\" d=\"{0}{1}\"/>", RoundRectPath(fx, fy, 7, rr), RoundRectPath(fx + 1, fy + 1, 5, rr - 0.6));
                    sb.AppendFormat(inv, "<rect x=\"{0}\" y=\"{1}\" width=\"3\" height=\"3\" rx=\"{2}\"/>\n", fx + 2, fy + 2, Math.Max(0, rr - 0.9));
                }
            }
            sb.Append("</g>\n");
            if (look.Logo != null)
            {
                double a = start + o, w = cells, pad = cells / 14.0, r = w - 2 * pad;
                sb.AppendFormat(inv, "<rect x=\"{0}\" y=\"{0}\" width=\"{1}\" height=\"{1}\" rx=\"{2}\" fill=\"{3}\"/>\n", a + pad, r, r * 0.18, Hex(look.Transparent ? Color.White : look.Back));
                double inner = r * 0.8;
                using (var ms = new MemoryStream())
                {
                    look.Logo.Save(ms, ImageFormat.Png);
                    sb.AppendFormat(inv, "<image x=\"{0}\" y=\"{0}\" width=\"{1}\" height=\"{1}\" preserveAspectRatio=\"xMidYMid meet\" href=\"data:image/png;base64,{2}\"/>\n",
                        a + pad + r * 0.1, inner, Convert.ToBase64String(ms.ToArray()));
                }
            }
            sb.Append("</svg>\n");
            return sb.ToString();
        }

        static string RoundRectPath(double x, double y, double s, double r)
        {
            r = Math.Max(0, Math.Min(r, s / 2));
            return string.Format(CultureInfo.InvariantCulture, "M{0} {1}h{2}a{3} {3} 0 0 1 {3} {3}v{4}a{3} {3} 0 0 1 -{3} {3}h-{2}a{3} {3} 0 0 1 -{3} -{3}v-{4}a{3} {3} 0 0 1 {3} -{3}z",
                x + r, y, s - 2 * r, r, s - 2 * r);
        }

        static string Hex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
    }

    /// <summary>The text a phone expects for each kind of QR code.</summary>
    public static class QrPayload
    {
        public static string Wifi(string ssid, string password, string security, bool hidden)
        {
            // security: "WPA" (WPA/WPA2/WPA3), "WEP" or "nopass"
            var sb = new StringBuilder("WIFI:T:").Append(security).Append(";S:").Append(Esc(ssid)).Append(';');
            if (security != "nopass") sb.Append("P:").Append(Esc(password)).Append(';');
            if (hidden) sb.Append("H:true;");
            return sb.Append(';').ToString();
        }

        static string Esc(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? "") { if (c == '\\' || c == ';' || c == ',' || c == ':' || c == '"') sb.Append('\\'); sb.Append(c); }
            return sb.ToString();
        }

        public static string Email(string to, string subject, string body)
        {
            var q = new StringBuilder();
            if (!string.IsNullOrEmpty(subject)) q.Append("subject=").Append(Uri.EscapeDataString(subject));
            if (!string.IsNullOrEmpty(body)) q.Append(q.Length > 0 ? "&" : "").Append("body=").Append(Uri.EscapeDataString(body));
            return "mailto:" + (to ?? "").Trim() + (q.Length > 0 ? "?" + q : "");
        }

        public static string Phone(string number) { return "tel:" + CleanNumber(number); }

        public static string Sms(string number, string message)
        {
            return "SMSTO:" + CleanNumber(number) + (string.IsNullOrEmpty(message) ? "" : ":" + message);
        }

        static string CleanNumber(string n)
        {
            var sb = new StringBuilder();
            foreach (char c in (n ?? "").Trim()) if (char.IsDigit(c) || c == '+' && sb.Length == 0 || c == '*' || c == '#') sb.Append(c);
            return sb.ToString();
        }
    }
}
