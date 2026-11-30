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
        Rectangle a = new Rectangle(15, 48, 116, 68);
        Rectangle b = new Rectangle(149, 48, 116, 68);
        Rectangle c = new Rectangle(15, 132, 116, 68);
        Rectangle d = new Rectangle(149, 132, 116, 68);
        DrawQuickButton(g, a, "screenshot", "Скриншот", Color.FromArgb(216, 224, 238));
        DrawQuickButton(g, b, "record", "Записать\nэкран", Color.FromArgb(232, 93, 76));
        DrawQuickButton(g, c, "note", "Заметка", Color.FromArgb(216, 224, 238));
        DrawQuickButton(g, d, "timer", "Таймер", Color.FromArgb(216, 224, 238));
    }

    static void DrawQuickButton(Graphics g, Rectangle r, string kind, string text, Color accent)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using (GraphicsPath p = RoundRect(r.X, r.Y, r.Width, r.Height, 12))
        {
            using (LinearGradientBrush b = new LinearGradientBrush(r, Color.FromArgb(63, 55, 66, 86), Color.FromArgb(47, 31, 39, 55), 90f)) g.FillPath(b, p);
            using (Pen edge = new Pen(Color.FromArgb(92, accent), 1f)) g.DrawPath(edge, p);
        }
        float cx=r.X+r.Width/2f, cy=r.Y+23;
        using(Pen pen=new Pen(accent,2.2f))
        using(SolidBrush br=new SolidBrush(accent))
        {
            pen.StartCap=pen.EndCap=LineCap.Round; pen.LineJoin=LineJoin.Round;
            if(kind=="screenshot")
            {
                g.DrawRectangle(pen,cx-10,cy-7,20,14);
                g.DrawEllipse(pen,cx-4,cy-4,8,8);
                g.DrawLine(pen,cx-14,cy-7,cx-14,cy-1); g.DrawLine(pen,cx-14,cy-7,cx-8,cy-7);
                g.DrawLine(pen,cx+14,cy+7,cx+14,cy+1); g.DrawLine(pen,cx+14,cy+7,cx+8,cy+7);
            }
            else if(kind=="record")
            {
                g.DrawEllipse(pen,cx-10,cy-10,20,20); g.FillEllipse(br,cx-5,cy-5,10,10);
            }
            else if(kind=="note")
            {
                g.DrawRectangle(pen,cx-9,cy-10,18,20);
                g.DrawLine(pen,cx-5,cy-4,cx+5,cy-4); g.DrawLine(pen,cx-5,cy+1,cx+3,cy+1);
                g.DrawLine(pen,cx+4,cy+8,cx+10,cy+2);
            }
            else if(kind=="timer")
            {
                g.DrawEllipse(pen,cx-10,cy-9,20,20); g.DrawLine(pen,cx,cy+1,cx,cy-5); g.DrawLine(pen,cx,cy+1,cx+5,cy+1);
                g.DrawLine(pen,cx-4,cy-13,cx+4,cy-13);
            }
        }
        using(Font ft=new Font("Segoe UI Semibold",11.5f,FontStyle.Regular,GraphicsUnit.Pixel))
        using(SolidBrush tb=new SolidBrush(Color.FromArgb(244,247,251)))
        using(StringFormat sf=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center})
            g.DrawString(text,ft,tb,new RectangleF(r.X+6,r.Y+40,r.Width-12,r.Height-42),sf);
    }

    void QuickActionClick(Point p)
    {
        if (p.Y >= 48 && p.Y < 116)
        {
            if (p.X < 140) QuickScreenshot(); else QuickRecord();
        }
        else if (p.Y >= 132 && p.Y < 200)
        {
            if (p.X < 140) QuickNote(); else AskTimer();
        }
    }
}
