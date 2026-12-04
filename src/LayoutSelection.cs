using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;

partial class VapePet
{
    readonly record struct LayoutTarget(IntPtr Window, IntPtr Focus, uint ThreadId, uint ProcessId);

    [StructLayout(LayoutKind.Sequential)]
    struct LayoutGuiThreadInfo
    {
        public uint Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint threadId, ref LayoutGuiThreadInfo info);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetLayoutWindowStyle(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern bool IsWindowUnicode(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message,
        UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);

    static LayoutTarget? ReadLayoutTarget()
    {
        const uint windowInteractionFlags = 0x1E; // move/size, menu, system menu or popup menu
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero) return null;
        uint thread = GetWindowThreadProcessId(window, out uint process);
        if (thread == 0 || process == 0 || process == Environment.ProcessId) return null;

        var info = new LayoutGuiThreadInfo { Size = (uint)Marshal.SizeOf<LayoutGuiThreadInfo>() };
        if (!GetGUIThreadInfo(thread, ref info) || info.Active != window || info.Focus == IntPtr.Zero
            || (info.Flags & windowInteractionFlags) != 0 || info.Capture != IntPtr.Zero || GetForegroundWindow() != window)
            return null;
        if (GetWindowThreadProcessId(info.Focus, out uint focusProcess) != thread || focusProcess != process) return null;
        return new LayoutTarget(window, info.Focus, thread, process);
    }

    static bool LayoutKeyDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    static bool LayoutModifiersDown() => LayoutKeyDown(0x10) || LayoutKeyDown(0x11) || LayoutKeyDown(0x12)
        || LayoutKeyDown(0x5B) || LayoutKeyDown(0x5C);

    static bool CanInsertInto(LayoutTarget target) => ReadLayoutTarget() == target && !LayoutModifiersDown()
        && !LayoutKeyDown(1) && !LayoutKeyDown(2) && !LayoutKeyDown(4) && !LayoutKeyDown(5) && !LayoutKeyDown(6);

    static bool IsNativeLayoutEdit(IntPtr window)
    {
        var name = new StringBuilder(64);
        GetClassName(window, name, name.Capacity);
        return IsWindowUnicode(window) && name.ToString().ToUpperInvariant() is
            "EDIT" or "RICHEDIT20W" or "RICHEDIT50W" or "RICHEDITD2D" or "RICHEDITD2DPT";
    }

    static TextPatternRange ReadEditableSelection(AutomationElement element, LayoutTarget target, bool nativeEdit, out TextPattern text)
    {
        text = null;
        if (element == null) return null;
        var current = element.Current;
        if (current.ProcessId != target.ProcessId || !current.HasKeyboardFocus || !current.IsEnabled || current.IsPassword
            || (current.ControlType != ControlType.Edit && (!nativeEdit || current.ControlType != ControlType.Document))
            || !element.TryGetCurrentPattern(TextPattern.Pattern, out object pattern)) return null;

        text = (TextPattern)pattern;
        TextPatternRange[] selection = text.GetSelection();
        if (selection is not { Length: 1 }) return null;
        var range = selection[0];
        if (range == null || range.CompareEndpoints(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End) >= 0)
            return null;
        object readOnly = range.GetAttributeValue(TextPattern.IsReadOnlyAttribute);
        if (readOnly is bool isReadOnly) return isReadOnly ? null : range;
        if (readOnly == AutomationElement.NotSupported && element.TryGetCurrentPattern(ValuePattern.Pattern, out object value)
            && !((ValuePattern)value).Current.IsReadOnly)
            return range;
        return null;
    }

    static (ValuePattern Pattern, string Original, string Replacement)? ReadLayoutValue(AutomationElement element,
        TextPattern text, TextPatternRange range, string selection, string converted)
    {
        const TextPatternRangeEndpoint start = TextPatternRangeEndpoint.Start, end = TextPatternRangeEndpoint.End;
        if (!element.TryGetCurrentPattern(ValuePattern.Pattern, out object pattern)) return null;
        var value = (ValuePattern)pattern;
        var document = text.DocumentRange;
        if (range.CompareEndpoints(start, document, start) < 0 || range.CompareEndpoints(end, document, end) > 0) return null;

        var before = document.Clone();
        before.MoveEndpointByRange(end, range, start);
        var after = document.Clone();
        after.MoveEndpointByRange(start, range, end);
        if (before.CompareEndpoints(end, range, start) != 0 || after.CompareEndpoints(start, range, end) != 0) return null;

        const int readLimit = KeyboardLayout.MaxTextLength + 1;
        string documentText = document.GetText(readLimit);
        if (documentText == null || documentText.Length > KeyboardLayout.MaxTextLength) return null;
        string prefix = before.GetText(readLimit), suffix = after.GetText(readLimit);
        if (value.Current.IsReadOnly) return null;
        string original = value.Current.Value;
        if (!KeyboardLayout.TryReplaceExactSelection(documentText, original, prefix, selection, suffix, converted, out string replacement))
            return null;
        return (value, original, replacement);
    }

    static void ReplaceSelectedLayoutText(LayoutTarget target)
    {
        try
        {
            if (!CanInsertInto(target)) return;
            bool nativeEdit = IsNativeLayoutEdit(target.Focus);
            const int editPasswordOrReadOnly = 0x20 | 0x800;
            if (nativeEdit && (GetLayoutWindowStyle(target.Focus, -16) & editPasswordOrReadOnly) != 0) return;

            var element = AutomationElement.FocusedElement;
            var range = ReadEditableSelection(element, target, nativeEdit, out TextPattern text);
            if (range == null) return;
            const int readLimit = KeyboardLayout.MaxTextLength + 1;
            string selection = range.GetText(readLimit);
            if (string.IsNullOrEmpty(selection) || selection.Length > KeyboardLayout.MaxTextLength || selection.Contains('\0')) return;
            string converted = KeyboardLayout.ConvertSelection(selection);
            if (converted == selection) return;
            var initialValue = nativeEdit ? null : ReadLayoutValue(element, text, range, selection, converted);
            if (!nativeEdit && initialValue == null) return;

            var currentElement = AutomationElement.FocusedElement;
            var currentRange = ReadEditableSelection(currentElement, target, nativeEdit, out TextPattern currentText);
            if (currentRange == null || !Automation.Compare(element, currentElement) || !range.Compare(currentRange)
                || currentRange.GetText(readLimit) != selection) return;

            if (nativeEdit)
            {
                if (!CanInsertInto(target) || (GetLayoutWindowStyle(target.Focus, -16) & editPasswordOrReadOnly) != 0) return;
                const uint replaceSelection = 0xC2, abortIfHung = 2, errorOnExit = 0x20;
                SendMessageTimeout(target.Focus, replaceSelection, (UIntPtr)1, converted, abortIfHung | errorOnExit, 250, out _);
            }
            else if (initialValue is { } original && ReadLayoutValue(currentElement, currentText, currentRange, selection, converted) is { } current
                && current.Original == original.Original && current.Replacement == original.Replacement
                && currentElement.Current.HasKeyboardFocus && CanInsertInto(target))
            {
                current.Pattern.SetValue(current.Replacement);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or COMException or UnauthorizedAccessException
            or ElementNotAvailableException or ElementNotEnabledException)
        {
            // Providers can disappear while focus changes. Selection data never leaves this operation.
        }
    }
}
