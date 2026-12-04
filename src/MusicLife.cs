using System;
using System.Collections.Generic;
using System.Drawing;

partial class VapePet
{
    // Only explicit genre tags are used. Unknown or conflicting tags stay neutral.
    static int MusicGenre(IEnumerable<string> genres)
    {
        if (genres == null) return 8;
        int found = 0;
        foreach (string value in genres)
        {
            string tag = (value ?? "").Trim().ToLowerInvariant();
            if (tag.Length == 0) continue;
            int style = tag switch {
                "chill" or "chillout" or "lo-fi" or "lofi" => 1,
                "hip-hop" or "hip hop" or "rap" => 2,
                "rock" or "metal" => 3,
                "electronic" or "electronica" or "phonk" => 4,
                "pop" or "dance" => 5,
                "jazz" or "soul" => 6,
                "ambient" => 7,
                _ => 8
            };
            if (style == 8 || found != 0 && found != style) return 8;
            found = style;
        }
        return found == 0 ? 8 : found;
    }

    readonly MusicAudioCapture musicAudio = new();
    float musicBlend, musicPhase, musicSpeed = .10f, musicDrive, musicAccent, musicSignalBlend, musicBandBalance;
    float musicStyleEnergy, musicStyleBass;
    int musicShownStyle = 8;
    int musicStyleCandidate = 8, musicWardrobeStyle = 8, musicWardrobeCandidate = 8;
    long musicCandidateSince, musicStyleChanged, musicWardrobeCandidateSince, musicWardrobeChanged;
    long musicLastPlaying, musicLastBeat, musicLastSound;
    (string Source, string Title, string Artist) musicTrack;
    MusicAudioFrame musicAnalysis;
    MusicMotion musicMotion, previousMusicMotion;
    const float MusicCycle = 2 * MathF.PI;
    int MusicStyle => musicShownStyle;
    bool MusicSession => HasMusicSession && (musicFromBrowser || mediaIsMusic);
    bool MusicSceneSafe => mode == 0 && pendingMode < 0 && !roaming && !chasing &&
        egg == null && movieT == 0 && !aiBusy && !dragging && !me.Jumping && !me.Hidden &&
        !me.Lying && !me.Sitting && !me.ZMove && !sleeping && !fsHidden && coffeeT <= 0 && yawnT <= 0 &&
        activePetEvent == null && petPoseTime <= 0 && changingOutfit == 0;
    bool MusicSceneClear => MusicSceneSafe && !me.Walking && !MenuOpen;
    bool MusicPlaying => petOptions.MusicLife && MusicSession && mediaPlaying;
    bool MusicEligible => MusicSceneClear && (MusicPlaying || MusicVisible);
    bool MusicVisible => musicBlend > .001f && MusicSceneSafe && !me.Walking;
    bool MusicAttireEligible => petOptions.MusicLife && MusicSession &&
        (MusicPlaying || Environment.TickCount64 - musicLastPlaying < 2000) &&
        petOptions.MusicOutfit && mode == 0 && pendingMode < 0 &&
        !roaming && !chasing && egg == null && movieT == 0 && !aiBusy && !me.Hidden &&
        !sleeping && changingOutfit == 0;

    void TickMusicLife()
    {
        long now = Environment.TickCount64;
        bool playing = MusicPlaying;
        if (playing) musicLastPlaying = now;
        bool listen = playing && petOptions.MusicAudio;
        var track = (mediaSource, mediaTitle, mediaArtist);
        bool changedTrack = track != musicTrack;
        if (changedTrack)
        {
            musicTrack = track;
            musicAudio.ResetAnalysis();
        }
        musicAudio.SetEnabled(listen);
        MusicAudioFrame frame = listen && !changedTrack ? musicAudio.Read() : default;
        bool audio = frame.Time != 0 && now - frame.Time < 500;
        musicAnalysis = audio ? frame : default;
        float sensitivity = petOptions.MusicSensitivity <= 0 ? .72f : petOptions.MusicSensitivity >= 2 ? 1.35f : 1f;
        float energy = Math.Clamp(MathF.Sqrt(frame.Energy) * 2.45f * sensitivity, 0, 1);
        float bass = frame.Bass / Math.Max(.001f, frame.Bass + frame.Mid + frame.Treble);
        float balance = (frame.Treble - frame.Bass) / Math.Max(.005f, frame.Bass + frame.Mid + frame.Treble);
        if (audio && frame.Energy > 0) musicLastSound = now;
        musicStyleEnergy += (energy - musicStyleEnergy) * .045f;
        musicStyleBass += (bass - musicStyleBass) * .05f;
        int manual = petOptions.MusicStyle is >= 1 and <= 8 ? petOptions.MusicStyle : 0;
        int fallback = musicFromBrowser || mediaGenreStyle == 0 ? 8 : mediaGenreStyle;
        int desired = manual != 0 ? manual : audio ? AudioMusicStyle(now, frame.Activity) : fallback;
        UpdateMusicStyles(now, desired, manual != 0 || !audio, audio && frame.Energy == 0, playing);

        if (audio && frame.BeatTime > musicLastBeat && now - frame.BeatTime < 180)
        {
            musicLastBeat = frame.BeatTime;
            musicAccent = Math.Max(musicAccent, frame.BeatStrength);
        }
        musicAccent *= .78f;
        musicDrive += (energy - musicDrive) * (energy > musicDrive ? .23f : .09f);
        musicBandBalance += (balance - musicBandBalance) * .10f;
        musicSignalBlend += ((audio ? 1 : 0) - musicSignalBlend) * .15f;
        musicBlend = Math.Clamp(musicBlend + (playing && MusicSceneClear ? .085f : -.085f), 0, 1);
        AdvanceMusicMotion();
    }

    int AudioMusicStyle(long now, float activity)
    {
        // These are descriptions of motion. Level and spectral balance provide no genre metadata.
        float energy = musicStyleEnergy, bass = musicStyleBass;
        if (now - musicLastSound > 650 || energy < (MusicStyle == 7 ? .24f : .17f)) return 7;
        if (energy > (MusicStyle == 3 ? .76f : .85f) && activity > (MusicStyle == 3 ? .14f : .19f) && bass < .56f) return 3;
        if (energy > (MusicStyle == 5 ? .61f : .69f) && (bass > .40f || activity > (MusicStyle == 5 ? .07f : .11f))) return 5;
        if (energy > .26f && (bass > (MusicStyle == 2 ? .38f : .45f) || activity > .12f)) return 2;
        if (energy < (MusicStyle == 1 ? .57f : .46f)) return 1;
        return 8;
    }

    void UpdateMusicStyles(long now, int desired, bool immediate, bool silence, bool playing)
    {
        if (!playing)
        {
            if (!petOptions.MusicLife || !MusicSession || now - musicLastPlaying >= 2000)
            {
                musicShownStyle = musicStyleCandidate = musicWardrobeStyle = musicWardrobeCandidate = 8;
                musicStyleChanged = musicCandidateSince = musicWardrobeChanged = musicWardrobeCandidateSince = 0;
                musicLastSound = 0;
            }
            return;
        }
        if (musicStyleCandidate != desired)
        {
            musicStyleCandidate = desired;
            musicCandidateSince = now;
        }
        if (musicShownStyle != desired && (immediate || now - musicCandidateSince >= 1450 && now - musicStyleChanged >= 2800))
        {
            musicShownStyle = desired;
            musicStyleChanged = now;
        }
        // A silent interval can relax the pose, but cannot select a different outfit.
        bool manual = petOptions.MusicStyle is >= 1 and <= 8;
        int wardrobe = silence && !manual ? musicWardrobeStyle : desired;
        if (musicWardrobeCandidate != wardrobe)
        {
            musicWardrobeCandidate = wardrobe;
            musicWardrobeCandidateSince = now;
        }
        if (musicWardrobeStyle != wardrobe && (manual ||
            now - musicWardrobeCandidateSince >= 5200 && now - musicWardrobeChanged >= 12000))
        {
            musicWardrobeStyle = wardrobe;
            musicWardrobeChanged = now;
        }
    }

    void AdvanceMusicMotion()
    {
        float tempo = MusicStyle switch { 1 => .085f, 3 => .20f, 4 => .17f, 5 => .15f, 7 => .050f, 8 => .10f, _ => .12f };
        if (AliveEnabled && MusicStyle != 7 && musicAnalysis.TempoConfidence >= .68f)
        {
            // A movement cycle spans two beats. Keep the existing style and phase continuity.
            float detected = Math.Clamp(musicAnalysis.Bpm * MusicCycle / 3600f, .07f, .23f);
            tempo += (detected - tempo) * (.6f * musicAnalysis.TempoConfidence);
        }
        // Beat accents change the pose and gently pull the phase through its velocity.
        float beatPull = musicAccent * MathF.Sin(musicPhase) * .075f;
        musicSpeed += (tempo + beatPull - musicSpeed) * .16f;
        musicPhase = (musicPhase + musicSpeed) % MusicCycle;
        float wave = MathF.Sin(musicPhase), cross = MathF.Cos(musicPhase);
        float accent = musicAccent, spring = wave * wave;
        float amount = musicBlend * (petOptions.MusicIntensity <= 0 ? .55f : petOptions.MusicIntensity >= 2 ? 1.4f : 1f);
        float response = Math.Min(1.13f, .12f + musicDrive * .97f + accent * .22f);
        amount *= 1 + musicSignalBlend * (response - 1);

        MusicMotion target = MusicStyle switch
        {
            1 => new(0, -1.6f - cross, 3.8f * wave, 8 * wave, 1.5f * cross, wave, .28f),
            2 => new(.45f * wave, 1.6f * spring + 3.1f * accent, 4.5f * wave, 8 * wave, 4.5f * accent, 1.1f * cross, 0),
            3 => new(.9f * wave, 3.6f * spring + 5.2f * accent, 3 * cross, 13 * wave, 7.5f * accent + 2.8f * cross, 1.5f * wave, 0),
            4 => new(.8f * cross, 2.9f * spring + 4.2f * accent, 4.8f * wave, 8.5f * cross, 4 * accent, 1.5f * cross, 0),
            5 => new(1.35f * wave, 2.8f * spring + 4.2f * accent, 5.2f * wave, 7.5f * wave, 3.8f * cross + 3 * accent, 1.6f * cross, 0),
            6 => new(.18f * cross, 1.1f * cross, 4.8f * wave, 11 * cross, 2 * wave + 2 * accent, 1.3f * wave, 0),
            7 => new(0, -7, 1.2f * wave, 7, 3.3f, .85f * cross, .75f),
            _ => new(0, .8f * spring + 2.0f * accent, 1.5f * wave, 4.2f * wave, 3.3f * accent, .9f * cross, 0)
        };
        // Silence quiets rhythmic motions while retaining the seated silhouette.
        float crouch = target.Crouch * musicBlend;
        float idleSeat = MusicStyle == 7 ? Math.Max(0, musicBlend - amount) : 0;
        target = new MusicMotion(target.Step * amount, target.Bob * amount - 7 * idleSeat, target.Sway * amount,
            (target.HeadTilt + 4 * musicBandBalance * cross) * amount + 7 * idleSeat,
            target.HeadDip * amount + 3.3f * idleSeat, target.Tail * amount, crouch);
        previousMusicMotion = musicMotion;
        musicMotion = MusicMotion.Blend(musicMotion, target, .30f);
    }

    MusicMotion DrawMusicMotion(Cat cat) => cat == me && MusicVisible
        ? MusicMotion.Blend(previousMusicMotion, musicMotion, motionAlpha) : default;

    readonly record struct MusicMotion(float Step, float Bob, float Sway, float HeadTilt, float HeadDip, float Tail, float Crouch)
    {
        public static MusicMotion Blend(MusicMotion a, MusicMotion b, float t) =>
            new(float.Lerp(a.Step, b.Step, t), float.Lerp(a.Bob, b.Bob, t), float.Lerp(a.Sway, b.Sway, t),
                float.Lerp(a.HeadTilt, b.HeadTilt, t), float.Lerp(a.HeadDip, b.HeadDip, t), float.Lerp(a.Tail, b.Tail, t),
                float.Lerp(a.Crouch, b.Crouch, t));
    }

    void ApplyMusicClothes(Cat cat)
    {
        if (cat != me || !MusicAttireEligible || musicWardrobeStyle >= 7) return;
        cat.Hat = 0; cat.Chain = false;
        switch (musicWardrobeStyle)
        {
            case 1: cat.Outfit = 1; cat.C1 = Color.FromArgb(137, 154, 174); cat.C2 = Color.FromArgb(99, 114, 139); break;
            case 2: cat.Outfit = 1; cat.C1 = Color.FromArgb(114, 91, 128); cat.C2 = Color.FromArgb(74, 66, 86); cat.Hat = 1; cat.HatC = Color.FromArgb(74, 60, 82); cat.Chain = true; break;
            case 3: cat.Outfit = 9; cat.C1 = Color.FromArgb(44, 43, 48); cat.C2 = Color.FromArgb(88, 85, 91); break;
            case 4: cat.Outfit = 4; cat.C1 = Color.FromArgb(42, 37, 61); cat.C2 = Color.FromArgb(165, 79, 181); break;
            case 5: cat.Outfit = 4; cat.C1 = Color.FromArgb(242, 105, 154); cat.C2 = Color.FromArgb(255, 218, 91); break;
            case 6: cat.Outfit = 3; cat.C1 = Color.FromArgb(93, 72, 81); cat.C2 = Color.FromArgb(65, 50, 59); break;
        }
    }
}
