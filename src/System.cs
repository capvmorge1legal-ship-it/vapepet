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

partial class VapePet
{
    // ================= не мешать: полноэкранные игры/видео и экономия кадров =================
    bool hideInFullscreen = true, fsHidden; int fsCheckT, calmT;
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();

    // котик спокоен: ничего не летит, не идёт, не говорит — достаточно 10 кадров в секунду
    bool CalmNow()
    {
        if (activePetEvent != null || petPoseTime > 0 || changingOutfit > 0 || (HasMusicSession && mediaPlaying)) return false;
        if (mode != 0 || pendingMode >= 0 || roaming || chasing || dragging) return false;
        if (parts.Count > 0 || flyers.Count > 0 || texts.Count > 0 || guests.Count > 0) return false;
        if (sleeping) return true;
        return !me.Walking && !me.Jumping && me.PuffT == 0 && me.Shake == 0 && me.SweatT == 0 && typingT == 0 && shakeT == 0;
    }

    bool ForegroundFullscreen()
    {
        try
        {
            int st;
            if (SHQueryUserNotificationState(out st) == 0 && (st == 3 || st == 4)) return true;   // игра D3D на весь экран / режим презентации
            IntPtr fw = GetForegroundWindow();
            if (fw == IntPtr.Zero || fw == GetShellWindow() || fw == GetDesktopWindow()) return false;
            uint pid; GetWindowThreadProcessId(fw, out pid);
            if (pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id) return false;
            StringBuilder cls = new StringBuilder(64); GetClassName(fw, cls, 64);
            string c = cls.ToString();
            if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Windows.UI.Core.CoreWindow") return false;
            RECT r; if (!GetWindowRect(fw, out r)) return false;
            Rectangle sb = Screen.FromHandle(Handle).Bounds;
            return r.L <= sb.Left && r.T <= sb.Top && r.R >= sb.Right && r.B >= sb.Bottom;
        }
        catch { return false; }
    }

    void FullscreenCheck()
    {
        bool fs = hideInFullscreen && !MenuOpen && ForegroundFullscreen();
        if (fs == fsHidden) return;
        fsHidden = fs;
        if (fs)
        {
            try { if (roaming) EndRoam(); } catch { }
            try { if (chasing) EndChase(); } catch { }
            activePetEvent = null; petPoseTime = 0;
            texts.Clear();
            ShowWindow(Handle, 0);
            HideFloatingWidgets();
        }
        else { ShowWindow(Handle, 4); hudDirty = true; RenderFrame(); }
    }

    // ================= обновления с GitHub =================
    public const string AppVersion = "4.0.0";
    bool autoUpdate = true, updBusy, updSaid; string savedVer = "";
    const int UpdEvery = 30 * 60 * 60 * 6;      // раз в 6 часов (30 кадров в секунду)
    int updTick = UpdEvery - 30 * 120, updStart;   // первая проверка через 2 минуты после запуска

    void UpdateTick()
    {
        if (!updSaid && ++updStart > 30 * 8)
        {
            updSaid = true;
            if (ReleaseUpdate.StartupNotice == "rollback")
                LifeSay("Не удалось обновиться. Предыдущая версия восстановлена.");
            else if (ReleaseUpdate.StartupNotice == "updated")
                LifeSay("Версия " + ReleaseUpdate.Current +
                    (ReleaseUpdate.Current.IsCandidate ? " установлена. Для Яндекс Музыки нужно расширение 1.0.4 или новее." : " установлена."));
            else if (savedVer.Length > 0 && savedVer != ReleaseUpdate.Current.ToString())
                LifeSay("Я обновился до версии " + ReleaseUpdate.Current + "!");
            if (savedVer != ReleaseUpdate.Current.ToString() || keysPlain) SaveSettings();
        }
        if (++updTick < UpdEvery) return;
        updTick = 0;
        if (autoUpdate) CheckUpdate(false);
    }

    static bool RunningAsExe => string.Equals(Environment.ProcessPath, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Path.GetFileName(Application.ExecutablePath), "VapePet.exe", StringComparison.OrdinalIgnoreCase);

    void CheckUpdate(bool manual)
    {
        if (Rc2Profile.Active && (!ReleaseUpdate.Current.IsAlpha || !manual || Rc2Profile.Shadow)) return;
        if (updBusy) return;
        if (!RunningAsExe) { if (manual) LifeSay("Обновление доступно из VapePet.exe"); return; }
        updBusy = true;
        string channel = ReleaseUpdate.Current.Channel;
        if (manual) LifeSay("Проверяю обновления " + channel + "…");
        string executable = Application.ExecutablePath;
        void OnUi(Action action) { try { BeginInvoke(action); } catch (InvalidOperationException) { } }
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            ReleaseUpdate.Stage stage = null;
            try
            {
                var release = await ReleaseUpdate.FindAsync();
                if (release != null)
                    stage = await ReleaseUpdate.PrepareAsync(release, executable, message => OnUi(() => LifeSay(message)));
                OnUi(() =>
                {
                    if (stage == null)
                    {
                        updBusy = false;
                        if (manual) LifeSay("Установлена последняя версия " + channel + " " + ReleaseUpdate.Current);
                        return;
                    }
                    if (ReleaseUpdate.Current.IsAlpha && MessageBox.Show(this,
                        "Установить " + release.Version + " в текущую папку Alpha и перезапустить VapePet?",
                        "Обновления Alpha",MessageBoxButtons.YesNo,MessageBoxIcon.Question) != DialogResult.Yes)
                    {
                        ReleaseUpdate.RemoveStage(stage.Path);
                        updBusy=false;
                        return;
                    }
                    ApplyUpdate(stage, release.Version);
                });
            }
            catch (Exception ex)
            {
                OnUi(() =>
                {
                    updBusy = false;
                    GuardLog("обновление", ex);
                    if (manual) LifeSay(ex is InvalidDataException ? ex.Message : "Не удалось получить обновление из GitHub или записать EXE.");
                });
            }
        });
    }

    void ApplyUpdate(ReleaseUpdate.Stage stage, ReleaseVersion version)
    {
        try
        {
            LifeSay("Обновляюсь до " + version + " и перезапускаюсь…");
            SaveSettings();
            ReleaseUpdate.BeginReplacement(stage, Rc2Profile.DirectoryPath, () =>
            {
                restarting = true;
                try { timer.Stop(); FreeDib(); } catch { }
                Application.Exit();
            });
        }
        catch (Exception ex)
        {
            updBusy = false;
            ReleaseUpdate.RemoveStage(stage.Path);
            GuardLog("помощник обновления", ex);
            LifeSay("Не удалось запустить обновление. Текущая версия сохранена.");
        }
    }
}
