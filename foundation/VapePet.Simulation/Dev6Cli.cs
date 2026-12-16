using VapePet.Core;

namespace VapePet.Simulation;

public static class Dev6Cli
{
    public static bool Handles(string command)=>command is"productivity-demo"or"productivity-preview"or"productivity-benchmark"or"productivity-security";
    public static object Execute(string[] args)
    {
        switch(args[0])
        {
            case"productivity-preview":if(args.Length<2)throw new InvalidDataException("productivity-preview requires an output directory");return ProductivityEvidenceGenerator.Generate(args[1]);
            case"productivity-benchmark":return new{Command="productivity-benchmark",Report=Dev6Performance.Measure()};
            case"productivity-security":return Security();
            case"productivity-demo":return Demo();
            default:throw new InvalidDataException("Unknown DEV6 command");
        }
    }
    private static object Demo()
    {
        using var runtime=new ProductivityRuntime();var workspace=runtime.Workspaces.Create("Работа","work","project-demo","work");
        var task=runtime.Tasks.Add(new(){Text="Synthetic DEV6 task",WorkspaceId=workspace.Id,ProjectId="project-demo",Priority=3,DueAtMs=3_600_000},0);
        var note=runtime.Notes.FromTemplate("technical","DEV6 demo",0,workspace.Id,"project-demo");runtime.Notes.LinkTask(note.Id,task.Id,"project-demo");
        runtime.Focus.Start("demo-focus",25,5,15,0,workspace.Id);runtime.Clipboard.HistoryEnabled=true;runtime.Clipboard.AddSynthetic("Safe synthetic text","demo",0);
        runtime.Launcher.AllowApplication("synthetic-editor","Synthetic Editor");var launch=runtime.Launcher.Execute("demo-launch","app.synthetic-editor",null,0);
        var brief=runtime.Briefing.Build("day",0);return new{Command="productivity-demo",Synthetic=true,Workspace=workspace,Task=task,Note=note,Focus=runtime.Focus.State.Active,Launch=launch,Briefing=brief,
            Modules=ProductivityInterfaceSections.All,RealClipboard=false,RealFiles=false,RealApplications=false,LiveIntegration="NOT TESTED"};
    }
    private static object Security()
    {
        using var runtime=new ProductivityRuntime();bool defaultClipboard=runtime.Clipboard.HistoryEnabled;
        var denied=runtime.Clipboard.AddSynthetic("Safe text","security",0);runtime.Clipboard.HistoryEnabled=true;var sensitive=runtime.Clipboard.AddSynthetic("password=do-not-store","security",0);
        string hash=StableHash.OfText("same");runtime.Files.Add(new(){Id="security-a",Path="/synthetic/a.txt",Size=4,ContentHash=hash});var plan=runtime.Files.PreviewOrganization();
        var fileDenied=runtime.Files.ApplyVirtual(plan.Id,null,0);var launchDenied=runtime.Launcher.Execute("unknown","unknown.action",null,0);
        runtime.ApplicationLauncher.FailNext=true;runtime.Launcher.AllowApplication("safe-mock","Safe Mock");var adapterFailure=runtime.Launcher.Execute("failure","app.safe-mock",null,0);
        var fake=runtime.Ai.Tools.Propose(new("dev6-fake","dev6-security","shell.execute","{}"));
        return new{Command="productivity-security",ClipboardHistoryDefault=defaultClipboard,DisabledStorageDenied=!denied.Success,SensitiveStorageDenied=!sensitive.Success,SensitiveEntries=runtime.Clipboard.Entries.Count,
            VirtualApplyDenied=!fileDenied.Success,UnknownLaunchDenied=!launchDenied.Success,AdapterFailureContained=!adapterFailure.Success,FakeToolRejected=!fake.Success,
            RealDesktopAccess=false,RealClipboardAccess=false,RealFilesystemAccess=false,RealProcessStarts=0,Protection="Typed allowlists and existing CapabilityBroker; no absolute content-classification guarantee"};
    }
    public static string Usage()=>"productivity-demo | productivity-preview DIR | productivity-benchmark | productivity-security";
}
