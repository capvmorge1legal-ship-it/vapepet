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
        DrawWidgetShell(g, r, "⚡  Быстрые действия", Color.FromArgb(255, 157, 52));
        DrawQuickButton(g, new Rectangle(15, 49, 142, 48), "▣", "Скриншот", Color.FromArgb(62, 133, 226));
        DrawQuickButton(g, new Rectangle(173, 49, 142, 48), "●", "Записать экран", Color.FromArgb(229, 86, 70));
        DrawQuickButton(g, new Rectangle(15, 105, 142, 48), "✎", "Заметка", Color.FromArgb(147, 102, 220));
        DrawQuickButton(g, new Rectangle(173, 105, 142, 48), "◷", "Таймер", Color.FromArgb(35, 205, 200));
    }

    static void DrawQuickButton(Graphics g, Rectangle r, string glyph, string text, Color accent)
    {
        using (GraphicsPath p = RoundRect(r.X, r.Y, r.Width, r.Height, 12))
        using (LinearGradientBrush b = new LinearGradientBrush(r, Color.FromArgb(54, 47, 59, 79), Color.FromArgb(44, 24, 31, 45), 90f))
        {
            g.FillPath(b, p);
            using (Pen edge = new Pen(Color.FromArgb(100, accent), 1f)) g.DrawPath(edge, p);
        }
        using (Font fi = new Font("Segoe UI Symbol", 14f, FontStyle.Bold))
        using (Font ft = new Font("Segoe UI Semibold", 9.5f))
        using (SolidBrush ai = new SolidBrush(accent))
        using (SolidBrush tb = new SolidBrush(Color.White))
        {
            g.DrawString(glyph, fi, ai, r.X + 12, r.Y + 11);
            g.DrawString(text, ft, tb, new RectangleF(r.X + 40, r.Y + 8, r.Width - 48, r.Height - 10));
        }
    }

    void QuickActionClick(Point p)
    {
        if (p.Y >= 49 && p.Y < 97)
        {
            if (p.X < 165) QuickScreenshot(); else QuickRecord();
        }
        else if (p.Y >= 105 && p.Y < 153)
        {
            if (p.X < 165) QuickNote(); else AskTimer();
        }
    }
}
