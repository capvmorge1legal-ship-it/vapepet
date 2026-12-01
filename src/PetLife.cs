using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

partial class VapePet
{
    string Holiday(DateTime date)
    {
        if (DateTime.TryParseExact(petOptions.Birthday, "dd.MM", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var birthday) && birthday.Month == date.Month && birthday.Day == date.Day) return "birthday";
        if ((date.Month == 12 && date.Day >= 29) || (date.Month == 1 && date.Day <= 2)) return "newyear";
        if (date.Month == 2 && date.Day == 23 || date.Month == 3 && date.Day == 8) return "holiday";
        return date.Month == 10 && date.Day == 31 ? "halloween" : null;
    }

    void TickHoliday()
    {
        if (!LifeFree || fsHidden) return;
        string holiday = Holiday(Now);
        if (holiday != null && Once("life-" + holiday))
        {
            StartPetPose(holiday, 175);
            PetPhrase("holiday");
        }
    }

    void DrawPetLifeProps(Graphics g)
    {
        if (petPoseTime <= 0 || !LifeFree || me.Hidden || fsHidden) return;
        float d = U(1), y = Ground + ZY(me.Z);
        float x = Math.Clamp(me.X + me.Dir * U(20), U(9), Math.Max(U(9), Width - U(9)));
        switch (petPose)
        {
            case "birthday":
                g.FillRectangle(Brushes.Peru, x - 5*d, y - 5*d, 10*d, 5*d);
                g.FillRectangle(Brushes.MistyRose, x - 5*d, y - 6*d, 10*d, 2*d);
                g.FillRectangle(Brushes.White, x, y - 11*d, d, 5*d);
                g.FillEllipse(Brushes.Gold, x-.5f*d, y-13*d, 2*d, 3*d);
                break;
            case "newyear":
                g.FillPolygon(Brushes.DarkSeaGreen, new[] { new PointF(x,y-20*d), new PointF(x-8*d,y-2*d), new PointF(x+8*d,y-2*d) });
                for (int i=0;i<4;i++) g.FillEllipse(i%2==0?Brushes.Gold:Brushes.IndianRed,x+(i%2==0?-1:1)*i*d,y-(6+3*i)*d,2*d,2*d);
                using (Pen cap = new Pen(Color.IndianRed, 2*d)) g.DrawArc(cap,me.X-5*d,CatTop(me)-4*d,10*d,6*d,180,180);
                break;
            case "holiday":
                g.FillRectangle(Brushes.IndianRed,x-4*d,y-8*d,8*d,8*d);
                g.FillRectangle(Brushes.Gold,x-d,y-8*d,2*d,8*d);
                break;
            case "halloween":
                g.FillEllipse(Brushes.Peru,x-6*d,y-8*d,12*d,8*d);
                g.FillEllipse(Brushes.Gold,x-3*d,y-6*d,2*d,2*d);
                g.FillEllipse(Brushes.Gold,x+d,y-6*d,2*d,2*d);
                break;
        }
    }

    [DllImport("kernel32.dll")]
    static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    ulong previousSystemIdle, previousSystemTotal;
    long nextSystemReaction;

    void TickSystemReaction()
    {
        if (tick % 150 != 0 || !LifeFree || fsHidden || activePetEvent != null) return;
        bool measured = GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
        ulong total = kernel + user;
        double usage = measured && previousSystemTotal != 0 && total > previousSystemTotal && idle >= previousSystemIdle
            ? 100 * (1 - (idle - previousSystemIdle) / (double)(total - previousSystemTotal)) : 0;
        previousSystemTotal = total; previousSystemIdle = idle;
        long now = Environment.TickCount64;
        if (now < nextSystemReaction) return;
        var power = SystemInformation.PowerStatus;
        if (power.PowerLineStatus == PowerLineStatus.Offline && power.BatteryLifePercent >= 0 &&
            power.BatteryLifePercent <= Math.Clamp(petOptions.LowBatteryPercent, 1, 100) / 100f)
        {
            StartPetPose("tired", 65);
            PetPhrase("motivation", "Даже у батарейки кончаются силы.");
        }
        else if (usage >= Math.Clamp(petOptions.HighCpuPercent, 1, 100))
        {
            me.SweatT = 80;
            StartPetPose("fan", 80);
            PetPhrase("heat");
        }
        else return;
        nextSystemReaction = now + 5 * 60000;
    }

    void TickMusicReaction()
    {
        if (!HasMusicSession || !mediaPlaying || !LifeFree || fsHidden || tick % (30 * 20) != 0) return;
        if (rnd.Next(3) == 0 && !string.IsNullOrWhiteSpace(mediaTitle)) PetPhrase("music", "Сейчас играет «" + mediaTitle + "»");
        else PetPhrase("music");
    }

    void DrawPetHeadphones(Graphics g, Cat cat)
    {
        if (cat != me || !HasMusicSession || !mediaPlaying || mode != 0 || cat.Lying || dragging) return;
        using var band = new Pen(Color.FromArgb(95, 78, 118), .9f);
        using var pad = new SolidBrush(Color.FromArgb(118, 104, 151));
        g.DrawArc(band, -6.9f, -23.6f, 13.8f, 12f, 188, 165);
        g.FillEllipse(pad, -7.5f,-18.5f,3.2f,5.3f);
        g.FillEllipse(pad, 4.3f,-18.5f,3.2f,5.3f);
    }

    void AskPetBirthday()
    {
        using var form = new Form { Text = "День рождения", ClientSize = new Size(250, 98),
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            MinimizeBox = false, MaximizeBox = false, TopMost = true };
        var entry = new TextBox { Text = petOptions.Birthday, Location = new Point(12, 31), Width = 226 };
        form.Controls.Add(new Label { Text = "ДД.ММ · пусто — отключить", AutoSize = true, Location = new Point(12, 9) });
        var ok = new Button { Text = "Сохранить", DialogResult = DialogResult.OK, Location = new Point(148, 63), Width = 90 };
        form.Controls.Add(entry); form.Controls.Add(ok); form.AcceptButton = ok;
        if (form.ShowDialog() != DialogResult.OK) return;
        string value = entry.Text.Trim();
        if (value.Length > 0 && !DateTime.TryParseExact(value, "dd.MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return;
        petOptions.Birthday = value;
        SavePetOptions();
    }
}
