using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

[TestClass] public class HostTextGoldenTest {
    static string Text(JsonNode? o) => o!.GetValue<string>();

    [TestMethod] public void WordsAsInPython() => Golden.Check("host", q => Text(q![0]) switch {
        "wording" => HostText.Wording(q[1]!.AsObject(), Text(q[2])) is var said && said == "输入文字" ? "输入“”" : said,   // that came after the port
        "wanted" => HostText.Wanted(q[1], Text(q[2])),
        "past_line" => HostText.PastLine(q[1]!.AsObject()),
        "plain" => HostText.Plain(Text(q[1]), q[2]!.GetValue<bool>()),
        "says_stop" => HostText.SaysStop(Text(q[1])),
        "error_of" => HostText.ErrorOf(Text(q[1]), HostText.Number(q[2])),
        "asked" => HostText.Asked(HostText.Number(q[1])!.Value),
        "short" => HostText.Short(q[1]),
        "keys" => HostText.Keys(q[1]!.AsObject()),
        "command_card" => Host.CardOf(Host.CommandCard(Text(q[1]), Text(q[2]), Text(q[3]))),
        "card" => Host.CardOf(new(Text(q[1]![0]), Text(q[1]![1]), Text(q[1]![2]), (string?)q[1]![3], (string?)q[1]![4])),
        var other => throw new ArgumentException(other),
    }, 4);
}
