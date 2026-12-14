using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace TwinCatMcp.Session;

/// <summary>
/// Starts a program as if the user had started it from the desktop, not as a child of this server. Both differences
/// were found live:
/// - MCP clients may end the whole process tree of a server. XAE must survive that, it may hold unsaved work.
/// - MCP clients pass only a few environment variables. XAE then starts with "A problem occurred when loading the
///   TcXaeShell menu".
/// </summary>
public static class DesktopLauncher
{
    private const uint CreateNewConsole = 0x00000010; // without it a console program ends at once; no effect on XAE
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint ProcessCreateProcess = 0x0080;
    private static readonly nint ParentProcessAttribute = 0x00020000;

    /// <returns>Process id.</returns>
    public static int Start(string executable, params string[] arguments)
    {
        var commandLine = new StringBuilder(string.Join(' ', arguments.Prepend(executable).Select(Quote)));

        // An elevated server needs an elevated XAE, which Explorer cannot be the parent of.
        var desktop = Environment.IsPrivilegedProcess ? IntPtr.Zero : OpenDesktop();
        var environment = IntPtr.Zero;
        var attributes = IntPtr.Zero;
        var parent = IntPtr.Zero;
        try
        {
            environment = CreateUserEnvironment();
            var startup = new StartupInfoEx { Size = Marshal.SizeOf<StartupInfoEx>() };
            var flags = CreateUnicodeEnvironment | CreateNewConsole;
            if (desktop != IntPtr.Zero)
            {
                nint size = 0;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                attributes = Marshal.AllocHGlobal(size);
                Check(InitializeProcThreadAttributeList(attributes, 1, 0, ref size));
                parent = Marshal.AllocHGlobal(IntPtr.Size);
                Marshal.WriteIntPtr(parent, desktop);
                Check(UpdateProcThreadAttribute(attributes, 0, ParentProcessAttribute, parent, IntPtr.Size, IntPtr.Zero, IntPtr.Zero));
                startup.Attributes = attributes;
                flags |= ExtendedStartupInfoPresent;
            }
            else
            {
                startup.Size -= IntPtr.Size;
            }

            // No handles are inherited: our standard handles carry the MCP protocol.
            Check(CreateProcess(
                executable, commandLine, IntPtr.Zero, IntPtr.Zero, false, flags, environment, Path.GetDirectoryName(executable), ref startup, out var process));
            CloseHandle(process.Thread);
            CloseHandle(process.Process);
            return process.ProcessId;
        }
        catch (Win32Exception e)
        {
            throw new ToolException($"{executable} could not be started: {e.Message}", e);
        }
        finally
        {
            if (attributes != IntPtr.Zero)
            {
                DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(attributes);
            }

            Marshal.FreeHGlobal(parent);
            DestroyEnvironmentBlock(environment);
            CloseHandle(desktop);
        }
    }

    /// <summary>Quotes one argument. Paths cannot contain quotes, and none of ours ends with a backslash.</summary>
    internal static string Quote(string argument) => argument.Contains('"')
        ? throw new ToolException($"Invalid path: {argument}")
        : $"\"{argument}\"";

    /// <summary>Explorer of this session, or zero when there is none.</summary>
    private static IntPtr OpenDesktop()
    {
        GetWindowThreadProcessId(GetShellWindow(), out var processId);
        return processId == 0 ? IntPtr.Zero : OpenProcess(ProcessCreateProcess, false, processId);
    }

    private static IntPtr CreateUserEnvironment()
    {
        const uint tokenQueryAndDuplicate = 0x0008 | 0x0002;
        Check(OpenProcessToken(Process.GetCurrentProcess().Handle, tokenQueryAndDuplicate, out var token));
        try
        {
            Check(CreateEnvironmentBlock(out var block, token, false));
            return block;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private static void Check(bool success)
    {
        if (!success)
        {
            throw new Win32Exception(); // reads the last error
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public int Size;
        public IntPtr Reserved;
        public IntPtr Desktop;
        public IntPtr Title;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public int CharsX;
        public int CharsY;
        public int Fill;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public IntPtr Reserved2;
        public IntPtr StandardInput;
        public IntPtr StandardOutput;
        public IntPtr StandardError;
        public IntPtr Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process;
        public IntPtr Thread;
        public int ProcessId;
        public int ThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateProcessW")]
    private static extern bool CreateProcess(
        string application, StringBuilder commandLine, IntPtr processSecurity, IntPtr threadSecurity, bool inheritHandles, uint flags,
        IntPtr environment, string? directory, ref StartupInfoEx startup, out ProcessInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref nint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(
        IntPtr list, uint flags, nint attribute, IntPtr value, nint size, IntPtr previousValue, IntPtr returnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr block, IntPtr token, bool inherit);

    [DllImport("userenv.dll")]
    private static extern bool DestroyEnvironmentBlock(IntPtr block);
}
