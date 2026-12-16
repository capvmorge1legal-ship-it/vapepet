namespace VapePet.Simulation;

public static class Dev4Cli
{
    public static bool Handles(string command) => command is "rig-preview" or "rig-benchmark" or "rig-diagnostics" or "animation-catalog" or "studio-demo";
    public static object Execute(string[] args)
    {
        switch (args[0])
        {
            case "rig-preview":
                if (args.Length < 2) throw new InvalidDataException("rig-preview requires an output directory"); return CharacterEvidenceGenerator.Generate(args[1]);
            case "rig-benchmark": return new { Command = "rig-benchmark", Report = Dev4Performance.Measure() };
            case "rig-diagnostics":
            {
                var quality = new VisualQualityEngine(); var rig = CharacterRigFactory.Create(); var ik = new InverseKinematics();
                var upper = rig.Evaluate().Bone(RigBones.FrontLeftUpper).WorldPosition;
                var reachable = ik.SolveTwoBone(rig, "front_left", upper + new RigPoint(16, 32));
                var unreachable = ik.SolveTwoBone(rig, "front_right", new(2000, 2000));
                var locomotion = new LocomotionEngine(CharacterRigFactory.Create()); locomotion.Start(LocomotionMode.Walk); for (int i = 0; i < 600; i++) locomotion.Step(1f / 120);
                return new { Command = "rig-diagnostics", Catalog = quality.CatalogReport(), OfflineRender = quality.OfflineRenderReport(), ReachableIk = reachable,
                    UnreachableIk = unreachable, Locomotion = new { locomotion.DistanceTravelled, locomotion.MaximumStanceSlip, locomotion.TimeMs }, LiveIntegration = "NOT TESTED" };
            }
            case "animation-catalog": return new { Command = "animation-catalog", Source = "20 independent procedural DEV4 programs; RC2 source assets not transferred",
                Clips = Dev4AnimationCatalog.All.Values.OrderBy(x => x.Id, StringComparer.Ordinal), Rc2MigrationMap = Dev4AnimationCatalog.Rc2MigrationMap(), SourceTransferred = false };
            case "studio-demo":
            {
                using var studio = new AnimationStudio2(); studio.ImportClip(Dev4AnimationCatalog.All["walk"]); studio.SelectClip("walk");
                studio.EditJoint(studio.CurrentClip.DurationMs / 2, RigBones.Head, 12); studio.PlaceAttachment("book", RigBones.FrontLeftPaw, new(8, 4), -8, 36);
                studio.AddToScene("walk", 0); var preview = studio.Preview(500); var interaction = studio.Interact(new("demo-speed", UiCommandType.QuickAction, "studio.speed", new() { ["value"] = "1.25" }));
                return new { Command = "studio-demo", Synthetic = true, preview, Interaction = interaction, Validation = studio.Ui.Validate(studio.Document), studio.Scene, studio.SavedClips };
            }
            default: throw new InvalidDataException("Unknown DEV4 command");
        }
    }
    public static string Usage() => "rig-preview DIR | rig-benchmark | rig-diagnostics | animation-catalog | studio-demo";
}
