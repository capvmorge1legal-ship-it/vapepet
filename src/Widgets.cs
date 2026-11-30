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
    int widgetsTick;

    void EnsureFloatingWidgets()
    {
        if (!floatingWidgets) { HideFloatingWidgets(); return; }
        if (weatherFloat == null || weatherFloat.IsDisposed)
            weatherFloat = NewWidget("weather", new Size(280, 92), weatherWidgetPos, DrawWeatherFloat, delegate { wxShow = false; SaveSettings(); HudChanged(); });
        if (infoFloat == null || infoFloat.IsDisposed)
            infoFloat = NewWidget("info", new Size(292, 168), infoWidgetPos, DrawInfoFloat, delegate { panelShow = false; SaveSettings(); HudChanged(); });
        if (musicFloat == null || musicFloat.IsDisposed)
            musicFloat = NewWidget("music", new Size(300, 120), musicWidgetPos, DrawMusicFloat, delegate { musicWidgetShow = false; SaveSettings(); });
        if (quickFloat == null || quickFloat.IsDisposed)
            quickFloat = NewWidget("quick", new Size(300, 150), quickWidgetPos, DrawQuickFloat, delegate { quickWidgetShow = false; SaveSettings(); });
        SyncFloatingVisibility();
    }

    FloatingWidget NewWidget(string id, Size size, Point saved, Action<Graphics, Rectangle> draw, Action hide)
    {
        Rectangle wa = PetScreen.WorkingArea;
        Point pos = saved == Point.Empty
            ? new Point(wa.Right - size.Width - 18, wa.Top + 18 + (id == "info" ? 104 : id == "music" ? 286 : id == "quick" ? 420 : 0))
            : saved;
        FloatingWidget w = new FloatingWidget(this, id, size, pos, draw, hide);
        w.MovedByUser = delegate (Point p) {
            if (id == "weather") weatherWidgetPos = p;
            else if (id == "info") infoWidgetPos = p;
            else if (id == "music") musicWidgetPos = p;
            else quickWidgetPos = p;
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
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        RectangleF card = new RectangleF(1, 1, r.Width - 3, r.Height - 3);
        using (GraphicsPath p = RoundRect(card.X, card.Y, card.Width, card.Height, 14))
        {
            using (LinearGradientBrush b = new LinearGradientBrush(card, Color.FromArgb(248, 29, 35, 49), Color.FromArgb(250, 19, 24, 36), 90f))
                g.FillPath(b, p);
            using (Pen edge = new Pen(Color.FromArgb(105, 82, 93, 113), 1f))
                g.DrawPath(edge, p);
        }

        using (GraphicsPath ac = RoundRect(13, 7, 34, 3, 1.5f))
        using (SolidBrush ab = new SolidBrush(Color.FromArgb(225, accent)))
            g.FillPath(ab, ac);

        using (Font ft = new Font("Segoe UI Semibold", 13f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (SolidBrush tb = new SolidBrush(Color.FromArgb(243, 246, 250)))
            g.DrawString(title, ft, tb, 15, 14);

        using (Pen line = new Pen(Color.FromArgb(52, 68, 89), 1f))
            g.DrawLine(line, 14, 34, r.Width - 14, 34);

        // tiny drag cue
        using (SolidBrush d = new SolidBrush(Color.FromArgb(105, 162, 174, 192)))
        {
            g.FillEllipse(d, r.Width - 28, 17, 3, 3);
            g.FillEllipse(d, r.Width - 21, 17, 3, 3);
            g.FillEllipse(d, r.Width - 14, 17, 3, 3);
        }
    }

    void DrawWeatherFloat(Graphics g, Rectangle r)
    {
        DrawWidgetShell(g, r, "Погода", Color.FromArgb(54, 194, 190));
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using (Font temp = new Font("Segoe UI Semibold", 28f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font mid = new Font("Segoe UI Semibold", 13f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font small = new Font("Segoe UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (Brush white = new SolidBrush(Color.FromArgb(244, 247, 251)))
        using (Brush dim = new SolidBrush(Color.FromArgb(165, 180, 201)))
        {
            if (!wxOk)
            {
                g.DrawString(wxErr != null ? "Нет связи" : "Загрузка…", mid, white, 18, 51);
                return;
            }
            int t = (int)Math.Round(wxTemp), fl = (int)Math.Round(wxFeels);
            string ts = (t < 0 ? "−" + (-t) : (t > 0 ? "+" + t : "0")) + "°";
            g.DrawString(ts, temp, white, 18, 46);
            g.DrawString(WxText(wxCode), mid, white, 92, 47);
            g.DrawString("ощущ. " + (fl < 0 ? "−" + (-fl) : fl.ToString()) + "°", small, dim, 92, 65);
            g.DrawString(wxCity + " · ветер " + wxWind.ToString("0") + " м/с", small, dim, 92, 78);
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
            g.DrawString(t, title, white, new RectangleF(80, 43, r.Width - 94, 18));
            g.DrawString(a, artist, dim, new RectangleF(80, 62, r.Width - 94, 16));
            string tm = mediaDuration > TimeSpan.Zero ? MediaTime(mediaPosition) + " / " + MediaTime(mediaDuration) : "";
            g.DrawString(tm, artist, dim, 80, 84);
        }

        RectangleF track = new RectangleF(80, 80, 86, 2.5f);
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
        readonly VapePet p; readonly string id; readonly Action<Graphics, Rectangle> draw; readonly Action hide;
        bool dragging, moved; Point downMouse, downWindow, downClient;
        public Action<Point> MovedByUser;

        public FloatingWidget(VapePet owner, string widgetId, Size size, Point pos, Action<Graphics, Rectangle> painter, Action hideAction)
        {
            p = owner; id = widgetId; draw = painter; hide = hideAction;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual; Size = size; Location = ClampToScreens(pos, size);
            Owner = owner;
            BackColor = Color.FromArgb(15, 20, 31);
            Region = new Region(RoundRect(0, 0, Width, Height, 18));
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); draw(e.Graphics, ClientRectangle); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right) { ContextMenuStrip m = new ContextMenuStrip(); m.Items.Add("Скрыть виджет", null, delegate { hide(); Hide(); }); m.Show(Cursor.Position); return; }
            if (e.Button != MouseButtons.Left) return;
            if (id == "music" && e.Y > 68)
            {
                if (e.X >= 175 && e.X < 211) { p.MediaPrev(); return; }
                if (e.X >= 211 && e.X < 255) { p.MediaToggle(); return; }
                if (e.X >= 255 && e.X < 294) { p.MediaNext(); return; }
            }
            if (id == "quick" && e.Y >= 45) { p.QuickActionClick(e.Location); return; }
            dragging = true; moved = false; downMouse = Cursor.Position; downWindow = Location; downClient = e.Location; Capture = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            Point cur = Cursor.Position;
            if (Math.Abs(cur.X - downMouse.X) > 3 || Math.Abs(cur.Y - downMouse.Y) > 3) moved = true;
            if (moved) Location = new Point(downWindow.X + cur.X - downMouse.X, downWindow.Y + cur.Y - downMouse.Y);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!dragging) return;
            dragging = false; Capture = false;
            if (!moved)
            {
                if (id == "weather") { p.FetchWeather(); p.HudChanged(); }
                else if (id == "info")
                {
                    if (downClient.Y < 40) p.BigOpen();
                    else
                    {
                        int idx = (downClient.Y - 42) / 30;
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
