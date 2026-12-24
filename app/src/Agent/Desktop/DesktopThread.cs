using System.Collections.Concurrent;

namespace SightPilot.Agent.Desktop;

/// <summary>ThreadPoolExecutor(1) of the core: every call to the desktop goes through this one thread, in the order given.</summary>
public sealed class DesktopThread : IDisposable {
    readonly BlockingCollection<Action> todo = [];

    public DesktopThread() {
        var thread = new Thread(() => {
            foreach (var act in todo.GetConsumingEnumerable()) act();
        }) { IsBackground = true, Name = "desktop" };
        thread.SetApartmentState(ApartmentState.MTA);   // where UI Automation belongs
        thread.Start();
    }

    /// <summary>What act returns or throws. Awaited on the loop it goes on there, never on the desktop thread.</summary>
    /// <param name="cancel">Ends the wait at once. What has not begun by then is not done; what has goes on, as with asyncio.</param>
    public Task<T> Run<T>(Func<T> act, CancellationToken cancel = default) {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var given = cancel.Register(() => done.TrySetCanceled(cancel));
        todo.Add(() => {   // InvalidOperationException once disposed of
            using var ended = given;   // only then: whoever calls it off meanwhile does not wait for the end
            if (cancel.IsCancellationRequested) {
                done.TrySetCanceled(cancel);
                return;
            }
            try {
                done.TrySetResult(act());
            } catch (Exception e) {
                done.TrySetException(e);
            }
        });
        return done.Task;
    }

    /// <summary>Takes nothing more. What was given before is still done.</summary>
    public void Dispose() => todo.CompleteAdding();
}
