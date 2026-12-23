using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using PaintDotNet.Effects;
using PaintDotNet.Rendering;

namespace PerspectiveWarp
{
    /// <summary>Transparent window laid exactly over the canvas. It draws the handles; Paint.NET draws the image.</summary>
    internal sealed class WarpOverlayForm : EffectConfigForm
    {
        private sealed class Handoff { public SourceArea Area; public bool Applied; }
        private static Handoff pending;

        private const int None = -1, Inside = 8;   // 0-3 corners, 4-7 edges (edge n joins corner n and n+1)
        private CanvasBridge bridge;
        private Handoff handoff;
        private SourceArea area;
        private Pt[] quad, dragStart;
        private readonly Stack<Pt[]> undo = new Stack<Pt[]>();
        private int active = None, hover = None, lastHandle = 0;
        private Pt dragFrom, panScroll;
        private Point panFrom;
        private bool dragging, panning, spaceDown, fast, ready;
        private readonly Timer timer = new Timer { Interval = 30 };
        private Pt lastA, lastB;
        private Rectangle lastBounds;
        private Rectangle[] buttons = new Rectangle[3];
        private int hoverButton = None;

        private readonly bool selectOnly;   // Quadrilateral Select: move the outline, not the pixels

        public WarpOverlayForm(bool selectOnly = false)
        {
            this.selectOnly = selectOnly;
            Text = selectOnly ? "Quadrilateral Select" : "Perspective Warp";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            timer.Tick += (s, e) => TrackCanvas();
        }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80000; return cp; }   // WS_EX_LAYERED
        }

        protected override EffectConfigToken OnCreateInitialToken() => new WarpToken();
        protected override void OnUpdateDialogFromToken(EffectConfigToken token) { }   // always start from the current image
        protected override void OnUpdateTokenFromDialog(EffectConfigToken dstToken)
        {
            var t = (WarpToken)dstToken;
            t.Area = area; t.Quad = (Pt[])quad?.Clone(); t.Fast = fast;
        }

        protected override void OnLoading()
        {
            base.OnLoading();
            handoff = pending; pending = null;
            try
            {
                bridge = new CanvasBridge(Owner);
                if (selectOnly) area = StartingSelection();
                else if (handoff != null) area = handoff.Area;
                else if (!bridge.SelectionIsEmpty) { Relaunch(); return; }
                else { RectInt32 r = ContentBounds(); area = new SourceArea { Rect = r, Corners = Corners(r) }; }
                if (area.Rect.Width < 1 || area.Rect.Height < 1)
                {
                    Fail("This layer is empty, so there's nothing to warp. Pick the layer with your image on it first.");
                    return;
                }
                quad = StartQuad();
                ready = true;
            }
            catch (Exception ex)
            {
                Fail(Text + " couldn't attach to the canvas. This Paint.NET version may not be compatible.\n\n" + (ex.InnerException ?? ex).Message);
            }
        }

        private void Fail(string message)
        {
            MessageBox.Show(Owner, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (!ready) { DialogResult = DialogResult.Cancel; Close(); return; }
            TrackCanvas();
            timer.Start();
            Activate();
        }

        /// <summary>
        /// Paint.NET clips effects to the selection, which would cut off anything dragged outside it.
        /// So: remember the selection, clear it, and start again unclipped.
        /// </summary>
        private unsafe void Relaunch()
        {
            RectInt32 r = Environment.Selection.RenderBounds;
            var mask = new byte[r.Width * r.Height];
            RectInt32? rect = r;
            fixed (byte* p = mask) Environment.Selection.MaskBitmap.CopyPixels(p, r.Width, (uint)mask.Length, rect);
            Pt[] corners = bridge.SelectionQuad();
            var h = new Handoff
            {
                Area = new SourceArea { Rect = r, Mask = Array.TrueForAll(mask, m => m == 255) ? null : mask, Corners = corners ?? Corners(r), IsQuad = corners != null }
            };
            CanvasBridge br = bridge;
            object info = Effect.EffectInfo;
            br.AfterEffectEnds(() =>
            {
                Action putBack = br.Deselect();
                try { pending = h; br.RunEffect(info); }
                finally { pending = null; if (!h.Applied) putBack(); }
            });
        }

        private RectInt32 ContentBounds()
        {
            SizeInt32 s = Environment.Document.Size;
            byte[] px = PerspectiveWarpEffect.ReadLayer(Environment, new RectInt32(0, 0, s.Width, s.Height));
            int l = s.Width, t = s.Height, r = -1, b = -1;
            for (int y = 0; y < s.Height; y++)
                for (int x = 0, i = y * s.Width * 4 + 3; x < s.Width; x++, i += 4)
                    if (px[i] != 0) { if (x < l) l = x; if (x > r) r = x; if (y < t) t = y; b = y; }
            return r < 0 ? new RectInt32(0, 0, 0, 0) : new RectInt32(l, t, r - l + 1, b - t + 1);
        }

        private static Pt[] Corners(RectInt32 r) =>
            new[] { new Pt(r.Left, r.Top), new Pt(r.Right, r.Top), new Pt(r.Right, r.Bottom), new Pt(r.Left, r.Bottom) };

        private Pt[] StartQuad() => (Pt[])area.Corners.Clone();

        private SourceArea StartingSelection()
        {
            SizeInt32 s = Environment.Document.Size;
            RectInt32 r = bridge.SelectionIsEmpty
                ? new RectInt32(s.Width / 4, s.Height / 4, Math.Max(1, s.Width / 2), Math.Max(1, s.Height / 2))
                : Environment.Selection.RenderBounds;
            Pt[] corners = bridge.SelectionIsEmpty ? null : bridge.SelectionQuad();
            return new SourceArea { Rect = r, Corners = corners ?? Corners(r) };
        }

        // ---- Mouse ----

        private Pt Screen(Point client) { Point p = PointToScreen(client); return new Pt(p.X, p.Y); }
        private float UiScale => DeviceDpi / 96f;
        private Pt[] ScreenQuad() => quad.Select(p => bridge.ToScreen(p) - new Pt(Left, Top)).ToArray();
        private static Pt Mid(Pt a, Pt b) => new Pt((a.X + b.X) / 2, (a.Y + b.Y) / 2);

        private int HitTest(Point p)
        {
            Pt[] q = ScreenQuad();
            double reach = 12 * UiScale, best = reach * reach;
            int hit = None;
            for (int i = 0; i < 8; i++)
            {
                Pt h = i < 4 ? q[i] : Mid(q[i - 4], q[(i - 3) & 3]);
                double d = (h.X - p.X) * (h.X - p.X) + (h.Y - p.Y) * (h.Y - p.Y);
                if (d < best && (i < 4 || hit < 0 || hit >= 4)) { best = d; hit = i; }
            }
            if (hit != None) return hit;
            using var path = new GraphicsPath();
            path.AddPolygon(q.Select(v => new PointF((float)v.X, (float)v.Y)).ToArray());
            return path.IsVisible(p) ? Inside : None;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!ready || dragging || panning) return;
            if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && spaceDown))
            {
                panning = true; panFrom = e.Location; panScroll = bridge.Scroll;
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            int b = Array.FindIndex(buttons, r => r.Contains(e.Location));
            if (b == 0) { Apply(); return; }
            if (b == 1) { CancelWarp(); return; }
            if (b == 2) { undo.Push(quad); quad = StartQuad(); Changed(false); return; }
            active = HitTest(e.Location);
            if (active == None) return;
            if (active != Inside) lastHandle = active;
            dragging = true;
            dragStart = (Pt[])quad.Clone();
            dragFrom = bridge.ToDocument(Screen(e.Location));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!ready) return;
            if (panning)
            {
                Pt a = bridge.ToDocument(Screen(panFrom)), b = bridge.ToDocument(Screen(e.Location));
                bridge.Scroll = panScroll - (b - a);
                TrackCanvas();
                return;
            }
            if (dragging)
            {
                Pt d = bridge.ToDocument(Screen(e.Location)) - dragFrom;
                if ((ModifierKeys & Keys.Shift) != 0) { if (Math.Abs(d.X) > Math.Abs(d.Y)) d.Y = 0; else d.X = 0; }
                MoveHandle(active, dragStart, d, true);
                return;
            }
            int hb = Array.FindIndex(buttons, r => r.Contains(e.Location));
            int h = hb >= 0 ? None : HitTest(e.Location);
            Cursor = hb >= 0 ? Cursors.Hand : spaceDown ? Cursors.SizeAll : h == Inside ? Cursors.SizeAll : h >= 0 ? Cursors.Cross : Cursors.Default;
            if (h != hover || hb != hoverButton) { hover = h; hoverButton = hb; Redraw(); }
        }

        private void MoveHandle(int handle, Pt[] from, Pt d, bool quick)
        {
            var q = (Pt[])from.Clone();
            for (int i = 0; i < 4; i++)
                if (handle == Inside || handle == i || handle - 4 == i || ((handle - 3) & 3) == i && handle >= 4 && handle < 8) q[i] = from[i] + d;
            if (selectOnly)
            {
                SizeInt32 s = Environment.Document.Size;   // a selection can't reach past the image
                for (int i = 0; i < 4; i++) q[i] = new Pt(Math.Clamp(q[i].X, 0, s.Width), Math.Clamp(q[i].Y, 0, s.Height));
            }
            if (!QuadMap.IsValid(q)) return;   // would fold the image over itself: stay at the last good position
            quad = q;
            Changed(quick);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (panning) { panning = false; return; }
            if (!dragging) return;
            dragging = false; active = None;
            if (!quad.SequenceEqual(dragStart)) { undo.Push(dragStart); Changed(false); }
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_MOUSEWHEEL = 0x20A, WM_POINTERWHEEL = 0x24E;   // Paint.NET turns on pointer input, which uses the second
            if (m.Msg == WM_MOUSEWHEEL || m.Msg == WM_POINTERWHEEL)
            {
                Wheel((short)((long)m.WParam >> 16));
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        private Pt CursorOnScreen => new Pt(MousePosition.X, MousePosition.Y);

        private void Wheel(int delta)
        {
            if (!ready || dragging) return;
            if ((ModifierKeys & (Keys.Control | Keys.Alt)) != 0) bridge.Zoom(delta > 0, CursorOnScreen);
            else if ((ModifierKeys & Keys.Shift) != 0) bridge.ScrollBy(-delta * UiScale, 0);
            else bridge.ScrollBy(0, -delta * UiScale);
            TrackCanvas();
        }

        // ---- Keyboard ----

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (!ready) return base.ProcessCmdKey(ref msg, keyData);
            int step = (keyData & Keys.Shift) != 0 ? 10 : 1;
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Enter: Apply(); return true;
                case Keys.Escape:
                    if (dragging) { dragging = false; active = None; quad = dragStart; Changed(false); }
                    else CancelWarp();
                    return true;
                case Keys.Z when (keyData & Keys.Control) != 0:
                    if (!dragging && undo.Count > 0) { quad = undo.Pop(); Changed(false); }
                    return true;
                case Keys.Oemplus or Keys.Add when (keyData & Keys.Control) != 0: if (!dragging) { bridge.Zoom(true, CursorOnScreen); TrackCanvas(); } return true;
                case Keys.OemMinus or Keys.Subtract when (keyData & Keys.Control) != 0: if (!dragging) { bridge.Zoom(false, CursorOnScreen); TrackCanvas(); } return true;
                case Keys.Left: Nudge(-step, 0); return true;
                case Keys.Right: Nudge(step, 0); return true;
                case Keys.Up: Nudge(0, -step); return true;
                case Keys.Down: Nudge(0, step); return true;
                case Keys.Space: spaceDown = true; return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space) spaceDown = false;
            base.OnKeyUp(e);
        }

        private void Nudge(int x, int y)
        {
            if (dragging) return;
            undo.Push(quad);
            MoveHandle(lastHandle, quad, new Pt(x, y), false);
        }

        // ---- Finish ----

        private void Changed(bool quick) { fast = quick; if (!selectOnly) UpdateTokenFromDialog(); Redraw(); }

        private void Apply()
        {
            if (dragging) return;
            timer.Stop();
            if (selectOnly)
            {
                CanvasBridge br = bridge;
                Pt[] q = quad;
                br.AfterEffectEnds(() => br.SelectQuad(q));
                CancelWarp();   // nothing to render: only the selection changes
                return;
            }
            if (quad.SequenceEqual(StartQuad())) { CancelWarp(); return; }
            if (fast) { fast = false; UpdateTokenFromDialog(); }
            if (handoff != null) handoff.Applied = true;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void CancelWarp()
        {
            timer.Stop();
            DialogResult = DialogResult.Cancel;
            Close();
        }

        protected override void OnDispose(bool disposing)
        {
            if (disposing) { timer.Dispose(); surface?.Dispose(); }
            base.OnDispose(disposing);
        }

        // ---- Drawing ----

        private void TrackCanvas()
        {
            if (!ready || IsDisposed) return;
            Rectangle r = bridge.CanvasScreenBounds;
            Pt a = bridge.ToScreen(new Pt(0, 0)), b = bridge.ToScreen(new Pt(1000, 1000));
            if (r == lastBounds && Bounds == r && a.Equals(lastA) && b.Equals(lastB)) return;
            lastBounds = r; lastA = a; lastB = b;
            if (Bounds != r) Bounds = r;
            Redraw();
        }

        private Bitmap surface;

        private void Redraw()
        {
            if (!ready || !IsHandleCreated || Width < 1 || Height < 1) return;
            if (surface == null || surface.Width != Width || surface.Height != Height)
            {
                surface?.Dispose();
                surface = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            }
            float s = UiScale;
            using (Graphics g = Graphics.FromImage(surface))
            {
                g.Clear(Color.FromArgb(1, 0, 0, 0));   // invisible, but still catches the mouse
                g.SmoothingMode = SmoothingMode.AntiAlias;
                PointF[] q = ScreenQuad().Select(v => new PointF((float)v.X, (float)v.Y)).ToArray();
                if (selectOnly)
                {
                    using var outside = new GraphicsPath(FillMode.Alternate);
                    outside.AddRectangle(new Rectangle(0, 0, Width, Height));
                    outside.AddPolygon(q);
                    using var dim = new SolidBrush(Color.FromArgb(90, 0, 0, 0));
                    g.FillPath(dim, outside);
                }
                using (var dark = new Pen(Color.FromArgb(150, 0, 0, 0), 3 * s)) g.DrawPolygon(dark, q);
                using (var light = new Pen(Color.FromArgb(255, 60, 160, 255), 1.4f * s)) g.DrawPolygon(light, q);
                for (int i = 7; i >= 0; i--)
                {
                    PointF p = i < 4 ? q[i] : new PointF((q[i - 4].X + q[(i - 3) & 3].X) / 2, (q[i - 4].Y + q[(i - 3) & 3].Y) / 2);
                    bool hot = i == active || (active == None && i == hover);
                    float h = (i < 4 ? 5.5f : 4f) * s * (hot ? 1.3f : 1);
                    using var fill = new SolidBrush(hot ? Color.FromArgb(255, 60, 160, 255) : Color.White);
                    using var edge = new Pen(Color.FromArgb(255, 20, 90, 170), 1.4f * s);
                    g.FillRectangle(fill, p.X - h, p.Y - h, 2 * h, 2 * h);
                    g.DrawRectangle(edge, p.X - h, p.Y - h, 2 * h, 2 * h);
                }
                DrawButtons(g, s);
            }
            Push(surface);
        }

        private void DrawButtons(Graphics g, float s)
        {
            string[] text = { selectOnly ? "Select (Enter)" : "Apply (Enter)", "Cancel (Esc)", "Reset" };
            using var font = new Font("Segoe UI", 12 * s, GraphicsUnit.Pixel);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            int h = (int)(28 * s), gap = (int)(6 * s);
            int[] w = text.Select(t => (int)(g.MeasureString(t, font).Width + 20 * s)).ToArray();
            int x = (Width - w.Sum() - 2 * gap) / 2, y = Height - h - (int)(16 * s);
            using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            for (int i = 0; i < 3; i++)
            {
                buttons[i] = new Rectangle(x, y, w[i], h);
                Color c = i == 0 ? Color.FromArgb(235, 25, 110, 210) : Color.FromArgb(225, 45, 45, 48);
                if (hoverButton == i) c = ControlPaint.Light(c, 0.3f);
                using var br = new SolidBrush(c);
                using var pen = new Pen(Color.FromArgb(160, 255, 255, 255), 1);
                g.FillRectangle(br, buttons[i]);
                g.DrawRectangle(pen, buttons[i]);
                g.DrawString(text[i], font, Brushes.White, buttons[i], fmt);
                x += w[i] + gap;
            }
        }

        private void Push(Bitmap bmp)
        {
            IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), hb = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mem, hb);
            try
            {
                var size = new Size(bmp.Width, bmp.Height);
                Point src = Point.Empty, pos = Location;
                int blend = 0x01FF0000;   // AC_SRC_OVER, opacity 255, AC_SRC_ALPHA
                UpdateLayeredWindow(Handle, screen, ref pos, ref size, mem, ref src, 0, ref blend, 2);
            }
            finally { SelectObject(mem, old); DeleteObject(hb); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen); }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref Point pos, ref Size size, IntPtr src, ref Point srcPos, int key, ref int blend, int flags);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
    }
}
