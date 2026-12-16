using System;
using System.Collections.Generic;
using System.Linq;

namespace VapePetApp.Alive;

internal enum AnimationCategory { Daily, Movement, Play, Emotion, Music, Special }
internal enum AnimationPhase { Idle, Prepare, Perform, Finish, Recovery }
internal enum AnimationOrigin { Autonomous, Manual, Music, Interaction }
internal enum AnimationOutcome { None, Completed, Cancelled, Skipped }

internal sealed record AnimationDefinition(string Id, string Title, AnimationCategory Category,
    AliveAction Action, int Duration, int Priority, int Cooldown, float MinEnergy = 0,
    float MaxEnergy = 1, string Prop = null);

internal readonly record struct AnimationContext(AlivePersonality Personality, AliveMode Mode,
    AliveEmotion Emotion, int Activity, bool Working, bool Night, float ExternalPhase = 0,
    float Accent = 0, float Preference = 0, bool Walking = false, float GaitTick = 0);

// Additive offsets keep the original cat, outfit and music renderer intact.
internal readonly record struct AnimationPose(float BodyX = 0, float BodyY = 0, float Rotation = 0,
    float ScaleX = 0, float ScaleY = 0, float HeadX = 0, float HeadY = 0, float HeadRotation = 0,
    float ArmL = 0, float ArmR = 0, float LegL = 0, float LegR = 0, float Step = 0,
    float Bob = 0, float Sway = 0, float Tail = 0, float Ear = 0, float Look = 0,
    float Blink = 0, float Prop = 0, int Expression = 0, int Mouth = 0, float Curl = 0,
    float Gait = 0, float GaitTick = 0)
{
    public static AnimationPose Lerp(AnimationPose a, AnimationPose b, float t) => new(
        float.Lerp(a.BodyX, b.BodyX, t), float.Lerp(a.BodyY, b.BodyY, t), float.Lerp(a.Rotation, b.Rotation, t),
        float.Lerp(a.ScaleX, b.ScaleX, t), float.Lerp(a.ScaleY, b.ScaleY, t), float.Lerp(a.HeadX, b.HeadX, t),
        float.Lerp(a.HeadY, b.HeadY, t), float.Lerp(a.HeadRotation, b.HeadRotation, t),
        float.Lerp(a.ArmL, b.ArmL, t), float.Lerp(a.ArmR, b.ArmR, t), float.Lerp(a.LegL, b.LegL, t),
        float.Lerp(a.LegR, b.LegR, t), float.Lerp(a.Step, b.Step, t), float.Lerp(a.Bob, b.Bob, t),
        float.Lerp(a.Sway, b.Sway, t), float.Lerp(a.Tail, b.Tail, t), float.Lerp(a.Ear, b.Ear, t),
        float.Lerp(a.Look, b.Look, t), float.Lerp(a.Blink, b.Blink, t), float.Lerp(a.Prop, b.Prop, t),
        t < .5 ? a.Expression : b.Expression, t < .5 ? a.Mouth : b.Mouth, float.Lerp(a.Curl, b.Curl, t),
        float.Lerp(a.Gait, b.Gait, t), a.Gait == 0 ? b.GaitTick : b.Gait == 0 || a.GaitTick == b.GaitTick ? a.GaitTick : float.Lerp(a.GaitTick, b.GaitTick, t));

    public static AnimationPose Scale(AnimationPose a, float k) => new(a.BodyX*k, a.BodyY*k, a.Rotation*k,
        a.ScaleX*k, a.ScaleY*k, a.HeadX*k, a.HeadY*k, a.HeadRotation*k, a.ArmL*k, a.ArmR*k,
        a.LegL*k, a.LegR*k, a.Step*k, a.Bob*k, a.Sway*k, a.Tail*k, a.Ear*k, a.Look*k,
        a.Blink*k, a.Prop*k, a.Expression, a.Mouth, a.Curl*k, a.Gait*k, a.GaitTick);
}

internal sealed record AnimationEvent(long Tick, string Kind, string Id, AnimationOrigin Origin, string Reason);

internal readonly record struct AnimationRenderSample(long RunId, int Age, AnimationPhase Phase, AnimationPose Pose);
internal readonly record struct AnimationCompletion(long RunId, AliveAction Action);

internal static class AnimationCatalog
{
    public static readonly AnimationDefinition[] Items =
    {
        new("groom_face", "Умывание мордочки", AnimationCategory.Daily, AliveAction.Groom, 120, 20, 90),
        new("ear_scratch", "Почёсывание уха", AnimationCategory.Daily, AliveAction.Groom, 105, 20, 100),
        new("paw_lick", "Облизывание лапы", AnimationCategory.Daily, AliveAction.Groom, 110, 20, 100),
        new("full_stretch", "Потягивание всем телом", AnimationCategory.Daily, AliveAction.Stretch, 90, 25, 75),
        new("yawn", "Зевание", AnimationCategory.Daily, AliveAction.Sleep, 85, 25, 100, 0, .72f),
        new("look_around", "Моргнуть и осмотреться", AnimationCategory.Daily, AliveAction.Explore, 95, 20, 60),
        new("knead", "Разминание передних лап", AnimationCategory.Daily, AliveAction.Rest, 125, 15, 110),
        new("shake_fur", "Встряхивание шерсти", AnimationCategory.Daily, AliveAction.Stretch, 85, 25, 140, .35f),
        new("tail_play", "Движения хвостом", AnimationCategory.Daily, AliveAction.Rest, 115, 15, 85),
        new("curl_up", "Сворачивание клубком", AnimationCategory.Daily, AliveAction.Sleep, 300, 20, 60),
        new("walk", "Обычная прогулка", AnimationCategory.Movement, AliveAction.Walk, 150, 20, 35),
        new("hop", "Прыжок", AnimationCategory.Movement, AliveAction.Explore, 85, 25, 125, .5f),
        new("yarn", "Игра с клубком", AnimationCategory.Play, AliveAction.Explore, 155, 20, 150, .3f, 1, "yarn"),
        new("butterfly", "Ловля бабочки", AnimationCategory.Play, AliveAction.Explore, 145, 20, 170, .42f, 1, "butterfly"),
        new("joy", "Радость", AnimationCategory.Emotion, AliveAction.Rest, 95, 30, 100, .3f),
        new("surprise", "Удивление", AnimationCategory.Emotion, AliveAction.Explore, 75, 30, 120),
        new("purr", "Довольное мурлыканье", AnimationCategory.Emotion, AliveAction.Rest, 140, 15, 90),
        new("curious", "Любопытство", AnimationCategory.Emotion, AliveAction.Explore, 105, 20, 75),
        new("coffee", "Пьёт кофе", AnimationCategory.Special, AliveAction.Rest, 160, 15, 240, 0, .8f, "coffee"),
        new("book", "Читает книгу", AnimationCategory.Special, AliveAction.Rest, 210, 15, 260, 0, .78f, "book"),
        new("laptop", "Работает за ноутбуком", AnimationCategory.Special, AliveAction.Rest, 210, 15, 260, .25f, 1, "laptop"),
        new("dance_chill", "Спокойный Lo-fi", AnimationCategory.Music, AliveAction.Rest, 180, 40, 0),
        new("dance_hiphop", "Хип-хоп", AnimationCategory.Music, AliveAction.Rest, 150, 40, 0, .25f),
        new("dance_rock", "Воздушная гитара", AnimationCategory.Music, AliveAction.Rest, 150, 40, 0, .4f, 1, "guitar"),
        new("dance_techno", "Техно-танец", AnimationCategory.Music, AliveAction.Rest, 150, 40, 0, .3f),
        new("dance_disco", "Диско", AnimationCategory.Music, AliveAction.Rest, 160, 40, 0, .3f),
        new("dance_jazz", "Джазовое покачивание", AnimationCategory.Music, AliveAction.Rest, 190, 40, 0),
        new("dance_ambient", "Ambient-движение", AnimationCategory.Music, AliveAction.Rest, 220, 40, 0),
        new("dance_neutral", "Мягкий музыкальный ритм", AnimationCategory.Music, AliveAction.Rest, 180, 40, 0)
    };

    public static AnimationDefinition Find(string id) => Items.FirstOrDefault(item => item.Id == id);
    public static string MusicId(int style) => style switch
    {
        1 => "dance_chill", 2 => "dance_hiphop", 3 => "dance_rock", 4 => "dance_techno",
        5 => "dance_disco", 6 => "dance_jazz", 7 => "dance_ambient", _ => "dance_neutral"
    };

    public static AnimationPose Evaluate(string id, float t, float phase, float accent, long tick)
    {
        t = Math.Clamp(t, 0, 1);
        float w = MathF.Sin(t * MathF.Tau), w2 = MathF.Sin(t * MathF.Tau * 2);
        float w4 = MathF.Sin(t * MathF.Tau * 4), pulse = MathF.Abs(MathF.Sin(t * MathF.Tau * 2));
        float music = MathF.Sin(phase), cross = MathF.Cos(phase), beat = Math.Clamp(accent, 0, 1);
        AnimationPose p = id switch
        {
            "groom_face" => new(HeadY: 4 + 2*w, HeadRotation: 8*w, ArmR: -128 + 22*w4,
                ArmL: -18, Blink: w > .82f ? 1 : 0, Tail: .7f*w, Mouth: 2),
            "ear_scratch" => new(HeadRotation: -13 + 3*w2, HeadY: 3, ArmR: -145 + 17*w4,
                Ear: 2.5f*w4, Rotation: -2, Tail: w),
            "paw_lick" => new(HeadY: 12 + 2*w2, HeadRotation: 18, ArmR: -112 + 7*w2,
                Blink: .65f, Mouth: w2 > 0 ? 2 : 0, Tail: .6f*w),
            "full_stretch" => new(BodyY: -4, ScaleX: -.11f, ScaleY: .18f, HeadY: -7,
                ArmL: -38, ArmR: 38, LegL: .5f, LegR: .5f, Tail: 2.5f, Blink: .4f),
            "yawn" => new(BodyY: 2*pulse, ScaleX: .035f*pulse, ScaleY: -.035f*pulse,
                HeadY: 5*pulse, HeadRotation: -9*pulse, Blink: pulse, Mouth: 3, Ear: pulse),
            "look_around" => new(HeadX: 2*w, HeadRotation: 18*w, Look: 2.5f*w,
                Blink: t is > .12f and < .19f or > .62f and < .69f ? 1 : 0, Ear: 1.5f*w2, Tail: .8f*w),
            "knead" => new(BodyY: 2 + 1.5f*w2, ScaleY: -.06f, HeadY: 8, HeadRotation: 5*w,
                ArmL: -67 + 23*w2, ArmR: -67 - 23*w2, Expression: 1, Blink: .35f, Tail: w),
            "shake_fur" => new(Rotation: 7*MathF.Sin(t*MathF.Tau*7), ScaleX: .045f*w4,
                HeadRotation: -8*MathF.Sin(t*MathF.Tau*7), Tail: 3*w4, Ear: 3*w4, Mouth: 1),
            "tail_play" => new(Rotation: 7*w, HeadRotation: -14*w, HeadX: 2*w,
                Tail: 4.5f*w2, ArmR: -42 + 18*w2, Look: 2*w, Expression: 1),
            "curl_up" => new(BodyY: 10, ScaleX: .14f, ScaleY: -.23f, HeadY: 17,
                HeadRotation: 23, ArmL: 25, ArmR: -25, Tail: 3 + .5f*w, Blink: 1, Expression: 4, Curl: 1),
            "walk" => new(Step: 1.2f*w4, Bob: 2*pulse, LegL: w4, LegR: -w4,
                ArmL: 24*w4, ArmR: -24*w4, HeadY: pulse, Tail: 1.2f*w),
            "hop" => new(BodyY: -19*MathF.Abs(w2), ScaleY: .09f*MathF.Cos(t*MathF.Tau*4),
                ScaleX: -.06f*MathF.Cos(t*MathF.Tau*4), ArmL: -55, ArmR: 55,
                LegL: w2, LegR: -w2, HeadY: -3*pulse, Tail: 2*w),
            "yarn" => new(BodyY: 2*pulse, Rotation: 3*w, HeadRotation: 10*w,
                ArmR: -62 + 34*w2, ArmL: -25 - 18*w2, Look: 2*w, Tail: 2*w, Prop: 1, Expression: 1),
            "butterfly" => new(BodyY: -8*pulse, HeadY: -5, HeadRotation: 12*w,
                ArmL: -105 + 24*w2, ArmR: 105 - 24*w2, LegL: w2, LegR: -w2,
                Look: 2*w2, Tail: 1.5f*w, Prop: 1, Expression: 3),
            "joy" => new(BodyY: -10*pulse, ScaleY: .04f*w2, ArmL: -125 + 12*w2,
                ArmR: 125 - 12*w2, HeadY: -3, Tail: 3*w2, Expression: 1, Mouth: 1),
            "surprise" => new(BodyY: -5*pulse, ScaleX: -.04f, ScaleY: .07f,
                HeadY: -6, ArmL: -48, ArmR: 48, Ear: -2, Expression: 3, Mouth: 3, Tail: 2),
            "purr" => new(BodyY: 3 + MathF.Sin(t*MathF.Tau*12)*.35f, ScaleY: -.07f,
                HeadY: 9, HeadRotation: 4*w, ArmL: -18, ArmR: 18, Blink: .8f,
                Tail: 1.4f*w, Expression: 1, Mouth: 4),
            "curious" => new(Rotation: 4*w, HeadX: 3*w, HeadRotation: 19*w,
                ArmR: -35 + 12*w2, Ear: 2*w2, Look: 3*w, Tail: 2*w),
            "coffee" => new(HeadY: 3 + 3*pulse, HeadRotation: 7, ArmR: -92 + 20*pulse,
                ArmL: -15, Blink: .35f + .5f*pulse, Tail: .7f*w, Prop: 1, Mouth: 2),
            "book" => new(BodyY: 3, ScaleY: -.05f, HeadY: 12, HeadRotation: 5*w,
                ArmL: -65, ArmR: 65, Look: w2, Blink: t is > .45f and < .5f ? 1 : 0, Prop: 1),
            "laptop" => new(BodyY: 3, ScaleY: -.04f, HeadY: 10, HeadRotation: 3*w,
                ArmL: -58 + 8*w4, ArmR: 58 - 8*w4, Look: 1.2f*w, Prop: 1),
            "dance_chill" => new(BodyY: -1.5f*(1+cross), Sway: 3*music, HeadRotation: 8*music,
                HeadY: 1.5f*cross, ArmL: 12*music, ArmR: -12*music, Tail: 1.4f*cross, Step: .35f*music),
            "dance_hiphop" => new(BodyY: -4*cross*cross - 4*beat, Sway: 2.5f*music,
                HeadRotation: 5*music, ArmL: -55 + 35*music, ArmR: 55 + 35*music,
                LegL: .7f*music, LegR: -.7f*music, Step: .8f*music, Tail: cross),
            "dance_rock" => new(BodyY: -5*cross*cross - 5*beat, Rotation: 4*music,
                HeadRotation: 14*music, HeadY: 4*cross, ArmL: -78 + 18*cross,
                ArmR: 62 + 28*music, Tail: 2*music, Prop: 1),
            "dance_techno" => new(BodyY: -4*cross*cross - 4*beat, Sway: 3*cross,
                HeadRotation: 7*cross, ArmL: -85*(music > 0 ? 1 : .2f),
                ArmR: 85*(music < 0 ? 1 : .2f), LegL: cross, LegR: -cross, Step: cross, Tail: music),
            "dance_disco" => new(BodyY: -4*cross*cross - 3*beat, Sway: 4*music,
                Rotation: 5*music, HeadRotation: 8*music, ArmL: -120 + 45*cross,
                ArmR: 45 - 90*cross, LegL: music, LegR: -music, Tail: 2*cross),
            "dance_jazz" => new(BodyY: -1.2f*cross, Sway: 2.2f*music, Rotation: 3*music,
                HeadRotation: 11*cross, ArmL: -32 + 14*music, ArmR: 32 + 14*music,
                Step: .45f*music, Tail: 1.7f*music),
            "dance_ambient" => new(BodyY: 3 + cross, ScaleY: -.04f, Sway: 1.3f*music,
                HeadY: 5, HeadRotation: 6*music, ArmL: 10*music, ArmR: -10*music,
                Blink: .4f, Tail: .8f*cross),
            "dance_neutral" => new(BodyY: -1.5f*cross*cross - 2*beat, Sway: 1.5f*music,
                HeadRotation: 4*music, ArmL: 12*music, ArmR: -12*music,
                Step: .3f*music, Tail: cross),
            _ => default
        };
        // Blink and ear micro-movements are present even between scheduled activities.
        return p;
    }

    public static AnimationPose Idle(long tick)
    {
        float breath = MathF.Sin(tick * .085f);
        return new(ScaleY: .012f*breath, ScaleX: -.008f*breath, Tail: .3f*MathF.Sin(tick*.06f),
            Ear: tick % 260 < 7 ? MathF.Sin(tick % 260 / 7f * MathF.PI) : 0,
            Blink: tick % 173 is >= 0 and <= 4 ? 1 : 0, Prop: 0);
    }
}

internal sealed class AnimationScheduler
{
    const int HistoryLimit = 64;
    const int MaxFrameGap = 5;
    readonly Random random;
    readonly Dictionary<string, int> autonomousCooldowns = new(StringComparer.Ordinal);
    readonly Queue<string> autonomousRecent = new();
    readonly OriginStatistics[] statistics = { new(), new(), new(), new() };
    AnimationDefinition current;
    AnimationOrigin origin;
    AnimationPose frame, previous, transitionFrom, lastPresentedPose;
    AnimationPhase previousPhase;
    long nextRunId;
    int age, prepare, perform, finish, recovery;
    int firstPerformAge, lastPerformAge, cancelAge, cancelTicks;
    bool presented, preparePresented, finishPresented, performGap, cancelling, offline;
    string cancelReason;
    bool alphaPlayback;

    internal sealed class OriginStatistics
    {
        public long Started, Completed, Cancelled, Skipped;
        public string LastCancelReason = "";
        internal readonly Queue<AnimationEvent> Events = new();
    }

    public AnimationScheduler(int seed) { random = new(seed); }
    public string CurrentId => current?.Id;
    public string CurrentTitle => current?.Title ?? "Спокойное ожидание";
    public string CurrentProp => current?.Prop;
    public AnimationPhase Phase { get; private set; }
    public AnimationOrigin Origin => origin;
    public bool Active => current != null;
    public bool UserOwned => Active && origin is AnimationOrigin.Manual or AnimationOrigin.Interaction;
    public bool AutonomousActive => Active && origin == AnimationOrigin.Autonomous;
    public bool OwnsGait => AutonomousActive && current.Id is "walk" or "hop";
    public bool MusicPreview => Active && origin == AnimationOrigin.Manual && current.Category == AnimationCategory.Music;
    public int RemainingTicks => !Active ? 0 : cancelling ? cancelTicks - cancelAge :
        Math.Max(0, prepare + perform + finish + recovery - age);
    public long Ticks { get; private set; }
    public long RunId { get; private set; }
    public long Started => statistics.Sum(entry => entry.Started);
    public long Completed => statistics.Sum(entry => entry.Completed);
    public long AutonomousCompleted => Stats(AnimationOrigin.Autonomous).Completed;
    public long ManualCompleted => Stats(AnimationOrigin.Manual).Completed;
    public long InteractionCompleted => Stats(AnimationOrigin.Interaction).Completed;
    public long MusicCycles => Stats(AnimationOrigin.Music).Completed;
    public long Cancelled => statistics.Sum(entry => entry.Cancelled);
    public long Skipped => statistics.Sum(entry => entry.Skipped);
    public string LastCancelReason { get; private set; } = "";
    public AnimationOutcome LastOutcome { get; private set; }
    public AnimationCompletion? PendingCompletion { get; private set; }
    public AnimationPose Frame => frame;
    public OriginStatistics Stats(AnimationOrigin source) => statistics[(int)source];
    public AnimationEvent[] History(AnimationOrigin? source = null) => source is AnimationOrigin selected
        ? Stats(selected).Events.ToArray()
        : statistics.SelectMany(entry => entry.Events).OrderBy(entry => entry.Tick).TakeLast(HistoryLimit).ToArray();

    public AnimationPose Render(float alpha) => previous == frame ? frame : AnimationPose.Lerp(previous, frame, Math.Clamp(alpha, 0, 1));
    public AnimationRenderSample Sample(float alpha) => new(RunId, age,
        alpha < .5f ? previousPhase : Phase, Render(alpha));

    public void AcknowledgePresented(AnimationRenderSample sample)
    {
        if (!Active || offline || sample.RunId != RunId || sample.Age != age)
            return;

        lastPresentedPose = sample.Pose;
        presented = true;
        if (cancelling || sample.Phase != Phase)
            return;

        if (Phase == AnimationPhase.Prepare && age > 0) preparePresented = true;
        if (Phase == AnimationPhase.Finish && age > prepare + perform) finishPresented = true;
        if (Phase == AnimationPhase.Perform)
        {
            if (firstPerformAge < 0) firstPerformAge = age;
            if (lastPerformAge >= 0 && age - lastPerformAge > MaxFrameGap) performGap = true;
            lastPerformAge = age;
        }
    }

    public bool StartAction(AliveAction action, AnimationContext value, ISet<string> disabled)
    {
        AnimationDefinition best = null;
        float bestScore = float.MinValue;
        foreach (AnimationDefinition item in AnimationCatalog.Items)
        {
            if (item.Action != action || item.Category == AnimationCategory.Music ||
                disabled?.Contains(item.Id) == true || autonomousCooldowns.GetValueOrDefault(item.Id) > 0 ||
                value.Emotion.Energy < item.MinEnergy || value.Emotion.Energy > item.MaxEnergy) continue;
            float score = (float)random.NextDouble() * .35f + value.Preference;
            if (autonomousRecent.Contains(item.Id)) score -= .65f;
            if (value.Personality == AlivePersonality.Calm && item.Category is AnimationCategory.Daily or AnimationCategory.Special) score += .28f;
            if (value.Personality == AlivePersonality.Curious && item.Category is AnimationCategory.Play or AnimationCategory.Movement or AnimationCategory.Emotion) score += .30f;
            if (value.Working && item.Category is AnimationCategory.Play or AnimationCategory.Movement) score -= .5f;
            if (value.Night && item.Action != AliveAction.Sleep && item.Action != AliveAction.Rest) score -= .4f;
            if (score > bestScore) { best = item; bestScore = score; }
        }
        if (best == null)
            return Reject(null, AnimationOrigin.Autonomous, "Нет доступной анимации для действия " + action);
        return Start(best.Id, value, AnimationOrigin.Autonomous);
    }

    public bool Reject(string id, AnimationOrigin source, string reason)
    {
        Stats(source).Skipped++;
        LastOutcome = AnimationOutcome.Skipped;
        Record("Skipped", id, source, reason);
        return false;
    }

    public bool Start(string id, AnimationContext value, AnimationOrigin source) =>
        Start(id, value, source, offlineRun: false);

    public bool StartOffline(string id, AnimationContext value, AnimationOrigin source) =>
        Start(id, value, source, offlineRun: true);

    public bool StartAlpha(string id, AnimationContext context, AnimationOrigin source, int durationTicks) =>
        Start(id,context,source,offlineRun:false,durationTicks);

    bool Start(string id, AnimationContext value, AnimationOrigin source, bool offlineRun, int durationTicks = 0)
    {
        AnimationDefinition definition = AnimationCatalog.Find(id);
        bool musicDefinition = definition?.Category == AnimationCategory.Music;
        if (definition == null || source == AnimationOrigin.Music && !musicDefinition ||
            source is AnimationOrigin.Autonomous or AnimationOrigin.Interaction && musicDefinition)
            return offlineRun ? false : Reject(id, source, "Неизвестная анимация или неверный источник");
        if (current != null && offline != offlineRun) return false;
        if (current != null && !cancelling && (origin == AnimationOrigin.Music && source != AnimationOrigin.Music ||
            origin == source && current.Priority > definition.Priority))
            return offlineRun ? false : Reject(id, source, "Приоритет текущего занятия выше");

        AnimationPose from = presented ? lastPresentedPose : AnimationCatalog.Idle(Ticks);
        if (current != null)
            FinishRun(false, cancelReason ?? "Переход к " + definition.Title);
        current = definition;
        alphaPlayback = durationTicks>0;
        origin = source;
        offline = offlineRun;
        RunId = ++nextRunId;
        age = 0;
        cancelling = false;
        cancelReason = null;
        presented = preparePresented = finishPresented = performGap = false;
        firstPerformAge = lastPerformAge = -1;
        float pace = value.Personality == AlivePersonality.Calm ? 1.12f : value.Personality == AlivePersonality.Curious ? .96f : 1;
        pace *= .90f + (1 - value.Emotion.Energy) * .18f;
        if (musicDefinition) pace = 1;
        perform = Math.Max(20, (int)Math.Round(definition.Duration * pace));
        prepare = Math.Max(5, perform / 9);
        finish = Math.Max(6, perform / 10);
        recovery = musicDefinition ? 0 : Math.Clamp((5 - Math.Clamp(value.Activity, 0, 4)) * 5, 4, 28);
        if (durationTicks > 0)
        {
            prepare = Math.Max(2,durationTicks / 6);
            finish = Math.Max(3,durationTicks / 5);
            recovery = 1;
            perform = Math.Max(4,durationTicks - prepare - finish - recovery);
        }
        transitionFrom = previous = frame = from;
        previousPhase = Phase = AnimationPhase.Prepare;

        if (offline) return true;
        LastOutcome = AnimationOutcome.None;
        Stats(source).Started++;
        Record("Started", id, source, definition.Title);
        if (source == AnimationOrigin.Autonomous)
        {
            if (autonomousRecent.Count == 6) autonomousRecent.Dequeue();
            autonomousRecent.Enqueue(id);
        }
        return true;
    }

    public void Tick(AnimationContext value)
    {
        Ticks++;
        foreach (string key in autonomousCooldowns.Keys.ToArray())
        {
            if (autonomousCooldowns[key] <= 1) autonomousCooldowns.Remove(key);
            else autonomousCooldowns[key]--;
        }
        previous = frame;
        previousPhase = Phase;
        AnimationPose idle = AnimationCatalog.Idle(Ticks);
        if (current == null)
        {
            Phase = AnimationPhase.Idle;
            frame = idle;
            return;
        }
        if (cancelling)
        {
            cancelAge++;
            frame = AnimationPose.Lerp(transitionFrom, idle, Smooth(cancelAge / (float)cancelTicks));
            if (cancelAge >= cancelTicks) FinishRun(false, cancelReason);
            return;
        }

        age++;
        int performEnd = prepare + perform, finishEnd = performEnd + finish;
        float phase = MusicPreview && !offline ? age * .11f : value.ExternalPhase;
        float accent = MusicPreview && !offline ? .5f + .5f * MathF.Cos(phase) : value.Accent;
        float progress = Math.Clamp((age - prepare) / (float)perform, 0, 1);
        AnimationPose target = AnimationCatalog.Evaluate(current.Id, progress, phase, accent, Ticks);
        if (alphaPlayback) target=AnimationPose.Scale(target,.6f+.2f*Math.Clamp(value.Activity,0,4));
        if (OwnsGait && value.Walking) target = target with { Gait = 1, GaitTick = value.GaitTick };
        if (age < prepare)
        {
            Phase = AnimationPhase.Prepare;
            frame = AnimationPose.Lerp(transitionFrom, target, Smooth(age / (float)prepare));
        }
        else if (age < performEnd)
        {
            Phase = AnimationPhase.Perform;
            frame = target;
        }
        else if (age < finishEnd)
        {
            Phase = AnimationPhase.Finish;
            frame = AnimationPose.Lerp(target, idle, Smooth((age - performEnd) / (float)finish));
        }
        else
        {
            Phase = AnimationPhase.Recovery;
            frame = idle;
        }

        if (age < finishEnd + recovery) return;

        // Require continuous visible Perform coverage and samples from both transitions.
        bool visualCycle = preparePresented && finishPresented && !performGap &&
            firstPerformAge >= prepare && firstPerformAge <= prepare + MaxFrameGap &&
            lastPerformAge >= performEnd - MaxFrameGap && lastPerformAge > firstPerformAge;
        FinishRun(visualCycle, "Не подтверждены кадры полного цикла");
    }

    public void Cancel(string reason, bool countImmediately = false)
    {
        if (current == null) return;
        if (countImmediately)
        {
            FinishRun(false, reason);
            return;
        }
        if (cancelling) return;
        cancelling = true;
        cancelReason = reason;
        transitionFrom = presented ? lastPresentedPose : AnimationCatalog.Idle(Ticks);
        previous = frame = transitionFrom;
        previousPhase = Phase = AnimationPhase.Finish;
        cancelAge = 0;
        cancelTicks = Math.Clamp(finish, 6, 16);
    }

    public void StopManual()
    {
        if (UserOwned) Cancel("Остановлено владельцем");
    }

    public void ConsumeCompletion(long id)
    {
        if (PendingCompletion?.RunId == id) PendingCompletion = null;
    }

    void FinishRun(bool completed, string reason)
    {
        if (!offline)
        {
            OriginStatistics stats = Stats(origin);
            if (completed)
            {
                stats.Completed++;
                LastOutcome = AnimationOutcome.Completed;
                if (origin == AnimationOrigin.Autonomous)
                    PendingCompletion = new(RunId, current.Action);
                Record("Completed", current.Id, origin, "Показан полный визуальный цикл");
            }
            else
            {
                stats.Cancelled++;
                stats.LastCancelReason = LastCancelReason = reason ?? "Прервано";
                LastOutcome = AnimationOutcome.Cancelled;
                Record("Cancelled", current.Id, origin, stats.LastCancelReason);
            }
            if (origin == AnimationOrigin.Autonomous)
                autonomousCooldowns[current.Id] = current.Cooldown;
        }
        current = null;
        RunId = 0;
        cancelling = false;
        previousPhase = Phase = AnimationPhase.Idle;
        previous = frame = AnimationCatalog.Idle(Ticks);
    }

    static float Smooth(float value) => (value = Math.Clamp(value, 0, 1)) * value * (3 - 2*value);
    void Record(string kind, string id, AnimationOrigin source, string reason)
    {
        Queue<AnimationEvent> events = Stats(source).Events;
        if (events.Count == HistoryLimit) events.Dequeue();
        events.Enqueue(new(Ticks, kind, id, source, reason));
    }
}
