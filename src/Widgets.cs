using System.Drawing.Imaging;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

partial class VapePet
{
    FloatingWidget weatherFloat, infoFloat, musicFloat, quickFloat, aliveFloat;
    public bool floatingWidgets = true, musicWidgetShow = true, quickWidgetShow = false, aliveWidgetShow = true;
    public Point? weatherWidgetPos, infoWidgetPos, musicWidgetPos, quickWidgetPos, aliveWidgetPos;
    public Size weatherWidgetSize = Size.Empty, infoWidgetSize = Size.Empty, musicWidgetSize = Size.Empty, quickWidgetSize = Size.Empty;
    public bool aliveWidgetExpanded;
    ToolStripMenuItem weatherToggle, infoToggle, musicToggle, quickToggle, aliveToggle, floatingToggle, networkToggle, mainNetworkToggle;
    readonly HashSet<string> pinnedWidgets = new HashSet<string>();
    const int DefaultWidgetWidth = 240, WidgetPadding = 4;
    int sharedWidgetWidth = DefaultWidgetWidth;
    bool showWidgetBounds;
    Point? widgetRowPosition;
    Point widgetRowDisplayPosition;
    bool AlphaDocked => alphaSession != null && !floatingWidgets;
    bool WidgetsAllowed => !fsHidden && (floatingWidgets || alphaSession != null);
    bool HasWidgetRow => widgetRowPosition.HasValue && !AlphaDocked;
    bool widgetRowPinned;
    bool widgetRowVertical;
    int widgetsTick;

    IEnumerable<FloatingWidget> VisibleWidgets()
    {
        foreach (var widget in new[] { weatherFloat, infoFloat, musicFloat, quickFloat, aliveFloat })
            if (widget != null && !widget.IsDisposed && widget.Visible) yield return widget;
    }

    bool IsRowLeader(FloatingWidget widget)
    {
        foreach (var visible in VisibleWidgets()) return ReferenceEquals(widget, visible);
        return false;
    }

    void ToggleWidgetRow(FloatingWidget source)
    {
        if (AlphaDocked) return;
        if (widgetRowPosition.HasValue)
        {
            widgetRowPosition = null;
            widgetRowPinned = false;
            if (weatherFloat != null && weatherWidgetPos.HasValue) weatherFloat.Location = weatherWidgetPos.Value;
            if (infoFloat != null && infoWidgetPos.HasValue) infoFloat.Location = infoWidgetPos.Value;
            if (musicFloat != null && musicWidgetPos.HasValue) musicFloat.Location = musicWidgetPos.Value;
            if (quickFloat != null && quickWidgetPos.HasValue) quickFloat.Location = quickWidgetPos.Value;
            if (aliveFloat != null && aliveWidgetPos.HasValue) aliveFloat.Location = aliveWidgetPos.Value;
        }
        else
        {
            weatherWidgetPos = weatherFloat?.Location;
            infoWidgetPos = infoFloat?.Location;
            musicWidgetPos = musicFloat?.Location;
            quickWidgetPos = quickFloat?.Location;
            aliveWidgetPos = aliveFloat?.Location;
            if (source == null)
                foreach (var widget in VisibleWidgets()) { source = widget; break; }
            if (source == null) return;
            widgetRowPosition = source.Location;
        }
        SyncFloatingVisibility();
        foreach (var widget in VisibleWidgets()) widget.Invalidate();
        SaveSettings();
    }

    void PositionWidgetRow()
    {
        if (AlphaDocked)
        {
            var visible = new List<FloatingWidget>(VisibleWidgets());
            var positions = DockWidgets(PetScreen.WorkingArea,visible.ConvertAll(widget=>widget.Size),
                Math.Max(6,(int)Math.Round(12*DeviceDpi/96f)));
            for(int i=0;i<visible.Count;i++)
                if(visible[i].Location!=positions[i])visible[i].Location=positions[i];
            return;
        }
        if (!widgetRowPosition.HasValue) return;
        int gap = Math.Max(1, (int)Math.Round(6 * DeviceDpi / 96f));
        int width = 0, height = 0;
        foreach (var widget in VisibleWidgets())
        {
            if (widgetRowVertical)
            {
                width = Math.Max(width, widget.Width);
                height += (height == 0 ? 0 : gap) + widget.Height;
            }
            else
            {
                width += (width == 0 ? 0 : gap) + widget.Width;
                height = Math.Max(height, widget.Height);
            }
        }
        if (width == 0) return;
        Point anchor = widgetRowPosition.Value;
        Rectangle area = Screen.FromPoint(anchor).WorkingArea;
        anchor = new Point(Math.Clamp(anchor.X, area.Left, Math.Max(area.Left, area.Right - width)),
            Math.Clamp(anchor.Y, area.Top, Math.Max(area.Top, area.Bottom - height)));
        widgetRowDisplayPosition = anchor;
        Point cursor = anchor;
        foreach (var widget in VisibleWidgets())
        {
            Point position = cursor;
            position.Offset(widgetRowVertical ? width - widget.Width : 0,
                widgetRowVertical ? 0 : (height - widget.Height) / 2);
            if (widget.Location != position) widget.Location = position;
            cursor.Offset(widgetRowVertical ? 0 : widget.Width + gap,
                widgetRowVertical ? widget.Height + gap : 0);
        }
    }

    void PositionFreshAlphaWidgets()
    {
        if(alphaSession==null || AlphaDocked || HasWidgetRow)return;
        var widgets = new List<FloatingWidget>(VisibleWidgets());
        var positions=DockWidgets(PetScreen.WorkingArea,widgets.ConvertAll(widget=>widget.Size),
            Math.Max(6,(int)Math.Round(12*DeviceDpi/96f)));
        for(int i=0;i<widgets.Count;i++)
        {
            var widget=widgets[i];
            Point? saved=ReferenceEquals(widget,weatherFloat)?weatherWidgetPos:
                ReferenceEquals(widget,infoFloat)?infoWidgetPos:
                ReferenceEquals(widget,musicFloat)?musicWidgetPos:
                ReferenceEquals(widget,aliveFloat)?aliveWidgetPos:quickWidgetPos;
            if(!saved.HasValue && !widget.LayoutInProgress && widget.Location!=positions[i])widget.Location=positions[i];
        }
    }

    internal static Point FitWidget(Rectangle area,Point origin,Size size) => new(
        Math.Clamp(origin.X,area.Left,Math.Max(area.Left,area.Right-size.Width)),
        Math.Clamp(origin.Y,area.Top,Math.Max(area.Top,area.Bottom-size.Height)));

    internal static Point[] DockWidgets(Rectangle area,IReadOnlyList<Size> sizes,int gap)
    {
        var positions=new Point[sizes.Count];
        if(sizes.Count==0)return positions;
        int widest=0;
        foreach(var size in sizes)widest=Math.Max(widest,size.Width);
        int right=area.Right-gap, top=area.Top+gap;
        for(int i=0;i<sizes.Count;i++)
        {
            var size=sizes[i];
            if(i>0&&top+size.Height>area.Bottom-gap)
            {
                top=area.Top+gap;
                right-=widest+gap;
            }
            positions[i]=FitWidget(area,new Point(right-size.Width,top),size);
            top+=size.Height+gap;
        }
        return positions;
    }

    void ToggleWidgetPlacement()
    {
        floatingWidgets=!floatingWidgets;
        if(floatingWidgets&&alphaSession!=null)DisposeFloatingWidgets();
        EnsureFloatingWidgets();
        SaveSettings();
        HudChanged();
    }

    void SetWidgetRowDirection(FloatingWidget source, bool vertical)
    {
        widgetRowVertical = vertical;
        if (!HasWidgetRow) { ToggleWidgetRow(source); return; }
        PositionWidgetRow();
        SaveSettings();
    }
    bool uiPreviewData;

    void EnsureFloatingWidgets()
    {
        if (!WidgetsAllowed) { ShowFloatingWidgets(); return; }
        if (wxShow && (weatherFloat == null || weatherFloat.IsDisposed))
            weatherFloat = NewWidget("weather", new Size(240, 112), weatherWidgetPos, weatherWidgetSize, DrawWeatherFloat, delegate { wxShow = false; SaveSettings(); HudChanged(); });
        if (panelShow && (infoFloat == null || infoFloat.IsDisposed))
            infoFloat = NewWidget("info", new Size(240, InfoHeight()), infoWidgetPos, infoWidgetSize, DrawInfoFloat, delegate { panelShow = false; SaveSettings(); HudChanged(); });
        if (musicWidgetShow && (musicFloat == null || musicFloat.IsDisposed))
            musicFloat = NewWidget("music", new Size(200, MusicCardHeight), musicWidgetPos, Size.Empty, DrawMusicFloat, delegate { musicWidgetShow = false; SaveSettings(); });
        if (quickWidgetShow && (quickFloat == null || quickFloat.IsDisposed))
            quickFloat = NewWidget("quick", new Size(280, 158), quickWidgetPos, quickWidgetSize, DrawQuickFloat, delegate { quickWidgetShow = false; SaveSettings(); });
        if (aliveWidgetShow && (aliveFloat == null || aliveFloat.IsDisposed))
            aliveFloat = NewWidget("alive", new Size(240, AliveHeight()), aliveWidgetPos, Size.Empty, DrawAliveFloat, delegate { aliveWidgetShow = false; SaveSettings(); });
        ShowFloatingWidgets();
    }

    FloatingWidget NewWidget(string id, Size baseSize, Point? saved, Size savedSize, Action<Graphics, Rectangle> draw, Action hide)
    {
        Rectangle wa = PetScreen.WorkingArea;
        Size actualSize = savedSize.Width > 0 && savedSize.Height > 0 ? savedSize : baseSize;
        Point pos;
        if (saved.HasValue) pos = saved.Value;
        else if (id == "weather") pos = new Point(wa.Left + 24, wa.Top + 24);
        else if (id == "info") pos = new Point(wa.Left + 24, wa.Top + 190);
        else if (id == "quick") pos = new Point(wa.Right - actualSize.Width - 24, wa.Top + 24);
        else if (id == "alive") pos = new Point(wa.Right - actualSize.Width - 24, wa.Top + 440);
        else pos = new Point(wa.Right - actualSize.Width - 24, wa.Top + 262);
        FloatingWidget w = new FloatingWidget(this, id, baseSize, actualSize, pos, draw, hide);
        w.LayoutChanged = delegate (Point p, Size? size) {
            if (!widgetRowPosition.HasValue && !AlphaDocked)
            {
                if (id == "weather") weatherWidgetPos = p;
                else if (id == "info") infoWidgetPos = p;
                else if (id == "music") musicWidgetPos = p;
                else if (id == "alive") aliveWidgetPos = p;
                else quickWidgetPos = p;
            }
            if (size.HasValue)
            {
                if (id == "weather") weatherWidgetSize = size.Value;
                else if (id == "info") infoWidgetSize = size.Value;
                else if (id == "music") musicWidgetSize = size.Value;
                else if (id == "quick") quickWidgetSize = size.Value;
            }
            PositionWidgetRow();
            SaveSettings();
        };
        return w;
    }

    void SyncFloatingVisibility() { EnsureFloatingWidgets(); HudChanged(); }

    void ShowFloatingWidgets()
    {
        if (weatherToggle != null) weatherToggle.Checked = wxShow;
        if (infoToggle != null) infoToggle.Checked = panelShow;
        if (networkToggle != null) networkToggle.Checked = panelShow;
        if (mainNetworkToggle != null) mainNetworkToggle.Checked = panelShow;
        if (musicToggle != null) musicToggle.Checked = musicWidgetShow;
        if (quickToggle != null) quickToggle.Checked = quickWidgetShow;
        if (aliveToggle != null) aliveToggle.Checked = aliveWidgetShow;
        if (floatingToggle != null) floatingToggle.Checked = floatingWidgets;
        UpdateWeatherMenu();
        if (!WidgetsAllowed) { HideFloatingWidgets(); return; }
        bool shown = SetWidgetVisible(weatherFloat, wxShow);
        shown |= SetWidgetVisible(infoFloat, panelShow);
        shown |= SetWidgetVisible(musicFloat, musicWidgetShow);
        shown |= SetWidgetVisible(quickFloat, quickWidgetShow);
        shown |= SetWidgetVisible(aliveFloat, aliveWidgetShow);
        PositionFreshAlphaWidgets();
        PositionWidgetRow();
        if (shown && !MenuOpen && !NoteOver)
        {
            var catWindow = roaming ? (Form)roamWin : chasing ? chaseWin : this;
            if (catWindow?.IsHandleCreated == true)
                SetWindowPos(catWindow.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }
    }

    static bool SetWidgetVisible(FloatingWidget f, bool on)
    {
        if (f == null || f.IsDisposed) return false;
        if (on)
        {
            f.KeepOnScreen();
            if (!f.Visible) { f.Show(); return true; }
        }
        else if (f.Visible) f.Hide();
        return false;
    }

    void HideFloatingWidgets()
    {
        foreach (Form f in new Form[] { weatherFloat, infoFloat, musicFloat, quickFloat, aliveFloat })
            try { if (f != null && !f.IsDisposed) f.Hide(); } catch { }
    }

    void ShowAllWidgets()
    {
        wxShow = true; panelShow = true; musicWidgetShow = true; quickWidgetShow = true; aliveWidgetShow = true; floatingWidgets = true;
        EnsureFloatingWidgets(); SaveSettings(); HudChanged();
    }

    void ResetWidgetLayout()
    {
        widgetRowPosition = null; widgetRowPinned = false;
        weatherWidgetPos = infoWidgetPos = musicWidgetPos = quickWidgetPos = aliveWidgetPos = null;
        weatherWidgetSize = infoWidgetSize = musicWidgetSize = quickWidgetSize = Size.Empty;
        DisposeFloatingWidgets();
        EnsureFloatingWidgets(); SaveSettings(); HudChanged();
    }

    void DisposeFloatingWidgets()
    {
        weatherFloat?.Dispose();
        infoFloat?.Dispose();
        musicFloat?.Dispose();
        quickFloat?.Dispose();
        aliveFloat?.Dispose();
        weatherFloat = infoFloat = musicFloat = quickFloat = aliveFloat = null;
    }

    void WidgetsTick()
    {
        if (++widgetsTick < 15) return;
        widgetsTick = 0;
        EnsureFloatingWidgets();
        foreach (FloatingWidget w in new FloatingWidget[] { weatherFloat, infoFloat, musicFloat, quickFloat, aliveFloat })
            try { if (w != null && !w.IsDisposed && w.Visible) w.RefreshContent(); } catch { }
        PositionWidgetRow();
    }

    AliveMonitorSnapshot aliveMonitorSnapshot;
    float aliveSmoothEnergy, aliveSmoothJoy, aliveSmoothCuriosity, aliveSmoothCalm;
    bool aliveSmoothInitialized;
    bool ExpandedAliveFits => uiPreviewData || PetScreen.WorkingArea.Height >= 648*DeviceDpi/96f;
    int AliveHeight() => aliveWidgetExpanded && ExpandedAliveFits ? 640 : 268;
    static Rectangle AliveExpand(int width) => new Rectangle(width - 80, 6, 22, 23);
    static Rectangle AliveLike(int width, int height) => new Rectangle(12, height - 34, (width - 30) / 2, 24);
    static Rectangle AliveDislike(int width, int height) => new Rectangle(18 + (width - 30) / 2, height - 34, (width - 30) / 2, 24);

    long aliveMonitorNextRefresh;

    void RefreshAliveMonitor()
    {
        long now = Environment.TickCount64;
        if (now < aliveMonitorNextRefresh) return;
        // The layout and the other widgets keep their existing refresh rate.
        aliveMonitorNextRefresh = now + 900;
        aliveMonitorSnapshot = CaptureAliveMonitor();
        if (!aliveSmoothInitialized)
        {
            aliveSmoothEnergy = aliveMonitorSnapshot.Energy;
            aliveSmoothJoy = aliveMonitorSnapshot.Joy;
            aliveSmoothCuriosity = aliveMonitorSnapshot.Curiosity;
            aliveSmoothCalm = aliveMonitorSnapshot.Calm;
            aliveSmoothInitialized = true;
        }
        else
        {
            aliveSmoothEnergy += (aliveMonitorSnapshot.Energy - aliveSmoothEnergy) * .35f;
            aliveSmoothJoy += (aliveMonitorSnapshot.Joy - aliveSmoothJoy) * .35f;
            aliveSmoothCuriosity += (aliveMonitorSnapshot.Curiosity - aliveSmoothCuriosity) * .35f;
            aliveSmoothCalm += (aliveMonitorSnapshot.Calm - aliveSmoothCalm) * .35f;
        }
    }

    void AliveWidgetClick(Point point, int width, int height)
    {
        if (AliveExpand(width).Contains(point))
        {
            if (alphaSession != null && !ExpandedAliveFits)
            {
                BeginInvoke((Action)ShowAliveInspector);
                return;
            }
            aliveWidgetExpanded = !aliveWidgetExpanded;
            SaveSettings();
            aliveFloat?.RefreshContent();
        }
        else if (AliveLike(width, height).Contains(point)) RateAlive(VapePetApp.Alive.AliveSignal.Positive);
        else if (AliveDislike(width, height).Contains(point)) RateAlive(VapePetApp.Alive.AliveSignal.Negative);
        else return;
        aliveFloat?.Invalidate();
    }

    static string AliveModeText(string value) => value switch
    {
        "Autonomous" => "Автономный", "Calm" => "Спокойный", "Working" => "Рабочий",
        "Musical" => "Музыкальный", "Active" => "Активный", "DoNotDisturb" => "Не беспокоить",
        "Manual" => "Ручной", _ => value
    };
    static string AlivePersonalityText(string value) => value switch
    {
        "Balanced" => "Уравновешенный", "Curious" => "Любопытный", "Calm" => "Спокойный", _ => value
    };
    static string AliveActionText(string value) => value switch
    {
        "Rest" => "Отдых", "Walk" => "Прогулка", "Explore" => "Исследование",
        "Stretch" => "Разминка", "Sleep" => "Сон", "Groom" => "Уход за шерстью", _ => value
    };
    static string AliveMemoryText(string value) => value switch
    {
        "Off" => "выключена", "Inactive" => "ожидает", "Empty" => "пустая", "Loaded" => "загружена",
        "Saved" => "сохранена", "Recovered" => "восстановлена", "UnsupportedVersion" => "новый формат защищён",
        "Invalid" => "ошибка данных", _ => value
    };

    void DrawAliveFloat(Graphics g, Rectangle r)
    {
        if (aliveMonitorSnapshot == null) RefreshAliveMonitor();
        AliveMonitorSnapshot data = aliveMonitorSnapshot;
        DrawWidgetShell(g, r, "ALIVE", MenuAc, compact: true);
        Color status = data.RuntimeError ? Color.FromArgb(239, 99, 99) : data.Enabled ? Color.FromArgb(84, 220, 112) : Color.FromArgb(125, 136, 154);
        using (Brush led = new SolidBrush(status)) g.FillEllipse(led, 13, 16, 8, 8);
        Rectangle expand = AliveExpand(r.Width);
        using (Pen ep = new Pen(Color.FromArgb(210, 226, 238), 1.5f))
        {
            int cx = expand.X + 11, cy = expand.Y + 11;
            g.DrawLine(ep, cx - 5, cy, cx + 5, cy);
            if (r.Height < 640) g.DrawLine(ep, cx, cy - 5, cx, cy + 5);
        }

        using Font label = new Font("Segoe UI", 10f, GraphicsUnit.Pixel);
        using Font small = new Font("Segoe UI", 11f, GraphicsUnit.Pixel);
        using Font semibold = new Font("Segoe UI Semibold", 11f, FontStyle.Bold, GraphicsUnit.Pixel);
        using Brush text = new SolidBrush(Color.FromArgb(238, 243, 249));
        using Brush dim = new SolidBrush(Color.FromArgb(157, 172, 194));
        string[] names = { "Энергия", "Радость", "Любопытство", "Спокойствие" };
        float[] values = { aliveSmoothEnergy, aliveSmoothJoy, aliveSmoothCuriosity, aliveSmoothCalm };
        Color[] colors = { Color.FromArgb(255, 174, 82), Color.FromArgb(245, 110, 154), Color.FromArgb(83, 200, 235), Color.FromArgb(126, 211, 153) };
        for (int i = 0; i < 4; i++)
        {
            int y = 42 + i * 22;
            g.DrawString(names[i], label, dim, 13, y);
            g.DrawString(((int)Math.Round(Math.Clamp(values[i], 0, 1) * 100)).ToString() + "%", label, text, r.Width - 37, y);
            Rectangle bar = new Rectangle(86, y + 11, Math.Max(20, r.Width - 128), 5);
            using (Brush back = new SolidBrush(Color.FromArgb(55, 68, 88))) g.FillRectangle(back, bar);
            using (Brush fill = new SolidBrush(colors[i]))
                g.FillRectangle(fill, bar.X, bar.Y, bar.Width * Math.Clamp(values[i], 0, 1), bar.Height);
        }
        using (StringFormat ellipsis = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
        {
            g.DrawString(AlivePersonalityText(data.Personality) + " · " + AliveModeText(data.Mode), small, dim,
                new RectangleF(13, 133, r.Width - 26, 17), ellipsis);
            g.DrawString(AliveActionText(data.Action), semibold, text, new RectangleF(13, 151, r.Width - 26, 17), ellipsis);
            string phase = data.Phase switch { "Prepare" => "подготовка", "Perform" => "выполнение",
                "Finish" => "завершение", "Recovery" => "восстановление", _ => "ожидание" };
            g.DrawString(data.Animation + " · " + phase + (data.RemainingTicks > 0 ? " · " +
                Math.Ceiling(data.RemainingTicks / 30.0).ToString("0") + " с" : ""), small, dim,
                new RectangleF(13, 169, r.Width - 26, 17), ellipsis);
        }
        TextRenderer.DrawText(g, "Причина: " + data.Reason, label, new Rectangle(13, 188, r.Width - 26, 28),
            Color.FromArgb(157, 172, 194), TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);

        if (r.Height >= 640)
        {
            string[] rows = data.SchedulerState != null
            ? [
                "Checkpoint: " + data.Memory,
                "Планы завершены: " + data.Completed,
                "Анимации: " + data.AnimationCompleted + " / " + data.AnimationStarted,
                "Отмены: " + data.AnimationCancelled + " · отказы: " + data.AnimationSkipped,
                "Причина отмены: " + data.LastCancelReason,
                "RAM: " + (data.RssBytes / 1048576.0).ToString("0.0") + " МБ · CPU: " +
                    (data.CpuPercent >= 0 ? data.CpuPercent.ToString("0.0") + "%" : "—"),
                "Ошибки: " + data.CaptureErrors + " · ручные анимации: " + data.ManualCompleted,
                "Scheduler: " + data.SchedulerState,
                "Director: " + data.DirectorState
            ]
            : new[] {
                "Память: " + AliveMemoryText(data.Memory),
                "ALIVE завершено: " + data.Completed + " · оценки: " + data.Feedback,
                "Анимации: " + data.AnimationCompleted + " / запусков " + data.AnimationStarted,
                "Отмены: " + data.AnimationCancelled + " · пропуски: " + data.AnimationSkipped,
                "Причина отмены: " + data.LastCancelReason,
                "RAM: " + (data.RssBytes / 1048576.0).ToString("0.0") + " МБ · CPU: " +
                    (data.CpuPercent >= 0 ? data.CpuPercent.ToString("0.0") + "%" : "—"),
                "BPM: " + (data.Bpm > 0 ? data.Bpm.ToString("0.0") : "—") + " · уверенность " + ((int)Math.Round(data.TempoConfidence * 100)) + "%",
                "Музыка: " + data.MusicProfile + " · циклы " + data.MusicCycles,
                "Ошибки аудиозахвата: " + data.CaptureErrors + " · ручные: " + data.ManualCompleted
            };
            for (int i = 0; i < rows.Length; i++)
            {
                Brush color = i == 8 && data.CaptureErrors > 0 || i == 3 && data.AnimationCancelled > 0 ? Brushes.Salmon : dim;
                g.DrawString(rows[i], small, color, new RectangleF(13, 216 + i * 21, r.Width - 26, 18),
                    new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
            }
            if (data.SchedulerState != null)
                TextRenderer.DrawText(g, (data.Plan ?? "Idle") + " • Scheduler " + data.SchedulerState +
                    " • Director " + data.DirectorState, label, new Rectangle(13, 408, r.Width - 26, 34),
                    Color.FromArgb(157, 172, 194), TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
            else
                TextRenderer.DrawText(g, "Привычки · " + data.Habits, label, new Rectangle(13, 408, r.Width - 26, 32),
                Color.FromArgb(157, 172, 194), TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
            g.DrawString("Последние события анимаций", semibold, text, 13, 446);
            int shown = Math.Min(7, data.AnimationHistory?.Length ?? 0);
            for (int i = 0; i < shown; i++)
                g.DrawString(data.AnimationHistory[i], label, dim, new RectangleF(13, 467 + i * 18, r.Width - 26, 16),
                    new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
        }

        DrawAliveRatingButton(g, AliveLike(r.Width, r.Height), "Нравится", data.Enabled, true);
        DrawAliveRatingButton(g, AliveDislike(r.Width, r.Height), "Не нравится", data.Enabled, false);
    }

    static void DrawAliveRatingButton(Graphics g, Rectangle r, string text, bool enabled, bool positive)
    {
        using GraphicsPath shape = RoundRect(r.X, r.Y, r.Width, r.Height, 8);
        using Brush fill = new SolidBrush(enabled ? Color.FromArgb(43, 57, 76) : Color.FromArgb(32, 39, 51));
        g.FillPath(fill, shape);
        using Font font = new Font("Segoe UI", 10f, GraphicsUnit.Pixel);
        TextRenderer.DrawText(g, (positive ? "+  " : "−  ") + text, font, r,
            enabled ? Color.FromArgb(229, 237, 246) : Color.FromArgb(105, 115, 132),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    static Rectangle InfoExpand(int width) => new Rectangle(width - 86, 6, 24, 24);
    static Rectangle InfoRowBounds(int index, int width) => new Rectangle(8, 37 + index * 22, width - 16, 20);
    int InfoHeight() => 43 + Math.Max(1, Math.Min(5, (uiPreviewData ? PreviewPanelRows() : PanelRows()).Count)) * 22;

    void DrawWidgetShell(Graphics g, Rectangle r, string title, Color accent, string icon = "", bool compact = false, bool divider = true)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        if (divider)
        using (Pen shine = new Pen(Color.FromArgb(70, 255, 255, 255), 1f))
            g.DrawLine(shine, 18, 35, r.Width - 18, 35);

        using (Font ft = new Font("Segoe UI Semibold", compact ? 14f : 17f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (SolidBrush tb = new SolidBrush(Color.FromArgb(245, 248, 252)))
            g.DrawString(title, ft, tb, compact ? 30 : icon.Length == 0 ? 16 : 51, 10);
        if (icon == "lightning")
            using (Brush ib = new SolidBrush(MenuAc))
                g.FillPolygon(ib, new[] { new Point(30, 8), new Point(19, 23), new Point(26, 23),
                    new Point(22, 35), new Point(39, 17), new Point(30, 17), new Point(35, 8) });


    }

    void DrawWeatherFloat(Graphics g, Rectangle r)
    {
        Color ac = Color.FromArgb(255, 192, 101);
        DrawWidgetShell(g, r, "", ac);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        Rectangle sky = new Rectangle(4, 4, r.Width - 8, r.Height - 8);
        using (GraphicsPath sp = RoundRect(sky.X, sky.Y, sky.Width, sky.Height, 12))
        {
            GraphicsState st = g.Save(); g.SetClip(sp);
            using (LinearGradientBrush sb = new LinearGradientBrush(sky, Color.FromArgb(24, 27, 54), Color.FromArgb(83, 59, 90), 90f)) g.FillRectangle(sb, sky);
            using (SolidBrush star = new SolidBrush(Color.FromArgb(125, 235, 240, 255)))
            {
                for (int i = 0; i < 28; i++)
                {
                    int sx = sky.X + 8 + ((i * 37) % Math.Max(12, sky.Width - 20));
                    int sy = sky.Y + 6 + ((i * 19) % Math.Max(10, sky.Height / 2));
                    float rr = (i % 4 == 0) ? 1.8f : 1.0f; g.FillEllipse(star, sx, sy, rr, rr);
                }
            }
            using (SolidBrush city = new SolidBrush(Color.FromArgb(145, 12, 18, 31)))
            {
                int baseY = sky.Bottom - 6;
                for (int x = sky.X; x < sky.Right; x += 14)
                {
                    int hh = 13 + ((x * 7) % 30);
                    g.FillRectangle(city, x, baseY - hh, 11, hh + 6);
                }
            }
            using (SolidBrush warm = new SolidBrush(Color.FromArgb(150, 255, 153, 52)))
            {
                for (int x = sky.X + 9, i = 0; x < sky.Right - 10; x += 28, i++)
                {
                    int yy = sky.Bottom - 15 - ((i * 7) % 22);
                    g.FillRectangle(warm, x, yy, 2, 3);
                }
            }
            g.Restore(st);
        }

        using (Font city = new Font("Segoe UI Semibold", 14f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (StringFormat cityFormat = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            g.DrawString(string.IsNullOrWhiteSpace(wxCity) ? "Погода" : wxCity, city, Brushes.White,
                new RectangleF(39, 9, r.Width - 98, 24), cityFormat);
        g.FillPolygon(Brushes.WhiteSmoke, new[] { new Point(17, 20), new Point(29, 20), new Point(23, 29) });
        g.FillEllipse(Brushes.WhiteSmoke, 17, 13, 12, 12);
        g.FillEllipse(Brushes.MidnightBlue, 21, 17, 4, 4);

        using (Font temp = new Font("Segoe UI Semibold", 30f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font mid = new Font("Segoe UI Semibold", 14f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font small = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (Brush white = new SolidBrush(Color.FromArgb(248, 250, 253)))
        using (Brush dim = new SolidBrush(Color.FromArgb(206, 218, 234)))
        {
            if (!wxOk)
            {
                g.DrawString(wxErr != null ? "Нет связи" : "Загрузка…", mid, white, 17, 49);
                return;
            }
            int t = (int)Math.Round(wxTemp), fl = (int)Math.Round(wxFeels);
            string ts = (t < 0 ? "−" + (-t) : (t > 0 ? "+" + t : "0")) + "°";
            g.DrawString(ts, temp, white, 17, 32);
            g.DrawString(WxText(wxCode), mid, white, 18, 66);
            g.DrawString("Ощущается " + (fl < 0 ? "−" + (-fl) : fl.ToString()) + "°", small, dim, 18, 82);
            g.DrawString("Ветер " + wxWind.ToString("0") + " м/с", small, dim, 18, 95);
        }

        if (wxCode == 0)
        {
            using (Brush sun = new SolidBrush(Color.FromArgb(255, 208, 104))) g.FillEllipse(sun, r.Width - 60, 41, 29, 29);
            return;
        }

        using (SolidBrush cloud = new SolidBrush(Color.FromArgb(225, 238, 242, 250)))
        using (Pen cloudEdge = new Pen(Color.FromArgb(90, 255, 255, 255), 1f))
        {
            GraphicsState icon = g.Save();
            g.TranslateTransform(r.Width - 45, 55);
            g.ScaleTransform(0.70f, 0.70f);
            const float cx = 0, cy = 0;
            g.FillEllipse(cloud, cx - 28, cy - 3, 30, 19);
            g.FillEllipse(cloud, cx - 13, cy - 17, 30, 30);
            g.FillEllipse(cloud, cx + 3, cy - 5, 28, 20);
            g.FillRectangle(cloud, cx - 22, cy + 2, 45, 12);
            g.DrawArc(cloudEdge, cx - 13, cy - 17, 30, 30, 190, 155);
            if (wxCode >= 51)
            {
                bool snow = (wxCode >= 71 && wxCode <= 77) || wxCode == 85 || wxCode == 86;
                using (Pen streak = new Pen(snow ? Color.WhiteSmoke : Color.FromArgb(126, 204, 255), 2f))
                    for (int i = -13; i <= 13; i += 13)
                        if (snow) g.DrawEllipse(streak, cx + i, cy + 20, 3, 3);
                        else g.DrawLine(streak, cx + i + 3, cy + 19, cx + i, cy + 27);
            }
            g.Restore(icon);
        }
    }

    List<PRow> PreviewPanelRows()
    {
        return new List<PRow> {
            new PRow { Text = "VPN · Финляндия, Хельсинки", Dot = Color.FromArgb(84, 220, 112) },
            new PRow { Text = "Интернет: 46 Мбит/с", Dot = Color.FromArgb(84, 220, 112) },
            new PRow { Text = "↓ 6,1 Мбит/с    ↑ 4,5 Мбит/с", Dot = Color.Empty },
            new PRow { Text = "$ 82,27      € 90,29", Dot = Color.Empty }
        };
    }

    void DrawInfoFloat(Graphics g, Rectangle r)
    {
        DrawWidgetShell(g, r, "VapePet", Color.FromArgb(76, 205, 218), compact: true);
        Paw(g, 19, 19, 5, MenuAc);
        List<PRow> rows = uiPreviewData ? PreviewPanelRows() : PanelRows();
        using (Font f = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (StringFormat format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
        {
            int shown = Math.Min(5, rows.Count);
            for (int i = 0; i < shown; i++)
            {
                PRow pr = rows[i];
                RectangleF rr = InfoRowBounds(i, r.Width);
                float y = rr.Y;
                using (GraphicsPath p = RoundRect(rr.X, rr.Y, rr.Width, rr.Height, 8))
                using (LinearGradientBrush b = new LinearGradientBrush(rr, Color.FromArgb(52, 47, 64, 85), Color.FromArgb(35, 29, 39, 56), 0f))
                    g.FillPath(b, p);

                float tx = 16;
                if (pr.Dot != Color.Empty)
                {
                    using (Brush halo = new SolidBrush(Color.FromArgb(40, pr.Dot))) g.FillEllipse(halo, 17, y + 6, 12, 12);
                    using (Brush d = new SolidBrush(pr.Dot)) g.FillEllipse(d, 20, y + 9, 6, 6);
                    tx = 29;
                }
                bool rates = i == rows.Count - 1 && !uiPreviewData;
                using (Brush tb = new SolidBrush(pr.TextC))
                {
                    g.DrawString(pr.Text, f, tb, new RectangleF(tx, y + 3, rr.Right - tx - (rates ? 24 : 6), 17), format);
                    if (rates) g.DrawString("↻", f, tb, rr.Right - 17, y + 2);
                }
            }
        }
        // tiny expand glyph, drawn instead of font symbol
        using (Pen p = new Pen(Color.FromArgb(205, 230, 235, 245), 1.7f))
        {
            p.StartCap = p.EndCap = LineCap.Round;
            Rectangle expand = InfoExpand(r.Width);
            int x = expand.X + 6, y = expand.Y + 5;
            g.DrawLine(p, x, y + 13, x + 13, y);
            g.DrawLines(p, new[] { new Point(x + 7, y), new Point(x + 13, y), new Point(x + 13, y + 6) });
            g.DrawLines(p, new[] { new Point(x, y + 7), new Point(x, y + 13), new Point(x + 6, y + 13) });
        }

    }

    const int MusicCardHeight = 68;
    string musicPressed;
    long musicPressedUntil;

    static Rectangle MusicPrevious(int width) => new Rectangle(46, 39, 26, 26);
    static Rectangle MusicTransport(int width) => new Rectangle(76, 39, 26, 26);
    static Rectangle MusicNext(int width) => new Rectangle(106, 39, 26, 26);
    static Rectangle MusicProgress(int width) => new Rectangle(140, 46, Math.Max(12, width - 152), 12);

    void MusicWidgetClick(Point point, int width)
    {
        if(alphaSession!=null)return;
        if (!HasMusicSession) return;
        Rectangle progress = MusicProgress(width);
        string pressed = null;
        if (MusicPrevious(width).Contains(point)) { pressed = "prev"; MediaPrev(); }
        else if (MusicTransport(width).Contains(point)) { pressed = "toggle"; MediaToggle(); }
        else if (MusicNext(width).Contains(point)) { pressed = "next"; MediaNext(); }
        else if (progress.Contains(point)) MediaSeek((point.X - progress.X) / (double)progress.Width);
        if (pressed != null)
        {
            musicPressed = pressed;
            musicPressedUntil = Environment.TickCount64 + 220;
            musicFloat?.Invalidate();
        }
    }

    void DrawMusicFloat(Graphics g, Rectangle r)
    {
        DrawWidgetShell(g, r, "", Color.FromArgb(94, 211, 218), divider: false);
        Rectangle art = new Rectangle(17, 10, 28, 28);
        using (GraphicsPath shape = RoundRect(art.X, art.Y, art.Width, art.Height, 6))
        {
            GraphicsState state = g.Save();
            g.SetClip(shape);
            if (mediaArtwork != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(mediaArtwork, art);
            }
            else
            {
                using (Brush fill = new SolidBrush(Color.FromArgb(48, 55, 74))) g.FillPath(fill, shape);
                using (Font note = new Font("Segoe UI Symbol", 16f, GraphicsUnit.Pixel))
                    g.DrawString("♫", note, Brushes.WhiteSmoke, 22, 13);
            }
            g.Restore(state);
        }

        bool available = HasMusicSession || uiPreviewData;
        using (Font title = new Font("Segoe UI Semibold", 12f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font artist = new Font("Segoe UI", 10f, GraphicsUnit.Pixel))
        using (Brush dim = new SolidBrush(Color.FromArgb(185, 197, 215)))
        using (StringFormat text = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
        {
            g.DrawString(string.IsNullOrWhiteSpace(mediaTitle) ? "Музыка" : mediaTitle, title, Brushes.WhiteSmoke,
                new RectangleF(47, 6, r.Width - 107, 16), text);
            g.DrawString(available ? mediaArtist : "Нет подключения", artist, dim,
                new RectangleF(47, 23, r.Width - 103, 14), text);
        }

        if (!available || alphaSession != null) return;
        bool pressing = Environment.TickCount64 < musicPressedUntil;
        DrawMediaButton(g, MusicPrevious(r.Width), "prev", pressing && musicPressed == "prev");
        DrawMediaButton(g, MusicTransport(r.Width), mediaPlaying ? "pause" : "play", pressing && musicPressed == "toggle");
        DrawMediaButton(g, MusicNext(r.Width), "next", pressing && musicPressed == "next");
        Rectangle progress = MusicProgress(r.Width);
        using (Brush track = new SolidBrush(Color.FromArgb(68, 82, 104)))
            g.FillRectangle(track, progress.X, progress.Y + 5, progress.Width, 2);
        if (mediaDuration > TimeSpan.Zero)
        {
            float fraction = (float)Math.Clamp(mediaPosition.TotalSeconds / mediaDuration.TotalSeconds, 0, 1);
            using (Brush played = new SolidBrush(MenuAc))
                g.FillRectangle(played, progress.X, progress.Y + 5, progress.Width * fraction, 2);
        }
    }

    static void DrawMediaButton(Graphics g, Rectangle r, string kind, bool pressed = false)
    {
        if (pressed) r = new Rectangle(r.X + 1, r.Y + 2, r.Width - 2, r.Height - 2);
        using (GraphicsPath p = RoundRect(r.X, r.Y, r.Width, r.Height, r.Height / 2f))
        {
            Color fill = kind == "play" || kind == "pause" ? Color.FromArgb(223, 144, 88) : Color.FromArgb(59, 49, 50);
            if (pressed) fill = Color.FromArgb(255, 173, 96);
            using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
            using (Pen ep = new Pen(Color.FromArgb(pressed ? 220 : 80, 246, 202, 166), 1f)) g.DrawPath(ep,p);
        }
        Color ic = kind is "play" or "pause" || pressed ? Color.FromArgb(46, 26, 19) : Color.FromArgb(245, 220, 199);
        using(Pen pen=new Pen(ic,2f))
        using(SolidBrush br=new SolidBrush(ic))
        {
            pen.StartCap=pen.EndCap=LineCap.Round;
            float cx=r.X+r.Width/2f, cy=r.Y+r.Height/2f;
            if(kind=="play")
            {
                PointF[] tri={new PointF(cx-4,cy-7),new PointF(cx+7,cy),new PointF(cx-4,cy+7)}; g.FillPolygon(br,tri);
            }
            else if(kind=="pause")
            {
                g.FillRectangle(br,cx-5,cy-7,3,14); g.FillRectangle(br,cx+2,cy-7,3,14);
            }
            else if(kind=="prev"||kind=="next")
            {
                int d=kind=="prev"?-1:1;
                g.DrawLine(pen,cx+d*6,cy-6,cx+d*6,cy+6);
                PointF[] tri=d<0?
                  new[]{new PointF(cx+5,cy-7),new PointF(cx-4,cy),new PointF(cx+5,cy+7)}:
                  new[]{new PointF(cx-5,cy-7),new PointF(cx+4,cy),new PointF(cx-5,cy+7)};
                g.FillPolygon(br,tri);
            }
        }
    }

    public static int RenderWidgetsPreview(string path)
    {
        try
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            using (VapePet p = new VapePet(96f, preview: true))
            {
                p.uiPreviewData = true;
                p.wxOk = true; p.wxErr = null; p.wxCity = "Егорьевск"; p.wxTemp = -6; p.wxFeels = -10; p.wxWind = 3; p.wxCode = 3;
                p.mediaSource = "YandexMusic"; p.mediaTitle = "Lo-Fi Vibes"; p.mediaArtist = "Яндекс Музыка";
                using (Image cover = SettingsWin.LoadUiAsset("preview-cover"))
                    if (cover != null) p.mediaArtwork = new Bitmap(cover);
                p.mediaPlaying = true; p.mediaPosition = TimeSpan.FromSeconds(102); p.mediaDuration = TimeSpan.FromSeconds(250);
                p.petOptions.AliveEnabled = true; p.petOptions.AlivePersistence = false;
                p.aliveBrain = new VapePetApp.Alive.AliveBrain(4187);
                for (int i = 0; i < 12; i++)
                    p.aliveBrain.Advance(new VapePetApp.Alive.AliveWorld(13, 4, false, false, false, false, false, false),
                        VapePetApp.Alive.AliveMode.Autonomous, VapePetApp.Alive.AlivePersonality.Curious, false);
                p.RefreshAliveMonitor();

                using (Bitmap bmp = new Bitmap(1000, 980, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (LinearGradientBrush bg = new LinearGradientBrush(new Rectangle(0,0,bmp.Width,bmp.Height), Color.FromArgb(20,25,36), Color.FromArgb(10,14,22), 90f)) g.FillRectangle(bg,0,0,bmp.Width,bmp.Height);

                    void DrawAt(string id, int x, int y, int width, int height, Action<Graphics, Rectangle> paint, bool pinned = false)
                    {
                        Size size = new Size(width, height);
                        using var widget = new FloatingWidget(p, id, size, size, Point.Empty, paint, () => { });
                        if (pinned) p.pinnedWidgets.Add(id); else p.pinnedWidgets.Remove(id);
                        GraphicsState state = g.Save();
                        g.TranslateTransform(x, y);
                        widget.PaintWidget(g);
                        g.Restore(state);
                    }
                    DrawAt("weather", 20, 20, 205, 112, p.DrawWeatherFloat);
                    DrawAt("info", 20, 155, 175, p.InfoHeight(), p.DrawInfoFloat, pinned: true);
                    DrawAt("info", 20, 300, 300, p.InfoHeight(), p.DrawInfoFloat);
                    DrawAt("quick", 380, 20, 280, 158, p.DrawQuickFloat);
                    DrawAt("music", 380, 260, 240, MusicCardHeight, p.DrawMusicFloat);
                    p.aliveWidgetExpanded = false;
                    DrawAt("alive", 720, 20, 240, p.AliveHeight(), p.DrawAliveFloat);
                    p.aliveWidgetExpanded = true;
                    DrawAt("alive", 720, 280, 240, p.AliveHeight(), p.DrawAliveFloat);

                    string dir = Path.GetDirectoryName(path); if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                p.mediaArtwork?.Dispose();
            }
            return File.Exists(path) ? 0 : 3;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(path + ".error.txt", ex.ToString()); } catch { }
            return 1;
        }
    }

    void ResizeWidgets(int width)
    {
        width = Math.Clamp(width, 205, 420);
        if (sharedWidgetWidth == width) return;
        sharedWidgetWidth = width;
        foreach (var widget in new[] { weatherFloat, infoFloat, musicFloat, quickFloat, aliveFloat })
            if (widget != null && !widget.IsDisposed)
            {
                widget.ApplySharedWidth();
            }
        PositionWidgetRow();
    }

    class FloatingWidget : Form
    {
        readonly VapePet p; readonly string id; readonly Action<Graphics, Rectangle> draw; readonly Action hide; readonly Size baseSize;
        int logicalHeight;
        float scale => DeviceDpi / 96f;
        int logicalWidth => p.sharedWidgetWidth;
        Bitmap content, frame;
        IntPtr cardDc, cardDib, cardOld, cardBits;
        bool presenting;
        bool dragging, moved, resizing, movingPinnedRow; Point downMouse, downWindow, downClient; Size downSize; Point rowAtMouseDown;
        enum Edge { None, Left, Right }
        Edge resizeEdge;

        Edge EdgeAt(Point point)
        {
            if (Pinned || IsControl(LogicalPoint(point))) return Edge.None;
            int margin = Math.Max(8, DeviceDpi / 10) + WidgetPadding;
            Edge horizontal = point.X < margin ? Edge.Left : point.X >= Width - margin ? Edge.Right : Edge.None;
            return InRow && horizontal == Edge.Left ? Edge.None : horizontal;
        }

        public Action<Point, Size?> LayoutChanged;

        public FloatingWidget(VapePet owner, string widgetId, Size designSize, Size actualSize, Point pos, Action<Graphics, Rectangle> painter, Action hideAction)
        {
            p = owner; id = widgetId; draw = painter; hide = hideAction; baseSize = designSize;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            logicalHeight = designSize.Height;
            ApplyCardSize();
            Location = ClampToScreens(pos, Size);
            // Owned windows are always kept above their owner by Windows.
            BackColor = Color.FromArgb(15, 20, 31);
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x80 | 0x08000000; return cp; }
        }
        public void ApplySharedWidth() { ApplyCardSize(); KeepOnScreen(); PresentCard(); }

        void ApplyCardSize() => Size = new Size((int)Math.Round((logicalWidth + 2 * WidgetPadding) * scale),
            (int)Math.Round((logicalHeight + 2 * WidgetPadding) * scale));

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyCardSize();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            ApplyCardSize();
            KeepOnScreen();
            p.PositionWidgetRow();
            PresentCard();
        }

        Point LogicalPoint(Point point) => new Point((int)Math.Floor(point.X / scale) - WidgetPadding,
            (int)Math.Floor(point.Y / scale) - WidgetPadding);

        bool InRow => p.HasWidgetRow;
        bool Pinned => p.AlphaDocked || (InRow ? p.widgetRowPinned : p.pinnedWidgets.Contains(id));
        bool ShowPin => !p.AlphaDocked && (!InRow || p.IsRowLeader(this));

        void TogglePin()
        {
            if (InRow) p.widgetRowPinned = !p.widgetRowPinned;
            else if (!p.pinnedWidgets.Remove(id)) p.pinnedWidgets.Add(id);
            p.SaveSettings();
            Invalidate();
        }

        public void RefreshContent()
        {
            if ((id == "info" || id == "alive") && !resizing && !dragging)
            {
                int height = id == "alive" ? p.AliveHeight() : p.InfoHeight();
                if (logicalHeight != height) { logicalHeight = height; ApplyCardSize(); KeepOnScreen(); }
            }
            if (id == "alive" && Visible) p.RefreshAliveMonitor();
            PresentCard();
        }

        internal bool LayoutInProgress => dragging || resizing;

        public void KeepOnScreen()
        {
            if (!InRow && !dragging && !resizing) Location = ClampToScreens(Location, Size);
        }

        void SetWidgetWidth(float ratio)
        {
            if (Pinned) return;
            p.ResizeWidgets((int)Math.Round(DefaultWidgetWidth * ratio));
            LayoutChanged?.Invoke(Location, null);
        }

        Rectangle CloseBounds => new Rectangle(logicalWidth - 28, 6, 22, 23);
        Rectangle PinBounds => new Rectangle(logicalWidth - 54, 6, 22, 23);
        Rectangle RowGripBounds => new Rectangle(8, 9, 12, logicalHeight - 18);
        bool IsControl(Point point) => CloseBounds.Contains(point) || (ShowPin && PinBounds.Contains(point))
            || (id == "info" && InfoExpand(logicalWidth).Contains(point))
            || (id == "alive" && (AliveExpand(logicalWidth).Contains(point) ||
                AliveLike(logicalWidth, logicalHeight).Contains(point) || AliveDislike(logicalWidth, logicalHeight).Contains(point)));

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) => PresentCard();
        protected override void OnShown(EventArgs e) { base.OnShown(e); ApplyCardSize(); PresentCard(); }

        public void PaintWidget(Graphics g)
        {
            using var layer = new Bitmap(logicalWidth + 8, logicalHeight + 8, PixelFormat.Format32bppPArgb);
            using var pixels = new Bitmap(layer.Width, layer.Height, PixelFormat.Format32bppPArgb);
            PaintLayer(pixels, layer, 1);
            g.DrawImageUnscaled(pixels, Point.Empty);
        }

        void PaintLayer(Bitmap pixels, Bitmap layer, float dpiScale)
        {
            using (Graphics details = Graphics.FromImage(layer))
            {
                details.Clear(Color.FromArgb(22, 27, 39));
                details.ScaleTransform(dpiScale, dpiScale);
                details.TranslateTransform(WidgetPadding, WidgetPadding);
                PaintContent(details);
            }
            using var g = Graphics.FromImage(pixels);
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float padding = WidgetPadding * dpiScale, stroke = 1.5f * dpiScale;
            using var shape = RoundRect(padding + stroke / 2, padding + stroke / 2,
                pixels.Width - 2 * padding - stroke, pixels.Height - 2 * padding - stroke, 13 * dpiScale);
            using var texture = new TextureBrush(layer, WrapMode.Clamp);
            g.FillPath(texture, shape);
            Color accent = id switch
            {
                "weather" => Color.FromArgb(255, 192, 101), "info" => Color.FromArgb(76, 205, 218),
                "quick" => Color.FromArgb(255, 157, 52), _ => Color.FromArgb(94, 211, 218)
            };
            using var border = new Pen(accent, stroke);
            g.DrawPath(border, shape);
            if (p.showWidgetBounds)
            {
                using var boundary = new Pen(Color.Magenta) { DashStyle = DashStyle.Dash };
                g.SmoothingMode = SmoothingMode.None;
                g.DrawRectangle(boundary, 0, 0, pixels.Width - 1, pixels.Height - 1);
            }
        }

        bool EnsureCardBuffer()
        {
            if (frame?.Size == ClientSize && cardBits != IntPtr.Zero) return true;
            FreeCardBuffer();
            cardDc = CreateCompatibleDC(IntPtr.Zero);
            var info = new BITMAPINFOHEADER { biSize = 40, biWidth = Width, biHeight = -Height, biPlanes = 1, biBitCount = 32 };
            cardDib = CreateDIBSection(cardDc, ref info, 0, out cardBits, IntPtr.Zero, 0);
            if (cardDib == IntPtr.Zero || cardDc == IntPtr.Zero || cardBits == IntPtr.Zero) { FreeCardBuffer(); return false; }
            cardOld = SelectObject(cardDc, cardDib);
            content = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            frame = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            return true;
        }

        public unsafe bool PresentCard()
        {
            if (presenting || !IsHandleCreated || !Visible || !EnsureCardBuffer()) return false;
            presenting = true;
            try
            {
                PaintLayer(frame, content, scale);
                var data = frame.LockBits(new Rectangle(Point.Empty, frame.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    int stride = Width * 4;
                    for (int y = 0; y < Height; y++)
                        Buffer.MemoryCopy((byte*)data.Scan0 + y * data.Stride, (byte*)cardBits + y * stride, stride, stride);
                }
                finally { frame.UnlockBits(data); }
                var dst = new POINT(Left, Top); var src = new POINT(0, 0);
                var size = new SIZE(Width, Height);
                var blend = new BLENDFUNCTION { SourceConstantAlpha = 255, AlphaFormat = 1 };
                return UpdateLayeredWindow(Handle, IntPtr.Zero, ref dst, ref size, cardDc, ref src, 0, ref blend, 2);
            }
            finally { presenting = false; }
        }

        void FreeCardBuffer()
        {
            if (cardOld != IntPtr.Zero) SelectObject(cardDc, cardOld);
            if (cardDib != IntPtr.Zero) DeleteObject(cardDib);
            if (cardDc != IntPtr.Zero) DeleteDC(cardDc);
            cardOld = cardDib = cardDc = cardBits = IntPtr.Zero;
            content?.Dispose(); content = null;
            frame?.Dispose(); frame = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) FreeCardBuffer();
            base.Dispose(disposing);
        }

        void PaintContent(Graphics g)
        {
            draw(g, new Rectangle(0, 0, logicalWidth, logicalHeight));
            if (ShowPin) DrawPin(g);
            if (InRow && Pinned)
            {
                using var grip = new SolidBrush(Color.FromArgb(190, 166, 198, 218));
                for (int i = -1; i <= 1; i++) g.FillEllipse(grip, 10, logicalHeight / 2 + i * 5, 3, 3);
            }
            Rectangle close = CloseBounds;
            using (SolidBrush closeBg = new SolidBrush(Color.FromArgb(145, 15, 20, 31)))
                g.FillEllipse(closeBg, close);
            using (Pen closePen = new Pen(Color.FromArgb(225, 240, 244, 250), 1.7f))
            {
                closePen.StartCap = closePen.EndCap = LineCap.Round;
                g.DrawLine(closePen, close.Left + 7, close.Top + 7, close.Right - 7, close.Bottom - 7);
                g.DrawLine(closePen, close.Right - 7, close.Top + 7, close.Left + 7, close.Bottom - 7);
            }
        }
        void DrawPin(Graphics g)
        {
            Rectangle pin = PinBounds;
            using (Brush bg = new SolidBrush(Pinned ? Color.FromArgb(90, 76, 205, 218) : Color.FromArgb(145, 15, 20, 31)))
                g.FillEllipse(bg, pin);
            using (Pen pinPen = new Pen(Pinned ? Color.FromArgb(147, 241, 247) : Color.WhiteSmoke, 1.5f))
            {
                int x = pin.Left + 11, y = pin.Top + 6;
                g.DrawLines(pinPen, new[] { new Point(x - 4, y), new Point(x + 4, y),
                    new Point(x + 2, y + 4), new Point(x + 4, y + 8), new Point(x - 4, y + 8),
                    new Point(x - 2, y + 4), new Point(x - 4, y) });
                g.DrawLine(pinPen, x, y + 8, x, y + 13);
            }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                ContextMenuStrip m = new ContextMenuStrip();
                ToolStripMenuItem sm = new ToolStripMenuItem("Ширина") { Enabled = !Pinned };
                m.Items.Add(InRow ? "Разъединить виджеты" : "Собрать виджеты в линию",
                    null, delegate { p.ToggleWidgetRow(this); });
                m.Items.Add(new ToolStripMenuItem("Расположить в колонку", null,
                    delegate { p.SetWidgetRowDirection(this, true); }) { Checked = InRow && p.widgetRowVertical });
                m.Items.Add(new ToolStripMenuItem("Расположить в ряд", null,
                    delegate { p.SetWidgetRowDirection(this, false); }) { Checked = InRow && !p.widgetRowVertical });
                m.Items.Add(InRow ? (Pinned ? "Открепить линию" : "Закрепить линию") :
                    (Pinned ? "Открепить" : "Закрепить"), null, delegate { TogglePin(); });
                if (id == "info" || id == "weather") sm.DropDownItems.Add("Узкий", null, delegate { SetWidgetWidth(0.70f); });
                sm.DropDownItems.Add("100%", null, delegate { SetWidgetWidth(1.00f); });
                sm.DropDownItems.Add("125%", null, delegate { SetWidgetWidth(1.25f); });
                sm.DropDownItems.Add("150%", null, delegate { SetWidgetWidth(1.50f); });
                m.Items.Add(sm);
                m.Items.Add(new ToolStripMenuItem("Показать границы окна", null, delegate
                {
                    p.showWidgetBounds = !p.showWidgetBounds;
                    foreach (var widget in p.VisibleWidgets()) widget.PresentCard();
                }) { Checked = p.showWidgetBounds });
                m.Items.Add("Сбросить ширину", null, delegate { SetWidgetWidth(1.00f); }).Enabled = !Pinned;
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add("Скрыть виджет", null, delegate { hide(); p.SyncFloatingVisibility(); });
                m.Closed += delegate { BeginInvoke((Action)m.Dispose); };
                m.Show(Cursor.Position); return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (ShowPin && PinBounds.Contains(LogicalPoint(e.Location))) { TogglePin(); return; }
            movingPinnedRow = InRow && Pinned && RowGripBounds.Contains(LogicalPoint(e.Location));
            resizeEdge = EdgeAt(e.Location);
            if (resizeEdge != Edge.None)
            {
                resizing = true; moved = false; downMouse = Cursor.Position; downWindow = Location; downSize = Size; Capture = true; return;
            }
            dragging = true; moved = false; downMouse = Cursor.Position; downWindow = Location; downClient = LogicalPoint(e.Location);
            if (InRow) rowAtMouseDown = p.widgetRowDisplayPosition;
            Capture = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (resizing)
            {
                Point cur0 = Cursor.Position;
                int dx = cur0.X - downMouse.X;
                bool left = resizeEdge == Edge.Left;
                p.ResizeWidgets((int)Math.Round((downSize.Width + (left ? -dx : dx)) / scale) - 2 * WidgetPadding);
                if (left && !InRow) Left = downWindow.X + downSize.Width - Width;
                return;
            }
            bool overClose = IsControl(LogicalPoint(e.Location));
            if (!dragging)
            {
                Cursor = InRow && Pinned && RowGripBounds.Contains(LogicalPoint(e.Location)) ? Cursors.SizeAll :
                    overClose ? Cursors.Hand : (EdgeAt(e.Location) == Edge.None ? Cursors.Default : Cursors.SizeWE);
                return;
            }
            Point cur = Cursor.Position;
            if (Math.Abs(cur.X - downMouse.X) > 3 || Math.Abs(cur.Y - downMouse.Y) > 3) moved = true;
            if (moved && !IsControl(downClient))
            {
                int dx = cur.X - downMouse.X, dy = cur.Y - downMouse.Y;
                if (InRow && (!Pinned || movingPinnedRow))
                {
                    p.widgetRowPosition = new Point(rowAtMouseDown.X + dx, rowAtMouseDown.Y + dy);
                    p.PositionWidgetRow();
                }
                else if (!Pinned) Location = new Point(downWindow.X + dx, downWindow.Y + dy);
            }
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && (resizing || dragging)) FinishGesture(false, Point.Empty);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && (resizing || dragging)) FinishGesture(true, e.Location);
            base.OnMouseUp(e);
        }

        void FinishGesture(bool allowClick, Point release)
        {
            bool resized = resizing;
            resizing = dragging = false;
            Capture = false;
            Cursor = Cursors.Default;
            if (resized || moved)
            {
                KeepOnScreen();
                LayoutChanged?.Invoke(Location, null);
                return;
            }
            if (!allowClick || !ClientRectangle.Contains(release)) return;

            Point logical = downClient;
            if (CloseBounds.Contains(logical))
            {
                hide();
                p.SyncFloatingVisibility();
            }
            else if (id == "weather") { p.FetchWeather(); p.HudChanged(); }
            else if (id == "quick") p.QuickActionClick(logical, logicalWidth);
            else if (id == "music") p.MusicWidgetClick(logical, logicalWidth);
            else if (id == "alive") p.AliveWidgetClick(logical, logicalWidth, logicalHeight);
            else if (id == "info")
            {
                if (p.alphaSession!=null) return;
                if (InfoExpand(logicalWidth).Contains(logical)) { p.BigOpen(); return; }
                if (p.alphaSession!=null) return;
                List<PRow> rows = p.PanelRows();
                for (int i = 0; i < Math.Min(5, rows.Count); i++)
                    if (InfoRowBounds(i, logicalWidth).Contains(logical)) { rows[i].Click?.Invoke(); return; }
            }
        }

        static Point ClampToScreens(Point point, Size size)
        {
            Rectangle area = Screen.FromRectangle(new Rectangle(point, size)).WorkingArea;
            return FitWidget(area,point,size);
        }
    }
}
