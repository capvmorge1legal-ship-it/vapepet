using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

partial class VapePet
{
    FloatingWidget weatherFloat, infoFloat, musicFloat, quickFloat;
    public bool floatingWidgets = true, musicWidgetShow = true, quickWidgetShow = false;
    public Point weatherWidgetPos = Point.Empty, infoWidgetPos = Point.Empty, musicWidgetPos = Point.Empty, quickWidgetPos = Point.Empty;
    public Size weatherWidgetSize = Size.Empty, infoWidgetSize = Size.Empty, musicWidgetSize = Size.Empty, quickWidgetSize = Size.Empty;
    int widgetsTick;
    bool uiPreviewData;

    void EnsureFloatingWidgets()
    {
        if (!floatingWidgets) { HideFloatingWidgets(); return; }
        if (weatherFloat == null || weatherFloat.IsDisposed)
            weatherFloat = NewWidget("weather", new Size(320, 150), weatherWidgetPos, weatherWidgetSize, DrawWeatherFloat, delegate { wxShow = false; SaveSettings(); HudChanged(); });
        if (infoFloat == null || infoFloat.IsDisposed)
            infoFloat = NewWidget("info", new Size(320, 205), infoWidgetPos, infoWidgetSize, DrawInfoFloat, delegate { panelShow = false; SaveSettings(); HudChanged(); });
        if (musicFloat == null || musicFloat.IsDisposed)
            musicFloat = NewWidget("music", new Size(280, 150), musicWidgetPos, musicWidgetSize, DrawMusicFloat, delegate { musicWidgetShow = false; SaveSettings(); });
        if (quickFloat == null || quickFloat.IsDisposed)
            quickFloat = NewWidget("quick", new Size(280, 220), quickWidgetPos, quickWidgetSize, DrawQuickFloat, delegate { quickWidgetShow = false; SaveSettings(); });
        SyncFloatingVisibility();
    }

    FloatingWidget NewWidget(string id, Size baseSize, Point saved, Size savedSize, Action<Graphics, Rectangle> draw, Action hide)
    {
        Rectangle wa = PetScreen.WorkingArea;
        Size actualSize = savedSize.Width > 0 && savedSize.Height > 0 ? savedSize : baseSize;
        Point pos;
        if (saved != Point.Empty) pos = saved;
        else if (id == "weather") pos = new Point(wa.Left + 24, wa.Top + 24);
        else if (id == "info") pos = new Point(wa.Left + 24, wa.Top + 190);
        else if (id == "quick") pos = new Point(wa.Right - actualSize.Width - 24, wa.Top + 24);
        else pos = new Point(wa.Right - actualSize.Width - 24, wa.Top + 262);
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
        Color ac = Color.FromArgb(76, 205, 218);
        DrawWidgetShell(g, r, string.IsNullOrWhiteSpace(wxCity) ? "Погода" : wxCity, ac);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        Rectangle sky = new Rectangle(10, 38, r.Width - 20, r.Height - 48);
        using (GraphicsPath sp = RoundRect(sky.X, sky.Y, sky.Width, sky.Height, 10))
        {
            GraphicsState st = g.Save(); g.SetClip(sp);
            using (LinearGradientBrush sb = new LinearGradientBrush(sky, Color.FromArgb(61, 70, 118), Color.FromArgb(27, 32, 59), 90f)) g.FillRectangle(sb, sky);
            using (SolidBrush star = new SolidBrush(Color.FromArgb(125, 235, 240, 255)))
            {
                for (int i = 0; i < 28; i++)
                {
                    int sx = sky.X + 8 + ((i * 37) % Math.Max(12, sky.Width - 20));
                    int sy = sky.Y + 6 + ((i * 19) % Math.Max(10, sky.Height / 2));
                    float rr = (i % 4 == 0) ? 1.8f : 1.0f; g.FillEllipse(star, sx, sy, rr, rr);
                }
            }
            using (SolidBrush city = new SolidBrush(Color.FromArgb(145, 12, 18, 31)))
            {
                int baseY = sky.Bottom - 6;
                for (int x = sky.X; x < sky.Right; x += 14)
                {
                    int hh = 13 + ((x * 7) % 30);
                    g.FillRectangle(city, x, baseY - hh, 11, hh + 6);
                }
            }
            using (SolidBrush warm = new SolidBrush(Color.FromArgb(150, 255, 153, 52)))
            {
                for (int x = sky.X + 9, i = 0; x < sky.Right - 10; x += 28, i++)
                {
                    int yy = sky.Bottom - 15 - ((i * 7) % 22);
                    g.FillRectangle(warm, x, yy, 2, 3);
                }
            }
            g.Restore(st);
        }

        using (Font temp = new Font("Segoe UI Semibold", 34f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font mid = new Font("Segoe UI Semibold", 16f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font small = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (Brush white = new SolidBrush(Color.FromArgb(248, 250, 253)))
        using (Brush dim = new SolidBrush(Color.FromArgb(206, 218, 234)))
        {
            if (!wxOk)
            {
                g.DrawString(wxErr != null ? "Нет связи" : "Загрузка…", mid, white, 20, 66);
                return;
            }
            int t = (int)Math.Round(wxTemp), fl = (int)Math.Round(wxFeels);
            string ts = (t < 0 ? "−" + (-t) : (t > 0 ? "+" + t : "0")) + "°";
            g.DrawString(ts, temp, white, 24, 63);
            g.DrawString(WxText(wxCode), mid, white, 118, 70);
            g.DrawString("Ощущается " + (fl < 0 ? "−" + (-fl) : fl.ToString()) + "°", small, dim, 119, 95);
            g.DrawString("ветер " + wxWind.ToString("0") + " м/с", small, dim, 119, 114);
        }

        using (SolidBrush cloud = new SolidBrush(Color.FromArgb(225, 238, 242, 250)))
        using (Pen cloudEdge = new Pen(Color.FromArgb(90, 255, 255, 255), 1f))
        {
            float cx = r.Width - 53, cy = 77;
            g.FillEllipse(cloud, cx - 28, cy - 3, 30, 19);
            g.FillEllipse(cloud, cx - 13, cy - 17, 30, 30);
            g.FillEllipse(cloud, cx + 3, cy - 5, 28, 20);
            g.FillRectangle(cloud, cx - 22, cy + 2, 45, 12);
            g.DrawArc(cloudEdge, cx - 13, cy - 17, 30, 30, 190, 155);
        }
    }

    List<PRow> PreviewPanelRows()
    {
        return new List<PRow> {
            new PRow { Text = "VPN · Финляндия, Хельсинки", Dot = Color.FromArgb(84, 220, 112) },
            new PRow { Text = "Интернет: 46 Мбит/с", Dot = Color.FromArgb(84, 220, 112) },
            new PRow { Text = "↓ 6,1 Мбит/с    ↑ 4,5 Мбит/с", Dot = Color.Empty },
            new PRow { Text = "$ 82,27      € 90,29", Dot = Color.Empty }
        };
    }

    void DrawInfoFloat(Graphics g, Rectangle r)
    {
        DrawWidgetShell(g, r, "VapePet", Color.FromArgb(76, 205, 218));
        List<PRow> rows = uiPreviewData ? PreviewPanelRows() : PanelRows();
        float y = 45;
        using (Font f = new Font("Segoe UI", 13f, FontStyle.Regular, GraphicsUnit.Pixel))
        {
            int shown = Math.Min(5, rows.Count);
            for (int i = 0; i < shown; i++)
            {
                PRow pr = rows[i];
                RectangleF rr = new RectangleF(13, y, r.Width - 26, 29);
                using (GraphicsPath p = RoundRect(rr.X, rr.Y, rr.Width, rr.Height, 8))
                using (LinearGradientBrush b = new LinearGradientBrush(rr, Color.FromArgb(52, 47, 64, 85), Color.FromArgb(35, 29, 39, 56), 0f))
                    g.FillPath(b, p);

                float tx = 22;
                if (pr.Dot != Color.Empty)
                {
                    using (Brush halo = new SolidBrush(Color.FromArgb(40, pr.Dot))) g.FillEllipse(halo, 18, y + 7, 15, 15);
                    using (Brush d = new SolidBrush(pr.Dot)) g.FillEllipse(d, 22, y + 11, 7, 7);
                    tx = 39;
                }
                using (Brush tb = new SolidBrush(pr.TextC))
                    g.DrawString(pr.Text, f, tb, new RectangleF(tx, y + 6, rr.Right - tx - 8, 18));
                y += 32;
            }
        }
        // tiny expand glyph, drawn instead of font symbol
        using (Pen p = new Pen(Color.FromArgb(205, 230, 235, 245), 1.7f))
        {
            p.StartCap = p.EndCap = LineCap.Round;
            float x=r.Width-27,y0=14;
            g.DrawLine(p,x,y0+7,x+8,y0-1); g.DrawLine(p,x+3,y0-1,x+8,y0-1); g.DrawLine(p,x+8,y0-1,x+8,y0+4);
        }
        // graffiti wave at bottom-right
        using (Pen p = new Pen(Color.FromArgb(110, 35, 205, 200), 3f))
        {
            p.StartCap=p.EndCap=LineCap.Round;
            g.DrawArc(p,r.Width-92,r.Height-40,78,32,185,135);
        }
    }

    void DrawMusicFloat(Graphics g, Rectangle r)
    {
        Color cyan = Color.FromArgb(94, 211, 218), pink = Color.FromArgb(210, 118, 191);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        RectangleF card = new RectangleF(2,2,r.Width-4,r.Height-4);
        using(GraphicsPath p=RoundRect(card.X,card.Y,card.Width,card.Height,15))
        {
            using(LinearGradientBrush b=new LinearGradientBrush(card,Color.FromArgb(250,29,35,50),Color.FromArgb(252,17,21,32),90f)) g.FillPath(b,p);
            using(Pen glow=new Pen(Color.FromArgb(48,cyan),5f)) g.DrawPath(glow,p);
            using(LinearGradientBrush eb=new LinearGradientBrush(card,cyan,pink,0f))
            using(Pen edge=new Pen(eb,1.2f)) g.DrawPath(edge,p);
        }

        // vinyl behind artwork
        using (SolidBrush vinyl = new SolidBrush(Color.FromArgb(232, 17, 19, 24))) g.FillEllipse(vinyl, 43, 34, 58, 58);
        using (Pen ring = new Pen(Color.FromArgb(62, 255, 255, 255), 1f)) { g.DrawEllipse(ring, 50, 41, 44, 44); g.DrawEllipse(ring, 58, 49, 28, 28); }
        using (SolidBrush lbl = new SolidBrush(Color.FromArgb(230, 255, 157, 52))) g.FillEllipse(lbl, 68, 59, 8, 8);
        Rectangle art = new Rectangle(14, 31, 58, 58);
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
                using (LinearGradientBrush b = new LinearGradientBrush(art, Color.FromArgb(236, 126, 60), Color.FromArgb(78, 49, 98), 45f)) g.FillPath(b, p);
            }
            g.Restore(st);
            using(Pen ep=new Pen(Color.FromArgb(100,255,255,255),1f)) g.DrawPath(ep,p);
        }

        using (Font title = new Font("Segoe UI Semibold", 15f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font artist = new Font("Segoe UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (Brush white = new SolidBrush(Color.FromArgb(246, 248, 251)))
        using (Brush dim = new SolidBrush(Color.FromArgb(162, 177, 198)))
        {
            string t = string.IsNullOrWhiteSpace(mediaTitle) ? "Яндекс Музыка" : mediaTitle;
            string a = string.IsNullOrWhiteSpace(mediaArtist) ? "Нет активного трека" : mediaArtist;
            g.DrawString(t, title, white, new RectangleF(112, 31, r.Width - 126, 22));
            g.DrawString(a, artist, dim, new RectangleF(112, 55, r.Width - 126, 17));
        }

        RectangleF track = new RectangleF(112, 80, r.Width - 132, 2.5f);
        using (Brush bg = new SolidBrush(Color.FromArgb(68, 82, 104))) g.FillRectangle(bg, track);
        if (mediaDuration.TotalMilliseconds > 1)
        {
            float k = (float)Math.Max(0, Math.Min(1, mediaPosition.TotalMilliseconds / mediaDuration.TotalMilliseconds));
            using (Brush ac = new SolidBrush(MenuAc)) g.FillRectangle(ac, track.X, track.Y, track.Width * k, track.Height);
        }

        DrawMediaButton(g, new Rectangle(113, 103, 30, 30), "prev");
        DrawMediaButton(g, new Rectangle(153, 98, 40, 40), mediaPlaying ? "pause" : "play");
        DrawMediaButton(g, new Rectangle(203, 103, 30, 30), "next");
        DrawMediaButton(g, new Rectangle(r.Width-42, 103, 28, 30), "repeat");

        // equalizer
        using(Pen eq=new Pen(mediaPlaying?MenuAc:Color.FromArgb(110,125,145),2.2f))
        {
            float ex=r.Width-28;
            g.DrawLine(eq,ex-8,32,ex-8,47); g.DrawLine(eq,ex-3,27,ex-3,47); g.DrawLine(eq,ex+2,35,ex+2,47);
        }
    }

    static void DrawMediaButton(Graphics g, Rectangle r, string kind)
    {
        using (GraphicsPath p = RoundRect(r.X, r.Y, r.Width, r.Height, r.Height / 2f))
        {
            using (SolidBrush b = new SolidBrush(kind == "play" ? Color.FromArgb(247, 255, 142, 61) : Color.FromArgb(54, 67, 88))) g.FillPath(b, p);
            using (Pen ep = new Pen(Color.FromArgb(70,255,255,255),1f)) g.DrawPath(ep,p);
        }
        Color ic = kind == "play" ? Color.White : Color.FromArgb(235,240,247);
        using(Pen pen=new Pen(ic,2f))
        using(SolidBrush br=new SolidBrush(ic))
        {
            pen.StartCap=pen.EndCap=LineCap.Round;
            float cx=r.X+r.Width/2f, cy=r.Y+r.Height/2f;
            if(kind=="play")
            {
                PointF[] tri={new PointF(cx-4,cy-7),new PointF(cx+7,cy),new PointF(cx-4,cy+7)}; g.FillPolygon(br,tri);
            }
            else if(kind=="pause")
            {
                g.FillRectangle(br,cx-5,cy-7,3,14); g.FillRectangle(br,cx+2,cy-7,3,14);
            }
            else if(kind=="prev"||kind=="next")
            {
                int d=kind=="prev"?-1:1;
                g.DrawLine(pen,cx-d*6,cy-7,cx-d*6,cy+7);
                PointF[] tri=d<0?
                  new[]{new PointF(cx+5,cy-7),new PointF(cx-4,cy),new PointF(cx+5,cy+7)}:
                  new[]{new PointF(cx-5,cy-7),new PointF(cx+4,cy),new PointF(cx-5,cy+7)};
                g.FillPolygon(br,tri);
            }
            else if(kind=="repeat")
            {
                g.DrawArc(pen,cx-7,cy-6,14,10,205,240);
                g.DrawLine(pen,cx+6,cy-2,cx+7,cy-7); g.DrawLine(pen,cx+6,cy-2,cx+2,cy-3);
            }
        }
    }

    public static int RenderWidgetsPreview(string path)
    {
        try
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            using (VapePet p = new VapePet(96f))
            {
                p.uiPreviewData = true;
                p.wxOk = true; p.wxErr = null; p.wxCity = "Егорьевск"; p.wxTemp = -6; p.wxFeels = -10; p.wxWind = 3; p.wxCode = 3;
                p.mediaSource = "YandexMusic"; p.mediaTitle = "Lo-Fi Vibes"; p.mediaArtist = "Яндекс Музыка";
                p.mediaPlaying = true; p.mediaPosition = TimeSpan.FromSeconds(102); p.mediaDuration = TimeSpan.FromSeconds(250);

                using (Bitmap bmp = new Bitmap(700, 470, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (LinearGradientBrush bg = new LinearGradientBrush(new Rectangle(0,0,bmp.Width,bmp.Height), Color.FromArgb(20,25,36), Color.FromArgb(10,14,22), 90f)) g.FillRectangle(bg,0,0,bmp.Width,bmp.Height);

                    Action<int,int,int,int,Action<Graphics,Rectangle>> drawAt = delegate(int x,int y,int w,int h,Action<Graphics,Rectangle> draw) {
                        GraphicsState st = g.Save(); g.TranslateTransform(x,y); draw(g,new Rectangle(0,0,w,h)); g.Restore(st);
                    };
                    drawAt(20,20,320,150,p.DrawWeatherFloat);
                    drawAt(20,190,320,205,p.DrawInfoFloat);
                    drawAt(380,20,280,220,p.DrawQuickFloat);
                    drawAt(380,260,280,150,p.DrawMusicFloat);

                    string dir = Path.GetDirectoryName(path); if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            return File.Exists(path) ? 0 : 3;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(path + ".error.txt", ex.ToString()); } catch { }
            return 1;
        }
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
                if (lx >= 105 && lx < 148) { p.MediaPrev(); return; }
                if (lx >= 148 && lx < 199) { p.MediaToggle(); return; }
                if (lx >= 199 && lx < 240) { p.MediaNext(); return; }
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
