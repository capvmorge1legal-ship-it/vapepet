using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

partial class VapePet
{
    void QuickScreenshot()
    {
        try
        {
            Rectangle vr = SystemInformation.VirtualScreen;
            using (Bitmap bmp = new Bitmap(vr.Width, vr.Height, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(vr.Left, vr.Top, 0, 0, vr.Size);
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "VapePet");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "VapePet-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".png");
                bmp.Save(file, ImageFormat.Png);
                ShellOpen(dir);
                LifeSay("Скриншот готов!");
            }
        }
        catch (Exception ex) { GuardLog("скриншот", ex); }
    }

    void QuickRecord()
    {
        try { ShellOpen("ms-gamebar:"); }
        catch (Exception ex) { GuardLog("запись экрана", ex); }
    }

    void QuickNote()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe") { UseShellExecute = true }); }
        catch (Exception ex) { GuardLog("заметка", ex); }
    }

    void DrawQuickFloat(Graphics g, Rectangle r)
    {
        DrawWidgetShell(g, r, "Быстрые действия", Color.FromArgb(255, 157, 52));
        DrawQuickButton(g, new Rectangle(13, 43, 132, 42), "▣", "Скриншот", Color.FromArgb(72, 142, 230));
        DrawQuickButton(g, new Rectangle(155, 43, 132, 42), "●", "Записать", Color.FromArgb(229, 91, 77));
        DrawQuickButton(g, new Rectangle(13, 94, 132, 42), "✎", "Заметка", Color.FromArgb(148, 105, 218));
        DrawQuickButton(g, new Rectangle(155, 94, 132, 42), "◷", "Таймер", Color.FromArgb(49, 194, 190));
    }

    static void DrawQuickButton(Graphics g, Rectangle r, string glyph, string text, Color accent)
    {
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using (GraphicsPath p = RoundRect(r.X, r.Y, r.Width, r.Height, 10))
        {
            using (SolidBrush b = new SolidBrush(Color.FromArgb(42, 62, 77, 101))) g.FillPath(b, p);
            using (Pen edge = new Pen(Color.FromArgb(78, accent), 1f)) g.DrawPath(edge, p);
        }
        using (Font fi = new Font("Segoe UI Symbol", 14f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font ft = new Font("Segoe UI Semibold", 11f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (SolidBrush ai = new SolidBrush(accent))
        using (SolidBrush tb = new SolidBrush(Color.FromArgb(242, 246, 250)))
        {
            g.DrawString(glyph, fi, ai, r.X + 12, r.Y + 12);
            g.DrawString(text, ft, tb, r.X + 39, r.Y + 13);
        }
    }

    void QuickActionClick(Point p)
    {
        if (p.Y >= 43 && p.Y < 85)
        {
            if (p.X < 150) QuickScreenshot(); else QuickRecord();
        }
        else if (p.Y >= 94 && p.Y < 136)
        {
            if (p.X < 150) QuickNote(); else AskTimer();
        }
    }
}
