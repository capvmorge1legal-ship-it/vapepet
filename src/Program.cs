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
        if (ReleaseUpdate.TryRunHelper(args, out int updateStatus))
        {
            Environment.ExitCode = updateStatus;
            return;
        }
        if (AliveHeadless.TryRun(args, out int headlessStatus))
        {
            Environment.ExitCode = headlessStatus;
            return;
        }
        if (args != null && args.Length == 3 && string.Equals(args[0], "--animation-preview", StringComparison.OrdinalIgnoreCase))
        {
            if (!Rc2Profile.SetUp(args[2])) { Environment.ExitCode = 2; return; }
            Environment.ExitCode = VapePet.RenderAnimationPreview(args[1]);
            return;
        }
        if (args != null && args.Length == 3 && string.Equals(args[0], "--settings-preview", StringComparison.OrdinalIgnoreCase))
        {
            Environment.ExitCode = Rc2Profile.SetUp(args[2]) ? VapePet.RenderSettingsPreview(args[1]) : 2;
            return;
        }
        if (args != null && args.Length > 0 && string.Equals(args[0], "--ui-preview", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length != 3 || !Rc2Profile.SetUp(args[2]))
            {
                Environment.ExitCode = 2;
                return;
            }
            string path = args.Length > 1 ? args[1] : Path.Combine(Environment.CurrentDirectory, "ui-preview.png");
            int a = VapePet.RenderSettingsPreview(path);
            string dir = Path.GetDirectoryName(path) ?? Environment.CurrentDirectory;
            string widgets = Path.Combine(dir, "widgets-preview.png");
            int b = VapePet.RenderWidgetsPreview(widgets);
            Environment.ExitCode = a != 0 ? a : b;
            return;
        }
        bool releaseCandidate = ReleaseUpdate.Current.IsCandidate;
        if (args.Length != 0 && (!releaseCandidate || args.Length != 2 ||
            !string.Equals(args[0], "--rc2-isolated", StringComparison.OrdinalIgnoreCase)))
        {
            Environment.ExitCode = 2;
            return;
        }
        if (releaseCandidate && !Rc2Profile.SetUp(args.Length == 0 ? null : args[1]))
        {
            Environment.ExitCode = 2;
            return;
        }
        VapePet.Start();
    }
}
