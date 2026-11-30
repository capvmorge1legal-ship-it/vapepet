using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

partial class VapePet
{
    FloatingWidget weatherFloat, infoFloat, musicFloat, quickFloat;
    public bool floatingWidgets = true, musicWidgetShow = true, quickWidgetShow = false;
    public Point weatherWidgetPos = Point.Empty, infoWidgetPos = Point.Empty, musicWidgetPos = Point.Empty, quickWidgetPos = Point.Empty;
    public Size weatherWidgetSize = Size.Empty, infoWidgetSize = Size.Empty, musicWidgetSize = Size.Empty, quickWidgetSize = Size.Empty;
    int widgetsTick;

    void EnsureFloatingWidgets()
    {
        if (!floatingWidgets) { HideFloatingWidgets(); return; }
        if (weatherFloat == null || weatherFloat.IsDisposed)
            weatherFloat = NewWidget("weather", new Size(280, 92), weatherWidgetPos, weatherWidgetSize, DrawWeatherFloat, delegate { wxShow = false; SaveSettings(); HudChanged(); });
        if (infoFloat == null || infoFloat.IsDisposed)
            infoFloat = NewWidget("info", new Size(292, 168), infoWidgetPos, infoWidgetSize, DrawInfoFloat, delegate { panelShow = false; SaveSettings(); HudChanged(); });
        if (musicFloat == null || musicFloat.IsDisposed)
            musicFloat = NewWidget("music", new Size(300, 120), musicWidgetPos, musicWidgetSize, DrawMusicFloat, delegate { musicWidgetShow = false; SaveSettings(); });
        if (quickFloat == null || quickFloat.IsDisposed)
            quickFloat = NewWidget("quick", new Size(300, 150), quickWidgetPos, quickWidgetSize, DrawQuickFloat, delegate { quickWidgetShow = false; SaveSettings(); });
        SyncFloatingVisibility();
    }

    FloatingWidget NewWidget(string id, Size baseSize, Point saved, Size savedSize, Action<Graphics, Rectangle> draw, Action hide)
    {
        Rectangle wa = PetScreen.WorkingArea;
        Size actualSize = savedSize.Width > 0 && savedSize.Height > 0 ? savedSize : baseSize;
        Point pos = saved == Point.Empty
            ? new Point(wa.Right - actualSize.Width - 18, wa.Top + 18 + (id == "info" ? 104 : id == "music" ? 286 : id == "quick" ? 420 : 0))
            : saved;
        FloatingWidget w = new FloatingWidget(this, id, baseSize, actualSize, pos, draw, hide);
        w.MovedByUser = delegate (Point p) {
            if (id == "weather") weatherWidgetPos = p;
            else if (id == "info") infoWidgetPos = p;
            else if (id == "music") musicWidgetPos = p;
            else quickWidgetPos = p;
            SaveSettings();
        };
        w.ResizedByUser = delegate (Size z) {
            if (id == "weather") weatherWidgetSize = z;
            else if (id == "info") infoWidgetSize = z;
            else if (id == "music") musicWidgetSize = z;
            else quickWidgetSize = z;
            SaveSettings();
        };
        return w;
    }

    void SyncFloatingVisibility()
    {
        if (!floatingWidgets) { HideFloatingWidgets(); return; }
        SetWidgetVisible(weatherFloat, wxShow);
        SetWidgetVisible(infoFloat, panelShow);
        SetWidgetVisible(musicFloat, musicWidgetShow && mediaSession != null);
        SetWidgetVisible(quickFloat, quickWidgetShow);
    }

    static void SetWidgetVisible(Form f, bool on)
    {
        if (f == null || f.IsDisposed) return;
        if (on) { if (!f.Visible) f.Show(); }
        else if (f.Visible) f.Hide();
    }

    void HideFloatingWidgets()
    {
        foreach (Form f in new Form[] { weatherFloat, infoFloat, musicFloat, quickFloat })
            try { if (f != null && !f.IsDisposed) f.Hide(); } catch { }
    }

    void ShowAllWidgets()
    {
        wxShow = true; panelShow = true; musicWidgetShow = true; quickWidgetShow = true; floatingWidgets = true;
        EnsureFloatingWidgets(); SaveSettings(); HudChanged();
    }

    void ResetWidgetLayout()
    {
        weatherWidgetPos = infoWidgetPos = musicWidgetPos = quickWidgetPos = Point.Empty;
        weatherWidgetSize = infoWidgetSize = musicWidgetSize = quickWidgetSize = Size.Empty;
        foreach (Form f in new Form[] { weatherFloat, infoFloat, musicFloat, quickFloat })
            try { if (f != null && !f.IsDisposed) f.Close(); } catch { }
        weatherFloat = infoFloat = musicFloat = quickFloat = null;
        EnsureFloatingWidgets(); SaveSettings(); HudChanged();
    }

    void WidgetsTick()
    {
        if (++widgetsTick < 15) return;
        widgetsTick = 0;
        EnsureFloatingWidgets();
        foreach (FloatingWidget w in new FloatingWidget[] { weatherFloat, infoFloat, musicFloat, quickFloat })
            try { if (w != null && !w.IsDisposed && w.Visible) w.Invalidate(); } catch { }
    }

    void DrawWidgetShell(Graphics g, Rectangle r, string title, Color accent)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        RectangleF card = new RectangleF(1.5f, 1.5f, r.Width - 3.5f, r.Height - 3.5f);
        using (GraphicsPath p = RoundRect(card.X, card.Y, card.Width, card.Height, 14))
        {
            using (LinearGradientBrush b = new LinearGradientBrush(card, Color.FromArgb(250, 28, 35, 49), Color.FromArgb(252, 16, 21, 32), 90f))
                g.FillPath(b, p);
            using (Pen glow = new Pen(Color.FromArgb(55, accent), 4f)) g.DrawPath(glow, p);
            using (Pen edge = new Pen(Color.FromArgb(205, accent), 1.2f)) g.DrawPath(edge, p);
        }
        using (Pen shine = new Pen(Color.FromArgb(70, 255, 255, 255), 1f))
            g.DrawLine(shine, 18, 35, r.Width - 18, 35);

        using (Font ft = new Font("Segoe UI Semibold", 13f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (SolidBrush tb = new SolidBrush(Color.FromArgb(245, 248, 252)))
            g.DrawString(title, ft, tb, 16, 14);

        using (Pen art = new Pen(Color.FromArgb(145, accent), 2f))
        {
            art.StartCap = art.EndCap = LineCap.Round;
            g.DrawLine(art, 15, 7, 65, 4);
            g.DrawArc(art, r.Width - 58, 4, 42, 18, 5, 112);
        }
        using (SolidBrush d = new SolidBrush(Color.FromArgb(88, accent)))
        {
            g.FillEllipse(d, r.Width - 26, 16, 4, 4);
            g.FillEllipse(d, r.Width - 18, 20, 2.5f, 2.5f);
        }
    }

    void DrawWeatherFloat(Graphics g, Rectangle r)
    {
        DrawWidgetShell(g, r, "Погода", Color.FromArgb(76, 205, 218));
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        Rectangle sky = new Rectangle(10, 38, r.Width - 20, r.Height - 48);
        using (GraphicsPath sp = RoundRect(sky.X, sky.Y, sky.Width, sky.Height, 10))
        {
            GraphicsState st = g.Save(); g.SetClip(sp);
            using (LinearGradientBrush sb = new LinearGradientBrush(sky, Color.FromArgb(54, 67, 113), Color.FromArgb(25, 31, 57), 90f)) g.FillRectangle(sb, sky);
            using (SolidBrush star = new SolidBrush(Color.FromArgb(120, 235, 240, 255)))
            {
                for (int i = 0; i < 18; i++)
                {
                    int sx = sky.X + 8 + ((i * 37) % Math.Max(12, sky.Width - 20));
                    int sy = sky.Y + 6 + ((i * 19) % Math.Max(10, sky.Height / 2));
                    float rr = (i % 3 == 0) ? 1.8f : 1.1f; g.FillEllipse(star, sx, sy, rr, rr);
                }
            }
            // skyline silhouette
            using (SolidBrush city = new SolidBrush(Color.FromArgb(130, 12, 18, 31)))
            {
                int baseY = sky.Bottom - 5;
                for (int x = sky.X; x < sky.Right; x += 13)
                {
                    int hh = 9 + ((x * 7) % 20);
                    g.FillRectangle(city, x, baseY - hh, 10, hh + 5);
                }
            }
            g.Restore(st);
        }

        using (Font temp = new Font("Segoe UI Semibold", 28f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font mid = new Font("Segoe UI Semibold", 13f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font small = new Font("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (Brush white = new SolidBrush(Color.FromArgb(248, 250, 253)))
        using (Brush dim = new SolidBrush(Color.FromArgb(195, 208, 226)))
        {
            if (!wxOk)
            {
                g.DrawString(wxErr != null ? "Нет связи" : "Загрузка…", mid, white, 18, 53);
                return;
            }
            int t = (int)Math.Round(wxTemp), fl = (int)Math.Round(wxFeels);
            string ts = (t < 0 ? "−" + (-t) : (t > 0 ? "+" + t : "0")) + "°";
            g.DrawString(ts, temp, white, 20, 49);
            g.DrawString(WxText(wxCode), mid, white, 93, 49);
            g.DrawString("Ощущается " + (fl < 0 ? "−" + (-fl) : fl.ToString()) + "°", small, dim, 93, 67);
            g.DrawString(wxCity + " · ветер " + wxWind.ToString("0") + " м/с", small, dim, 93, 82);
        }

        // soft cloud, like the reference card
        using (SolidBrush cloud = new SolidBrush(Color.FromArgb(215, 238, 242, 250)))
        {
            float cx = r.Width - 47, cy = 64;
            g.FillEllipse(cloud, cx - 25, cy - 3, 27, 17);
            g.FillEllipse(cloud, cx - 12, cy - 14, 27, 27);
            g.FillEllipse(cloud, cx + 2, cy - 4, 26, 18);
            g.FillRectangle(cloud, cx - 20, cy + 2, 42, 11);
        }
    }

    void DrawInfoFloat(Graphics g, Rectangle r)
    {
        DrawWidgetShell(g, r, "VapePet", Color.FromArgb(255, 157, 52));
        List<PRow> rows = PanelRows();
        float y = 42;
        using (Font f = new Font("Segoe UI Semibold", 12f, FontStyle.Regular, GraphicsUnit.Pixel))
        {
            int shown = Math.Min(4, rows.Count);
            for (int i = 0; i < shown; i++)
            {
                PRow pr = rows[i];
                RectangleF rr = new RectangleF(13, y, r.Width - 26, 27);
                using (GraphicsPath p = RoundRect(rr.X, rr.Y, rr.Width, rr.Height, 8))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(i % 2 == 0 ? 38 : 29, 76, 91, 114)))
                    g.FillPath(b, p);

                float tx = 22;
                if (pr.Dot != Color.Empty)
                {
                    using (Brush halo = new SolidBrush(Color.FromArgb(42, pr.Dot))) g.FillEllipse(halo, 19, y + 7, 13, 13);
                    using (Brush d = new SolidBrush(pr.Dot)) g.FillEllipse(d, 22, y + 10, 7, 7);
                    tx = 38;
                }
                using (Brush tb = new SolidBrush(pr.TextC))
                    g.DrawString(pr.Text, f, tb, new RectangleF(tx, y + 6, rr.Right - tx - 8, 17));
                y += 30;
            }
        }
    }

    void DrawMusicFloat(Graphics g, Rectangle r)
    {
        DrawWidgetShell(g, r, MediaIsYandex ? "Яндекс Музыка" : "Музыка", Color.FromArgb(255, 157, 52));
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        // vinyl disc behind artwork
        using (SolidBrush vinyl = new SolidBrush(Color.FromArgb(225, 20, 22, 27))) g.FillEllipse(vinyl, 45, 47, 50, 50);
        using (Pen ring = new Pen(Color.FromArgb(75, 255, 255, 255), 1f)) { g.DrawEllipse(ring, 51, 53, 38, 38); g.DrawEllipse(ring, 57, 59, 26, 26); }
        using (SolidBrush lbl = new SolidBrush(Color.FromArgb(228, 255, 157, 52))) g.FillEllipse(lbl, 67, 69, 8, 8);
        Rectangle art = new Rectangle(14, 43, 54, 54);
        using (GraphicsPath p = RoundRect(art.X, art.Y, art.Width, art.Height, 10))
        {
            GraphicsState st = g.Save(); g.SetClip(p);
            if (mediaArtwork != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(mediaArtwork, art);
            }
            else
            {
                using (LinearGradientBrush b = new LinearGradientBrush(art, Color.FromArgb(236, 126, 60), Color.FromArgb(78, 49, 98), 45f))
                    g.FillPath(b, p);
                using (Font note = new Font("Segoe UI Symbol", 22f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("♪", note, Brushes.White, art, sf);
            }
            g.Restore(st);
        }

        using (Font title = new Font("Segoe UI Semibold", 12f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font artist = new Font("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (Brush white = new SolidBrush(Color.FromArgb(246, 248, 251)))
        using (Brush dim = new SolidBrush(Color.FromArgb(162, 177, 198)))
        {
            string t = string.IsNullOrWhiteSpace(mediaTitle) ? "Нет активного трека" : mediaTitle;
            string a = string.IsNullOrWhiteSpace(mediaArtist) ? (MediaIsYandex ? "Яндекс Музыка" : "Медиасессия Windows") : mediaArtist;
            g.DrawString(t, title, white, new RectangleF(108, 43, r.Width - 122, 18));
            g.DrawString(a, artist, dim, new RectangleF(108, 62, r.Width - 122, 16));
            string tm = mediaDuration > TimeSpan.Zero ? MediaTime(mediaPosition) + " / " + MediaTime(mediaDuration) : "";
            g.DrawString(tm, artist, dim, 108, 84);
        }

        RectangleF track = new RectangleF(108, 80, 70, 2.5f);
        using (Brush bg = new SolidBrush(Color.FromArgb(61, 75, 96))) g.FillRectangle(bg, track);
        if (mediaDuration.TotalMilliseconds > 1)
        {
            float k = (float)Math.Max(0, Math.Min(1, mediaPosition.TotalMilliseconds / mediaDuration.TotalMilliseconds));
            using (Brush ac = new SolidBrush(MenuAc)) g.FillRectangle(ac, track.X, track.Y, track.Width * k, track.Height);
        }

        DrawMediaButton(g, new Rectangle(180, 76, 28, 28), "⏮");
        DrawMediaButton(g, new Rectangle(215, 72, 36, 36), mediaPlaying ? "Ⅱ" : "▶");
        DrawMediaButton(g, new Rectangle(258, 76, 28, 28), "⏭");
    }

    static void DrawMediaButton(Graphics g, Rectangle r, string glyph)
    {
        using (GraphicsPath p = RoundRect(r.X, r.Y, r.Width, r.Height, r.Height / 2))
        using (Brush b = new SolidBrush(Color.FromArgb(54, 67, 88))) g.FillPath(b, p);
        using (Font f = new Font("Segoe UI Symbol", 11f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            g.DrawString(glyph, f, Brushes.White, r, sf);
    }

    class FloatingWidget : Form
    {
        readonly VapePet p; readonly string id; readonly Action<Graphics, Rectangle> draw; readonly Action hide; readonly Size baseSize;
        bool dragging, moved, resizing; Point downMouse, downWindow, downClient; Size downSize;
        public Action<Point> MovedByUser;
        public Action<Size> ResizedByUser;

        public FloatingWidget(VapePet owner, string widgetId, Size designSize, Size actualSize, Point pos, Action<Graphics, Rectangle> painter, Action hideAction)
        {
            p = owner; id = widgetId; draw = painter; hide = hideAction; baseSize = designSize;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual; Size = actualSize; MinimumSize = new Size((int)(designSize.Width * 0.70f), (int)(designSize.Height * 0.70f)); MaximumSize = new Size((int)(designSize.Width * 1.75f), (int)(designSize.Height * 1.75f)); Location = ClampToScreens(pos, actualSize);
            Owner = owner;
            BackColor = Color.FromArgb(15, 20, 31);
            Region = new Region(RoundRect(0, 0, Width, Height, 18));
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; } // native drop shadow
        }
        void SetWidgetScale(float k)
        {
            int w = Math.Max(MinimumSize.Width, Math.Min(MaximumSize.Width, (int)Math.Round(baseSize.Width * k)));
            int h = Math.Max(MinimumSize.Height, Math.Min(MaximumSize.Height, (int)Math.Round(baseSize.Height * k)));
            Size = new Size(w, h); Location = ClampToScreens(Location, Size);
            if (ResizedByUser != null) ResizedByUser(Size);
            if (MovedByUser != null) MovedByUser(Location);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            GraphicsState st = e.Graphics.Save();
            float sx = Width / (float)baseSize.Width, sy = Height / (float)baseSize.Height;
            e.Graphics.ScaleTransform(sx, sy);
            draw(e.Graphics, new Rectangle(0, 0, baseSize.Width, baseSize.Height));
            e.Graphics.Restore(st);
            // resize grip
            using (Pen gp = new Pen(Color.FromArgb(105, 160, 174, 194), 1f))
            {
                gp.StartCap = gp.EndCap = LineCap.Round;
                for (int i = 0; i < 3; i++) e.Graphics.DrawLine(gp, Width - 6 - i * 4, Height - 3, Width - 3, Height - 6 - i * 4);
            }
        }
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (IsHandleCreated) Region = new Region(RoundRect(0, 0, Width, Height, 14));
            Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                ContextMenuStrip m = new ContextMenuStrip();
                ToolStripMenuItem sm = new ToolStripMenuItem("Размер");
                sm.DropDownItems.Add("80%", null, delegate { SetWidgetScale(0.80f); });
                sm.DropDownItems.Add("100%", null, delegate { SetWidgetScale(1.00f); });
                sm.DropDownItems.Add("125%", null, delegate { SetWidgetScale(1.25f); });
                sm.DropDownItems.Add("150%", null, delegate { SetWidgetScale(1.50f); });
                m.Items.Add(sm);
                m.Items.Add("Сбросить размер", null, delegate { SetWidgetScale(1.00f); });
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add("Скрыть виджет", null, delegate { hide(); Hide(); });
                m.Show(Cursor.Position); return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (e.X >= Width - 18 && e.Y >= Height - 18)
            {
                resizing = true; moved = false; downMouse = Cursor.Position; downSize = Size; Capture = true; return;
            }
            if (id == "music" && e.Y > Height * 0.56f)
            {
                float lx = e.X * baseSize.Width / (float)Width;
                if (lx >= 175 && lx < 211) { p.MediaPrev(); return; }
                if (lx >= 211 && lx < 255) { p.MediaToggle(); return; }
                if (lx >= 255 && lx < 294) { p.MediaNext(); return; }
            }
            if (id == "quick" && e.Y >= Height * 0.28f)
            {
                Point logical = new Point((int)(e.X * baseSize.Width / (float)Width), (int)(e.Y * baseSize.Height / (float)Height));
                p.QuickActionClick(logical); return;
            }
            dragging = true; moved = false; downMouse = Cursor.Position; downWindow = Location; downClient = e.Location; Capture = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (resizing)
            {
                Point cur0 = Cursor.Position;
                int dx = cur0.X - downMouse.X, dy = cur0.Y - downMouse.Y;
                float aspect = baseSize.Width / (float)baseSize.Height;
                int nw = Math.Max(MinimumSize.Width, Math.Min(MaximumSize.Width, downSize.Width + dx));
                int nh = (int)Math.Round(nw / aspect);
                if (nh < MinimumSize.Height) { nh = MinimumSize.Height; nw = (int)Math.Round(nh * aspect); }
                if (nh > MaximumSize.Height) { nh = MaximumSize.Height; nw = (int)Math.Round(nh * aspect); }
                Size = new Size(nw, nh);
                Cursor = Cursors.SizeNWSE; return;
            }
            bool overGrip = e.X >= Width - 18 && e.Y >= Height - 18;
            if (!dragging) { Cursor = overGrip ? Cursors.SizeNWSE : Cursors.Default; return; }
            Point cur = Cursor.Position;
            if (Math.Abs(cur.X - downMouse.X) > 3 || Math.Abs(cur.Y - downMouse.Y) > 3) moved = true;
            if (moved) Location = new Point(downWindow.X + cur.X - downMouse.X, downWindow.Y + cur.Y - downMouse.Y);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (resizing)
            {
                resizing = false; Capture = false; Cursor = Cursors.Default;
                Location = ClampToScreens(Location, Size);
                if (ResizedByUser != null) ResizedByUser(Size);
                if (MovedByUser != null) MovedByUser(Location);
                return;
            }
            if (!dragging) return;
            dragging = false; Capture = false;
            if (!moved)
            {
                if (id == "weather") { p.FetchWeather(); p.HudChanged(); }
                else if (id == "info")
                {
                    int ly = (int)(downClient.Y * baseSize.Height / (float)Height);
                    if (ly < 40) p.BigOpen();
                    else
                    {
                        int idx = (ly - 42) / 30;
                        List<PRow> rows = p.PanelRows();
                        if (idx >= 0 && idx < rows.Count && rows[idx].Click != null) try { rows[idx].Click(); } catch { }
                    }
                }
            }
            Location = ClampToScreens(Location, Size);
            if (moved && MovedByUser != null) MovedByUser(Location);
        }
        static Point ClampToScreens(Point p, Size s)
        {
            Rectangle all = SystemInformation.VirtualScreen;
            int x = Math.Max(all.Left - s.Width + 80, Math.Min(all.Right - 80, p.X));
            int y = Math.Max(all.Top, Math.Min(all.Bottom - 50, p.Y));
            return new Point(x, y);
        }
    }
}
