namespace SightPilot.Agent.Desktop;

/// <summary>ThreadPoolExecutor(1) of the core: every call to the desktop goes through this one thread, in the order given.</summary>
public sealed class DesktopThread : IDisposable {
    /// <summary>What act returns or throws. Awaited on the loop it goes on there.</summary>
    public Task<T> Run<T>(Func<T> act) => throw new NotImplementedException();
    public void Dispose() => throw new NotImplementedException();
}
