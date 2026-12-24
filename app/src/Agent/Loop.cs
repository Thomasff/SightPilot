using System.Collections.Concurrent;

namespace SightPilot.Agent;

/// <summary>One thread that does everything in turn, as asyncio.run() has it: what awaits goes on here, so nothing else
/// runs between two awaits and the state of the core needs no locks. Work that blocks goes to Task.Run.</summary>
public sealed class Loop : SynchronizationContext {
    readonly BlockingCollection<(SendOrPostCallback Do, object? With)> todo = [];

    /// <summary>The one this code runs on: asyncio.get_running_loop().</summary>
    public static Loop Here => Current as Loop ?? throw new InvalidOperationException("no running loop");

    /// <summary>Runs until main is done, and passes its error on. What is left then is dropped.</summary>
    public static void Run(Func<Task> main) {
        var before = Current;
        var loop = new Loop();
        SetSynchronizationContext(loop);
        try {
            var task = main();
            task.ContinueWith(_ => loop.Post(_ => loop.todo.CompleteAdding(), null), TaskScheduler.Default);
            foreach (var (act, with) in loop.todo.GetConsumingEnumerable())
                try {
                    act(with);
                } catch (Exception e) {
                    Console.Error.WriteLine(e);   // asyncio also only notes it and goes on
                }
            task.GetAwaiter().GetResult();
        } finally {
            SetSynchronizationContext(before);
        }
    }

    /// <summary>From any thread, as call_soon_threadsafe.</summary>
    public override void Post(SendOrPostCallback d, object? state) {
        try {
            todo.Add((d, state));
        } catch (InvalidOperationException) { }   // it has ended
    }

    /// <summary>call_soon, call_soon_threadsafe: from any thread, in the order given, never at once.</summary>
    public void Soon(Action act) => Post(_ => act(), null);

    /// <summary>call_later. Disposed of on the loop before its time, it does nothing any more.</summary>
    public IDisposable Later(double seconds, Action act) {
        var timer = new Timer();
        _ = Wait();
        return timer;
        async Task Wait() {
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, seconds))).ConfigureAwait(false);
            Soon(() => {
                if (!timer.Off) act();
            });
        }
    }

    sealed class Timer : IDisposable {
        public bool Off;
        public void Dispose() => Off = true;
    }

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException("nobody waits for the loop");
    public override SynchronizationContext CreateCopy() => this;
}
