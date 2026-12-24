namespace SightPilot.Agent;

/// <summary>asyncio.Event. Only for use on the loop.</summary>
public sealed class Signal {
    TaskCompletionSource now = New();

    static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsSet => now.Task.IsCompleted;

    public void Set() => now.TrySetResult();

    /// <summary>Who waited when it was set goes on all the same.</summary>
    public void Clear() {
        if (IsSet) now = New();
    }

    public Task Wait() => now.Task;
}
