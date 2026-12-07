using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using VapePetApp.Alive;

partial class VapePet
{
    void DrawAnimationProps(Graphics g)
    {
        AnimationPose pose = AnimationRenderPose;
        string prop = animationScheduler.CurrentProp;
        if (prop == null || pose.Prop <= .01f || me.Hidden || fsHidden) return;
        float d = U(1), alpha = Math.Clamp(pose.Prop, 0, 1);
        float ground = Ground + ZY(me.Z), x = me.X + me.Dir * U(18);
        int A(int value) => (int)(value * alpha);
        using var outline = new Pen(Color.FromArgb(A(220), 54, 48, 55), Math.Max(1, d * .65f));
        using var cream = new SolidBrush(Color.FromArgb(A(245), 244, 224, 192));
        using var accent = new SolidBrush(Color.FromArgb(A(245), 238, 145, 75));
        using var teal = new SolidBrush(Color.FromArgb(A(240), 82, 181, 184));
        outline.StartCap = LineCap.Round; outline.EndCap = LineCap.Round;
        switch (prop)
        {
            case "yarn":
            {
                float bx = x + me.Dir * MathF.Sin(tick * .15f) * 6*d;
                float by = ground - (4 + MathF.Abs(MathF.Sin(tick*.12f))*2)*d;
                g.DrawLine(outline, me.X + me.Dir*8*d, ground-18*d, bx, by);
                g.FillEllipse(accent, bx-5*d, by-5*d, 10*d, 10*d); g.DrawEllipse(outline, bx-5*d, by-5*d, 10*d, 10*d);
                g.DrawArc(outline, bx-3*d, by-3*d, 6*d, 5*d, 20, 250);
                g.DrawArc(outline, bx-4*d, by-d, 8*d, 4*d, 150, 220);
                break;
            }
            case "butterfly":
            {
                float bx = x + me.Dir*MathF.Sin(tick*.09f)*9*d, by = ground - (45 + MathF.Sin(tick*.13f)*9)*d;
                float wing = (3 + MathF.Abs(MathF.Sin(tick*.55f))*3)*d;
                g.FillEllipse(teal, bx-wing, by-wing*.7f, wing, wing*1.4f);
                g.FillEllipse(accent, bx, by-wing*.7f, wing, wing*1.4f);
                g.DrawLine(outline, bx, by-wing*.4f, bx, by+wing*.8f);
                break;
            }
            case "coffee":
            {
                float cy = ground - 22*d;
                g.FillRectangle(cream, x-4*d, cy, 8*d, 7*d); g.DrawRectangle(outline, x-4*d, cy, 8*d, 7*d);
                g.DrawArc(outline, x+2*d, cy+d, 5*d, 4*d, 270, 180);
                for (int i = -1; i <= 1; i++) g.DrawArc(outline, x+i*2*d-d, cy-6*d, 2*d, 5*d, 80, 180);
                break;
            }
            case "book":
            {
                float by = ground - 22*d;
                g.FillPolygon(cream, new[] { new PointF(x-11*d,by-5*d), new PointF(x,by-2*d), new PointF(x+11*d,by-5*d),
                    new PointF(x+10*d,by+6*d), new PointF(x,by+3*d), new PointF(x-10*d,by+6*d) });
                g.DrawLine(outline, x, by-2*d, x, by+4*d);
                g.DrawLine(outline, x-8*d, by-1*d, x-2*d, by+1*d); g.DrawLine(outline, x+2*d, by+1*d, x+8*d, by-1*d);
                break;
            }
            case "laptop":
            {
                float by = ground - 18*d;
                g.FillPolygon(teal, new[] { new PointF(x-9*d,by-10*d), new PointF(x+9*d,by-10*d),
                    new PointF(x+7*d,by+3*d), new PointF(x-7*d,by+3*d) });
                g.DrawPolygon(outline, new[] { new PointF(x-9*d,by-10*d), new PointF(x+9*d,by-10*d),
                    new PointF(x+7*d,by+3*d), new PointF(x-7*d,by+3*d) });
                g.FillPolygon(cream, new[] { new PointF(x-12*d,by+3*d), new PointF(x+12*d,by+3*d),
                    new PointF(x+8*d,by+6*d), new PointF(x-8*d,by+6*d) });
                g.FillEllipse(accent, x-d, by-6*d, 2*d, 2*d);
                break;
            }
            case "guitar":
            {
                float gy = ground - 26*d;
                GraphicsState state = g.Save();
                g.TranslateTransform(x, gy); g.RotateTransform(me.Dir * -22);
                g.FillEllipse(accent, -6*d, -4*d, 10*d, 12*d); g.DrawEllipse(outline, -6*d, -4*d, 10*d, 12*d);
                g.FillEllipse(cream, -3*d, -d, 3*d, 3*d);
                using (Pen neck = new Pen(Color.FromArgb(A(255), 137, 92, 62), 3*d)) g.DrawLine(neck, 0, 0, 12*d, -12*d);
                g.DrawLine(outline, -4*d, 4*d, 12*d, -12*d);
                g.Restore(state);
                break;
            }
        }
    }
}
