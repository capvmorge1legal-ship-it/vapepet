using System.Security.Cryptography;
using System.Text.Json;

namespace VapePet.Simulation;

public sealed record CharacterEvidenceEntry(string Id, string File, int Width, int Height, int NonBackgroundPixels, string Sha256);
public sealed record CharacterEvidenceManifest(int Version, string Renderer, string Evidence, int AnimationClips,
    int SequenceFrames, IReadOnlyList<CharacterEvidenceEntry> Files);

public static class CharacterEvidenceGenerator
{
    private static readonly CharacterRenderStyle Style = new();
    public static CharacterEvidenceManifest Generate(string outputDirectory)
    {
        string root = Path.GetFullPath(outputDirectory); Directory.CreateDirectory(root); var renderer = new CharacterRenderer(); var files = new List<CharacterEvidenceEntry>();
        void Save(string id, CharacterRenderFrame frame, string? relative = null)
        {
            string file = relative ?? id + ".png"; string path = Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar)); frame.SavePng(path);
            int nonBackground = frame.CountNonBackgroundPixels(Style.Color(Style.Background)); if (nonBackground < 20) throw new InvalidDataException("Empty character evidence " + id);
            files.Add(new(id, file, frame.Width, frame.Height, nonBackground, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant()));
        }
        CharacterRenderFrame Small(AnimationClip clip, int time, bool skeleton = false)
        {
            var rig = CharacterRigFactory.Create(); rig.RootPosition = new(160, clip.Id == "jump" ? 220 : 180); var engine = new SkeletalAnimationEngine(rig); engine.Play(clip, 0, transitionMs: 0);
            var pose = engine.Sample(time).Pose; var attachments = new AttachmentEngine();
            string item = clip.Id switch { "guitar" => "guitar", "drink" => "cup", "read" => "book", "sleep" => "pillow", _ => "" };
            if (item.Length > 0) attachments.Attach(item); return renderer.Render(pose, attachments.Evaluate(pose), Style, 320, 320, skeleton);
        }

        var baseRig = CharacterRigFactory.Create(); var basePose = baseRig.Evaluate(); Save("skeleton", renderer.Render(basePose, showSkeleton: true));
        var views = Enum.GetValues<CharacterView>().Select(view => renderer.Render(baseRig.Evaluate(view), showSkeleton: true)).ToArray(); Save("views", renderer.Compose(views, 2));

        var midFrames = new List<CharacterRenderFrame>(); int sequenceFrames = 0;
        foreach (var clip in Dev4AnimationCatalog.All.Values.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            var frames = new List<CharacterRenderFrame>(); for (int i = 0; i < 6; i++)
            {
                int time = i * clip.DurationMs / 6; var frame = Small(clip, time, i == 0); frames.Add(frame); sequenceFrames++;
                Save(clip.Id + "-frame-" + i, frame, "sequences/" + clip.Id + "/frame-" + i.ToString("000") + ".png");
            }
            midFrames.Add(frames[3]); Save(clip.Id + "-contact", renderer.Compose(frames, 3), "contacts/" + clip.Id + ".png");
        }
        Save("animation-catalog-contact", renderer.Compose(midFrames, 4));

        var ikFrames = new List<CharacterRenderFrame>(); foreach (var target in new[] { new RigPoint(280, 365), new RigPoint(345, 360), new RigPoint(375, 335), new RigPoint(270, 340) })
        {
            var rig = CharacterRigFactory.Create(); var ik = new InverseKinematics(); ik.SolveTwoBone(rig, "front_right", target); ik.LookAt(rig, target);
            ikFrames.Add(renderer.Render(rig.Evaluate(), showSkeleton: true));
        }
        Save("ik-targets", renderer.Compose(ikFrames, 2));

        var transitionRig = CharacterRigFactory.Create(); var transition = new SkeletalAnimationEngine(transitionRig); transition.Play(Dev4AnimationCatalog.All["walk"], 0, transitionMs: 0); transition.Sample(300);
        transition.Play(Dev4AnimationCatalog.All["run"], 300, transitionMs: 240); var transitionFrames = new List<CharacterRenderFrame>();
        for (int i = 0; i < 8; i++) transitionFrames.Add(renderer.Render(transition.Sample(300 + i * 30).Pose, showSkeleton: i == 0)); Save("transition", renderer.Compose(transitionFrames, 4));

        var attachmentRig = CharacterRigFactory.Create(); var attachments = new AttachmentEngine(); foreach (string id in new[] { "guitar", "headphones", "hoodie", "pillow" }) attachments.Attach(id);
        var attachmentViews = Enum.GetValues<CharacterView>().Select(view => { var pose = attachmentRig.Evaluate(view); return renderer.Render(pose, attachments.Evaluate(pose), showSkeleton: true); }).ToArray();
        Save("attachments-views", renderer.Compose(attachmentViews, 2));
        var clothingFrames = new List<CharacterRenderFrame>(); foreach (var set in new[] { new[] { "hoodie", "glasses" }, new[] { "leather_jacket", "hat" }, new[] { "headphones", "game_controller" }, new[] { "book", "pencil" } })
        {
            var items = new AttachmentEngine(); foreach (string id in set) items.Attach(id); var pose = CharacterRigFactory.Create().Evaluate(); clothingFrames.Add(renderer.Render(pose, items.Evaluate(pose)));
        }
        Save("clothing-accessories", renderer.Compose(clothingFrames, 2));

        var physics = PhysicsEngine.CreateTestScene(); physics.AddSpring(new("toy-link", "yarn", "ball", 70, 1.5f, .4f)); var physicsFrames = new List<CharacterRenderFrame>();
        for (int i = 0; i < 8; i++) { for (int step = 0; step < 16; step++) physics.Step(PhysicsEngine.FixedStep); physicsFrames.Add(renderer.RenderPhysics(physics, 400, 240)); }
        Save("physics-interactions", renderer.Compose(physicsFrames, 4));

        var creator = new CharacterCreator(); var appearanceFrames = new List<CharacterRenderFrame>();
        foreach (var appearance in CharacterCreator.DemoAppearances())
        {
            var rig = creator.CreateRig(appearance); rig.RootPosition = new(160, 180); var items = new AttachmentEngine(); creator.ApplyItems(appearance, items);
            var pose = rig.Evaluate(); appearanceFrames.Add(renderer.Render(pose, items.Evaluate(pose), creator.Style(appearance), 320, 320));
        }
        Save("appearance-variants", renderer.Compose(appearanceFrames, 5));

        var locomotionRig = CharacterRigFactory.Create(); var locomotion = new LocomotionEngine(locomotionRig); locomotionRig.RootPosition = new(400, 310); locomotion.Start(LocomotionMode.Backup); var locomotionFrames = new List<CharacterRenderFrame>();
        for (int i = 0; i < 8; i++) { for (int step = 0; step < 12; step++) locomotion.Step(1f / 120); locomotionFrames.Add(renderer.Render(locomotion.Step(0).Pose, showSkeleton: i == 0)); }
        Save("locomotion-sequence", renderer.Compose(locomotionFrames, 4));

        using (var studio = new AnimationStudio2())
        {
            studio.ImportClip(Dev4AnimationCatalog.All["guitar"]); studio.SelectClip("guitar"); studio.PlaceAttachment("guitar", RigBones.Body, new(28, 12), -18, 35);
            var preview = studio.Preview(450); Save("studio2-rig-preview", renderer.Render(preview.Animation.Pose, preview.Attachments, showSkeleton: true));
            var ui = new OfflineRenderer().Render(studio.Document, new ThemeEngine().Current, DpiLevel.Dpi100); string path = Path.Combine(root, "studio2-ui.png"); ui.SavePng(path);
            files.Add(new("studio2-ui", "studio2-ui.png", ui.Width, ui.Height, ui.CountNonBackgroundPixels(), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant()));
        }
        return new(1, "CharacterRenderer RGBA + PngEncoder", "Programmatic synthetic rig output; not generated illustrations or interactive screenshots",
            Dev4AnimationCatalog.All.Count, sequenceFrames, files);
    }
}
