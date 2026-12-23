using System;
using System.Collections.Generic;

namespace PerspectiveWarp
{
    public struct Pt
    {
        public double X, Y;
        public Pt(double x, double y) { X = x; Y = y; }
        public static Pt operator +(Pt a, Pt b) => new Pt(a.X + b.X, a.Y + b.Y);
        public static Pt operator -(Pt a, Pt b) => new Pt(a.X - b.X, a.Y - b.Y);
        public static double Cross(Pt a, Pt b) => a.X * b.Y - a.Y * b.X;
    }

    /// <summary>Maps output pixels back into the source rectangle. Corners run TL, TR, BR, BL.</summary>
    public sealed class QuadMap
    {
        internal readonly double A, B, C, D, E, F, G, H, I;
        internal readonly double[] Nx = new double[4], Ny = new double[4], Nd = new double[4];
        public readonly double MinX, MinY, MaxX, MaxY;

        public static bool IsValid(Pt[] q)
        {
            double sign = 0;
            for (int i = 0; i < 4; i++)
            {
                Pt e1 = q[(i + 1) & 3] - q[i], e2 = q[(i + 2) & 3] - q[(i + 1) & 3];
                double l1 = Math.Sqrt(e1.X * e1.X + e1.Y * e1.Y), l2 = Math.Sqrt(e2.X * e2.X + e2.Y * e2.Y);
                if (!(l1 >= 1) || !(l2 >= 1)) return false;
                double s = Pt.Cross(e1, e2) / (l1 * l2);
                if (!(Math.Abs(s) > 0.005)) return false;      // corner is flat or folded
                if (sign == 0) sign = Math.Sign(s);
                else if (Math.Sign(s) != sign) return false;   // not convex
            }
            return true;
        }

        public QuadMap(Pt[] q, int w, int h)
            : this(q, new[] { new Pt(0, 0), new Pt(w, 0), new Pt(w, h), new Pt(0, h) }) { }

        /// <summary>Unit square -> quad (Heckbert), row major.</summary>
        private static double[] SquareTo(Pt[] q)
        {
            double dx1 = q[1].X - q[2].X, dx2 = q[3].X - q[2].X, sx = q[0].X - q[1].X + q[2].X - q[3].X;
            double dy1 = q[1].Y - q[2].Y, dy2 = q[3].Y - q[2].Y, sy = q[0].Y - q[1].Y + q[2].Y - q[3].Y;
            double det = dx1 * dy2 - dx2 * dy1;
            double g = (sx * dy2 - dx2 * sy) / det, h = (dx1 * sy - sx * dy1) / det;
            return new[]
            {
                q[1].X - q[0].X + g * q[1].X, q[3].X - q[0].X + h * q[3].X, q[0].X,
                q[1].Y - q[0].Y + g * q[1].Y, q[3].Y - q[0].Y + h * q[3].Y, q[0].Y,
                g, h, 1
            };
        }

        /// <param name="q">Where the corners are dragged to, in document pixels.</param>
        /// <param name="src">Where the corners came from, in source-buffer pixels.</param>
        public QuadMap(Pt[] q, Pt[] src)
        {
            double[] d = SquareTo(q), s = SquareTo(src);
            double[] v =
            {
                d[4] * d[8] - d[5] * d[7], d[2] * d[7] - d[1] * d[8], d[1] * d[5] - d[2] * d[4],
                d[5] * d[6] - d[3] * d[8], d[0] * d[8] - d[2] * d[6], d[2] * d[3] - d[0] * d[5],
                d[3] * d[7] - d[4] * d[6], d[1] * d[6] - d[0] * d[7], d[0] * d[4] - d[1] * d[3]
            };
            double M(int r, int c) => s[r * 3] * v[c] + s[r * 3 + 1] * v[3 + c] + s[r * 3 + 2] * v[6 + c];
            A = M(0, 0); B = M(0, 1); C = M(0, 2);
            D = M(1, 0); E = M(1, 1); F = M(1, 2);
            G = M(2, 0); H = M(2, 1); I = M(2, 2);

            double cx = (q[0].X + q[1].X + q[2].X + q[3].X) / 4, cy = (q[0].Y + q[1].Y + q[2].Y + q[3].Y) / 4;
            if (G * cx + H * cy + I < 0)
            { A = -A; B = -B; C = -C; D = -D; E = -E; F = -F; G = -G; H = -H; I = -I; }

            MinX = MinY = double.MaxValue; MaxX = MaxY = double.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Pt p = q[i], e = q[(i + 1) & 3] - p;
                double len = Math.Sqrt(e.X * e.X + e.Y * e.Y), nx = -e.Y / len, ny = e.X / len;
                double off = -(nx * p.X + ny * p.Y);
                if (nx * cx + ny * cy + off < 0) { nx = -nx; ny = -ny; off = -off; }
                Nx[i] = nx; Ny[i] = ny; Nd[i] = off;
                MinX = Math.Min(MinX, p.X); MaxX = Math.Max(MaxX, p.X);
                MinY = Math.Min(MinY, p.Y); MaxY = Math.Max(MaxY, p.Y);
            }
        }

        public double Coverage(double x, double y)
        {
            double cov = 1;
            for (int i = 0; i < 4; i++)
            {
                double d = Nx[i] * x + Ny[i] * y + Nd[i] + 0.5;
                if (d <= 1e-6) return 0;
                if (d < 1 - 1e-6) cov *= d;
            }
            return cov;
        }
    }

    /// <summary>Holds the lifted pixels (premultiplied BGRA) and their mipmaps.</summary>
    public sealed class Warper
    {
        private struct Level { public byte[] P; public int W, H; }
        private readonly List<Level> levels = new List<Level>();
        public readonly int Width, Height;

        /// <param name="bgra">Straight-alpha BGRA, tightly packed.</param>
        public Warper(byte[] bgra, byte[] mask, int w, int h)
        {
            Width = w; Height = h;
            var p = new byte[bgra.Length];
            for (int i = 0, m = 0; i < p.Length; i += 4, m++)
            {
                int al = mask == null ? bgra[i + 3] : (bgra[i + 3] * mask[m] + 127) / 255;
                p[i] = (byte)((bgra[i] * al + 127) / 255);
                p[i + 1] = (byte)((bgra[i + 1] * al + 127) / 255);
                p[i + 2] = (byte)((bgra[i + 2] * al + 127) / 255);
                p[i + 3] = (byte)al;
            }
            levels.Add(new Level { P = p, W = w, H = h });
            while (w > 1 || h > 1)
            {
                int nw = Math.Max(1, (w + 1) / 2), nh = Math.Max(1, (h + 1) / 2);
                var n = new byte[nw * nh * 4];
                byte[] src = p; int sw = w, sh = h;
                System.Threading.Tasks.Parallel.For(0, nh, y =>
                {
                    int y0 = Math.Min(2 * y, sh - 1) * sw, y1 = Math.Min(2 * y + 1, sh - 1) * sw;
                    for (int x = 0; x < nw; x++)
                    {
                        int x0 = Math.Min(2 * x, sw - 1), x1 = Math.Min(2 * x + 1, sw - 1), o = (y * nw + x) * 4;
                        for (int c = 0; c < 4; c++)
                            n[o + c] = (byte)((src[(y0 + x0) * 4 + c] + src[(y0 + x1) * 4 + c] + src[(y1 + x0) * 4 + c] + src[(y1 + x1) * 4 + c] + 2) >> 2);
                    }
                });
                p = n; w = nw; h = nh;
                levels.Add(new Level { P = p, W = w, H = h });
            }
        }

        private unsafe void Bilinear(int lv, double u, double v, double weight, double* acc)
        {
            Level l = levels[lv];
            double fx = u * l.W / Width - 0.5, fy = v * l.H / Height - 0.5;
            int ix = (int)Math.Floor(fx), iy = (int)Math.Floor(fy);
            double tx = fx - ix, ty = fy - iy;
            int x0 = Math.Clamp(ix, 0, l.W - 1), x1 = Math.Clamp(ix + 1, 0, l.W - 1);
            int y0 = Math.Clamp(iy, 0, l.H - 1) * l.W, y1 = Math.Clamp(iy + 1, 0, l.H - 1) * l.W;
            double w00 = (1 - tx) * (1 - ty) * weight, w10 = tx * (1 - ty) * weight, w01 = (1 - tx) * ty * weight, w11 = tx * ty * weight;
            fixed (byte* p = l.P)
            {
                byte* a = p + (y0 + x0) * 4, b = p + (y0 + x1) * 4, c = p + (y1 + x0) * 4, d = p + (y1 + x1) * 4;
                for (int i = 0; i < 4; i++) acc[i] += a[i] * w00 + b[i] * w10 + c[i] * w01 + d[i] * w11;
            }
        }

        private static unsafe void CubicWeights(double t, double* w)
        {
            double t2 = t * t, t3 = t2 * t;
            w[0] = 0.5 * (-t3 + 2 * t2 - t);
            w[1] = 0.5 * (3 * t3 - 5 * t2 + 2);
            w[2] = 0.5 * (-3 * t3 + 4 * t2 + t);
            w[3] = 0.5 * (t3 - t2);
        }

        private unsafe void Bicubic(double u, double v, double* acc)
        {
            Level l = levels[0];
            double fx = u - 0.5, fy = v - 0.5;
            int ix = (int)Math.Floor(fx), iy = (int)Math.Floor(fy);
            double* wx = stackalloc double[4]; double* wy = stackalloc double[4];
            CubicWeights(fx - ix, wx); CubicWeights(fy - iy, wy);
            fixed (byte* p = l.P)
                for (int j = 0; j < 4; j++)
                {
                    byte* row = p + (long)Math.Clamp(iy + j - 1, 0, l.H - 1) * l.W * 4;
                    for (int i = 0; i < 4; i++)
                    {
                        byte* s = row + Math.Clamp(ix + i - 1, 0, l.W - 1) * 4;
                        double w = wx[i] * wy[j];
                        acc[0] += s[0] * w; acc[1] += s[1] * w; acc[2] += s[2] * w; acc[3] += s[3] * w;
                    }
                }
            acc[3] = Math.Clamp(acc[3], 0, 255);
            for (int i = 0; i < 3; i++) acc[i] = Math.Clamp(acc[i], 0, acc[3]);
        }

        /// <summary>Composites one warped row over dst (straight BGRA) starting at document pixel (x0, y).</summary>
        public unsafe void RenderRow(QuadMap m, byte* dst, int x0, int y, int count, bool fast)
        {
            double py = y + 0.5;
            if (py < m.MinY - 1 || py > m.MaxY + 1) return;
            int from = (int)Math.Max(0, Math.Floor(m.MinX - 1 - x0)), to = (int)Math.Min(count, Math.Ceiling(m.MaxX + 1 - x0));
            double* c = stackalloc double[4];
            for (int n = from; n < to; n++)
            {
                double px = x0 + n + 0.5, cov = m.Coverage(px, py);
                if (cov <= 0) continue;
                double w = m.G * px + m.H * py + m.I;
                if (w <= 0) continue;
                double iw = 1 / w, u = (m.A * px + m.B * py + m.C) * iw, v = (m.D * px + m.E * py + m.F) * iw;
                double ux = (m.A - u * m.G) * iw, vx = (m.D - v * m.G) * iw, uy = (m.B - u * m.H) * iw, vy = (m.E - v * m.H) * iw;
                double lx = Math.Sqrt(ux * ux + vx * vx), ly = Math.Sqrt(uy * uy + vy * vy);
                double major = Math.Max(lx, ly);
                c[0] = c[1] = c[2] = c[3] = 0;
                if (major <= 1.001)
                {
                    if (fast) Bilinear(0, u, v, 1, c); else Bicubic(u, v, c);
                }
                else
                {
                    int maxTaps = fast ? 2 : 16;
                    double minor = Math.Max(1, Math.Max(Math.Abs(ux * vy - uy * vx) / major, major / maxTaps));
                    double lod = Math.Min(Math.Log2(minor), levels.Count - 1);
                    int taps = Math.Clamp((int)Math.Ceiling(major / minor - 0.001), 1, maxTaps);
                    double sx = lx >= ly ? ux : uy, sy = lx >= ly ? vx : vy;
                    int l0 = (int)lod, l1 = Math.Min(l0 + 1, levels.Count - 1);
                    double f = lod - l0;
                    if (fast) { l0 = (int)Math.Round(lod); f = 0; }
                    for (int t = 0; t < taps; t++)
                    {
                        double o = (t + 0.5) / taps - 0.5, uu = u + sx * o, vv = v + sy * o;
                        Bilinear(l0, uu, vv, (1 - f) / taps, c);
                        if (f > 0) Bilinear(l1, uu, vv, f / taps, c);
                    }
                }

                byte* d = dst + n * 4;
                double sa = c[3] * cov / 255, da = d[3] / 255.0 * (1 - sa), oa = sa + da;
                if (oa <= 0.0005) { d[0] = d[1] = d[2] = d[3] = 0; continue; }
                for (int i = 0; i < 3; i++) d[i] = (byte)Math.Clamp((c[i] * cov + d[i] * da) / oa + 0.5, 0, 255);
                d[3] = (byte)Math.Clamp(oa * 255 + 0.5, 0, 255);
            }
        }
    }
}
