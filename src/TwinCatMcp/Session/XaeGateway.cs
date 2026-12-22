using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using TwinCatMcp.Com;

namespace TwinCatMcp.Session;

/// <summary>A COM call that is running, or that was given up but has not returned yet.</summary>
public sealed record PendingCall(string Tool, DateTime StartedUtc)
{
    public int Seconds => (int)(DateTime.UtcNow - StartedUtc).TotalSeconds;
}

/// <summary>
/// The only way from a tool to XAE. Runs one call at a time on the STA thread and watches it from outside: a modal
/// dialog or a timeout ends the waiting, while the COM call itself cannot be interrupted. Until that call returns,
/// further calls fail at once instead of queueing behind it.
/// </summary>
public sealed class XaeGateway(StaThread sta, XaeSession session, Cli cli, ILogger<XaeGateway> logger)
{
    private static readonly TimeSpan FirstProbe = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ConfirmDelay = TimeSpan.FromSeconds(2);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile PendingCall? _running;
    private volatile PendingCall? _abandoned;

    /// <summary>The call XAE is busy with, if any.</summary>
    public PendingCall? Pending => _abandoned ?? _running;

    /// <param name="changes">True for tools that change the project: their outcome is unknown when the waiting ends early.</param>
    public async Task<T> CallAsync<T>(
        string tool, Func<XaeSession, T> work, CancellationToken cancellationToken, TimeSpan? timeout = null, bool changes = false)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_abandoned is { } blocking)
            {
                throw new ToolException($"XAE is blocked by {blocking.Tool}, started {blocking.Seconds} s ago.{DialogSuffix()} See get_xae_status.");
            }

            if (await ConfirmedDialogAsync(null, cancellationToken).ConfigureAwait(false) is { } open)
            {
                throw new ToolException($"XAE dialog is open: {open}. Nothing was done. Ask the user to close it, then retry.");
            }

            return await RunAsync(tool, work, timeout ?? cli.Timeout, changes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<T> RunAsync<T>(string tool, Func<XaeSession, T> work, TimeSpan limit, bool changes, CancellationToken cancellationToken)
    {
        // Not disposed: the STA thread may still look at the token after this method has returned.
        var abandoned = new CancellationTokenSource();
        var call = new PendingCall(tool, DateTime.UtcNow);
        _running = call;
        var task = sta.InvokeAsync(() => session.Run(work, abandoned.Token), limit, abandoned.Token);
        try
        {
            if (await WatchAsync(task, limit, cancellationToken).ConfigureAwait(false) is { } reason)
            {
                var backup = session.BackupFile is { } file ? $" The old content of the visualization is in {file}." : "";
                throw new ToolException(changes ? $"{reason} The outcome of {tool} is unknown: read the object before retrying.{backup}" : reason);
            }

            return await task.ConfigureAwait(false);
        }
        catch (Exception e) when (e is not ToolException || IsGone(e))
        {
            logger.LogWarning(e, "{Tool} failed", tool);
            throw await TranslateAsync(tool, e).ConfigureAwait(false);
        }
        finally
        {
            if (!task.IsCompleted)
            {
                _abandoned = call;
                _ = task.ContinueWith(
                    t =>
                    {
                        logger.LogInformation("{Tool} returned late: {Result}", tool, t.Exception?.InnerException?.Message ?? "ok");
                        _abandoned = null;
                    },
                    TaskScheduler.Default);
                await abandoned.CancelAsync().ConfigureAwait(false);
            }

            _running = null;
        }
    }

    /// <summary>Waits for the call. Returns null when it has ended, otherwise the reason to stop waiting.</summary>
    private async Task<string?> WatchAsync(Task call, TimeSpan limit, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var wait = FirstProbe;
        while (true)
        {
            var remaining = limit - watch.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                return $"XAE did not answer within {(int)limit.TotalSeconds} s.";
            }

            await Task.WhenAny(call, Task.Delay(remaining < wait ? remaining : wait, cancellationToken)).ConfigureAwait(false);
            if (call.IsCompleted)
            {
                return null;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return "The call was cancelled.";
            }

            if (await ConfirmedDialogAsync(call, cancellationToken).ConfigureAwait(false) is { } dialog)
            {
                return $"XAE dialog is open: {dialog}. Ask the user to close it.";
            }

            wait = ProbeInterval;
        }
    }

    /// <summary>A dialog that is still there after a short while. Brief progress windows are not worth an error.</summary>
    private async Task<XaeDialog?> ConfirmedDialogAsync(Task? call, CancellationToken cancellationToken)
    {
        if (session.ProcessId is not { } processId || DialogProbe.Find(processId) is null)
        {
            return null;
        }

        var delay = Task.Delay(ConfirmDelay, cancellationToken);
        await Task.WhenAny(call ?? delay, delay).ConfigureAwait(false);
        return call is { IsCompleted: true } ? null : DialogProbe.Find(processId);
    }

    private string DialogSuffix() =>
        session.ProcessId is { } processId && DialogProbe.Find(processId) is { } dialog ? $" Open dialog: {dialog}." : "";

    private async Task<ToolException> TranslateAsync(string tool, Exception error)
    {
        if (IsGone(error))
        {
            await sta.InvokeAsync(
                () =>
                {
                    session.Reset();
                    return true;
                },
                TimeSpan.Zero).ConfigureAwait(false);
            return error as ToolException ?? new ToolException("XAE is no longer running (closed or crashed). The session was reset; call open_project to continue.", error);
        }

        return error is COMException com
            ? new ToolException($"XAE reported an error: {com.Message.Trim()}{(IsRejected(com) ? " XAE is busy, retry later." : "")}{(com.Message.Contains("Name mismatch", StringComparison.Ordinal) ? " The name is probably a reserved word." : "")}{DialogSuffix()}", com)
            : Unexpected(tool, error);
    }

    /// <summary>The type and the place in the reply; the stack only in the local log (SPEC_0_6 5.3).</summary>
    internal static ToolException Unexpected(string tool, Exception error)
    {
        var place = ErrorLog.Place(error);
        var logged = ErrorLog.Write(tool, error);
        return new ToolException($"Unexpected error: {error.GetType().Name}: {error.Message}{(place is null ? "" : $" (at {place})")}. "
            + (logged ? "The stack is in the local error log of the server (errors.log)." : "The local error log could not be written."), error);
    }

    private static bool IsRejected(COMException error) => unchecked((uint)error.HResult) is 0x80010001 or 0x8001010A;

    /// <summary>RPC_S_SERVER_UNAVAILABLE, RPC_S_CALL_FAILED, RPC_E_DISCONNECTED, also as the cause of an explained error.</summary>
    public static bool IsGone(Exception error) => error is InvalidComObjectException
        || (error is COMException com && unchecked((uint)com.HResult) is 0x800706BA or 0x800706BE or 0x80010108)
        || (error is ToolException { InnerException: { } cause } && IsGone(cause));
}
