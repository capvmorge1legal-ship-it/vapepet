using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

partial class VapePet
{
    FloatingWidget weatherFloat, infoFloat, musicFloat, quickFloat;
    public bool floatingWidgets = true, musicWidgetShow = true, quickWidgetShow = true;
    public Point weatherWidgetPos = Point.Empty, infoWidgetPos = Point.Empty, musicWidgetPos = Point.Empty, quickWidgetPos = Point.Empty;
    int widgetsTick;

    void EnsureFloatingWidgets()
    {
        if (!floatingWidgets) { HideFloatingWidgets(); return; }
        if (weatherFloat == null || weatherFloat.IsDisposed)
            weatherFloat = NewWidget("weather", new Size(320, 112), weatherWidgetPos, DrawWeatherFloat, delegate { wxShow = false; SaveSettings(); HudChanged(); });
        if (infoFloat == null || infoFloat.IsDisposed)
            infoFloat = NewWidget("info", new Size(330, 202), infoWidgetPos, DrawInfoFloat, delegate { panelShow = false; SaveSettings(); HudChanged(); });
        if (musicFloat == null || musicFloat.IsDisposed)
            musicFloat = NewWidget("music", new Size(330, 132), musicWidgetPos, DrawMusicFloat, delegate { musicWidgetShow = false; SaveSettings(); });
        if (quickFloat == null || quickFloat.IsDisposed)
            quickFloat = NewWidget("quick", new Size(330, 170), quickWidgetPos, DrawQuickFloat, delegate { quickWidgetShow = false; SaveSettings(); });
        SyncFloatingVisibility();
    }

    FloatingWidget NewWidget(string id, Size size, Point saved, Action<Graphics, Rectangle> draw, Action hide)
    {
        Rectangle wa = PetScreen.WorkingArea;
        Point pos = saved == Point.Empty
            ? new Point(wa.Right - size.Width - 24, wa.Top + 24 + (id == "info" ? 126 : id == "music" ? 344 : id == "quick" ? 490 : 0))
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
        using (GraphicsPath p = RoundRect(r.X + 1, r.Y + 1, r.Width - 3, r.Height - 3, 18))
        using (LinearGradientBrush b = new LinearGradientBrush(r, Color.FromArgb(246, 25, 33, 49), Color.FromArgb(246, 12, 17, 27), 90f))
        {
            g.FillPath(b, p);
            using (Pen edge = new Pen(Color.FromArgb(210, accent), 1.4f)) g.DrawPath(edge, p);
        }
        using (Pen spray = new Pen(Color.FromArgb(145, 35, 205, 200), 2f)) { spray.StartCap = spray.EndCap = LineCap.Round; g.DrawLine(spray, 12, 8, 74, 4); }
        using (Pen orange = new Pen(Color.FromArgb(165, 255, 157, 52), 1.7f)) { orange.StartCap = orange.EndCap = LineCap.Round; g.DrawArc(orange, r.Width - 82, -10, 70, 34, 8, 120); }
        using (Font ft = new Font("Segoe UI Semibold", 11f, FontStyle.Bold))
        using (SolidBrush tb = new SolidBrush(Color.FromArgb(245, 248, 252)))
            g.DrawString(title, ft, tb, 18, 12);
        using (Pen line = new Pen(Color.FromArgb(65, 86, 110))) g.DrawLine(line, 16, 38, r.Width - 16, 38);
        using (SolidBrush d = new SolidBrush(Color.FromArgb(75, 255, 157, 52))) { g.FillEllipse(d, r.Width - 27, 10, 5, 5); g.FillEllipse(d, r.Width - 19, 15, 3, 3); }
    }

    void DrawWeatherFloat(Graphics g, Rectangle r)
    {
        DrawWidgetShell(g, r, "☁  Погода", Color.FromArgb(35, 205, 200));
        using (Font huge = new Font("Segoe UI Semibold", 25f, FontStyle.Bold))
        using (Font mid = new Font("Segoe UI Semibold", 12f, FontStyle.Bold))
        using (Font small = new Font("Segoe UI", 9f))
        using (Brush white = new SolidBrush(Color.White))
        using (Brush dim = new SolidBrush(Color.FromArgb(170, 188, 210)))
        {
            if (!wxOk) { g.DrawString(wxErr != null ? "Нет связи" : "Загрузка…", mid, white, 22, 58); return; }
            int t = (int)Math.Round(wxTemp), fl = (int)Math.Round(wxFeels);
            string ts = (t < 0 ? "−" + (-t) : (t > 0 ? "+" + t : "0")) + "°";
            g.DrawString(ts, huge, white, 20, 46);
            g.DrawString(WxText(wxCode), mid, white, 104, 51);
            g.DrawString("ощущ. " + (fl < 0 ? "−" + (-fl) : fl.ToString()) + "°", small, dim, 105, 74);
            g.DrawString(wxCity + " · ветер " + wxWind.ToString("0") + " м/с", small, dim, 105, 91);
        }
    }

    void DrawInfoFloat(Graphics g, Rectangle r)
    {
        DrawWidgetShell(g, r, "🐾  VapePet", MenuAc);
        List<PRow> rows = PanelRows();
        float y = 47;
        using (Font f = new Font("Segoe UI Semibold", 10.5f))
        using (Font small = new Font("Segoe UI", 8.5f))
        {
            int shown = Math.Min(4, rows.Count);
            for (int i = 0; i < shown; i++)
            {
                PRow pr = rows[i];
                RectangleF rr = new RectangleF(14, y, r.Width - 28, 31);
                using (GraphicsPath p = RoundRect(rr.X, rr.Y, rr.Width, rr.Height, 9))
                using (LinearGradientBrush b = new LinearGradientBrush(rr, Color.FromArgb(55, 42, 56, 77), Color.FromArgb(42, 23, 31, 45), 90f)) g.FillPath(b, p);
                if (pr.Dot != Color.Empty) using (Brush d = new SolidBrush(pr.Dot)) g.FillEllipse(d, 24, y + 10, 10, 10);
                using (Brush tb = new SolidBrush(pr.TextC)) g.DrawString(pr.Text, f, tb, pr.Dot != Color.Empty ? 43 : 24, y + 5);
                y += 35;
            }
        }
    }

    void DrawMusicFloat(Graphics g, Rectangle r)
    {
        DrawWidgetShell(g, r, MediaIsYandex ? "♫  Яндекс Музыка" : "♫  Музыка", Color.FromArgb(255, 157, 52));
        Rectangle art = new Rectangle(16, 49, 62, 62);
        using (GraphicsPath p = RoundRect(art.X, art.Y, art.Width, art.Height, 12))
        {
            GraphicsState st = g.Save(); g.SetClip(p);
            if (mediaArtwork != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(mediaArtwork, art);
            }
            else
            {
                using (LinearGradientBrush b = new LinearGradientBrush(art, Color.FromArgb(255, 116, 55), Color.FromArgb(72, 41, 91), 45f)) g.FillPath(b, p);
                using (Font note = new Font("Segoe UI Symbol", 24f, FontStyle.Bold))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("♪", note, Brushes.White, art, sf);
            }
            g.Restore(st);
            using (Pen edge = new Pen(Color.FromArgb(120, 255, 157, 52), 1.2f)) g.DrawPath(edge, p);
        }

        using (Font title = new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold))
        using (Font artist = new Font("Segoe UI", 8.5f))
        using (Brush white = new SolidBrush(Color.White))
        using (Brush dim = new SolidBrush(Color.FromArgb(170, 188, 210)))
        {
            string t = string.IsNullOrWhiteSpace(mediaTitle) ? "Нет активного трека" : mediaTitle;
            string a = string.IsNullOrWhiteSpace(mediaArtist) ? (MediaIsYandex ? "Яндекс Музыка" : "Медиасессия Windows") : mediaArtist;
            g.DrawString(t, title, white, new RectangleF(92, 48, r.Width - 108, 22));
            g.DrawString(a, artist, dim, new RectangleF(92, 70, r.Width - 108, 18));
            string tm = mediaDuration > TimeSpan.Zero ? MediaTime(mediaPosition) + " / " + MediaTime(mediaDuration) : "";
            g.DrawString(tm, artist, dim, 92, 94);
        }
        // progress + tiny equalizer
        RectangleF track = new RectangleF(92, 89, 92, 3);
        using (Brush bg = new SolidBrush(Color.FromArgb(65, 86, 110))) g.FillRectangle(bg, track);
        if (mediaDuration.TotalMilliseconds > 1)
        {
            float k = (float)Math.Max(0, Math.Min(1, mediaPosition.TotalMilliseconds / mediaDuration.TotalMilliseconds));
            using (Brush ac = new SolidBrush(MenuAc)) g.FillRectangle(ac, track.X, track.Y, track.Width * k, track.Height);
        }
        using (Pen eq = new Pen(mediaPlaying ? MenuAc : Color.FromArgb(95, 112, 136), 2f))
        {
            float ex = r.Width - 20;
            g.DrawLine(eq, ex - 8, 17, ex - 8, mediaPlaying ? 28 : 24);
            g.DrawLine(eq, ex - 3, 13, ex - 3, mediaPlaying ? 29 : 22);
            g.DrawLine(eq, ex + 2, 19, ex + 2, mediaPlaying ? 28 : 24);
        }
        DrawMediaButton(g, new Rectangle(196, 88, 30, 28), "⏮");
        DrawMediaButton(g, new Rectangle(231, 84, 38, 36), mediaPlaying ? "Ⅱ" : "▶");
        DrawMediaButton(g, new Rectangle(274, 88, 30, 28), "⏭");
    }

    static void DrawMediaButton(Graphics g, Rectangle r, string glyph)
    {
        using (GraphicsPath p = RoundRect(r.X, r.Y, r.Width, r.Height, r.Height / 2))
        using (Brush b = new SolidBrush(Color.FromArgb(65, 76, 98))) g.FillPath(b, p);
        using (Font f = new Font("Segoe UI Symbol", 10f, FontStyle.Bold))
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
            if (id == "music" && e.Y > 80)
            {
                if (e.X >= 190 && e.X < 229) { p.MediaPrev(); return; }
                if (e.X >= 229 && e.X < 273) { p.MediaToggle(); return; }
                if (e.X >= 273 && e.X < 312) { p.MediaNext(); return; }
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
                        int idx = (downClient.Y - 47) / 35;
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
