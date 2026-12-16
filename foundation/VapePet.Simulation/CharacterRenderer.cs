using System.Diagnostics;

namespace VapePet.Simulation;

public sealed record CharacterRenderStyle(string Fur = "#8B8F98", string FurDark = "#555B64", string Eye = "#62C9B7",
    string Accent = "#D96C75", string Background = "#F4F1EA", string Skeleton = "#17202A")
{
    public (byte R, byte G, byte B) Color(string value) => Parse(value);
    public static (byte R, byte G, byte B) Parse(string value)
    {
        if (value.Length != 7 || value[0] != '#' || !uint.TryParse(value.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out uint rgb)) throw new InvalidDataException("Color must be #RRGGBB");
        return ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }
}

public sealed class CharacterRenderFrame
{
    private readonly byte[] pixels;
    public int Width { get; }
    public int Height { get; }
    public long RenderNanos { get; internal set; }
    public RigPose Pose { get; }
    public IReadOnlyList<AttachmentFrame> Attachments { get; }
    internal CharacterRenderFrame(int width, int height, byte[] pixels, RigPose pose, IReadOnlyList<AttachmentFrame> attachments)
    { Width=width;Height=height;this.pixels=pixels;Pose=pose;Attachments=attachments; }
    public (byte R,byte G,byte B,byte A) Pixel(int x,int y) { if(x<0||y<0||x>=Width||y>=Height)throw new ArgumentOutOfRangeException();int i=(y*Width+x)*4;return(pixels[i],pixels[i+1],pixels[i+2],pixels[i+3]); }
    public int CountNonBackgroundPixels((byte R,byte G,byte B) background) { int n=0;for(int i=0;i<pixels.Length;i+=4)if(pixels[i]!=background.R||pixels[i+1]!=background.G||pixels[i+2]!=background.B)n++;return n; }
    public void SavePng(string path) => PngEncoder.Write(path,Width,Height,pixels);
}

public sealed class CharacterRenderer
{
    private sealed class Canvas
    {
        public readonly int W,H; public readonly byte[] P;
        public Canvas(int w,int h,(byte R,byte G,byte B) c){W=w;H=h;P=new byte[w*h*4];for(int i=0;i<P.Length;i+=4){P[i]=c.R;P[i+1]=c.G;P[i+2]=c.B;P[i+3]=255;}}
        public void Set(int x,int y,(byte R,byte G,byte B) c){if((uint)x>=(uint)W||(uint)y>=(uint)H)return;int i=(y*W+x)*4;P[i]=c.R;P[i+1]=c.G;P[i+2]=c.B;P[i+3]=255;}
        public void Circle(RigPoint center,float radius,(byte R,byte G,byte B) c,bool fill=true)
        {
            int x0=Math.Max(0,(int)(center.X-radius-1)),x1=Math.Min(W-1,(int)(center.X+radius+1)),y0=Math.Max(0,(int)(center.Y-radius-1)),y1=Math.Min(H-1,(int)(center.Y+radius+1));
            float r2=radius*radius,inner=Math.Max(0,radius-1.5f);for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++){float d=(x-center.X)*(x-center.X)+(y-center.Y)*(y-center.Y);if(d<=r2&&(fill||d>=inner*inner))Set(x,y,c);}
        }
        public void Line(RigPoint a,RigPoint b,float width,(byte R,byte G,byte B) c)
        {
            float minX=Math.Min(a.X,b.X)-width,maxX=Math.Max(a.X,b.X)+width,minY=Math.Min(a.Y,b.Y)-width,maxY=Math.Max(a.Y,b.Y)+width;
            int x0=Math.Max(0,(int)minX),x1=Math.Min(W-1,(int)Math.Ceiling(maxX)),y0=Math.Max(0,(int)minY),y1=Math.Min(H-1,(int)Math.Ceiling(maxY));var ab=b-a;float len=ab.X*ab.X+ab.Y*ab.Y,r=width/2;
            for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++){var ap=new RigPoint(x-a.X,y-a.Y);float t=len==0?0:Math.Clamp((ap.X*ab.X+ap.Y*ab.Y)/len,0,1);var p=a+ab*t;if((x-p.X)*(x-p.X)+(y-p.Y)*(y-p.Y)<=r*r)Set(x,y,c);}
        }
        public void Rect(OrientedRect rect,(byte R,byte G,byte B) fill,(byte R,byte G,byte B) border)
        {
            var corners=rect.Corners();float minX=corners.Min(x=>x.X),maxX=corners.Max(x=>x.X),minY=corners.Min(x=>x.Y),maxY=corners.Max(x=>x.Y);
            int x0=Math.Max(0,(int)minX),x1=Math.Min(W-1,(int)Math.Ceiling(maxX)),y0=Math.Max(0,(int)minY),y1=Math.Min(H-1,(int)Math.Ceiling(maxY));
            for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++){var local=new RigPoint(x-rect.Center.X,y-rect.Center.Y).Rotate(-rect.Angle);if(Math.Abs(local.X)<=rect.Width/2&&Math.Abs(local.Y)<=rect.Height/2)Set(x,y,Math.Abs(local.X)>rect.Width/2-1.5f||Math.Abs(local.Y)>rect.Height/2-1.5f?border:fill);}
        }
    }

    public CharacterRenderFrame Render(RigPose pose,IReadOnlyList<AttachmentFrame>? attachments=null,CharacterRenderStyle? style=null,int width=640,int height=480,bool showSkeleton=false)
    {
        if(width is <64 or >4096||height is <64 or >4096)throw new InvalidDataException("Render dimensions invalid");style??=new();attachments??=[];
        var watch=Stopwatch.StartNew();var canvas=new Canvas(width,height,style.Color(style.Background));var fur=style.Color(style.Fur);var dark=style.Color(style.FurDark);var accent=style.Color(style.Accent);
        canvas.Line(new(40,390),new(width-40,390),2,dark);
        foreach(var item in attachments.Where(x=>x.Visible&&x.Depth<0))DrawAttachment(canvas,item,style);
        DrawRole(canvas,pose,"tail",14,dark);DrawRole(canvas,pose,"upper_limb",17,dark,"back");DrawRole(canvas,pose,"lower_limb",14,dark,"back");DrawRole(canvas,pose,"paw",16,dark,"back");
        var body=pose.Bone(RigBones.Body).WorldPosition;var spine=pose.Bone(RigBones.Spine).WorldPosition;var neck=pose.Bone(RigBones.Neck).WorldPosition;
        canvas.Line(body,spine,66,fur);canvas.Line(spine,neck,54,fur);canvas.Circle(body,31,fur);
        DrawRole(canvas,pose,"upper_limb",17,fur,"front");DrawRole(canvas,pose,"lower_limb",14,fur,"front");DrawRole(canvas,pose,"paw",17,fur,"front");
        var head=pose.Bone(RigBones.Head);canvas.Line(neck,head.WorldPosition,35,fur);canvas.Circle(head.WorldPosition,32,fur);
        DrawRole(canvas,pose,"ear",12,fur);canvas.Circle(pose.Point("ear_left"),9,fur);canvas.Circle(pose.Point("ear_right"),9,fur);
        var eye=style.Color(style.Eye);canvas.Circle(pose.Point("eye_left"),5,eye);canvas.Circle(pose.Point("eye_right"),5,eye);
        if(pose.LocalAngles.GetValueOrDefault("eyelid_left")>45){canvas.Line(pose.Point("eye_left")+new RigPoint(-6,0),pose.Point("eye_left")+new RigPoint(6,0),3,dark);canvas.Line(pose.Point("eye_right")+new RigPoint(-6,0),pose.Point("eye_right")+new RigPoint(6,0),3,dark);}
        canvas.Line(pose.Point("mouth")+new RigPoint(-6,0),pose.Point("mouth")+new RigPoint(6,0),Math.Max(2,2+pose.LocalAngles.GetValueOrDefault(RigBones.Mouth)/8),accent);
        foreach(var item in attachments.Where(x=>x.Visible&&x.Depth>=0))DrawAttachment(canvas,item,style);
        if(showSkeleton){var skeleton=style.Color(style.Skeleton);foreach(var bone in pose.Bones.Values){canvas.Line(bone.WorldPosition,bone.End,2,skeleton);canvas.Circle(bone.WorldPosition,3,accent);}foreach(var item in attachments.Where(x=>x.Visible)){var corners=item.Bounds.Corners();for(int i=0;i<4;i++)canvas.Line(corners[i],corners[(i+1)%4],1,accent);}}
        watch.Stop();return new(width,height,canvas.P,pose,attachments){RenderNanos=watch.ElapsedTicks*100};
    }
    private static void DrawRole(Canvas canvas,RigPose pose,string role,float width,(byte R,byte G,byte B) color,string? side=null)
    {
        foreach(var bone in pose.Bones.Values.Where(x=>x.Role==role||role=="paw"&&x.Role=="paw"))
        {
            bool isBack=bone.Id.Contains("back_",StringComparison.Ordinal)||bone.Id.Contains("left",StringComparison.Ordinal);if(side=="back"&&!isBack||side=="front"&&isBack)continue;
            canvas.Line(bone.WorldPosition,bone.End,width,color);canvas.Circle(bone.End,width*.48f,color);
        }
    }
    private static void DrawAttachment(Canvas canvas,AttachmentFrame item,CharacterRenderStyle style)
    {
        string color=item.AttachmentId switch{"headphones"=>"263238","glasses"=>"334455","hat"=>"7A4EAB","hoodie"=>"4D78A8","leather_jacket"=>"3B3130","guitar"=>"B86B35","cup"=>"E8E1D5","book"=>"4B7B6F","pencil"=>"D5A72E","fishing_rod"=>"76553B","binoculars"=>"384B45","pillow"=>"C891A6","game_controller"=>"555D83",_=>"888888"};
        canvas.Rect(item.Bounds,style.Color("#"+color),style.Color("#20242A"));
        if(item.AttachmentId=="headphones"){canvas.Line(item.WorldPosition+new RigPoint(-30,0),item.WorldPosition+new RigPoint(-30,28),7,style.Color("#20242A"));canvas.Line(item.WorldPosition+new RigPoint(30,0),item.WorldPosition+new RigPoint(30,28),7,style.Color("#20242A"));}
    }
    public CharacterRenderFrame RenderPhysics(PhysicsEngine physics, int width = 800, int height = 480)
    {
        if (width is < 64 or > 4096 || height is < 64 or > 4096 || !physics.Bounds.Valid) throw new InvalidDataException("Physics render dimensions invalid");
        var watch = Stopwatch.StartNew(); var style = new CharacterRenderStyle(); var canvas = new Canvas(width, height, style.Color(style.Background));
        float sx = width / (physics.Bounds.Right - physics.Bounds.Left), sy = height / (physics.Bounds.Bottom - physics.Bounds.Top);
        RigPoint Map(RigPoint p) => new((p.X - physics.Bounds.Left) * sx, (p.Y - physics.Bounds.Top) * sy);
        var dark = style.Color(style.FurDark); canvas.Line(Map(new(physics.Bounds.Left, physics.Bounds.Bottom)), Map(new(physics.Bounds.Right, physics.Bounds.Bottom)), 3, dark);
        foreach (var spring in physics.Springs.Values) canvas.Line(Map(physics.Bodies[spring.BodyA].Position), Map(physics.Bodies[spring.BodyB].Position), 2, style.Color("#7A4EAB"));
        foreach (var body in physics.Bodies.Values.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            var center = Map(body.Position); var color = style.Color(body.Kind switch { "yarn" => "#B86B35", "ball" => "#4D78A8", "skateboard" => "#555D83", _ => "#8B8F98" });
            if (body.Kind == "skateboard") canvas.Rect(new(center, body.Radius * 2.5f * sx, body.Radius * .55f * sy, 0), color, dark);
            else if (body.Kind == "box") canvas.Rect(new(center, body.Radius * 2 * sx, body.Radius * 2 * sy, 0), color, dark);
            else { canvas.Circle(center, body.Radius * Math.Min(sx, sy), color); canvas.Circle(center, body.Radius * .3f, dark, false); }
        }
        var pose = CharacterRigFactory.Create().Evaluate(); watch.Stop();
        return new(width, height, canvas.P, pose, []) { RenderNanos = watch.ElapsedTicks * 100 };
    }
    public CharacterRenderFrame Compose(IReadOnlyList<CharacterRenderFrame> frames,int columns,CharacterRenderStyle? style=null)
    {
        if(frames.Count==0||columns<1)throw new InvalidDataException("Contact sheet input invalid");int w=frames[0].Width,h=frames[0].Height;if(frames.Any(x=>x.Width!=w||x.Height!=h))throw new InvalidDataException("Mixed frame sizes");int rows=(frames.Count+columns-1)/columns;
        var output=new Canvas(w*columns,h*rows,(style??new()).Color((style??new()).Background));for(int i=0;i<frames.Count;i++)for(int y=0;y<h;y++)for(int x=0;x<w;x++){var p=frames[i].Pixel(x,y);output.Set((i%columns)*w+x,(i/columns)*h+y,(p.R,p.G,p.B));}
        return new(w*columns,h*rows,output.P,frames[^1].Pose,frames[^1].Attachments);
    }
}
