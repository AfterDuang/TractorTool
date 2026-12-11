using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Threading;

namespace TractorTool.Platform;

// Install once after Avalonia creates the UI thread's platform and main windows.
// The platform's hidden HWND also receives session messages; a MainWindow hook alone misses it.
[SupportedOSPlatform("windows")]
internal sealed class WindowsSessionShutdown : IDisposable
{
    private const uint QueryEndSession = 0x0011, EndSession = 0x0016, NcDestroy = 0x0082;
    private readonly Func<Task> _stop;
    private readonly Action<Exception> _report;
    private readonly SubclassProc _procedure;
    private readonly HashSet<nint> _windows = [];
    private bool _ending;

    internal WindowsSessionShutdown(Func<Task> stop, Action<Exception> report)
    {
        Dispatcher.UIThread.VerifyAccess();
        _stop = stop;
        _report = report;
        _procedure = WindowProcedure;
        if (!EnumThreadWindows(GetCurrentThreadId(), (window, _) =>
            {
                if (!SetWindowSubclass(window, _procedure, 0, 0)) return false;
                _windows.Add(window);
                return true;
            }, 0))
        {
            Dispose();
            throw new InvalidOperationException("无法登记 Windows 会话退出处理。请重新启动软件。");
        }
    }

    private nint WindowProcedure(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        // A query may be cancelled by another application. Do not close windows or stop services yet.
        if (message == QueryEndSession) return 1;
        if (message == EndSession)
        {
            var result = DefSubclassProc(window, message, wParam, lParam);
            if (wParam != 0 && !_ending)
            {
                _ending = true;
                try { WaitForShutdown(); }
                catch (Exception ex) { _report(ex); }
            }
            return result;
        }
        if (message == NcDestroy)
        {
            RemoveWindowSubclass(window, _procedure, 0);
            _windows.Remove(window);
        }
        return DefSubclassProc(window, message, wParam, lParam);
    }

    private void WaitForShutdown()
    {
        // Windows may terminate the process after WM_ENDSESSION returns. Keep this callback
        // alive while async saves/cleanup use the dispatcher, but never wait indefinitely.
        var stopping = _stop().WaitAsync(TimeSpan.FromSeconds(4));
        if (!stopping.IsCompleted)
        {
            var frame = new DispatcherFrame();
            _ = FinishFrameAsync(stopping, frame);
            Dispatcher.UIThread.PushFrame(frame);
        }
        if (!stopping.IsCompleted)
            throw new InvalidOperationException("界面调度器已停止，系统退出清理尚未完成。");
        stopping.GetAwaiter().GetResult();
    }

    private static async Task FinishFrameAsync(Task stopping, DispatcherFrame frame)
    {
        try { await stopping; }
        catch { /* The native callback reports the task's failure after the frame returns. */ }
        finally { frame.Continue = false; }
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        foreach (var window in _windows) RemoveWindowSubclass(window, _procedure, 0);
        _windows.Clear();
    }

    private delegate bool EnumWindowProc(nint window, nint data);
    private delegate nint SubclassProc(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumThreadWindows(uint thread, EnumWindowProc callback, nint data);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);
}
