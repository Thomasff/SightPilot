namespace SightPilot.Agent.Voice;

static class Daemon {
    /// <summary>threading.Thread(target=act, daemon=True).start(): it does not keep the program running, and an error ends
    /// only this thread, where .NET would end the program.</summary>
    public static void Start(Action act) => new Thread(() => {
        try {
            act();
        } catch (Exception e) {
            Console.Error.WriteLine(e);
        }
    }) { IsBackground = true }.Start();
}
