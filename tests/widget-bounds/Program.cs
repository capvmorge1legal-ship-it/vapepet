using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

static class Program
{
    const BindingFlags Members = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static object Call(object target, string name, params object[] args) => target.GetType().GetMethod(name, Members).Invoke(target, args);
    static void Set(object target, string name, object value) => target.GetType().GetField(name, Members).SetValue(target, value);
    static void Check(bool condition, string error) { if (!condition) throw new InvalidOperationException(error); }

    [STAThread]
    static void Main(string[] args)
    {
        bool before = args.Length > 1 && args[1] == "--before";
        string output = args.Length > 0 ? args[0] : Environment.CurrentDirectory;
        Directory.CreateDirectory(output);
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        using var pet = new VapePet(96, true);
        Set(pet, "uiPreviewData", false);
        Set(pet, "wxOk", true);
        Set(pet, "wxCode", 73);
        Set(pet, "wxTemp", -8f);
        Set(pet, "vpnName", "Happ");
        Set(pet, "vpnPrevState", "Happ");
        Set(pet, "widgetRowPosition", new Point(20, 20));
        Set(pet, "widgetRowPinned", true);
        Set(pet, "panelShow", true);
        if (!before)
        {
            Call(pet, "ResizeWidgets", 205);
            Set(pet, "musicFromBrowser", true);
            foreach (int logicalWidth in new[]{205, 240, 420})
            {
                Rectangle last = Rectangle.Empty;
                foreach (string method in new[]{"MusicPrevious", "MusicTransport", "MusicNext", "MusicProgress"})
                {
                    var r = (Rectangle)typeof(VapePet).GetMethod(method, Members).Invoke(null, new object[]{logicalWidth});
                    Check(new Rectangle(4,4,logicalWidth-8,78).Contains(r), method + ": clips card");
                    Check(!last.IntersectsWith(r), method + ": overlaps controls");
                    last = r;
                }
            }
        }
        var controlType = typeof(VapePet).GetNestedType("FloatingWidget", BindingFlags.NonPublic);
        var samples = new[]{("weather", "DrawWeatherFloat", 112), ("info", "DrawInfoFloat", 131), ("music", "DrawMusicFloat", before ? 66 : 82)};
        foreach (float scale in new[]{1f, 1.25f, 1.5f})
        {
            int padding = before ? 0 : 8;
            int width = (int)Math.Round(((before ? 240 : 205) + padding) * scale);
            using var sheet = new Bitmap(width * 2 + 36, (int)Math.Ceiling((326 + 3 * padding + 12) * scale) + 26);
            using var canvas = Graphics.FromImage(sheet);
            canvas.Clear(Color.FromArgb(34, 39, 45));
            for (int column = 0; column < 2; column++)
            {
                Set(pet, "wxCity", column == 0 ? "Йошкар-Ола" : "Петропавловск-Камчатский, длинное название");
                Set(pet, "geoLine", column == 0 ? "Казахстан" : "Финляндия, Хельсинки — длинное название");
                Set(pet, "mediaTitle", column == 0 ? "Короткий трек" : "Трек с длинным названием для проверки");
                Set(pet, "mediaArtist", "Исполнитель");
                int top = 12;
                foreach (var (id, method, height) in samples)
                {
                    var paint = (Action<Graphics, Rectangle>)typeof(VapePet).GetMethod(method, Members)
                        .CreateDelegate(typeof(Action<Graphics, Rectangle>), pet);
                    var size = new Size(240, height);
                    using var control = (Form)Activator.CreateInstance(controlType, new object[] {pet,id,size,size,Point.Empty,paint,(Action)(()=>{})});
                    int h = (int)Math.Round((height + padding) * scale);
                    using var bitmap = new Bitmap(width,h,PixelFormat.Format32bppPArgb);
                    if (before)
                    {
                        using var g = Graphics.FromImage(bitmap);
                        g.ScaleTransform(scale,scale);
                        if (control.Region != null) g.SetClip(control.Region, CombineMode.Replace);
                        Call(control,"PaintWidget",g);
                    }
                    else
                    {
                        using var layer = new Bitmap(width,h,PixelFormat.Format32bppPArgb);
                        Call(control,"PaintLayer",bitmap,layer,scale);
                        Check(control.Region == null, $"{id}: window region");
                        int gap = (int)Math.Round(4 * scale);
                        for (int y = 0; y < h; y++)
                            for (int x = 0; x < gap - 1; x++)
                                Check(bitmap.GetPixel(x,y).A == 0 && bitmap.GetPixel(width-1-x,y).A == 0, $"{id}: side padding");
                        for (int x = 0; x < width; x++)
                            for (int y = 0; y < gap - 1; y++)
                                Check(bitmap.GetPixel(x,y).A == 0 && bitmap.GetPixel(x,h-1-y).A == 0, $"{id}: top/bottom padding");
                        Check(bitmap.GetPixel(width/2,h/2).A == 255 &&
                              bitmap.GetPixel(gap,h/2).A > 0 && bitmap.GetPixel(width-1-gap,h/2).A > 0,
                              $"{id}: missing side border");
                        Set(pet,"showWidgetBounds",true);
                        Call(control,"PaintLayer",bitmap,layer,scale);
                        Set(pet,"showWidgetBounds",false);
                    }
                    canvas.DrawImageUnscaled(bitmap,12+column*(width+12),top);
                    top += h+(int)Math.Round(6*scale);
                }
            }
            sheet.Save(Path.Combine(output,$"widgets-{(before?"before":"after")}-{scale*100:0}.png"));
            Console.WriteLine($"{scale*100:0}%: {(before?"baseline":"margin and border tests passed")}");
        }
        if (!before)
        {
            Call(pet,"EnsureFloatingWidgets");
            Application.DoEvents();
            var status = typeof(VapePet).GetField("infoFloat",Members).GetValue(pet);
            Check((bool)Call(status,"PresentCard"),"UpdateLayeredWindow");
            Call(pet,"ResizeWidgets",275);
            Check((bool)Call(status,"PresentCard"),"Resize layered card");
            Call(pet,"DisposeFloatingWidgets");
        }
    }
}
