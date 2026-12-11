using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using TractorTool;

internal static class WindowsSessionShutdownChecks
{
    private const uint QueryEndSession = 0x0011, EndSession = 0x0016, ProbeMessage = 0x8001;

    public static void Run(Action<string, Action> check)
    {
        if (!OperatingSystem.IsWindows()) return;

        check("Windows session query preserves the application and cancelled shutdown reaches existing windows", () =>
        {
            using var platform = new ProbeWindow();
            using var main = new ProbeWindow();
            var starts = 0;
            var errors = new List<Exception>();
            using var adapter = CreateAdapter(() => { starts++; return Task.CompletedTask; }, errors.Add);
            foreach (var window in new[] { platform, main })
            {
                var cancelled = 0;
                foreach (var flags in new nint[] { 0, unchecked((nint)0x80000000u) })
                {
                    Require(SendMessage(window.Handle, QueryEndSession, 0, flags) == 1,
                        "The UI thread's hidden and main HWND must both accept shutdown and logoff queries.");
                    Require(window.Queries == 0, "The original query handler would prematurely stop the application.");
                    SendMessage(window.Handle, EndSession, 0, flags);
                    Require(window.CancelledEnds == ++cancelled, "A cancelled result must reach the original window procedure.");
                }
                Require(SendMessage(window.Handle, ProbeMessage, 0, 0) == 17,
                    "Unrelated messages must retain their original behavior.");
            }
            Require(starts == 0 && errors.Count == 0, "Query or cancellation must not stop services.");
            platform.Dispose();
            Require(SendMessage(main.Handle, QueryEndSession, 0, 0) == 1,
                "Destroying one HWND must not detach the remaining window.");
            adapter.Dispose();
            Require(SendMessage(main.Handle, QueryEndSession, 0, 0) == 0 && main.Queries == 1,
                "Disposal must restore the original window procedure.");
        });

        check("Windows session end drains dispatcher-dependent cleanup once across duplicate HWND notifications", () =>
        {
            using var platform = new ProbeWindow();
            using var main = new ProbeWindow();
            var starts = 0;
            var errors = new List<Exception>();
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var adapter = CreateAdapter(() =>
            {
                starts++;
                Require(platform.ConfirmedEnds == 1, "The original handler must receive the result before cleanup may destroy its HWND.");
                Dispatcher.UIThread.Post(() =>
                {
                    // A second window can be notified while the first callback pumps async cleanup.
                    SendMessage(main.Handle, EndSession, 1, 0);
                    completed.SetResult();
                });
                return completed.Task;
            }, errors.Add);
            SendMessage(platform.Handle, EndSession, 1, 0);
            Require(completed.Task.IsCompletedSuccessfully && starts == 1 && errors.Count == 0,
                "The native callback must wait for UI continuations without recursively starting another shutdown.");
            Require(main.ConfirmedEnds == 1, "Duplicate notifications must still reach their original HWND handlers.");
            SendMessage(platform.Handle, EndSession, 1, 0);
            Require(starts == 1 && platform.ConfirmedEnds == 2 && errors.Count == 0,
                "A later duplicate must not start cleanup again.");
        });

        check("Windows session cleanup timeout returns to Windows and reports the incomplete operation once", () =>
        {
            using var window = new ProbeWindow();
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var errors = new List<Exception>();
            var starts = 0;
            using var adapter = CreateAdapter(() => { starts++; return pending.Task; }, errors.Add);
            try
            {
                var elapsed = Stopwatch.StartNew();
                SendMessage(window.Handle, EndSession, 1, 0);
                Require(!pending.Task.IsCompleted && errors is [TimeoutException] && elapsed.Elapsed < TimeSpan.FromSeconds(10),
                    "An unfinished asynchronous cleanup must have a bounded wait and retain its timeout diagnostic.");
                SendMessage(window.Handle, EndSession, 1, 0);
                Require(starts == 1 && errors.Count == 1, "A duplicate session result must not restart or re-report timed-out cleanup.");
            }
            finally { pending.TrySetResult(); Dispatcher.UIThread.RunJobs(); }
        });
    }

    private static IDisposable CreateAdapter(Func<Task> stop, Action<Exception> report) =>
        (IDisposable)Activator.CreateInstance(typeof(App).Assembly.GetType("TractorTool.Platform.WindowsSessionShutdown", throwOnError: true)!,
            BindingFlags.Instance | BindingFlags.NonPublic, binder: null, args: [stop, report], culture: null)!;

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    // No visible window, Avalonia desktop lifetime, real session termination or application data.
    // Its original query veto models the hidden platform HWND that a main-window-only hook misses.
    private sealed class ProbeWindow : IDisposable
    {
        private readonly SubclassProc _procedure;
        public nint Handle { get; private set; }
        public int Queries { get; private set; }
        public int CancelledEnds { get; private set; }
        public int ConfirmedEnds { get; private set; }

        public ProbeWindow()
        {
            _procedure = WindowProcedure;
            Handle = CreateWindowEx(0, "STATIC", "TractorTool session check", 0, 0, 0, 0, 0, 0, 0, 0, 0);
            if (Handle == 0) throw new InvalidOperationException("Could not create the hidden fixture HWND.");
            if (!SetWindowSubclass(Handle, _procedure, 1, 0))
            {
                Dispose();
                throw new InvalidOperationException("Could not install the fixture window procedure.");
            }
        }

        private nint WindowProcedure(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
        {
            if (message == QueryEndSession) { Queries++; return 0; }
            if (message == EndSession)
            {
                if (wParam == 0) CancelledEnds++; else ConfirmedEnds++;
                return 0;
            }
            if (message == ProbeMessage) return 17;
            return DefSubclassProc(window, message, wParam, lParam);
        }

        public void Dispose()
        {
            if (Handle == 0) return;
            DestroyWindow(Handle);
            Handle = 0;
            GC.KeepAlive(_procedure);
        }
    }

    private delegate nint SubclassProc(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data);
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateWindowEx(uint extendedStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);
}
