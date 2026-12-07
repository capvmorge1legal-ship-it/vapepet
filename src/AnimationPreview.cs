using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;
using VapePetApp.Alive;

partial class VapePet
{
    static AnimationContext PreviewAnimationContext(float phase = 0) => new(AlivePersonality.Balanced,
        AliveMode.Autonomous, new AliveEmotion(.8f, .65f, .6f, .6f), 2, false, false, phase, .35f);

    void RenderAnimationTile(Graphics g, Rectangle bounds, AnimationDefinition definition, int steps, float phase)
    {
        using (SolidBrush background = new SolidBrush(Color.FromArgb(22, 29, 41))) g.FillRectangle(background, bounds);
        GraphicsState state = g.Save();
        g.SetClip(bounds);
        g.TranslateTransform(bounds.X, bounds.Y);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        me.Lying = false;
        bool curl = definition.Id == "curl_up";
        Ground = curl ? 138 : 188; me.X = curl ? 100 : 110;
        me.Y = 0; me.Dir = 1; me.View = 0; me.Scale = 1;
        me.Sitting = false; me.Walking = false; me.Hidden = false;
        me.HappyT = 0; me.AngryT = 0; me.SweatT = 0; me.Shake = 0; me.BlinkT = 0;
        for (int i = 0; animationScheduler.Active && i < 1000; i++)
        {
            tick++;
            animationScheduler.Tick(PreviewAnimationContext());
        }
        AnimationOrigin source = definition.Category == AnimationCategory.Music ? AnimationOrigin.Music : AnimationOrigin.Manual;
        if (!animationScheduler.StartOffline(definition.Id, PreviewAnimationContext(phase), source))
            throw new InvalidOperationException("Preview animation start rejected: " + definition.Id);
        for (int i = 0; i < steps; i++)
        {
            tick++;
            animationScheduler.Tick(PreviewAnimationContext(phase + (i - steps + 1) * .11f));
        }
        float baseU = u;
        u *= 1.65f;
        try { DrawCat(g, me); DrawAnimationProps(g); }
        finally { u = baseU; }
        g.Restore(state);
        using Font font = new Font("Segoe UI", 11f, GraphicsUnit.Pixel);
        TextRenderer.DrawText(g, definition.Title, font, new Rectangle(bounds.X + 7, bounds.Y + 199, bounds.Width - 14, 34),
            Color.FromArgb(235, 239, 245), TextFormatFlags.HorizontalCenter | TextFormatFlags.Top |
            TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
        using Pen edge = new Pen(Color.FromArgb(48, 62, 80));
        g.DrawRectangle(edge, bounds);
    }

    public static int RenderAnimationPreview(string path)
    {
        try
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            using VapePet p = new VapePet(96f, preview: true);
            p.petOptions.AliveEnabled = true; p.petOptions.AlivePersistence = false;
            p.EnsureAliveBrain();
            const int tileW = 220, tileH = 240, columns = 5;
            AnimationDefinition[] items = AnimationCatalog.Items;
            int rows = (items.Length + columns - 1) / columns;
            using (Bitmap sheet = new Bitmap(columns * tileW, rows * tileH, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(sheet))
            using (SolidBrush background = new SolidBrush(Color.FromArgb(22, 29, 41)))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillRectangle(background, 0, 0, sheet.Width, sheet.Height);
                for (int i = 0; i < items.Length; i++)
                {
                    AnimationDefinition item = items[i];
                    int steps = Math.Max(5, item.Duration / 9) + item.Duration / 3;
                    p.RenderAnimationTile(g, new Rectangle(i % columns * tileW, i / columns * tileH, tileW, tileH), item, steps, .7f);
                }
                sheet.Save(path, ImageFormat.Png);
            }

            AnimationDefinition[] dances = items.Where(item => item.Category == AnimationCategory.Music).ToArray();
            string musicPath = Path.Combine(directory ?? "", "music-cycles.png");
            using (Bitmap music = new Bitmap(4 * tileW, dances.Length * tileH, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(music))
            using (SolidBrush background = new SolidBrush(Color.FromArgb(22, 29, 41)))
            {
                g.FillRectangle(background, 0, 0, music.Width, music.Height);
                for (int row = 0; row < dances.Length; row++)
                    for (int column = 0; column < 4; column++)
                    {
                        int steps = Math.Max(5, dances[row].Duration / 9) + 12;
                        p.RenderAnimationTile(g, new Rectangle(column * tileW, row * tileH, tileW, tileH), dances[row], steps,
                            column * MathF.PI / 2);
                    }
                music.Save(musicPath, ImageFormat.Png);
            }
            string manifest = Path.Combine(directory ?? "", "animation-catalog.json");
            File.WriteAllText(manifest, JsonSerializer.Serialize(new
            {
                schema = 1,
                implementation = "VapePet 4.1 ALIVE Evolution intermediate RC1",
                count = items.Length,
                autonomous = items.Count(item => item.Category != AnimationCategory.Music),
                music = dances.Length,
                liveVisualAcceptance = "NOT TESTED",
                evidence = new[] { Path.GetFileName(path), "music-cycles.png" },
                items = items.Select(item => new { item.Id, item.Title, category = item.Category.ToString(),
                    action = item.Action.ToString(), item.Duration, item.Priority, item.Cooldown, item.Prop })
            }, new JsonSerializerOptions { WriteIndented = true }));
            return File.Exists(path) && File.Exists(musicPath) && File.Exists(manifest) ? 0 : 3;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(path + ".error.txt", ex.ToString()); } catch { }
            return 1;
        }
    }

    internal static void CheckAnimationRendering(string parent)
    {
        string outputDirectory = Path.Combine(parent, "animation-render-" + Guid.NewGuid().ToString("N"));
        if (!Rc2Profile.SetUp(outputDirectory))
            throw new InvalidOperationException("Не удалось создать изолированный профиль теста рисунка");
        using var pet = new VapePet(96f, preview: true);
        pet.petOptions.AliveEnabled = true;
        pet.petOptions.AlivePersistence = false;
        pet.me.Hidden = false;
        pet.me.X = 110;
        pet.me.Dir = 1;
        pet.Ground = 188;
        pet.motionAlpha = .8f;
        pet.u *= 1.65f;
        using var image = new Bitmap(220, 240, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(image);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        AnimationScheduler scheduler = pet.animationScheduler;
        HashSet<string> frames = new();

        void DrawRun(string id, AnimationOrigin origin, bool acceptOffscreenFrame, bool offline = false)
        {
            bool started = offline ? scheduler.StartOffline(id, PreviewAnimationContext(), origin) :
                scheduler.Start(id, PreviewAnimationContext(), origin);
            if (!started) throw new InvalidOperationException("Отрисовка не запустилась: " + id);
            for (int i = 0; scheduler.Active && i < 1000; i++)
            {
                pet.tick++;
                scheduler.Tick(PreviewAnimationContext(i * .13f));
                AnimationRenderSample sample = scheduler.Sample(pet.motionAlpha);
                graphics.Clear(Color.Transparent);
                bool drawn = pet.DrawCat(graphics, pet.me);
                if (!drawn) throw new InvalidOperationException("Рабочий DrawCat не отрисовал кадр: " + id);
                pet.DrawAnimationProps(graphics);
                if (sample.Phase == AnimationPhase.Perform && i % 20 == 0)
                {
                    using var data = new MemoryStream();
                    image.Save(data, ImageFormat.Png);
                    frames.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data.ToArray())));
                }
                // Validate the same gate as the live path, after drawing into an in-memory bitmap.
                // Desktop presentation is only exercised by the live PushLayered call.
                pet.ConfirmAnimationPresentation(sample, drawn, acceptOffscreenFrame, visible: true);
            }
            if (scheduler.Active) throw new InvalidOperationException("Визуальный цикл превысил лимит");
        }

        DrawRun("groom_face", AnimationOrigin.Autonomous, acceptOffscreenFrame: false);
        if (scheduler.AutonomousCompleted != 0 || scheduler.Cancelled != 1)
            throw new InvalidOperationException("Отрисованный, но непереданный цикл записан как завершённый");
        DrawRun("groom_face", AnimationOrigin.Autonomous, acceptOffscreenFrame: true);
        if (scheduler.AutonomousCompleted != 1 || frames.Count < 3)
            throw new InvalidOperationException("Рабочий renderer не показал разные фазы умывания");

        long startedBeforeOffline = scheduler.Started;
        int historyBeforeOffline = scheduler.History().Length;
        DrawRun("yarn", AnimationOrigin.Manual, acceptOffscreenFrame: true, offline: true);
        if (scheduler.Started != startedBeforeOffline || scheduler.History().Length != historyBeforeOffline ||
            scheduler.ManualCompleted != 0 || scheduler.Cancelled != 1)
            throw new InvalidOperationException("Экспорт кадров изменил статистику анимаций");

        foreach (AnimationDefinition dance in AnimationCatalog.Items.Where(item => item.Category == AnimationCategory.Music))
        {
            frames.Clear();
            DrawRun(dance.Id, AnimationOrigin.Manual, acceptOffscreenFrame: true);
            if (frames.Count < 3) throw new InvalidOperationException("Студия рисует статичный танец: " + dance.Id);
        }
        if (scheduler.ManualCompleted != 8 || scheduler.MusicCycles != 0)
            throw new InvalidOperationException("Студия отправила результат в счётчик живой музыки");

        CheckCurlCancellation(pet, image, graphics, outputDirectory);
        CheckGaitCancellation(pet, image, graphics, outputDirectory);
        CheckUserOwnedDecisionPause(pet);

        pet.me.Hidden = true;
        if (pet.DrawCat(graphics, pet.me))
            throw new InvalidOperationException("DrawCat вернул видимый кадр для скрытого кота");
        foreach (AnimationOrigin origin in new[] { AnimationOrigin.Autonomous, AnimationOrigin.Manual, AnimationOrigin.Interaction })
        {
            long cancellations = scheduler.Stats(origin).Cancelled;
            scheduler.Start("groom_face", PreviewAnimationContext(), origin);
            pet.TickAlive();
            if (scheduler.Active || scheduler.Stats(origin).Cancelled != cancellations + 1)
                throw new InvalidOperationException("Скрытый кот продолжает анимацию " + origin);
        }
    }

    static void CheckCurlCancellation(VapePet pet, Bitmap image, Graphics graphics, string outputDirectory)
    {
        AnimationScheduler scheduler = pet.animationScheduler;
        AnimationContext context = PreviewAnimationContext();
        if (!scheduler.Start("curl_up", context, AnimationOrigin.Autonomous))
            throw new InvalidOperationException("Не запустилась проверка отмены клубка");
        for (int i = 0; i < 80; i++) scheduler.Tick(context);
        if (scheduler.Phase != AnimationPhase.Perform || scheduler.Sample(pet.motionAlpha).Pose.Curl != 1)
            throw new InvalidOperationException("Для проверки нужна середина визуального клубка");

        byte[] DrawSnapshot()
        {
            graphics.Clear(Color.Transparent);
            if (!pet.DrawCat(graphics, pet.me))
                throw new InvalidOperationException("DrawCat не нарисовал кадр отмены клубка");
            using var png = new MemoryStream();
            image.Save(png, ImageFormat.Png);
            return png.ToArray();
        }

        byte[] curled = DrawSnapshot();
        pet.me.Lying = true;
        byte[] legacy = DrawSnapshot();
        pet.me.Lying = false;
        if (!curled.AsSpan().SequenceEqual(legacy))
            throw new InvalidOperationException("Полный клубок отличается от исходной лежачей геометрии");

        AnimationRenderSample lastPresented = scheduler.Sample(pet.motionAlpha);
        pet.ConfirmAnimationPresentation(lastPresented, drewPlayer: true, presented: true, visible: true);
        pet.aliveVisualAction = AliveAction.Sleep;
        pet.aliveVisualRunId = scheduler.RunId;
        pet.sleeping = true;
        long cancelled = scheduler.Stats(AnimationOrigin.Autonomous).Cancelled;
        pet.ClearAliveMotion();
        if (!DrawSnapshot().AsSpan().SequenceEqual(curled))
            throw new InvalidOperationException("Первый кадр отмены клубка перескочил с показанной позы");

        using var proof = new Bitmap(6 * image.Width, image.Height, PixelFormat.Format32bppArgb);
        using var strip = Graphics.FromImage(proof);
        strip.Clear(Color.FromArgb(22, 29, 41));
        strip.DrawImageUnscaled(image, 0, 0);
        float previous = 1f;
        int column = 1;
        HashSet<string> changedFrames = new();
        for (int i = 0; i < 32 && scheduler.Active; i++)
        {
            scheduler.Tick(context);
            float amount = scheduler.Sample(pet.motionAlpha).Pose.Curl;
            if (amount > previous)
                throw new InvalidOperationException("Отмена клубка должна плавно уменьшать поворот");
            byte[] png = DrawSnapshot();
            if (amount > .2f && amount < .8f)
                changedFrames.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png)));
            if (i is 2 or 5 or 8 or 11)
                strip.DrawImageUnscaled(image, image.Width * column++, 0);
            previous = amount;
        }
        strip.DrawImageUnscaled(image, 5 * image.Width, 0);
        if (scheduler.Active || previous != 0 || changedFrames.Count < 3 || DrawSnapshot().AsSpan().SequenceEqual(curled) ||
            scheduler.Stats(AnimationOrigin.Autonomous).Cancelled != cancelled + 1)
            throw new InvalidOperationException("Промежуточные кадры не довели отмену клубка в исходную позу");

        proof.Save(Path.Combine(outputDirectory, "curl-cancellation.png"), ImageFormat.Png);
    }

    static void CheckGaitCancellation(VapePet pet, Bitmap image, Graphics graphics, string outputDirectory)
    {
        AnimationScheduler scheduler = pet.animationScheduler;
        using var proof = new Bitmap(6 * image.Width, 2 * image.Height, PixelFormat.Format32bppArgb);
        using var strip = Graphics.FromImage(proof);
        strip.Clear(Color.FromArgb(22, 29, 41));

        string Capture()
        {
            graphics.Clear(Color.Transparent);
            if (!pet.DrawCat(graphics, pet.me))
                throw new InvalidOperationException("DrawCat не нарисовал кадр остановки походки");
            using var png = new MemoryStream();
            image.Save(png, ImageFormat.Png);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png.ToArray()));
        }

        string[] actions = { "walk", "hop" };
        for (int row = 0; row < actions.Length; row++)
        {
            string id = actions[row];
            pet.me.Walking = true;
            if (!scheduler.Start(id, PreviewAnimationContext(), AnimationOrigin.Autonomous))
                throw new InvalidOperationException("Не запустилась проверка остановки: " + id);
            for (int i = 0; i < 36; i++)
            {
                pet.tick++;
                scheduler.Tick(PreviewAnimationContext() with { Walking = true, GaitTick = pet.tick });
            }
            AnimationRenderSample lastPresented = scheduler.Sample(pet.motionAlpha);
            if (scheduler.Phase != AnimationPhase.Perform || lastPresented.Pose.Gait != 1)
                throw new InvalidOperationException("Нужен кадр активной походки: " + id);
            string before = Capture();
            pet.ConfirmAnimationPresentation(lastPresented, drewPlayer: true, presented: true, visible: true);
            pet.aliveVisualAction = id == "walk" ? AliveAction.Walk : AliveAction.Explore;
            pet.aliveVisualRunId = scheduler.RunId;
            pet.ClearAliveMotion();
            if (pet.me.Walking || Capture() != before)
                throw new InvalidOperationException("Кадр остановки перескочил или кот продолжил путь: " + id);
            strip.DrawImageUnscaled(image, 0, row * image.Height);

            float previous = 1;
            var middleFrames = new HashSet<string>();
            int column = 1;
            for (int i = 0; i < 32 && scheduler.Active; i++)
            {
                pet.tick++;
                scheduler.Tick(PreviewAnimationContext());
                AnimationPose pose = scheduler.Sample(pet.motionAlpha).Pose;
                if (pose.Gait > previous || (pose.Gait > 0 && pose.GaitTick != lastPresented.Pose.GaitTick))
                    throw new InvalidOperationException("Остановка не затухает из показанной фазы: " + id);
                string pixels = Capture();
                if (pose.Gait > .15f && pose.Gait < .85f) middleFrames.Add(pixels);
                if (i is 1 or 3 or 5 or 7)
                    strip.DrawImageUnscaled(image, image.Width * column++, row * image.Height);
                previous = pose.Gait;
            }
            strip.DrawImageUnscaled(image, 5 * image.Width, row * image.Height);
            if (scheduler.Active || previous != 0 || middleFrames.Count < 3 || Capture() == before)
                throw new InvalidOperationException("В bitmap нет полного затухания походки: " + id);
        }

        pet.me.Walking = true;
        string legacyWalking = Capture();
        pet.me.Walking = false;
        if (Capture() == legacyWalking)
            throw new InvalidOperationException("Походка вне ALIVE перестала реагировать на штатный флаг Walking");

        proof.Save(Path.Combine(outputDirectory, "gait-cancellation.png"), ImageFormat.Png);
    }

    static void CheckUserOwnedDecisionPause(VapePet pet)
    {
        pet.aliveBrain = new AliveBrain(8175);
        var world = new AliveWorld(14, 18, false, false, false, false, false, false);
        pet.AdvanceAliveDecision(world, AliveMode.Autonomous, null);
        long steps = pet.aliveBrain.Steps;
        AliveDecision state = pet.aliveBrain.State;
        AliveEmotion emotion = pet.aliveBrain.Emotion;
        pet.aliveFeedback = AliveSignal.Positive;

        foreach (AnimationOrigin origin in new[] { AnimationOrigin.Manual, AnimationOrigin.Interaction })
        {
            if (!pet.animationScheduler.Start("groom_face", PreviewAnimationContext(), origin))
                throw new InvalidOperationException("Не удалось запустить пользовательский сценарий");
            for (int i = 0; i < 20; i++)
                pet.AdvanceAliveDecision(world with { Menu = true }, AliveMode.Autonomous, null);
            if (pet.aliveBrain.Steps != steps || pet.aliveBrain.State != state ||
                pet.aliveBrain.Emotion != emotion || pet.aliveFeedback != AliveSignal.Positive)
                throw new InvalidOperationException("Пользовательская анимация изменила решение или эмоции ALIVE");
            pet.animationScheduler.Cancel("конец проверки", countImmediately: true);
        }

        pet.AdvanceAliveDecision(world, AliveMode.Autonomous, null);
        if (pet.aliveBrain.Steps != steps + 1 || pet.aliveFeedback != AliveSignal.None)
            throw new InvalidOperationException("ALIVE не возобновился после пользовательской анимации");
    }
}
