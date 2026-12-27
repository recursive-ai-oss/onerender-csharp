using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace OneRender.Layout;

/// <summary>
/// Carries one layout engine's nested work on to a further thread when the running thread is nearly out of stack. A stack overflow ends
/// the process and cannot be caught, and how much stack is left depends on the caller, so no nesting limit alone prevents it.
/// </summary>
/// <remarks>
/// The thread that hands work on waits until it is done, so the engine is only ever run by one thread at a time, and it holds no lock
/// while it does. A further thread is kept until the outermost nesting level returns, so many siblings at the same depth share it.
/// Nothing is allocated, and no thread is started, while the stack has room.
/// </remarks>
internal sealed class StackRelay
{
    private const int StackSize = 16 * 1024 * 1024;

    private Worker? _first;
    private Worker? _running;
    private int _open;

    /// <summary>Set by tests to act as a platform that cannot start threads.</summary>
    internal bool ThreadsUnavailable { get; set; }

    /// <summary>The threads started since this object was made.</summary>
    internal int ThreadsStarted { get; private set; }

    /// <summary>True while the running thread has room for another level (the runtime's own margin, 128 KB on 64-bit systems).</summary>
    public static bool HasRoom => RuntimeHelpers.TryEnsureSufficientExecutionStack();

    /// <summary>Marks the start of a nesting level. Every call is matched by one of <see cref="Leave"/>.</summary>
    public void Enter() => _open++;

    /// <summary>Ends a nesting level; ending the outermost one ends the further threads.</summary>
    public void Leave()
    {
        if (--_open == 0 && _first is not null)
        {
            _first.Stop();
            _first = null;
        }
    }

    /// <summary>
    /// Runs <paramref name="job"/> on a further thread and waits for it. What it throws is thrown here, unchanged. False, with the job
    /// not run, when no thread can be started.
    /// </summary>
    public bool TryRun(Action job)
    {
        if (ThreadsUnavailable || OperatingSystem.IsBrowser() || OperatingSystem.IsWasi())
        {
            return false;
        }

        Worker? caller = _running;
        Worker? worker = caller is null ? _first : caller.Next;
        if (worker is null)
        {
            try
            {
                worker = new Worker(StackSize);
            }
            catch (Exception e) when (e is OutOfMemoryException or ThreadStartException or PlatformNotSupportedException)
            {
                return false;
            }

            ThreadsStarted++;
            if (caller is null)
            {
                _first = worker;
            }
            else
            {
                caller.Next = worker;
            }
        }

        _running = worker;
        try
        {
            worker.Run(job);
        }
        finally
        {
            _running = caller;
        }

        return true;
    }

    private sealed class Worker
    {
        // The hand-over in both directions: true while the job is this thread's to run.
        private readonly object _gate = new();
        private bool _mine;
        private readonly Thread _thread;
        private Action? _job;
        private ExecutionContext? _context;
        private CultureInfo? _culture;
        private CultureInfo? _uiCulture;
        private ExceptionDispatchInfo? _error;

        public Worker(int stackSize)
        {
            _thread = new Thread(Loop, stackSize) { IsBackground = true, Name = "OneRender layout" };
            _thread.UnsafeStart();
        }

        // The thread that continues from this one when it runs low in turn.
        public Worker? Next { get; set; }

        public void Run(Action job)
        {
            _job = job;
            // The caller's async locals and culture, for the host code the layout calls.
            _context = ExecutionContext.Capture();
            _culture = CultureInfo.CurrentCulture;
            _uiCulture = CultureInfo.CurrentUICulture;
            Hand(true);
            WaitFor(false);
            ExceptionDispatchInfo? error = _error;
            _error = null;
            _job = null;
            _context = null;
            error?.Throw();
        }

        public void Stop()
        {
            Next?.Stop();
            _job = null;
            Hand(true);
            _thread.Join();
        }

        private void Hand(bool mine)
        {
            lock (_gate)
            {
                _mine = mine;
                Monitor.Pulse(_gate);
            }
        }

        private void WaitFor(bool mine)
        {
            lock (_gate)
            {
                while (_mine != mine)
                {
                    Monitor.Wait(_gate);
                }
            }
        }

        private void Loop()
        {
            while (true)
            {
                WaitFor(true);
                if (_job is null)
                {
                    return;
                }

                try
                {
                    if (_context is null)
                    {
                        Invoke();
                    }
                    else
                    {
                        ExecutionContext.Run(_context, static s => ((Worker)s!).Invoke(), this);
                    }
                }
                catch (Exception e)
                {
                    _error = ExceptionDispatchInfo.Capture(e);
                }

                Hand(false);
            }
        }

        private void Invoke()
        {
            CultureInfo.CurrentCulture = _culture!;
            CultureInfo.CurrentUICulture = _uiCulture!;
            _job!();
        }
    }
}
