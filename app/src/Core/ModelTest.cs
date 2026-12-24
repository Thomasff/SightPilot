using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// Whether a saved model answers, asked by the page of settings.
///   "settings.test" { quick }   sends one short request to the main or the quick model -> { ms } until all of the answer was there
/// </summary>
/// <param name="note">Hears of every request, see <see cref="ModelClient"/>.</param>
public class ModelTest(Models models, Action<JsonObject> note) : IService {
    public IEnumerable<string> Handles => ["settings.test"];

    public async Task<JsonNode?> Handle(string type, JsonObject message) {
        bool quick = message["quick"]?.GetValueKind() == System.Text.Json.JsonValueKind.True;
        var model = (quick ? models.Quick() : models.Main())
            ?? throw new UserError(quick ? "快速模型没有可用的密钥，现在由主模型代做" : "还没有可用的密钥");
        long ms = 0;
        var messages = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "测试连接，只回复一个字：好" });
        // An answer cut short is an answer too: some think first.
        await ModelClient.Ask(model, new("test", messages) { MaxTokens = 20, Limit = TimeSpan.FromSeconds(20) },
            record => { ms = (long)record["ms"]!; note(record); }, null, CancellationToken.None);
        return new JsonObject { ["ms"] = ms };
    }
}
