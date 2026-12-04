using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

partial class VapePet
{
    bool startupPetReaction;
    void TickStartupReaction()
    {
        if (startupPetReaction || tick < 45 || !LifeFree || fsHidden) return;
        startupPetReaction = true;
        if (rnd.Next(1000) < 15)
        {
            string[] surprises = { "guitar", "craft", "paint" };
            StartPetPose(surprises[rnd.Next(surprises.Length)], 135);
        }
        PetPhrase("startup");
    }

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
            case "guitar":
                g.FillEllipse(Brushes.Peru, x-6*d, y-12*d, 8*d, 7*d);
                using (Pen neck = new Pen(Color.Sienna, 2*d)) g.DrawLine(neck,x-d,y-8*d,x+7*d,y-16*d);
                break;
            case "craft":
                g.FillRectangle(Brushes.BurlyWood,x-7*d,y-5*d,14*d,5*d);
                using (Pen hammer = new Pen(Color.SlateGray, 2*d)) g.DrawLine(hammer,x,y-6*d,x+3*d,y-13*d);
                break;
            case "paint":
                g.FillRectangle(Brushes.LightSteelBlue,x-7*d,y-15*d,14*d,15*d);
                g.FillRectangle(Brushes.LightCoral,x-6*d,y-12*d,10*d,3*d);
                break;
            case "fan":
                g.FillPie(Brushes.MistyRose,x-6*d,y-18*d,12*d,12*d,185,165);
                break;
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
        if (cat != me || mode != 0 || pendingMode >= 0 || cat.Lying || dragging ||
            (musicT <= 0 && (!HasMusicSession || !mediaPlaying))) return;
        using var band = new Pen(Color.FromArgb(76, 57, 57), .75f);
        using var pad = new SolidBrush(Color.FromArgb(127, 91, 83));
        g.DrawArc(band, -5.8f, -24.9f, 12.4f, 10.2f, 185, 170);
        if (curView != 1) g.FillEllipse(pad, -6.35f, -20.25f, 1.8f, 3.2f);
        g.FillEllipse(pad, 5.7f, -20.25f, 1.8f, 3.2f);
    }

    long nextPetReminder;
    int reminderKind;
    static readonly string[] PetReminderTexts = { "Выпей воды", "Разомни спину", "Посмотри вдаль" };

    void TickPetReminder()
    {
        if (!petOptions.Reminders || fsHidden || tick % 30 != 0) return;
        long now = Environment.TickCount64;
        long interval = Math.Clamp(petOptions.ReminderMinutes, 1, 1440) * 60000L;
        if (nextPetReminder == 0) nextPetReminder = now + interval;
        if (now < nextPetReminder || !LifeFree || me.Hidden || sleeping || MenuOpen) return;
        Say(PetReminderTexts[reminderKind++ % PetReminderTexts.Length], me.X, CatTop(me) - U(2), 'K');
        nextPetReminder = now + interval;
    }

    void AddPetLifeSettings(ToolStripItemCollection items)
    {
        void Toggle(string label, bool enabled, Action<bool> set)
        {
            var item = new ToolStripMenuItem(label) { Checked = enabled, CheckOnClick = true };
            item.Click += delegate { set(item.Checked); SavePetOptions(); };
            MakeToggle(item);
            items.Add(item);
        }
        Toggle("Музыкальная жизнь", petOptions.MusicLife, value => petOptions.MusicLife = value);
        Toggle("Музыкальный наряд", petOptions.MusicOutfit, value => petOptions.MusicOutfit = value);
        Toggle("Реакция на звук · системный микс Windows", petOptions.MusicAudio, value => petOptions.MusicAudio = value);
        void Choices(string label, string[] options, int current, Action<int> set)
        {
            var menu = new ToolStripMenuItem(label);
            for (int i = 0; i < options.Length; i++)
            {
                int choice = i;
                var item = new ToolStripMenuItem(options[i]) { Checked = current == i };
                item.Click += delegate
                {
                    set(choice);
                    foreach (ToolStripMenuItem sibling in menu.DropDownItems) sibling.Checked = sibling == item;
                    SavePetOptions();
                };
                menu.DropDownItems.Add(item);
            }
            items.Add(menu);
        }
        Choices("Стиль музыки", new[] { "Авто", "Chill / Lo-fi", "Hip-hop / Rap", "Rock / Metal", "Electronic / Phonk", "Pop / Dance", "Jazz / Soul", "Ambient", "Neutral" },
            petOptions.MusicStyle is >= 0 and <= 8 ? petOptions.MusicStyle : 0, value => petOptions.MusicStyle = value);
        Choices("Активность музыки", new[] { "Спокойно", "Обычно", "Активно" },
            petOptions.MusicIntensity is >= 0 and <= 2 ? petOptions.MusicIntensity : 1, value => petOptions.MusicIntensity = value);
        Choices("Чувствительность к звуку", new[] { "Низкая", "Обычная", "Высокая" },
            petOptions.MusicSensitivity is >= 0 and <= 2 ? petOptions.MusicSensitivity : 1, value => petOptions.MusicSensitivity = value);
        Toggle("Погодные реакции", petOptions.WeatherReactions, value => petOptions.WeatherReactions = value);
        Toggle("Фразы", petOptions.Phrases, value => petOptions.Phrases = value);
        Toggle("Напоминания", petOptions.Reminders, value => { petOptions.Reminders = value; nextPetReminder = 0; });
        items.Add("Частота и болтливость…", null, delegate { AskPetFrequency(); });
    }

    void AskPetFrequency()
    {
        using var form = new Form { Text = "Живость кота", ClientSize = new Size(280, 164),
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            MinimizeBox = false, MaximizeBox = false, TopMost = true };
        var volume = new TrackBar { Minimum = 0, Maximum = 100, TickFrequency = 25,
            Value = Math.Clamp(petOptions.Talkativeness, 0, 100), Bounds = new Rectangle(12, 27, 252, 45) };
        var minutes = new NumericUpDown { Minimum = 1, Maximum = 1440,
            Value = Math.Clamp(petOptions.ReminderMinutes, 1, 1440), Bounds = new Rectangle(181, 82, 82, 25) };
        var ok = new Button { Text = "Сохранить", DialogResult = DialogResult.OK, Bounds = new Rectangle(166, 121, 97, 30) };
        form.Controls.Add(new Label { Text = "Болтливость", AutoSize = true, Location = new Point(12, 9) });
        form.Controls.Add(new Label { Text = "Напоминать раз в … мин", AutoSize = true, Location = new Point(12, 85) });
        form.Controls.AddRange(new Control[] { volume, minutes, ok }); form.AcceptButton = ok;
        if (form.ShowDialog() != DialogResult.OK) return;
        petOptions.Talkativeness = volume.Value;
        petOptions.ReminderMinutes = (int)minutes.Value;
        nextPetReminder = 0;
        SavePetOptions();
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
