using System.Runtime.InteropServices;
using System.Text;

namespace TwinCatMcp.Session;

/// <summary>A modal window of the XAE process. Text and buttons are empty for WPF windows, which have no child windows.</summary>
public sealed record XaeDialog(string Title, string Text, IReadOnlyList<string> Buttons)
{
    public override string ToString()
    {
        var text = Text.Length > 0 ? $" - {Text}" : "";
        var buttons = Buttons.Count > 0 ? $" [{string.Join(" | ", Buttons)}]" : "";
        return $"{(Title.Length > 0 ? Title : "(no title)")}{text}{buttons}";
    }
}

/// <summary>
/// Finds modal windows of a process by plain Win32, so it works while every COM call is blocked. Reads only: nothing is
/// ever clicked or closed.
/// </summary>
public static class DialogProbe
{
    private const string DialogClass = "#32770";

    public static XaeDialog? Find(int processId)
    {
        XaeDialog? found = null;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner != processId || !IsWindowVisible(window) || !IsWindowEnabled(window) || !IsModal(window))
            {
                return true;
            }

            found = Describe(window);
            return false;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>A modal window disables its owner. This also covers WPF windows; a message box may have no owner.</summary>
    private static bool IsModal(IntPtr window)
    {
        var owner = GetWindow(window, GW_OWNER);
        return owner == IntPtr.Zero ? ClassOf(window) == DialogClass : !IsWindowEnabled(owner);
    }

    private static XaeDialog Describe(IntPtr window)
    {
        var texts = new List<string>();
        var buttons = new List<string>();
        EnumChildWindows(window, (child, _) =>
        {
            var text = TextOf(child).Trim();
            if (text.Length > 0 && IsWindowVisible(child))
            {
                switch (ClassOf(child))
                {
                    case "Static":
                        texts.Add(text);
                        break;
                    case "Button":
                        buttons.Add(text.Replace("&", ""));
                        break;
                }
            }

            return true;
        }, IntPtr.Zero);
        return new XaeDialog(TextOf(window).Trim(), string.Join(" ", texts), buttons);
    }

    private static string TextOf(IntPtr window)
    {
        // InternalGetWindowText would miss child texts; WM_GETTEXT with a timeout never hangs on a busy window.
        var text = new StringBuilder(2048);
        return SendMessageTimeout(window, WM_GETTEXT, text.Capacity, text, SMTO_ABORTIFHUNG, 500, out _) != IntPtr.Zero ? text.ToString() : "";
    }

    private static string ClassOf(IntPtr window)
    {
        var name = new StringBuilder(256);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private const uint GW_OWNER = 4;
    private const uint WM_GETTEXT = 0x000D;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    private delegate bool EnumProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeout(
        IntPtr window, uint message, nint capacity, StringBuilder text, uint flags, uint milliseconds, out IntPtr result);
}
