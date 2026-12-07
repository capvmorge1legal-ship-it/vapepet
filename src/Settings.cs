using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

partial class VapePet
{
    // ================= окно настроек =================
    // Строится из тех же пунктов, что раньше были в подменю «Настройки» (settingsRoot):
    // заголовки → вкладки, тумблеры → переключатели, подменю-выбор (размер, пугливость, монитор) → кнопки-сегменты,
    // остальные пункты → строки-действия. Обработчики пунктов те же, поэтому логика не дублируется.
    ToolStripMenuItem settingsRoot;
    SettingsWin settingsWin;

    public void OpenSettings(string tab)
    {
        if (settingsWin == null || settingsWin.IsDisposed) settingsWin = new SettingsWin(this);
        settingsWin.ShowTab(tab);
    }

    public static int RenderSettingsPreview(string path)
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.SetDefaultFont(new Font(new FontFamily("Microsoft Sans Serif"), 8.25f));
            Application.EnableVisualStyles();
            using (VapePet p = new VapePet(96f, preview: true))
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                void Render(string target, float scale, int logicalHeight, string tab = null)
                {
                    using SettingsWin f = new SettingsWin(p, scale, (int)Math.Round(logicalHeight * scale), tab);
                    f.Layout2();
                    using Bitmap bmp = new Bitmap(f.ClientSize.Width, f.ClientSize.Height, PixelFormat.Format32bppArgb);
                    using (Graphics g = Graphics.FromImage(bmp)) f.PaintSettings(g);
                    if (tab == null) f.VerifyMonitorPreview(bmp);
                    bmp.Save(target, ImageFormat.Png);
                }
                Render(path, 1f, 824);
                string stem = Path.Combine(dir ?? "", Path.GetFileNameWithoutExtension(path));
                Render(stem + "-100.png", 1.00f, 824);
                Render(stem + "-125.png", 1.25f, 824);
                Render(stem + "-150.png", 1.50f, 824);
                Render(stem + "-animations-100.png", 1.00f, 560, "Анимации");
                Render(stem + "-animations-125.png", 1.25f, 560, "Анимации");
                Render(stem + "-animations-150.png", 1.50f, 560, "Анимации");
            }
            return File.Exists(path) ? 0 : 3;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(path + ".error.txt", ex.ToString()); } catch { }
            return 1;
        }
    }

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    class SettingsWin : Form
    {
        class SRow
        {
            public int Kind;   // 0 заголовок, 1 тумблер, 2 выбор, 3 действие, 4 пояснение
            public string Text; public ToolStripMenuItem Item; public List<ToolStripMenuItem> Choices = new List<ToolStripMenuItem>();
            public Rectangle R; public List<Rectangle> ChoiceR = new List<Rectangle>();
        }
        class STab { public string Name; public Image Icon; public List<SRow> Rows = new List<SRow>(); public Rectangle R; }

        static readonly Color Bg = Color.FromArgb(15, 20, 31), Side = Color.FromArgb(18, 24, 36), Card = Color.FromArgb(27, 35, 51);
        static readonly Color TextC = Color.FromArgb(241, 245, 250), DimC = Color.FromArgb(151, 165, 186), Line = Color.FromArgb(57, 74, 98);

        readonly VapePet p;
        readonly float s;
        readonly Font fText, fHead, fTitle, fSmall, fTab;
        readonly Image bannerArt, mascotArt;
        List<STab> tabs = new List<STab>();
        int cur, scroll, sideScroll, hoverRow = -1, hoverChoice = -1, hoverTab = -1, contentH;
        readonly System.Windows.Forms.Timer refreshT = new System.Windows.Forms.Timer();

        public SettingsWin(VapePet owner, float? previewScale = null, int? previewHeight = null, string previewTab = null)
        {
            p = owner;
            if (previewScale.HasValue) s = previewScale.Value;
            else
            {
                using Graphics g = Graphics.FromHwnd(IntPtr.Zero);
                Rectangle area = Screen.PrimaryScreen.WorkingArea;
                s = Math.Min(g.DpiX / 96f, Math.Min(area.Width / 920f, area.Height / 828f));
            }
            Text = "Настройки VapePet";
            FormBorderStyle = FormBorderStyle.None; MaximizeBox = false; MinimizeBox = true; ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen; TopMost = true; DoubleBuffered = true; AutoScaleMode = AutoScaleMode.None;
            BackColor = Bg; KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            fText = new Font("Segoe UI", S(14), FontStyle.Regular, GraphicsUnit.Pixel); fHead = new Font("Segoe UI Semibold", S(11), FontStyle.Bold, GraphicsUnit.Pixel); fTitle = new Font("Segoe UI Semibold", S(22), FontStyle.Bold, GraphicsUnit.Pixel);
            fSmall = new Font("Segoe UI", S(12), FontStyle.Regular, GraphicsUnit.Pixel); fTab = new Font("Segoe UI Semibold", S(17), FontStyle.Regular, GraphicsUnit.Pixel);
            bannerArt = LoadUiAsset("banner"); mascotArt = LoadUiAsset("mascot");
            ClientSize = new Size(S(906), previewHeight ?? S(824));
            refreshT.Interval = 800; refreshT.Tick += delegate { Rebuild(); };
            KeyDown += delegate (object o, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
            Rebuild();
            if (previewTab != null)
                for (int i = 0; i < tabs.Count; i++)
                    if (tabs[i].Name == previewTab) { cur = i; break; }
        }

        public static Image LoadUiAsset(string name)
        {
            try
            {
                using (Stream stream = typeof(VapePet).Assembly.GetManifestResourceStream("VapePet.UI." + name + ".png"))
                {
                    if (stream == null) return null;
                    using (Image source = Image.FromStream(stream, false, true))
                        return new Bitmap(source);
                }
            }
            catch { return null; }
        }

        static void DrawCover(Graphics g, Image img, Rectangle dst)
        {
            if (img == null || dst.Width <= 0 || dst.Height <= 0) return;
            float scale = Math.Max(dst.Width / (float)img.Width, dst.Height / (float)img.Height);
            float sw = dst.Width / scale, sh = dst.Height / scale;
            float sx = (img.Width - sw) / 2f, sy = (img.Height - sh) / 2f;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(img, dst, sx, sy, sw, sh, GraphicsUnit.Pixel);
        }

        int S(float v) { return (int)Math.Round(v * s); }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; }
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Region = new Region(RoundRect(0, 0, ClientSize.Width, ClientSize.Height, S(15)));
        }
        protected override void OnShown(EventArgs e) { base.OnShown(e); refreshT.Start(); }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                refreshT.Dispose();
                bannerArt?.Dispose();
                mascotArt?.Dispose();
                fText?.Dispose();
                fHead?.Dispose();
                fTitle?.Dispose();
                fSmall?.Dispose();
                fTab?.Dispose();
            }
            base.Dispose(disposing);
        }

        public void ShowTab(string name)
        {
            Rebuild();
            if (name != null) for (int i = 0; i < tabs.Count; i++) if (tabs[i].Name.StartsWith(name)) { cur = i; scroll = 0; }
            if (cur < tabs.Count)
            {
                int top = SideTop + cur * SidePitch, bottom = top + SideRowHeight;
                if (top - sideScroll < TitleH + S(4)) sideScroll = top - TitleH - S(4);
                if (bottom - sideScroll > SideViewportBottom) sideScroll = bottom - SideViewportBottom;
            }
            Layout2(); Invalidate();
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        // ---------- модель ----------
        static bool IsToggle(ToolStripItem it) { return it.Tag is string && (string)it.Tag == "toggle"; }
        static bool IsHeader(ToolStripItem it) { return it is ToolStripLabel && it.Tag is string && (string)it.Tag == "header"; }

        static bool IsChoiceMenu(ToolStripMenuItem mi)
        {
            int n = 0, chk = 0;
            foreach (ToolStripItem c in mi.DropDownItems)
            {
                if (!c.Available || c is ToolStripSeparator) continue;
                ToolStripMenuItem cm = c as ToolStripMenuItem;
                if (cm == null || IsToggle(cm) || cm.DropDownItems.Count > 0) return false;
                n++; if (cm.Checked) chk++;
            }
            return n >= 1 && chk >= 1;
        }

        static readonly string[] TabOrder = { "Общие", "Котик", "ALIVE Engine", "Взаимодействия", "Анимации", "Погода", "Сеть и VPN", "Голос и ИИ", "Интеграции", "Обновления", "О приложении" };

        STab GetTab(string name)
        {
            string caption = Array.Find(TabOrder, item => string.Equals(item, name, StringComparison.OrdinalIgnoreCase)) ?? name;
            STab tab = tabs.Find(item => string.Equals(item.Name, caption, StringComparison.OrdinalIgnoreCase));
            if (tab != null) return tab;
            tab = new STab { Name = caption };
            tabs.Add(tab);
            return tab;
        }

        void Rebuild()
        {
            string was = cur < tabs.Count ? tabs[cur].Name : null;
            tabs = new List<STab>();
            if (p.settingsRoot == null) return;
            STab t = null;
            foreach (ToolStripItem it in p.settingsRoot.DropDownItems)
            {
                if (!it.Available || it is ToolStripSeparator) continue;
                if (IsHeader(it))
                {
                    string name = Clean(it.Text).Trim();
                    t = GetTab(name.StartsWith("Версия", StringComparison.OrdinalIgnoreCase) ? "Обновления" : name);
                    if (name.StartsWith("Версия", StringComparison.OrdinalIgnoreCase)) { SRow v = new SRow(); v.Kind = 4; v.Text = "VapePet " + ReleaseUpdate.Current + (ReleaseUpdate.Current.IsCandidate ? " · канал RC · отдельный профиль" : " · канал Stable"); t.Rows.Add(v); }
                    continue;
                }
                if (t == null) t = GetTab("Общие");
                ToolStripMenuItem mi = it as ToolStripMenuItem;
                if (mi == null) continue;
                RaiseDropDownOpening(mi);
                if (mi.DropDownItems.Count > 0)
                {
                    if (Equals(mi.Tag, "inline-settings")) { AddItems(t, mi.DropDownItems, Clean(mi.Text)); continue; }
                    if (IsChoiceMenu(mi)) { t.Rows.Add(ChoiceRow(mi)); continue; }
                    // подменю с переключателями и действиями — отдельная вкладка
                    STab sub = GetTab(Clean(mi.Text)); sub.Icon = mi.Image;
                    AddItems(sub, mi.DropDownItems, null);
                    continue;
                }
                t.Rows.Add(LeafRow(mi));
            }
            // вкладки в удобном порядке: Вид, Котик сам, остальное, Обновления в конце
            tabs.Sort(delegate (STab a, STab b) { return Rank(a).CompareTo(Rank(b)); });
            cur = 0;
            if (was != null) for (int i = 0; i < tabs.Count; i++) if (tabs[i].Name == was) cur = i;
            if (IsHandleCreated) { Layout2(); Invalidate(); }
        }

        static int Rank(STab t)
        {
            int rank = Array.IndexOf(TabOrder, t.Name);
            return rank >= 0 ? rank : TabOrder.Length;
        }

        void AddItems(STab tab, ToolStripItemCollection list, string head)
        {
            if (head != null) { SRow h = new SRow(); h.Kind = 0; h.Text = head; tab.Rows.Add(h); }
            foreach (ToolStripItem it in list)
            {
                if (!it.Available || it is ToolStripSeparator) continue;
                if (IsHeader(it)) { SRow h = new SRow(); h.Kind = 0; h.Text = Clean(it.Text); tab.Rows.Add(h); continue; }
                ToolStripMenuItem mi = it as ToolStripMenuItem;
                if (mi == null) continue;
                if (mi.DropDownItems.Count > 0)
                {
                    RaiseDropDownOpening(mi);
                    if (IsChoiceMenu(mi)) tab.Rows.Add(ChoiceRow(mi));
                    else AddItems(tab, mi.DropDownItems, Clean(mi.Text).ToUpperInvariant());
                    continue;
                }
                tab.Rows.Add(LeafRow(mi));
            }
        }

        SRow ChoiceRow(ToolStripMenuItem mi)
        {
            SRow r = new SRow(); r.Kind = 2; r.Text = Clean(mi.Text); r.Item = mi;
            foreach (ToolStripItem c in mi.DropDownItems) { ToolStripMenuItem cm = c as ToolStripMenuItem; if (cm != null && cm.Available) r.Choices.Add(cm); }
            return r;
        }

        static SRow LeafRow(ToolStripMenuItem mi)
        {
            SRow r = new SRow(); r.Item = mi; r.Text = Clean(mi.Text);
            r.Kind = IsToggle(mi) ? 1 : 3;
            return r;
        }

        static string Clean(string t) { return (t ?? "").Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&"); }

        // ---------- раскладка ----------
        int SideW { get { return S(242); } }
        int TitleH { get { return S(56); } }
        Rectangle CloseR { get { return new Rectangle(ClientSize.Width - S(48), 0, S(48), TitleH); } }
        Rectangle MinR { get { return new Rectangle(ClientSize.Width - S(96), 0, S(48), TitleH); } }
        bool HomeTab { get { return cur < tabs.Count && tabs[cur].Name == "Общие"; } }
        const int HomeBannerHeight = 136, HomeViewHeight = 162;
        int HomeViewTop => TitleH + S(HomeBannerHeight + 18);
        int HomeBehaviorTop => HomeViewTop + S(HomeViewHeight + 8);
        int HomeWidgetsTop => HomeBehaviorTop + S(164);

        SRow RowStarts(string text)
        {
            if (cur >= tabs.Count) return null;
            foreach (SRow r in tabs[cur].Rows) if ((r.Text ?? "").StartsWith(text, StringComparison.OrdinalIgnoreCase)) return r;
            return null;
        }

        SRow HomeLayoutHotkeyRow() => p.layoutHotkeyItem == null ? null : tabs[cur].Rows.Find(row => row.Item == p.layoutHotkeyItem);

        SRow[] HomeBehavior()
        {
            STab cat = tabs.Find(t => t.Name == "Котик");
            return new[] { "Автопрогулки", "Следит за загрузками", "Убегает от уведомлений" }
                .Select(prefix => cat?.Rows.Find(r => r.Text.StartsWith(prefix, StringComparison.Ordinal))).ToArray();
        }

        void LayoutHome(int x0, int w)
        {
            foreach (SRow r in tabs[cur].Rows) { r.R = Rectangle.Empty; r.ChoiceR.Clear(); }

            int y1 = HomeViewTop, pad = S(18);
            SRow size = RowStarts("Размер"), mon = RowStarts("Монитор"), corner = RowStarts("Угол"), fright = RowStarts("Пуглив");

            if (size != null)
            {
                size.R = new Rectangle(x0 + pad, y1 + S(34), w - pad * 2, S(38));
                int cx0 = x0 + S(165), avail = w - S(430);
                int n = Math.Max(1, size.Choices.Count);
                for (int i = 0; i < n; i++)
                {
                    int cx = cx0 + (n == 1 ? 0 : i * avail / (n - 1));
                    size.ChoiceR.Add(new Rectangle(cx - S(18), y1 + S(30), S(36), S(42)));
                }
            }
            if (mon != null)
            {
                mon.R = new Rectangle(x0 + S(155), y1 + S(79), w - S(380), S(32));
            }
            if (corner != null)
            {
                corner.R = new Rectangle(x0 + w - S(154), y1 + S(72), S(140), S(45));
                int bw = S(58), bx = x0 + w - S(145);
                for (int i = 0; i < corner.Choices.Count; i++) corner.ChoiceR.Add(new Rectangle(bx + i * (bw + S(6)), corner.R.Y, bw, S(38)));
            }

            SRow hotkey = HomeLayoutHotkeyRow();
            if (hotkey != null)
                hotkey.R = new Rectangle(x0 + pad, y1 + S(122), w - pad * 2, S(32));

            int y2 = HomeBehaviorTop;
            if (fright != null)
            {
                fright.R = new Rectangle(x0 + pad, y2 + S(38), w - pad * 2, S(38));
                int n = Math.Max(1, fright.Choices.Count), bx = x0 + S(150), gap = S(6);
                int bw = Math.Max(S(82), (w - S(175) - gap * (n - 1)) / n);
                for (int i = 0; i < n; i++) fright.ChoiceR.Add(new Rectangle(bx + i * (bw + gap), y2 + S(34), bw, S(34)));
            }

            SRow[] behavior = HomeBehavior();
            int tile = (w - S(44)) / 3;
            for (int i = 0; i < behavior.Length; i++)
                if (behavior[i] != null)
                    behavior[i].R = new Rectangle(x0 + S(16) + i * (tile + S(6)), y2 + S(83), tile, S(60));

            int y3 = HomeWidgetsTop;
            SRow[] wr = HomeWidgets();
            for (int i = 0; i < wr.Length; i++)
            {
                int col = i % 4, row = i / 4;
                wr[i].R = new Rectangle(x0 + pad + col * ((w - pad * 2) / 4), y3 + S(42) + row * S(38), (w - pad * 2) / 4 - S(6), S(30));
            }

            contentH = y3 + S(290);
        }

        int SideViewportBottom => ClientSize.Height - S(42);
        int SidePitch => SidebarPitch(ClientSize.Height, s, tabs.Count);
        int SideTop => TitleH + (SidePitch == S(51) ? S(28) : S(10));
        int SideRowHeight => SidePitch - S(4);
        int SideMaxScroll => Math.Max(0, SideTop + tabs.Count * SidePitch - SideViewportBottom);

        internal static int SidebarPitch(int clientHeight, float scale, int tabCount)
        {
            int Scale(int value) => (int)Math.Round(value * scale);
            int bottom = clientHeight - Scale(42);
            if (tabCount == 0 || Scale(56) + Scale(28) + tabCount * Scale(51) <= bottom) return Scale(51);
            return Math.Clamp((bottom - Scale(56) - Scale(10)) / tabCount, Scale(37), Scale(50));
        }

        internal static int SidebarArtworkHeight(int clientHeight, float scale, int tabCount, int sideScroll)
        {
            int Scale(int value) => (int)Math.Round(value * scale);
            int pitch = SidebarPitch(clientHeight, scale, tabCount);
            int listBottom = Scale(56) + (pitch == Scale(51) ? Scale(28) : Scale(10)) + tabCount * pitch - sideScroll;
            int top = Math.Max(clientHeight - Scale(307), listBottom + Scale(8));
            return Math.Max(0, clientHeight - Scale(48) - top);
        }

        internal void Layout2()
        {
            sideScroll = Math.Clamp(sideScroll, 0, SideMaxScroll);
            int y = SideTop - sideScroll;
            for (int i = 0; i < tabs.Count; i++) { tabs[i].R = new Rectangle(S(16), y, SideW - S(28), SideRowHeight); y += SidePitch; }
            if (cur >= tabs.Count) return;
            int x0 = SideW + S(12), w = ClientSize.Width - x0 - S(17);
            if (HomeTab) LayoutHome(x0, w);
            else
            {
                y = TitleH + S(100);
                foreach (SRow r in tabs[cur].Rows)
                {
                    int h;
                    switch (r.Kind)
                    {
                        case 0: h = S(34); break;
                        case 4: h = TextRenderer.MeasureText(r.Text, fSmall, new Size(w, 1000), TextFormatFlags.WordBreak).Height + S(14); break;
                        case 2:
                            {
                                r.ChoiceR.Clear();
                                int cx = x0 + S(16), cy = y + S(38);
                                foreach (ToolStripMenuItem c in r.Choices)
                                {
                                    int cw = TextRenderer.MeasureText(Clean(c.Text), fText).Width + S(28);
                                    if (cx + cw > x0 + w - S(12)) { cx = x0 + S(16); cy += S(40); }
                                    r.ChoiceR.Add(new Rectangle(cx, cy, cw, S(32)));
                                    cx += cw + S(8);
                                }
                                h = cy + S(32) + S(14) - y;
                                break;
                            }
                        default: h = S(56); break;
                    }
                    r.R = new Rectangle(x0, y, w, h);
                    y += h + (r.Kind == 0 ? 0 : S(8));
                }
                contentH = y + S(20);
            }
            scroll = Math.Clamp(scroll, 0, Math.Max(0, contentH - ClientSize.Height));
        }

        // ---------- мышь ----------
        Point Content(Point pt) { return pt.X >= SideW ? new Point(pt.X, pt.Y + scroll) : pt; }

        List<SRow> InteractiveRows()
        {
            var rows = tabs[cur].Rows;
            if (!HomeTab) return rows;
            SRow[] widgets = HomeWidgets();
            return rows.Except(widgets).Concat(widgets).Concat(HomeBehavior().Where(r => r != null)).ToList();
        }

        SRow[] HomeWidgets() => new[] { RowStarts("Погода"), RowStarts("Сеть и курсы"),
            RowStarts("Музыка"), RowStarts("Быстрые"), RowStarts("ALIVE Monitor"), RowStarts("Свободные") }
            .Where(row => row != null).ToArray();

        int HoverRowAt(Point point, List<SRow> rows, out int choice)
        {
            int row = -1;
            choice = -1;
            for (int i = 0; i < rows.Count; i++)
            {
                SRow candidate = rows[i];
                if (!candidate.R.Contains(point)) continue;
                if (candidate.Kind == 1 || candidate.Kind == 3 || (HomeTab && candidate.Text == "Монитор"))
                    row = i;
                if (candidate.Kind != 2) continue;
                if (HomeTab && candidate.Text.StartsWith("Размер", StringComparison.OrdinalIgnoreCase) && candidate.ChoiceR.Count > 0)
                {
                    row = i;
                    choice = 0;
                    int best = int.MaxValue;
                    for (int k = 0; k < candidate.ChoiceR.Count; k++)
                    {
                        int distance = Math.Abs(point.X - (candidate.ChoiceR[k].Left + candidate.ChoiceR[k].Width / 2));
                        if (distance < best) { best = distance; choice = k; }
                    }
                }
                else
                {
                    for (int k = 0; k < candidate.ChoiceR.Count; k++)
                        if (candidate.ChoiceR[k].Contains(point)) { row = i; choice = k; }
                }
            }
            return row;
        }

        internal void VerifyMonitorPreview(Bitmap rendered)
        {
            SRow monitor = HomeWidgets().Single(row => ReferenceEquals(row.Item, p.aliveToggle));
            Rectangle area = monitor.R;
            area.Offset(0, -scroll);
            if (!new Rectangle(Point.Empty, rendered.Size).Contains(area))
                throw new InvalidOperationException("ALIVE Monitor находится вне снимка настроек");
            List<SRow> rows = InteractiveRows();
            int hit = HoverRowAt(Content(new Point(area.X + area.Width / 2, area.Y + area.Height / 2)), rows, out _);
            if (hit < 0 || !ReferenceEquals(rows[hit].Item, p.aliveToggle))
                throw new InvalidOperationException("Координаты переключателя ALIVE Monitor не ведут к его обработчику");

            using Bitmap changed = new Bitmap(rendered.Width, rendered.Height, PixelFormat.Format32bppArgb);
            bool original = monitor.Item.Checked;
            try
            {
                monitor.Item.Checked = !original;
                using Graphics graphics = Graphics.FromImage(changed);
                PaintSettings(graphics);
            }
            finally { monitor.Item.Checked = original; }

            int changedPixels = 0;
            Rectangle indicator = new Rectangle(area.X + S(2), area.Y + S(3), S(22), S(22));
            for (int y = indicator.Top; y < indicator.Bottom; y++)
                for (int x = indicator.Left; x < indicator.Right; x++)
                    if (rendered.GetPixel(x, y) != changed.GetPixel(x, y)) changedPixels++;
            if (changedPixels < 20)
                throw new InvalidOperationException("Значок ALIVE Monitor не меняется при смене состояния переключателя");
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int ht = -1, hr = -1, hc = -1;
            if (e.X < SideW && e.Y >= TitleH && e.Y < SideViewportBottom)
                for (int i = 0; i < tabs.Count; i++) if (tabs[i].R.Contains(e.Location)) ht = i;
            if (cur < tabs.Count && e.X >= SideW)
                hr = HoverRowAt(Content(e.Location), InteractiveRows(), out hc);
            if (ht != hoverTab || hr != hoverRow || hc != hoverChoice)
            {
                hoverTab = ht; hoverRow = hr; hoverChoice = hc;
                Cursor = (ht >= 0 || hr >= 0 || CloseR.Contains(e.Location) || MinR.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            else if (e.Y < TitleH) Invalidate(new Rectangle(0, 0, ClientSize.Width, TitleH));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && e.Y < TitleH && !CloseR.Contains(e.Location) && !MinR.Contains(e.Location))
            {
                ReleaseCapture();
                SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
            }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hoverTab = hoverRow = hoverChoice = -1; Invalidate(); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e.X < SideW)
            {
                sideScroll = Math.Clamp(sideScroll - e.Delta / 2, 0, SideMaxScroll);
                Layout2();
            }
            else
            {
                int maxScroll = Math.Max(0, contentH - ClientSize.Height);
                scroll = Math.Clamp(scroll - e.Delta / 2, 0, maxScroll);
            }
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (CloseR.Contains(e.Location)) { Close(); return; }
            if (MinR.Contains(e.Location)) { WindowState = FormWindowState.Minimized; return; }

            if (hoverTab >= 0) { cur = hoverTab; scroll = 0; Layout2(); Invalidate(); return; }
            if (cur >= tabs.Count || e.X < SideW || e.Y < TitleH) return;
            List<SRow> rows = InteractiveRows();
            int hit = HoverRowAt(Content(e.Location), rows, out int choiceIndex);
            if (hit < 0) return;
            SRow r = rows[hit];
            if (HomeTab && r.Text == "Монитор")
            {
                var monitors = new ContextMenuStrip();
                foreach (ToolStripMenuItem choice in r.Choices)
                    monitors.Items.Add(new ToolStripMenuItem(choice.Text, null, delegate { choice.PerformClick(); Rebuild(); }) { Checked = choice.Checked });
                monitors.Closed += delegate { monitors.Dispose(); };
                monitors.Show(this, new Point(r.R.X, r.R.Bottom - scroll));
                return;
            }
            ToolStripMenuItem target = r.Kind == 2 ? (choiceIndex >= 0 && choiceIndex < r.Choices.Count ? r.Choices[choiceIndex] : null) : r.Item;
            if (target == null) return;
            try { target.PerformClick(); } catch (Exception ex) { p.GuardLog("настройки", ex); }
            p.HudChanged();
            BeginInvoke((Action)delegate { if (!IsDisposed) Rebuild(); });
        }

        // ---------- рисование ----------
        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e) => PaintSettings(e.Graphics);

        internal void PaintSettings(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Bg);
            DrawTitleBar(g);
            // боковая панель
            using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(0, TitleH, SideW, ClientSize.Height - TitleH), Color.FromArgb(22, 30, 45), Side, 90f)) g.FillRectangle(b, 0, TitleH, SideW, ClientSize.Height - TitleH);
            using (Pen pen = new Pen(Color.FromArgb(90, 35, 205, 200))) g.DrawLine(pen, SideW, TitleH, SideW, ClientSize.Height);

            GraphicsState tabsClip = g.Save();
            g.SetClip(new Rectangle(0, TitleH, SideW, Math.Max(0, SideViewportBottom - TitleH)));
            for (int i = 0; i < tabs.Count; i++)
            {
                STab t = tabs[i]; bool on = i == cur, hot = i == hoverTab;
                if (on || hot)
                    using (GraphicsPath gp = RoundRect(t.R.X, t.R.Y, t.R.Width, t.R.Height, S(10)))
                    {
                        using (SolidBrush b = new SolidBrush(on ? Color.FromArgb(112, 63, 34) : Color.FromArgb(31, 41, 57))) g.FillPath(b, gp);
                        using (Pen ep = new Pen(on ? Color.FromArgb(235, 255, 157, 52) : Color.FromArgb(55, 70, 91), 1f)) g.DrawPath(ep, gp);
                    }
                Color ta = on ? MenuAc : Color.FromArgb(230, 235, 242);
                Rectangle ir = new Rectangle(t.R.X + S(20), t.R.Y + (t.R.Height - S(29)) / 2, S(29), S(29));
                DrawTabIcon(g, ir, t.Name, ta);
                if (on) using (GraphicsPath ap = RoundRect(t.R.X + S(2), t.R.Y + S(8), S(3), t.R.Height - S(16), S(1.5f))) using (SolidBrush b = new SolidBrush(MenuAc)) g.FillPath(b, ap);
                TextRenderer.DrawText(g, t.Name, fTab, new Rectangle(t.R.X + S(71), t.R.Y, t.R.Width - S(77), t.R.Height), on ? Color.FromArgb(255, 224, 190) : TextC, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            g.Restore(tabsClip);
            int artHeight = SidebarArtworkHeight(ClientSize.Height, s, tabs.Count, sideScroll);
            if (artHeight >= S(64) && mascotArt != null)
            {
                Rectangle mr = new Rectangle(S(2), ClientSize.Height - S(48) - artHeight, SideW - S(3), artHeight);
                GraphicsState mst = g.Save();
                using (GraphicsPath mp = RoundRect(mr.X, mr.Y, mr.Width, mr.Height, S(14))) g.SetClip(mp);
                DrawCover(g, mascotArt, mr);
                g.Restore(mst);
            }
            else if (artHeight >= S(120)) DrawSidebarCat(g, SideW / 2f, ClientSize.Height - S(110));
            using (SolidBrush led = new SolidBrush(Color.FromArgb(70, 220, 95))) g.FillEllipse(led, S(28), ClientSize.Height - S(29), S(9), S(9));
            TextRenderer.DrawText(g, "VapePet  " + ReleaseUpdate.Current, fSmall, new Rectangle(S(43), ClientSize.Height - S(34), SideW - S(55), S(24)), DimC, TextFormatFlags.Left | TextFormatFlags.NoPrefix);
            if (cur >= tabs.Count) return;

            // compact urban header, integrated with the page
            int x0 = SideW + S(12);
            g.SetClip(new Rectangle(SideW + 1, TitleH, ClientSize.Width - SideW - 1, ClientSize.Height - TitleH));
            g.TranslateTransform(0, -scroll);
            DrawMural(g, x0, TitleH + S(8), ClientSize.Width - x0 - S(17), HomeTab ? S(HomeBannerHeight) : S(70), tabs[cur].Name);
            if (HomeTab) DrawHome(g, x0, ClientSize.Width - x0 - S(17));
            else
            {
                List<SRow> rows = tabs[cur].Rows;
                for (int i = 0; i < rows.Count; i++) DrawRow(g, rows[i], i == hoverRow);
            }
            g.ResetTransform(); g.ResetClip();
            DrawWindowFrame(g);
        }

        void DrawWindowFrame(Graphics g)
        {
            RectangleF rr = new RectangleF(S(1), S(1), ClientSize.Width - S(2), ClientSize.Height - S(2));
            using (GraphicsPath p = RoundRect(rr.X, rr.Y, rr.Width, rr.Height, S(15)))
            using (LinearGradientBrush eb = new LinearGradientBrush(rr, Color.White, Color.White, 82f))
            {
                eb.InterpolationColors = new ColorBlend
                {
                    Colors = new[] { Color.FromArgb(177, 232, 243), Color.FromArgb(111, 124, 150), Color.FromArgb(255, 164, 82) },
                    Positions = new[] { 0f, 0.38f, 1f }
                };
                using (Pen glow = new Pen(Color.FromArgb(78, MenuAc), Math.Max(1, S(4)))) g.DrawPath(glow, p);
                using (Pen pen = new Pen(eb, Math.Max(1, S(2)))) g.DrawPath(pen, p);
            }
        }

        void DrawTitleBar(Graphics g)
        {
            Rectangle r = new Rectangle(0, 0, ClientSize.Width, TitleH);
            using (LinearGradientBrush b = new LinearGradientBrush(r, Color.FromArgb(29, 39, 57), Color.FromArgb(18, 24, 36), 0f)) g.FillRectangle(b, r);
            using (Pen edge = new Pen(Color.FromArgb(60, 76, 98), 1f)) g.DrawLine(edge, 0, TitleH - 1, ClientSize.Width, TitleH - 1);
            Paw(g, S(47), S(31), S(12), MenuAc);
            using (Pen separator = new Pen(Color.FromArgb(72, 80, 94)))
                g.DrawLine(separator, S(197), S(17), S(197), S(40));
            using (Font brand = new Font("Segoe UI Semibold", S(25), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font sub = new Font("Segoe UI", S(18), FontStyle.Regular, GraphicsUnit.Pixel))
            using (SolidBrush wb = new SolidBrush(Color.FromArgb(246, 248, 251)))
            using (SolidBrush db = new SolidBrush(Color.FromArgb(185, 198, 216)))
            {
                g.DrawString("VapePet", brand, wb, S(74), S(10));
                g.DrawString("Настройки", sub, db, S(215), S(15));
            }
            bool hc = !p.uiPreviewData && CloseR.Contains(PointToClient(Cursor.Position));
            bool hm = !p.uiPreviewData && MinR.Contains(PointToClient(Cursor.Position));
            if (hm) using (SolidBrush h = new SolidBrush(Color.FromArgb(38, 255, 255, 255))) g.FillRectangle(h, MinR);
            if (hc) using (SolidBrush h = new SolidBrush(Color.FromArgb(58, 220, 75, 75))) g.FillRectangle(h, CloseR);
            using (Pen p = new Pen(Color.FromArgb(225, 235, 240, 248), S(1.4f))) { p.StartCap = p.EndCap = LineCap.Round; g.DrawLine(p, MinR.X + S(18), S(27), MinR.Right - S(18), S(27)); g.DrawLine(p, CloseR.X + S(18), S(19), CloseR.Right - S(18), S(31)); g.DrawLine(p, CloseR.Right - S(18), S(19), CloseR.X + S(18), S(31)); }
        }

        void DrawSectionCard(Graphics g, Rectangle r, string icon, string title, Color accent)
        {
            using (GraphicsPath p = RoundRect(r.X, r.Y, r.Width, r.Height, S(12)))
            {
                using (LinearGradientBrush b = new LinearGradientBrush(r, Color.FromArgb(36, 38, 49), Color.FromArgb(25, 28, 37), 90f)) g.FillPath(b, p);
                using (Pen edge = new Pen(Color.FromArgb(70, 83, 104), 1f)) g.DrawPath(edge, p);
            }
            using (Font fi = new Font("Segoe UI Symbol", S(15), FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font ft = new Font("Segoe UI Semibold", S(15), FontStyle.Bold, GraphicsUnit.Pixel))
            using (SolidBrush ab = new SolidBrush(accent))
            using (SolidBrush wb = new SolidBrush(TextC))
            {
                g.DrawString(icon, fi, ab, r.X + S(14), r.Y + S(10));
                g.DrawString(title, ft, wb, r.X + S(40), r.Y + S(10));
            }
        }

        void DrawHome(Graphics g, int x0, int w)
        {
            Rectangle view = new Rectangle(x0, HomeViewTop, w, S(HomeViewHeight));
            Rectangle behavior = new Rectangle(x0, HomeBehaviorTop, w, S(154));
            Rectangle widgets = new Rectangle(x0, HomeWidgetsTop, w, S(120));
            Rectangle styles = new Rectangle(x0, HomeWidgetsTop + S(130), w, S(152));
            DrawSectionCard(g, view, "▣", "Вид и интерфейс", MenuAc);
            DrawSectionCard(g, behavior, "●", "Поведение", MenuAc);
            DrawSectionCard(g, widgets, "▦", "Виджеты на рабочем столе", MenuAc);
            DrawSectionCard(g, styles, "◉", "Стиль интерфейса", MenuAc);

            SRow hotkey = HomeLayoutHotkeyRow();
            if (hotkey != null)
                DrawRow(g, hotkey, tabs[cur].Rows.IndexOf(hotkey) == hoverRow);

            SRow size = RowStarts("Размер"), mon = RowStarts("Монитор"), corner = RowStarts("Угол"), fright = RowStarts("Пуглив");

            using (Font label = new Font("Segoe UI", S(12), FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font value = new Font("Segoe UI Semibold", S(12), FontStyle.Bold, GraphicsUnit.Pixel))
            using (SolidBrush wb = new SolidBrush(TextC))
            using (SolidBrush db = new SolidBrush(DimC))
            {
                if (size != null)
                {
                    g.DrawString("Размер котика", label, wb, view.X + S(18), view.Y + S(45));
                    int lx = view.X + S(165), rx = view.Right - S(265), cy = view.Y + S(56);
                    using (Pen tr = new Pen(Color.FromArgb(86, 102, 126), S(3))) { tr.StartCap = tr.EndCap = LineCap.Round; g.DrawLine(tr, lx, cy, rx, cy); }
                    int on = 0; for (int i = 0; i < size.Choices.Count; i++) if (size.Choices[i].Checked) on = i;
                    int px = size.Choices.Count <= 1 ? lx : lx + on * (rx - lx) / (size.Choices.Count - 1);
                    using (Pen fill = new Pen(MenuAc, S(3))) { fill.StartCap = fill.EndCap = LineCap.Round; g.DrawLine(fill, lx, cy, px, cy); }
                    using (SolidBrush glow = new SolidBrush(Color.FromArgb(65, MenuAc))) g.FillEllipse(glow, px - S(12), cy - S(12), S(24), S(24));
                    using (SolidBrush dot = new SolidBrush(MenuAc)) g.FillEllipse(dot, px - S(7), cy - S(7), S(14), S(14));
                    string pct = Math.Round(100 * SizeSteps[p.sizeIdx] / SizeSteps[1]) + " %";
                    g.DrawString(pct, value, wb, view.Right - S(240), view.Y + S(44));
                }
                if (mon != null)
                {
                    g.DrawString("Монитор", label, wb, view.X + S(18), view.Y + S(87));
                    Rectangle box = mon.R;
                    using (GraphicsPath p = RoundRect(box.X, box.Y, box.Width, box.Height, S(8)))
                    { using (SolidBrush b = new SolidBrush(Color.FromArgb(34, 43, 60))) g.FillPath(b, p); using (Pen ep = new Pen(Color.FromArgb(80, 96, 119))) g.DrawPath(ep, p); }
                    string mt = "Основной монитор";
                    foreach (ToolStripMenuItem c in mon.Choices) if (c.Checked) { mt = Clean(c.Text); break; }
                    TextRenderer.DrawText(g, mt, label, Rectangle.Inflate(box, -S(30), 0), TextC, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                    g.DrawString("⌄", value, db, box.Right - S(22), box.Y + S(6));
                }
                if (corner != null)
                {
                    g.DrawString("Угол экрана", label, wb, view.Right - S(158), view.Y + S(52));
                    for (int i = 0; i < corner.Choices.Count && i < corner.ChoiceR.Count; i++)
                    {
                        Rectangle c = corner.ChoiceR[i]; bool on = corner.Choices[i].Checked;
                        using (GraphicsPath p = RoundRect(c.X, c.Y, c.Width, c.Height, S(8)))
                        { using (SolidBrush b = new SolidBrush(on ? Color.FromArgb(104, 65, 36) : Color.FromArgb(35, 43, 59))) g.FillPath(b, p); using (Pen ep = new Pen(on ? MenuAc : Color.FromArgb(70, 84, 105))) g.DrawPath(ep, p); }
                        using (Pen cp = new Pen(on ? MenuAc : Color.FromArgb(180, 190, 205), S(2))) { cp.StartCap = cp.EndCap = LineCap.Round; if (i == 1) { g.DrawLine(cp, c.X + S(15), c.Bottom - S(10), c.Right - S(12), c.Bottom - S(10)); g.DrawLine(cp, c.Right - S(12), c.Y + S(9), c.Right - S(12), c.Bottom - S(10)); } else { g.DrawLine(cp, c.X + S(12), c.Bottom - S(10), c.Right - S(15), c.Bottom - S(10)); g.DrawLine(cp, c.X + S(12), c.Y + S(9), c.X + S(12), c.Bottom - S(10)); } }
                    }
                }

                if (fright != null)
                {
                    g.DrawString("Пугливость", label, wb, behavior.X + S(18), behavior.Y + S(48));
                    for (int i = 0; i < fright.Choices.Count && i < fright.ChoiceR.Count; i++)
                    {
                        Rectangle c = fright.ChoiceR[i]; bool on = fright.Choices[i].Checked;
                        using (GraphicsPath p = RoundRect(c.X, c.Y, c.Width, c.Height, c.Height / 2f))
                        using (SolidBrush b = new SolidBrush(on ? MenuAc : Color.FromArgb(38, 47, 64))) g.FillPath(b, p);
                        g.DrawString(Clean(fright.Choices[i].Text), label, on ? Brushes.Black : wb, c.X + S(12), c.Y + S(9));
                    }
                    foreach (SRow row in HomeBehavior())
                    {
                        if (row == null) continue;
                        Rectangle tile = row.R;
                        using (GraphicsPath shape = RoundRect(tile.X, tile.Y, tile.Width, tile.Height, S(10)))
                        using (LinearGradientBrush fill = new LinearGradientBrush(tile, Color.FromArgb(38, 40, 52), Color.FromArgb(26, 28, 39), 90f))
                        using (Pen edge = new Pen(Color.FromArgb(65, 71, 88)))
                        {
                            g.FillPath(fill, shape);
                            g.DrawPath(edge, shape);
                        }
                        TextRenderer.DrawText(g, row.Text, label, new Rectangle(tile.X + S(9), tile.Y + S(7), tile.Width - S(18), S(19)), TextC, TextFormatFlags.EndEllipsis);
                        bool enabled = row.Item.Checked;
                        Rectangle track = new Rectangle(tile.Right - S(53), tile.Bottom - S(31), S(39), S(23));
                        using (GraphicsPath pill = RoundRect(track.X, track.Y, track.Width, track.Height, track.Height / 2f))
                        using (Brush fill = new SolidBrush(enabled ? MenuAc : Line)) g.FillPath(fill, pill);
                        g.FillEllipse(Brushes.WhiteSmoke, (enabled ? track.Right - S(19) : track.Left + S(3)), track.Y + S(3), S(16), S(16));
                    }
                }

                foreach (SRow rr in HomeWidgets())
                {
                    if (rr == null || rr.R.IsEmpty) continue;
                    bool on = rr.Item != null && rr.Item.Checked;
                    Rectangle sq = new Rectangle(rr.R.X + S(2), rr.R.Y + S(3), S(22), S(22));
                    using (GraphicsPath p = RoundRect(sq.X, sq.Y, sq.Width, sq.Height, S(5)))
                    { using (SolidBrush b = new SolidBrush(on ? MenuAc : Color.FromArgb(43, 53, 70))) g.FillPath(b, p); using (Pen ep = new Pen(on ? MenuAc : Color.FromArgb(77, 91, 111))) g.DrawPath(ep, p); }
                    if (on) { using (Pen ck = new Pen(Color.FromArgb(40, 28, 15), S(2))) { ck.StartCap = ck.EndCap = LineCap.Round; g.DrawLines(ck, new Point[] { new Point(sq.X + S(5), sq.Y + S(11)), new Point(sq.X + S(9), sq.Bottom - S(6)), new Point(sq.Right - S(5), sq.Y + S(6)) }); } }
                    string wt = rr.Text;
                    if (wt.StartsWith("Сеть и курсы")) wt = "Сеть и VPN";
                    if (wt.StartsWith("Свободные")) wt = "Свободное размещение";
                    g.DrawString(wt, label, wb, rr.R.X + S(31), rr.R.Y + S(7));
                }

                string[] stn = new string[] { "Урбан", "Тёмный", "Светлый", "Минимал", "Классика" };
                for (int i = 0; i < stn.Length; i++)
                {
                    int gap = S(9), bw = (styles.Width - S(36) - gap * 4) / 5;
                    Rectangle t = new Rectangle(styles.X + S(18) + i * (bw + gap), styles.Y + S(40), bw, S(65));
                    using (GraphicsPath p = RoundRect(t.X, t.Y, t.Width, t.Height, S(9)))
                    {
                        Color c1 = i == 0 ? Color.FromArgb(45, 73, 91) : i == 1 ? Color.FromArgb(31, 38, 54) : i == 2 ? Color.FromArgb(218, 224, 232) : i == 3 ? Color.FromArgb(177, 188, 203) : Color.FromArgb(210, 207, 199);
                        Color c2 = i == 0 ? Color.FromArgb(83, 45, 63) : ControlPaint.Dark(c1, 0.08f);
                        using (LinearGradientBrush b = new LinearGradientBrush(t, c1, c2, 25f)) g.FillPath(b, p);
                        using (Pen ep = new Pen(i == 0 ? MenuAc : Color.FromArgb(90, 103, 124), i == 0 ? S(2) : S(1))) g.DrawPath(ep, p);
                    }
                    if (i == 0 && bannerArt != null)
                    {
                        GraphicsState state = g.Save();
                        using (GraphicsPath clip = RoundRect(t.X, t.Y, t.Width, t.Height, S(9))) g.SetClip(clip, CombineMode.Intersect);
                        DrawCover(g, bannerArt, t);
                        g.Restore(state);
                        using (GraphicsPath outline = RoundRect(t.X, t.Y, t.Width, t.Height, S(9)))
                        using (Pen edge = new Pen(MenuAc, S(2))) g.DrawPath(edge, outline);
                    }
                    SizeF ms = g.MeasureString(stn[i], label); using (SolidBrush sb = new SolidBrush(i == 0 ? MenuAc : TextC)) g.DrawString(stn[i], label, sb, t.X + (t.Width - ms.Width) / 2, t.Bottom + S(6));
                }
            }
        }

        void DrawRow(Graphics g, SRow r, bool hot)
        {
            Rectangle R = r.R;
            if (r.Kind == 0)
            {
                TextRenderer.DrawText(g, r.Text.ToUpperInvariant(), fHead, new Rectangle(R.X + S(4), R.Y + S(10), R.Width, R.Height - S(10)), DimC, TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping);
                return;
            }
            if (r.Kind == 4)
            {
                TextRenderer.DrawText(g, r.Text, fSmall, new Rectangle(R.X + S(4), R.Y, R.Width - S(8), R.Height), DimC, TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping);
                return;
            }
            using (GraphicsPath gp = RoundRect(R.X, R.Y, R.Width, R.Height, S(10)))
            {
                using (LinearGradientBrush b = new LinearGradientBrush(R, hot && r.Kind != 2 ? Color.FromArgb(37, 48, 66) : Color.FromArgb(29, 37, 53), Color.FromArgb(24, 31, 45), 90f)) g.FillPath(b, gp);
                using (Pen pen = new Pen(hot ? Color.FromArgb(100, 54, 194, 190) : Color.FromArgb(51, 66, 87))) g.DrawPath(pen, gp);
            }
            int ix = R.X + S(16);
            if (r.Item != null && r.Item.Image != null && r.Kind != 1)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(r.Item.Image, new Rectangle(ix, R.Y + (r.Kind == 2 ? S(9) : (R.Height - S(22)) / 2), S(22), S(22)));
                ix += S(32);
            }
            if (r.Kind == 2)
            {
                TextRenderer.DrawText(g, r.Text, fText, new Rectangle(ix, R.Y + S(6), R.Width - S(40), S(28)), TextC, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping);
                for (int k = 0; k < r.Choices.Count; k++)
                {
                    Rectangle c = r.ChoiceR[k]; bool on = r.Choices[k].Checked, h = hot && k == hoverChoice;
                    using (GraphicsPath gp = RoundRect(c.X, c.Y, c.Width, c.Height, c.Height / 2f))
                    {
                        using (SolidBrush b = new SolidBrush(on ? MenuAc : h ? Color.FromArgb(48, 65, 88) : Color.FromArgb(36, 47, 67))) g.FillPath(b, gp);
                    }
                    TextRenderer.DrawText(g, Clean(r.Choices[k].Text), fText, c, on ? Color.FromArgb(40, 24, 10) : TextC, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping);
                }
                return;
            }
            Color tc = r.Item != null && !r.Item.Enabled ? DimC : TextC;
            TextRenderer.DrawText(g, r.Text, fText, new Rectangle(ix, R.Y, R.Right - ix - S(80), R.Height), tc, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.EndEllipsis);
            if (r.Kind == 1)
            {
                bool on = r.Item.Checked;
                Rectangle sw = new Rectangle(R.Right - S(62), R.Y + (R.Height - S(26)) / 2, S(46), S(26));
                using (GraphicsPath gp = RoundRect(sw.X, sw.Y, sw.Width, sw.Height, sw.Height / 2f))
                using (SolidBrush b = new SolidBrush(on ? MenuAc : Color.FromArgb(55, 69, 92))) g.FillPath(b, gp);
                int d = S(20), kx = on ? sw.Right - d - S(3) : sw.X + S(3);
                using (SolidBrush b = new SolidBrush(Color.White)) g.FillEllipse(b, kx, sw.Y + S(3), d, d);
            }
            else
            {
                int cx = R.Right - S(24), cy = R.Y + R.Height / 2;
                using (Pen pen = new Pen(hot ? MenuAc : Color.FromArgb(130, 136, 158), 1.8f * s)) { pen.StartCap = pen.EndCap = LineCap.Round; g.DrawLines(pen, new Point[] { new Point(cx - S(3), cy - S(5)), new Point(cx + S(2), cy), new Point(cx - S(3), cy + S(5)) }); }
            }
        }

        void DrawMural(Graphics g, int x, int y, int w, int h, string section)
        {
            Rectangle R = new Rectangle(x, y, w, h);
            using (GraphicsPath p = RoundRect(R.X, R.Y, R.Width, R.Height, 14))
            {
                using (LinearGradientBrush b = new LinearGradientBrush(R, Color.FromArgb(31, 41, 58), Color.FromArgb(22, 28, 41), 0f)) g.FillPath(b, p);
                using (Pen edge = new Pen(Color.FromArgb(62, 78, 101), 1f)) g.DrawPath(edge, p);
            }
            // subtle brick / spray texture from the chosen street reference
            using (Pen brick = new Pen(Color.FromArgb(32, 112, 132, 154), 1f))
            {
                int bx = x + Math.Max(220, w / 2);
                for (int yy = y + 10, row = 0; yy < y + h; yy += 14, row++)
                {
                    g.DrawLine(brick, bx, yy, x + w - 10, yy);
                    int off = (row % 2) * 19;
                    for (int xx = bx + off; xx < x + w - 10; xx += 38) g.DrawLine(brick, xx, yy, xx, Math.Min(y + h - 3, yy + 14));
                }
            }
            using (SolidBrush spray = new SolidBrush(Color.FromArgb(70, 35, 205, 200)))
            {
                g.FillEllipse(spray, x + w - 150, y + 16, 5, 5); g.FillEllipse(spray, x + w - 132, y + 31, 3, 3);
                g.FillEllipse(spray, x + w - 119, y + 10, 3, 3);
            }
            using (GraphicsPath ac = RoundRect(x + 16, y + 11, 48, 4, 2))
            using (SolidBrush ab = new SolidBrush(MenuAc)) g.FillPath(ab, ac);
            using (Pen teal = new Pen(Color.FromArgb(145, 35, 205, 200), 2.4f)) { teal.StartCap = teal.EndCap = LineCap.Round; g.DrawLine(teal, x + w - 112, y + 18, x + w - 35, y + 10); }
            using (Pen orange = new Pen(Color.FromArgb(135, 255, 157, 52), 2f)) { orange.StartCap = orange.EndCap = LineCap.Round; g.DrawArc(orange, x + w - 88, y + 25, 62, 24, 10, 120); }
            if (section == "Общие" && bannerArt != null)
            {
                Rectangle ir = new Rectangle(x + 2, y + 2, w - 4, h - 4);
                GraphicsState bst = g.Save();
                using (GraphicsPath bp = RoundRect(ir.X, ir.Y, ir.Width, ir.Height, 13)) g.SetClip(bp);
                DrawCover(g, bannerArt, ir);
                using (LinearGradientBrush shade = new LinearGradientBrush(ir, Color.FromArgb(22, 8, 12, 20), Color.FromArgb(0, 8, 12, 20), 0f)) g.FillRectangle(shade, ir);
                g.Restore(bst);
                using (Pen glow = new Pen(Color.FromArgb(135, 35, 205, 200), 1.2f)) using (GraphicsPath bp = RoundRect(ir.X, ir.Y, ir.Width, ir.Height, 13)) g.DrawPath(glow, bp);
                return;
            }
            else if (section == "Общие")
            {
                using (Font logo = new Font("Segoe UI Black", 34f, FontStyle.Bold | FontStyle.Italic, GraphicsUnit.Pixel))
                using (SolidBrush wb = new SolidBrush(Color.FromArgb(242, 238, 231))) g.DrawString("VapePet", logo, wb, x + 56, y + 15);
                DrawHeaderCat(g, x + w - 73, y + 38);
            }
            else
            {
                using (Font title = new Font("Segoe UI Semibold", 22f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font meta = new Font("Segoe UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel))
                using (SolidBrush wb = new SolidBrush(Color.FromArgb(246, 248, 251)))
                using (SolidBrush db = new SolidBrush(Color.FromArgb(152, 168, 190)))
                {
                    g.DrawString(section, title, wb, x + 16, y + 23);
                    g.DrawString("VapePet  /  настройки", meta, db, x + 17, y + 50);
                }
            }
        }

        static void DrawHeaderCat(Graphics g, float cx, float cy)
        {
            using (Pen ink = new Pen(Color.FromArgb(38, 30, 33), 1.8f))
            using (SolidBrush hood = new SolidBrush(Color.FromArgb(29, 166, 165)))
            using (SolidBrush fur = new SolidBrush(Color.FromArgb(213, 139, 76)))
            using (SolidBrush cream = new SolidBrush(Color.FromArgb(242, 220, 193)))
            {
                // hoodie / shoulders
                using (GraphicsPath body = RoundRect(cx - 27, cy + 9, 54, 26, 12)) { g.FillPath(hood, body); g.DrawPath(ink, body); }
                // ears
                PointF[] le = { new PointF(cx - 20, cy - 4), new PointF(cx - 13, cy - 20), new PointF(cx - 5, cy - 5) };
                PointF[] re = { new PointF(cx + 20, cy - 4), new PointF(cx + 13, cy - 20), new PointF(cx + 5, cy - 5) };
                g.FillPolygon(fur, le); g.DrawPolygon(ink, le); g.FillPolygon(fur, re); g.DrawPolygon(ink, re);
                g.FillEllipse(fur, cx - 22, cy - 10, 44, 34); g.DrawEllipse(ink, cx - 22, cy - 10, 44, 34);
                g.FillEllipse(cream, cx - 14, cy + 3, 28, 15);
                using (SolidBrush amber = new SolidBrush(Color.FromArgb(232, 174, 70)))
                using (SolidBrush pupil = new SolidBrush(Color.FromArgb(30, 26, 28)))
                {
                    g.FillEllipse(amber, cx - 12, cy - 1, 7, 6); g.FillEllipse(amber, cx + 5, cy - 1, 7, 6);
                    g.FillEllipse(pupil, cx - 9.5f, cy, 2.4f, 4); g.FillEllipse(pupil, cx + 7.5f, cy, 2.4f, 4);
                }
                using (SolidBrush nose = new SolidBrush(Color.FromArgb(82, 48, 48))) g.FillEllipse(nose, cx - 2.5f, cy + 8, 5, 3.5f);
                using (Pen cord = new Pen(Color.FromArgb(255, 157, 52), 1.5f)) { g.DrawLine(cord, cx - 6, cy + 17, cx - 6, cy + 29); g.DrawLine(cord, cx + 6, cy + 17, cx + 6, cy + 29); }
            }
        }

        static Color TabAccent(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (n.StartsWith("общ")) return Color.FromArgb(255, 157, 52);
            if (n.StartsWith("кот")) return Color.FromArgb(54, 194, 190);
            if (n.StartsWith("погод")) return Color.FromArgb(78, 143, 226);
            if (n.Contains("ии") || n.Contains("голос")) return Color.FromArgb(151, 110, 221);
            if (n.Contains("сеть") || n.Contains("vpn")) return Color.FromArgb(64, 176, 205);
            if (n.StartsWith("интег")) return Color.FromArgb(116, 126, 220);
            if (n.StartsWith("обнов")) return Color.FromArgb(76, 142, 220);
            return Color.FromArgb(100, 119, 147);
        }
        static void DrawTabIcon(Graphics g, Rectangle r, string name, Color color)
        {
            string n = (name ?? "").ToLowerInvariant();
            using (Pen p = new Pen(color, Math.Max(1.5f, r.Width / 13f)))
            using (SolidBrush b = new SolidBrush(color))
            {
                p.StartCap = p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, u = r.Width / 26f;
                if (n.StartsWith("общ"))
                {
                    g.FillEllipse(b, cx - 5*u, cy - 1*u, 10*u, 8*u);
                    g.FillEllipse(b, cx - 9*u, cy - 8*u, 5*u, 6*u); g.FillEllipse(b, cx - 3*u, cy - 11*u, 5*u, 6*u);
                    g.FillEllipse(b, cx + 2*u, cy - 11*u, 5*u, 6*u); g.FillEllipse(b, cx + 7*u, cy - 8*u, 5*u, 6*u);
                }
                else if (n.StartsWith("кот"))
                {
                    PointF[] pts = {
                        new PointF(cx-9*u,cy-4*u),new PointF(cx-6*u,cy-12*u),new PointF(cx-1*u,cy-7*u),
                        new PointF(cx+1*u,cy-7*u),new PointF(cx+6*u,cy-12*u),new PointF(cx+9*u,cy-4*u),
                        new PointF(cx+8*u,cy+6*u),new PointF(cx,cy+11*u),new PointF(cx-8*u,cy+6*u)
                    };
                    g.DrawPolygon(p, pts); g.FillEllipse(b,cx-4*u,cy-1*u,2*u,2*u); g.FillEllipse(b,cx+2*u,cy-1*u,2*u,2*u); g.DrawLine(p,cx,cy+2*u,cx,cy+4*u);
                }
                else if (n.StartsWith("погод"))
                {
                    g.DrawEllipse(p,cx-8*u,cy-5*u,9*u,9*u); g.DrawEllipse(p,cx-2*u,cy-9*u,11*u,11*u);
                    g.DrawArc(p,cx-10*u,cy-2*u,20*u,11*u,0,180); g.DrawLine(p,cx-10*u,cy+3*u,cx+10*u,cy+3*u);
                }
                else if (n.Contains("сеть") || n.Contains("vpn"))
                {
                    g.DrawArc(p,cx-10*u,cy-8*u,20*u,16*u,205,130); g.DrawArc(p,cx-7*u,cy-4*u,14*u,11*u,205,130);
                    g.DrawArc(p,cx-4*u,cy,8*u,6*u,205,130); g.FillEllipse(b,cx-1.5f*u,cy+6*u,3*u,3*u);
                }
                else if (n.Contains("ии") || n.Contains("голос"))
                {
                    g.DrawEllipse(p,cx-8*u,cy-9*u,16*u,18*u); g.DrawLine(p,cx,cy-12*u,cx,cy+12*u);
                    g.DrawArc(p,cx-11*u,cy-5*u,7*u,10*u,270,180); g.DrawArc(p,cx+4*u,cy-5*u,7*u,10*u,90,180);
                    g.DrawLine(p,cx-7*u,cy-3*u,cx+7*u,cy-3*u); g.DrawLine(p,cx-7*u,cy+3*u,cx+7*u,cy+3*u);
                }
                else if (n.StartsWith("интег"))
                {
                    PointF[] top = { new PointF(cx,cy-11*u),new PointF(cx+9*u,cy-6*u),new PointF(cx,cy-1*u),new PointF(cx-9*u,cy-6*u) };
                    g.DrawPolygon(p,top); g.DrawLine(p,cx-9*u,cy-6*u,cx-9*u,cy+5*u); g.DrawLine(p,cx+9*u,cy-6*u,cx+9*u,cy+5*u);
                    g.DrawLine(p,cx-9*u,cy+5*u,cx,cy+11*u); g.DrawLine(p,cx+9*u,cy+5*u,cx,cy+11*u); g.DrawLine(p,cx,cy-1*u,cx,cy+11*u);
                }
                else if (n.StartsWith("обнов"))
                {
                    g.DrawArc(p,cx-9*u,cy-9*u,18*u,18*u,35,280);
                    g.DrawLine(p,cx+7*u,cy-8*u,cx+10*u,cy-8*u); g.DrawLine(p,cx+10*u,cy-8*u,cx+10*u,cy-4*u);
                }
                else
                {
                    g.DrawEllipse(p,cx-9*u,cy-9*u,18*u,18*u);
                    g.DrawLine(p,cx,cy-2*u,cx,cy+7*u); g.FillEllipse(b,cx-1.4f*u,cy-6*u,2.8f*u,2.8f*u);
                }
            }
        }

        static void DrawSidebarCat(Graphics g, float cx, float cy)
        {
            using (Pen ink = new Pen(Color.FromArgb(35, 27, 30), 3))
            using (SolidBrush fur = new SolidBrush(Color.FromArgb(235, 141, 67)))
            using (SolidBrush cream = new SolidBrush(Color.FromArgb(248, 222, 190)))
            {
                PointF[] l = { new PointF(cx - 34, cy - 2), new PointF(cx - 20, cy - 30), new PointF(cx - 8, cy - 8) };
                PointF[] r = { new PointF(cx + 34, cy - 2), new PointF(cx + 20, cy - 30), new PointF(cx + 8, cy - 8) };
                g.FillPolygon(fur, l); g.DrawPolygon(ink, l); g.FillPolygon(fur, r); g.DrawPolygon(ink, r);
                // teal hood behind the head
                using (SolidBrush hood = new SolidBrush(Color.FromArgb(28, 172, 170))) g.FillEllipse(hood, cx - 42, cy - 28, 84, 68);
                g.FillEllipse(fur, cx - 35, cy - 20, 70, 52); g.DrawEllipse(ink, cx - 35, cy - 20, 70, 52);
                g.FillEllipse(cream, cx - 22, cy - 1, 44, 24);
                using (GraphicsPath body = RoundRect(cx - 42, cy + 18, 84, 38, 16))
                using (SolidBrush hoodie = new SolidBrush(Color.FromArgb(34, 42, 58))) g.FillPath(hoodie, body);
                using (Pen cord = new Pen(Color.FromArgb(35, 205, 200), 2.2f)) { g.DrawLine(cord, cx - 7, cy + 26, cx - 8, cy + 42); g.DrawLine(cord, cx + 7, cy + 26, cx + 8, cy + 42); }
                using (Pen eye = new Pen(Color.FromArgb(38, 29, 31), 2.2f)) { g.DrawArc(eye, cx - 18, cy - 3, 13, 8, 195, 150); g.DrawArc(eye, cx + 5, cy - 3, 13, 8, 195, 150); }
                using (SolidBrush nose = new SolidBrush(Color.FromArgb(70, 42, 40))) g.FillEllipse(nose, cx - 3, cy + 6, 6, 4);
                using (GraphicsPath paw = RoundRect(cx - 48, cy + 21, 96, 24, 12))
                using (SolidBrush ledge = new SolidBrush(Color.FromArgb(36, 45, 62))) g.FillPath(ledge, paw);
                g.FillEllipse(fur, cx - 31, cy + 13, 23, 18); g.DrawEllipse(ink, cx - 31, cy + 13, 23, 18);
                g.FillEllipse(fur, cx + 8, cy + 13, 23, 18); g.DrawEllipse(ink, cx + 8, cy + 13, 23, 18);
            }
        }

        static void Paw(Graphics g, float cx, float cy, float r, Color c)
        {
            using (SolidBrush b = new SolidBrush(c))
            {
                g.FillEllipse(b, cx - r * 0.75f, cy - r * 0.2f, r * 1.5f, r * 1.25f);
                g.FillEllipse(b, cx - r * 1.25f, cy - r * 0.95f, r * 0.62f, r * 0.75f);
                g.FillEllipse(b, cx - r * 0.55f, cy - r * 1.45f, r * 0.62f, r * 0.75f);
                g.FillEllipse(b, cx + r * 0.0f, cy - r * 1.45f, r * 0.62f, r * 0.75f);
                g.FillEllipse(b, cx + r * 0.65f, cy - r * 0.95f, r * 0.62f, r * 0.75f);
            }
        }


    }
}
