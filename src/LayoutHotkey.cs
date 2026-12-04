using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

partial class VapePet
{
    const int LayoutHotkeyFirst = 0x4B1F;
    const int LayoutHotkeySecond = 0x4B20;

    Keys layoutHotkey;
    int registeredLayoutHotkey;
    bool layoutReplacementRunning;
    ToolStripMenuItem layoutHotkeyItem;

    static bool IsLayoutHotkey(Keys key)
    {
        const Keys modifiers = Keys.Control | Keys.Alt | Keys.Shift;
        Keys code = key & Keys.KeyCode;
        return (key & ~(modifiers | Keys.KeyCode)) == 0 && (key & Keys.Control) != 0 && (key & (Keys.Alt | Keys.Shift)) != 0
            && (code is >= Keys.A and <= Keys.Z or >= Keys.D0 and <= Keys.D9 or >= Keys.F1 and <= Keys.F12);
    }

    static string LayoutHotkeyName(Keys key) => key == Keys.None ? "не назначено" : new KeysConverter().ConvertToInvariantString(key);

    void RefreshLayoutHotkeyItem()
    {
        if (layoutHotkeyItem == null) return;
        string status = layoutHotkey != Keys.None && registeredLayoutHotkey == 0 && clipInited ? " (недоступно)" : "";
        layoutHotkeyItem.Text = "Исправление раскладки · " + LayoutHotkeyName(layoutHotkey) + status + "…";
    }

    static uint LayoutHotkeyModifiers(Keys key)
    {
        uint modifiers = 0;
        if ((key & Keys.Alt) != 0) modifiers |= 1;
        if ((key & Keys.Control) != 0) modifiers |= 2;
        if ((key & Keys.Shift) != 0) modifiers |= 4;
        return modifiers;
    }

    bool TryRegisterLayoutHotkey(Keys key)
    {
        const uint noRepeat = 0x4000;
        int nextId = registeredLayoutHotkey == LayoutHotkeyFirst ? LayoutHotkeySecond : LayoutHotkeyFirst;
        if (key != Keys.None && !RegisterHotKey(Handle, nextId, LayoutHotkeyModifiers(key) | noRepeat, (uint)(key & Keys.KeyCode)))
            return false;

        if (registeredLayoutHotkey != 0 && !UnregisterHotKey(Handle, registeredLayoutHotkey))
        {
            if (key != Keys.None) UnregisterHotKey(Handle, nextId);
            return false;
        }

        registeredLayoutHotkey = key == Keys.None ? 0 : nextId;
        return true;
    }

    void LayoutHotkeyInit()
    {
        if (layoutHotkey == Keys.None || registeredLayoutHotkey != 0) return;
        if (!TryRegisterLayoutHotkey(layoutHotkey))
            MessageBox.Show(this, $"Сочетание {LayoutHotkeyName(layoutHotkey)} занято или зарезервировано Windows. Выберите другое в настройках VapePet.",
                "Исправление раскладки", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        RefreshLayoutHotkeyItem();
    }

    void ConfigureLayoutHotkey()
    {
        Keys candidate = layoutHotkey;
        using var dialog = new Form
        {
            Text = "Исправление раскладки", StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            ShowInTaskbar = false, ClientSize = new Size(420, 142), KeyPreview = true
        };
        var instruction = new Label
        {
            Text = "Нажмите Ctrl и Alt или Shift вместе с буквой A–Z, цифрой или F1–F12.",
            Bounds = new Rectangle(12, 12, 396, 38)
        };
        var value = new Label { Text = LayoutHotkeyName(candidate), Bounds = new Rectangle(12, 54, 396, 24) };
        var clear = new Button { Text = "Сбросить", Bounds = new Rectangle(12, 96, 93, 30) };
        var save = new Button { Text = "Сохранить", Bounds = new Rectangle(210, 96, 100, 30), DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Отмена", Bounds = new Rectangle(316, 96, 92, 30), DialogResult = DialogResult.Cancel };
        clear.Click += (_, _) => { candidate = Keys.None; value.Text = LayoutHotkeyName(candidate); };
        dialog.KeyDown += (_, e) =>
        {
            if (!IsLayoutHotkey(e.KeyData)) return;
            candidate = e.KeyData;
            value.Text = LayoutHotkeyName(candidate);
            e.SuppressKeyPress = true;
        };
        dialog.Controls.AddRange(new Control[] { instruction, value, clear, save, cancel });
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;

        if (dialog.ShowDialog(this) != DialogResult.OK || (candidate == layoutHotkey && registeredLayoutHotkey != 0)) return;
        if (!TryRegisterLayoutHotkey(candidate))
        {
            MessageBox.Show(this, $"Не удалось назначить {LayoutHotkeyName(candidate)}. Если сочетание занято, выберите другое. Прежняя настройка сохранена.",
                "Исправление раскладки", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        layoutHotkey = candidate;
        SaveSettings();
        RefreshLayoutHotkeyItem();
    }

    async void HandleLayoutHotkey(Message message)
    {
        if (registeredLayoutHotkey == 0 || message.WParam.ToInt32() != registeredLayoutHotkey || layoutReplacementRunning) return;
        uint chord = (uint)message.LParam.ToInt64();
        if ((chord & 0xF) != LayoutHotkeyModifiers(layoutHotkey) || (chord >> 16) != (uint)(layoutHotkey & Keys.KeyCode)) return;
        var target = ReadLayoutTarget();
        if (target is null) return;

        layoutReplacementRunning = true;
        try
        {
            int trigger = (int)(chord >> 16);
            for (int attempt = 0; LayoutModifiersDown() || LayoutKeyDown(trigger); attempt++)
            {
                if (attempt == 40 || ReadLayoutTarget() != target) return;
                await Task.Delay(15);
            }
            if (ReadLayoutTarget() == target) await Task.Run(() => ReplaceSelectedLayoutText(target.Value));
        }
        finally { layoutReplacementRunning = false; }
    }
}
