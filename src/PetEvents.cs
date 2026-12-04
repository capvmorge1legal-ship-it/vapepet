using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;

partial class VapePet
{
    record PetEvent(string Name, string Condition, int Weight, int Duration);
    static readonly PetEvent[] PetEvents =
    {
        new("sled", "snow", 4, 110), new("board", "snow", 3, 110), new("snowman", "snow", 3, 160),
        new("snowball", "snow", 2, 70), new("angel", "snow", 2, 120), new("flakes", "snow", 2, 75),
        new("lounger", "sun", 3, 135), new("cocktail", "sun", 3, 95), new("cream", "sun", 2, 100),
        new("hose", "heat", 3, 105), new("tub", "heat", 3, 130), new("icecream", "heat", 3, 115), new("fan", "heat", 3, 100),
        new("puddle", "rain", 4, 90), new("boat", "rain", 3, 120), new("umbrella", "rain", 3, 120),
        new("umbrella", "storm", 5, 120), new("hat", "wind", 4, 95), new("against", "wind", 3, 90),
        new("look", "fog", 3, 90), new("torch", "fog", 4, 110), new("tea", "night", 3, 115)
    };
    PetEvent activePetEvent;
    int petEventAge, petPoseTime;
    string petPose;
    long nextPetEventAt;
    readonly Dictionary<string, long> eventCooldowns = new();
    float eventAim, petEventStartX;

    bool CanPlayPetEvent => LifeFree && !me.Hidden && !me.Lying && !me.Walking &&
        !me.Sitting && !sleeping && !MenuOpen && !fsHidden && coffeeT == 0 && yawnT == 0 && petPoseTime == 0;

    void TickPetEvents()
    {
        if (petPoseTime > 0) petPoseTime--;
        if (activePetEvent != null)
        {
            if (!CanPlayPetEvent || !petOptions.WeatherReactions || ++petEventAge >= activePetEvent.Duration)
                activePetEvent = null;
            else if (activePetEvent.Name is "sled" or "board" or "against")
            {
                float travel = activePetEvent.Name == "against" ? 9 : 26;
                float progress = petEventAge / (float)activePetEvent.Duration;
                me.X = me.TX = Math.Clamp(petEventStartX + me.Dir * U(travel) * progress,
                    U(12), Math.Max(U(12), Width - U(12)));
            }
            return;
        }
        if (tick % 15 != 0 || !petOptions.WeatherReactions || !WxActive || !CanPlayPetEvent || changingOutfit > 0) return;
        long now = Environment.TickCount64;
        if (now < nextPetEventAt) return;
        string category = WeatherPhraseCategory();
        var candidates = new List<PetEvent>();
        int weight = 0;
        foreach (var item in PetEvents)
            if (item.Condition == category && eventCooldowns.GetValueOrDefault(item.Name) <= now)
            {
                candidates.Add(item);
                weight += item.Weight;
            }
        if (weight == 0) return;
        int choice = rnd.Next(weight);
        foreach (var item in candidates)
        {
            choice -= item.Weight;
            if (choice >= 0) continue;
            activePetEvent = item;
            petEventAge = 0;
            petEventStartX = me.X;
            eventAim = Math.Clamp(PointToClient(System.Windows.Forms.Cursor.Position).X - me.X, -U(37), U(37));
            int min = Math.Clamp(petOptions.EventMinMinutes, 1, 120);
            int max = Math.Clamp(petOptions.EventMaxMinutes, min, 120);
            nextPetEventAt = now + rnd.Next(min, max + 1) * 60000L;
            eventCooldowns[item.Name] = nextPetEventAt;
            PetPhrase(category);
            break;
        }
    }

    void StartPetPose(string pose, int time)
    {
        activePetEvent = null;
        petPose = pose;
        petPoseTime = time;
    }

    void ApplyPetPose(Graphics g, Cat cat)
    {
        if (cat != me || mode != 0 || pendingMode >= 0) return;
        if (dragging)
        {
            g.RotateTransform((float)Math.Sin(tick * .33) * 8);
            return;
        }
        if (AliveEnabled && aliveVisualAction is VapePetApp.Alive.AliveAction.Stretch or VapePetApp.Alive.AliveAction.Groom)
        {
            float phase = (tick - (aliveNextDecisionTick - 30) + motionAlpha) / 30f;
            float activityMotion = MathF.Sin(Math.Clamp(phase, 0, 1) * MathF.PI);
            if (aliveVisualAction == VapePetApp.Alive.AliveAction.Stretch)
                g.ScaleTransform(1f - .04f * activityMotion, 1f + .11f * activityMotion);
            else
                g.RotateTransform(7 * activityMotion);
        }
        if (petPoseTime > 0)
        {
            if (petPose == "flip")
            {
                g.TranslateTransform(0, -13);
                g.RotateTransform((30 - petPoseTime) * 12);
                g.TranslateTransform(0, 13);
            }
            else if (petPose == "stretch") g.ScaleTransform(0.94f, 1f + .18f * (float)Math.Sin(petPoseTime * Math.PI / 35));
            else if (petPose == "fan") g.RotateTransform((float)Math.Sin(tick * .44) * 7);
            else if (petPose == "tired") g.RotateTransform(20 * (float)Math.Sin(petPoseTime * Math.PI / 65));
        }
        var motion = activePetEvent;
        if (motion == null) return;
        float t = (float)petEventAge / motion.Duration;
        float wave = (float)Math.Sin(t * Math.PI * 2);
        switch (motion.Name)
        {
            case "puddle": case "board": case "sled": g.TranslateTransform(0, -Math.Abs(wave) * 5); g.RotateTransform(wave * 10); break;
            case "angel": g.RotateTransform(wave * 48); break;
            case "lounger": case "tub": g.RotateTransform(-13); g.ScaleTransform(1.08f, .82f); break;
            case "against": g.RotateTransform(15 + wave * 6); break;
            default: g.RotateTransform(wave * 6); break;
        }
    }

    void DrawPetEvent(Graphics g)
    {
        if (activePetEvent == null || me.Hidden || fsHidden) return;
        float t = (float)petEventAge / activePetEvent.Duration;
        float swing = (float)Math.Sin(t * Math.PI * 2);
        PointF paw = Paw(me);
        float x = Math.Clamp(paw.X + U(8), U(12), Math.Max(U(12), Width - U(12)));
        float ground = Ground + ZY(me.Z);
        float d = U(1);
        using var ice = new SolidBrush(Color.FromArgb(190, 188, 226, 242));
        using var accent = new SolidBrush(Color.FromArgb(237, 177, 115));
        using var white = new SolidBrush(Color.FromArgb(240, 244, 246, 245));
        using var edge = new Pen(Color.FromArgb(183, 96, 71, 70), d * .7f);
        switch (activePetEvent.Name)
        {
            case "sled":
            case "board":
                using (Pen runner = new Pen(activePetEvent.Name == "sled" ? Color.Sienna : Color.Teal, d * 1.3f))
                    g.DrawArc(runner, me.X - 9*d, ground - 3*d, 18*d, 5*d, 0, 170);
                break;
            case "snowman":
                g.FillEllipse(white, x - 5*d, ground - 9*d, 10*d, 9*d);
                g.FillEllipse(white, x - 3.5f*d, ground - 14*d, 7*d, 7*d);
                g.FillEllipse(Brushes.Peru, x, ground - 11.5f*d, 3*d, 1.6f*d);
                break;
            case "snowball":
                g.FillEllipse(white, Math.Clamp(paw.X + eventAim*t, 0, Width - 3*d), paw.Y - d*(2 + 11*t*(1-t)), 3*d, 3*d);
                break;
            case "flakes":
            case "angel":
                for (int i = 0; i < 6; i++)
                    g.FillEllipse(white, x - (10-i*3)*d, ground - (6+13*((t+i*.13f)%1))*d, d, d);
                break;
            case "lounger":
                g.DrawLines(edge, new[] { new PointF(me.X-11*d,ground-9*d), new PointF(me.X-3*d,ground-2*d), new PointF(me.X+11*d,ground-2*d) });
                break;
            case "cocktail": case "tea": case "icecream": case "cream":
                g.FillPolygon(accent, new[] { new PointF(x-2*d,paw.Y), new PointF(x+2*d,paw.Y), new PointF(x+d,paw.Y+5*d), new PointF(x-d,paw.Y+5*d) });
                if (activePetEvent.Name == "icecream") g.FillEllipse(white, x-2*d,paw.Y-d*(3-t),4*d,d*(3-t));
                else g.DrawLine(edge,x+d,paw.Y,x+3*d,paw.Y-4*d);
                break;
            case "tub": case "puddle": case "boat":
                g.FillEllipse(ice, x-9*d,ground-(activePetEvent.Name=="tub"?6:2)*d,18*d,activePetEvent.Name=="tub"?7*d:3*d);
                if (activePetEvent.Name=="boat")
                    g.FillPolygon(white,new[] { new PointF(x-5*d+swing*d,ground-4*d),new PointF(x+4*d+swing*d,ground-4*d),new PointF(x+2*d,ground-d),new PointF(x-3*d,ground-d) });
                break;
            case "hose":
                g.DrawArc(edge,x-7*d,paw.Y-2*d,9*d,10*d,270,190);
                for(int i=0;i<6;i++) g.FillEllipse(ice,x+i*d,paw.Y-(1+i*.7f+swing)*d,1.3f*d,1.3f*d);
                break;
            case "fan":
                g.FillPie(accent, x - 5*d, paw.Y - 7*d, 10*d, 10*d, 180+swing*24, 160);
                break;
            case "hat":
                g.FillEllipse(accent, x + swing*5*d,paw.Y-9*d-6*d*Math.Abs(swing),5*d,3*d);
                break;
            case "torch":
                g.FillPolygon(accent, new[] { new PointF(x,paw.Y),new PointF(x+11*d,paw.Y-5*d),new PointF(x+11*d,paw.Y+4*d) });
                break;
        }
    }
}
