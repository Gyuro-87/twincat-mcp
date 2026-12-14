using System.Runtime.InteropServices;

namespace TwinCatMcp.Com;

/// <summary>
/// OLE message filter of the STA thread. Retries calls that a busy XAE rejects (SERVERCALL_RETRYLATER), which is the
/// pattern Beckhoff recommends for the Automation Interface.
/// </summary>
internal sealed class MessageFilter : IOleMessageFilter
{
    private const int ServerCallRetryLater = 2;
    private const int RetryDelayMs = 150;

    /// <summary>Time a rejected call is retried. Only used on the STA thread.</summary>
    [ThreadStatic]
    internal static TimeSpan RetryTimeout;

    /// <summary>Set when nobody waits for the call any more, so that a rejected call is not repeated later.</summary>
    [ThreadStatic]
    internal static CancellationToken Abandoned;

    public static void Register() => Marshal.ThrowExceptionForHR(CoRegisterMessageFilter(new MessageFilter(), out _));

    public static void Revoke() => CoRegisterMessageFilter(null, out _);

    int IOleMessageFilter.HandleInComingCall(int callType, IntPtr taskCaller, int tickCount, IntPtr interfaceInfo)
        => 0; // SERVERCALL_ISHANDLED

    int IOleMessageFilter.RetryRejectedCall(IntPtr taskCallee, int tickCount, int rejectType)
        => rejectType == ServerCallRetryLater && !Abandoned.IsCancellationRequested && tickCount < RetryTimeout.TotalMilliseconds ? RetryDelayMs : -1;

    int IOleMessageFilter.MessagePending(IntPtr taskCallee, int tickCount, int pendingType)
        => 2; // PENDINGMSG_WAITDEFPROCESS

    [DllImport("ole32.dll")]
    private static extern int CoRegisterMessageFilter(IOleMessageFilter? newFilter, out IOleMessageFilter? oldFilter);
}

[ComImport]
[Guid("00000016-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOleMessageFilter
{
    [PreserveSig]
    int HandleInComingCall(int callType, IntPtr taskCaller, int tickCount, IntPtr interfaceInfo);

    [PreserveSig]
    int RetryRejectedCall(IntPtr taskCallee, int tickCount, int rejectType);

    [PreserveSig]
    int MessagePending(IntPtr taskCallee, int tickCount, int pendingType);
}
