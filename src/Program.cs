using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// точка входа для VapePet.exe (при запуске из PowerShell не используется)
static class VapePetProgram
{
    // открыть ссылку, папку или файл так, как это делает Проводник
    public static void Shell(string target, string args = null)
    {
        System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(target);
        if (args != null) psi.Arguments = args;
        psi.UseShellExecute = true;
        System.Diagnostics.Process.Start(psi);
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (ReleaseUpdate.TryRunHelper(args,out int updateExit))
        {
            Environment.ExitCode=updateExit;
            return;
        }
        if (ReleaseUpdate.TryDeliveryProbe(args,out int probeExit))
        {
            Environment.ExitCode=probeExit;
            return;
        }
        if (args.Length == 2 && args[0] == "--alpha-startup-test")
        {
            Environment.ExitCode = ProbeStartup(args[1]);
            return;
        }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        var defaultProfile = string.IsNullOrEmpty(local) ? null : Path.Combine(local, Rc2Profile.ProfileName);
        try
        {
            if(args.Length==0)defaultProfile=ReleaseUpdate.PinnedAlphaProfile()??defaultProfile;
            Environment.ExitCode = Run(args, defaultProfile, trace => VapePet.Start(trace));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            Rc2Profile.WriteStartupFailure(defaultProfile,[ex.Message]);
            Environment.ExitCode=3;
        }
    }

    static int Run(string[] args, string defaultProfile, Func<Action<string>, bool> start)
    {
        string mode = args.Length == 0 ? "--alpha-profile" : args[0];
        var stages = new List<string>();
        string startupLog = null;
        void Record(string stage)
        {
            stages.Add($"{DateTimeOffset.UtcNow:O} {stage}");
            if (startupLog == null) return;
            try { File.WriteAllLines(startupLog, stages, Encoding.UTF8); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine(ex.Message); }
        }
        int Fail(int code, string reason)
        {
            Console.Error.WriteLine(reason);
            Record(reason);
            if (startupLog == null && mode is ("--alpha-profile" or "--alpha-shadow"))
                Rc2Profile.WriteStartupFailure(defaultProfile, stages);
            return code;
        }

        try
        {
            Record(args.Length == 0 ? "Launch requested with default profile" : "Launch requested with explicit arguments");
            if (args.Length != 0 && (args.Length != 2 ||
                mode is not ("--alpha-profile" or "--alpha-shadow" or "--alpha-safety" or "--alpha-test")))
                return Fail(2, "Usage: VapePet.exe [--alpha-profile <absolute Alpha profile path>]");

            Record($"Selected mode {mode}");
            if(ReleaseUpdate.AlphaUpdateBlocksStartup())return Fail(3,"Идёт обновление экземпляра Alpha.");
            using var owner = Rc2Profile.Open(args.Length == 0 ? defaultProfile : args[1], out string profileError);
            if (owner == null) return Fail(3, profileError);
            startupLog = Rc2Profile.PathIn("logs", "startup.log");
            Record("Alpha profile open; writer lock held");
            if (mode == "--alpha-safety") return AliveHeadless.AlphaSafety();
            if (mode == "--alpha-test") return AliveHeadless.AlphaIntegration();

            Rc2Profile.Shadow = mode == "--alpha-shadow";
            return start(Record) ? 0 : Fail(3, "The Alpha runtime mutex is already held.");
        }
        catch (Exception ex)
        {
            string detail = ex.ToString();
            return Fail(4, detail.Length > 8192 ? detail[..8192] : detail);
        }
    }

    // Exercise the real no-argument routing, profile lock and Windows mutex without constructing a Form.
    static int ProbeStartup(string profile)
    {
        if (!Rc2Profile.TryAbsolutePath(profile, out profile) ||
            !string.Equals(Path.GetFileName(profile), Rc2Profile.ProfileName, StringComparison.OrdinalIgnoreCase) ||
            Directory.Exists(profile)) return 5;

        int invalid = Run(["--alpha-profile", "relative-profile"], profile,
            _ => throw new InvalidOperationException("Invalid profile reached WinForms"));
        if (invalid != 3) return 6;

        // RC1's startup guard rejects an existing named mutex.
        using var legacy = new Mutex(false, "VapePet_SingleInstance");
        return Run([], profile, trace => VapePet.Start(trace, reached =>
            reached("HEADLESS probe reached WinForms entry boundary")));
    }
}
