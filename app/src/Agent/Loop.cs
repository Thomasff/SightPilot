using System.Collections.Concurrent;

namespace SightPilot.Agent;

/// <summary>One thread that does everything in turn, as asyncio.run() has it: what awaits goes on here, so nothing else
/// runs between two awaits and the state of the core needs no locks. Work that blocks goes to Task.Run.</summary>
public sealed class Loop : SynchronizationContext {
    readonly BlockingCollection<(SendOrPostCallback Do, object? With)> todo = [];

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

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException("nobody waits for the loop");
    public override SynchronizationContext CreateCopy() => this;
}
