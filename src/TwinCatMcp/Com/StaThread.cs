using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace TwinCatMcp.Com;

/// <summary>
/// The only thread that touches COM. It pumps Windows messages while idle, which COM needs in a single-threaded
/// apartment. Work is executed in order; waiting, timeouts and dialog detection are the caller's job.
/// </summary>
public sealed class StaThread : IDisposable
{
    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly Thread _thread;
    private volatile bool _disposed;

    public StaThread()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "XAE COM" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public Task<T> InvokeAsync<T>(Func<T> work, TimeSpan retryTimeout, CancellationToken abandoned = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Enqueue(() =>
        {
            MessageFilter.RetryTimeout = retryTimeout;
            MessageFilter.Abandoned = abandoned;
            try
            {
                completion.SetResult(work());
            }
            catch (Exception e)
            {
                completion.SetException(e);
            }
        });
        _signal.Set();
        return completion.Task;
    }

    private void Run()
    {
        MessageFilter.Register();
        var handles = new[] { _signal.SafeWaitHandle.DangerousGetHandle() };
        while (!_disposed)
        {
            while (_queue.TryDequeue(out var work))
            {
                work();
            }

            MsgWaitForMultipleObjectsEx(1, handles, 200, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
            while (PeekMessage(out var message, IntPtr.Zero, 0, 0, PM_REMOVE))
            {
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        }

        MessageFilter.Revoke();
    }

    public void Dispose()
    {
        _disposed = true;
        _signal.Set();
    }

    private const uint QS_ALLINPUT = 0x04FF;
    private const uint MWMO_INPUTAVAILABLE = 0x0004;
    private const uint PM_REMOVE = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr Window;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr[] handles, uint milliseconds, uint wakeMask, uint flags);

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out MSG message, IntPtr window, uint filterMin, uint filterMax, uint remove);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG message);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG message);
}
