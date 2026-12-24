using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>What experiments/host/twin.py found to differ between the two cores.</summary>
[TestClass] public class TwinFixTest : CommandPlay {
    [TestMethod] public void TheAppGoesDuringACommand() {
        bool gone = false;
        Go(new(Slow(Run("Start-Sleep 30"))), [Once(() => host.Commands.Live().Count > 0, () => {
            host.Later(host.Close());
            gone = true;
        }, 0.3), Once(() => gone && host.Commands.Live().Count == 0, () => { }, 0.1)]);
        Assert.AreEqual("stop", host.Commands.All[0].EndedBy);   // the task was stopped first; it was "exit"
    }
}
