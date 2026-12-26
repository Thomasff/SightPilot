using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SightPilot.Core;

/// <summary>
/// Whether a saved model answers, asked by the page of settings.
///   "settings.test" { quick }   sends one short request to the main or the quick model
///                               -> { ms, sees?, tools?, thinks? } ms until all of the answer was there
/// A main model other than the usual one is also asked to click on something in a picture:
///   sees    "yes", "off" when it pointed elsewhere, "no" when it takes no pictures or did not point at all
///   tools   whether it used the tool it was given, and went on after that
///   thinks  whether it thinks before every answer, though told not to where there is a word for that
/// </summary>
/// <param name="note">Hears of every request, see <see cref="ModelClient"/>.</param>
public partial class ModelTest(Models models, Action<JsonObject> note) : IService {
    // Where the red square is in the picture, 1024 x 576 with squares of 50. Far from there on a scale of 0 to 1000,
    // which some models answer in; the tasks go by the pixels of the picture.
    const int X = 760, Y = 420, Near = 30;
    static string Ask => Language.Of(
        "图片宽 1024、高 576 像素。请调用 click，点红色方块的中心。x 和 y 是图片上的像素坐标，从左上角算起。",
        "The picture is 1024 pixels wide and 576 pixels high. Call click to click the center of the red square. x and y are pixel coordinates in the picture, counted from its top left corner.");
    static string Where => Language.Of(
        "图片宽 1024、高 576 像素。红色方块的中心在哪里？只回复 x 和 y 两个数，用逗号隔开。x 和 y 是图片上的像素坐标，从左上角算起。",
        "The picture is 1024 pixels wide and 576 pixels high. Where is the center of the red square? Reply only with the two numbers x and y, separated by a comma. x and y are pixel coordinates in the picture, counted from its top left corner.");
    static string Click => $$"""
        [{ "name": "click", "description": "{{Language.Of("点击图片上的一点", "Click a point in the picture")}}", "parameters": { "type": "object", "required": ["x", "y"],
           "properties": { "x": { "type": "integer", "description": "{{Language.Of("横向像素", "Horizontal pixel")}}" }, "y": { "type": "integer", "description": "{{Language.Of("纵向像素", "Vertical pixel")}}" } } } }]
        """;

    const string Picture = "data:image/png;base64," +
        "iVBORw0KGgoAAAANSUhEUgAABAAAAAJABAMAAADhuwnmAAAAElBMVEX09ffwtCg8oFo0eNyCWsjcKCgY4a7yAAACiElEQVR42u3dvQ3CMBCAUdsJPSMwQkZg" +
        "hOxJwwiMwAiMQB9+0qY5KkRM/F57UiDnT+4QKQEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABsRP7q07ohGDyv" +
        "Vl2nYgUCQAAIAAEgAASAABAAAkAACAABIAAEgAAQAAJAAAgAASAABIAAEAACQAAIAAEgAASAABAAAkAACAABIAAEgAAQAAJAAAgAASAABIAAEADpj/8xhGjN" +
        "+2DwvrsBEAACQAAIAAEgAASAABAAAkAACAABIAAEgAAQAAJAAAgAASAABIAAEAACQAAIAAEgAASAABAAAkAACAABIAAEgAAQAAIQAAJAAAgAASAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA+yQ28YzkEg9dNAMUKBIAAEAACQAAIAAEgAASAABAAAkAACAABIAAEgAAQAAJAAAgAASAABIAAEAACQAAI" +
        "AAEgAASAABAAAkAACAABIAAEgAAQAAJAAAgAASAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIC6ZSv4qd0YDKbzOl+oOJO2CUAACAABIAAE" +
        "gAAQAAJAAAgAASAABIAAEAACQABsSb/Opx6DwePiSNwACAABIAAEgAAQAAJAAAgAASAABIAAEAACQAAIAAEgAASAABAAAkAACAABIAAEQKrp18Htmk5uAASA" +
        "ABAAAkAACAABIAAEgAAQAAJAAAgAASAABIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAGBhBmT7DV8W" +
        "VtzAAAAAAElFTkSuQmCC";

    public IEnumerable<string> Handles => ["settings.test"];

    public async Task<JsonNode?> Handle(string type, JsonObject message) {
        bool quick = message["quick"]?.GetValueKind() == JsonValueKind.True;
        var model = (quick ? models.Quick() : models.Main())
            ?? throw new UserError(quick ? Texts.TestNoQuick : Texts.TestNoKey);
        long ms = 0;
        var messages = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = Language.Of("测试连接，只回复一个字：好", "Testing the connection. Reply with one word only: OK") });
        // An answer cut short is an answer too: some think first.
        var answer = await ModelClient.Ask(model, new("test", messages) { MaxTokens = 20, Limit = ModelClient.Patience(model, TimeSpan.FromSeconds(20)) },
            record => { ms = (long)record["ms"]!; note(record); }, null, CancellationToken.None);
        var result = new JsonObject { ["ms"] = ms };
        if (!quick && (model.Url, model.Name) != (Models.Url, Models.MainName)) {
            (result["sees"], result["tools"]) = await Look(model, note);
            // Not all tell of their thoughts, or have any about a question this short.
            result["thinks"] = answer.Thought || OwnThoughts.Effort(model.Address.Host, model.Name, hard: false) is not null;
        }
        return result;
    }

    public static async Task<(string Sees, bool Tools)> Look(ModelAt model, Action<JsonObject> note) {
        var messages = About(Ask);
        try {
            var answer = await Next(true);
            string sees = Sees(answer);
            if (answer.Calls.Count == 0) return (sees, false);
            messages.Add((JsonNode)answer.Message(model));
            foreach (var c in answer.Calls) messages.Add((JsonNode)new JsonObject { ["role"] = "tool", ["tool_call_id"] = c.Id, ["content"] = Language.Of("点好了", "Clicked") });
            try {
                await Next(true);
                return (sees, true);
            } catch (ModelError e) when (Refuses(e)) {
                return (sees, false);
            }
        } catch (ModelError e) when (Refuses(e)) {
            // It answered before, so it is the picture or the tool that it does not take.
            messages = About(Where);
            try {
                return (Sees(await Next(false)), false);
            } catch (ModelError again) when (Refuses(again)) {
                return ("no", false);
            }
        }

        static JsonArray About(string text) => new(new JsonObject {
            ["role"] = "user",
            ["content"] = new JsonArray(
                new JsonObject { ["type"] = "text", ["text"] = text },
                new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = Picture } }),
        });

        Task<ModelAnswer> Next(bool tools) => ModelClient.Ask(model, new("test", messages) {
            Tools = tools ? JsonNode.Parse(Click)!.AsArray() : null, MaxTokens = 300, Limit = ModelClient.Patience(model, TimeSpan.FromSeconds(60)),
        }, note, null, CancellationToken.None);

        // One that does not use the tool may still say where.
        static string Sees(ModelAnswer answer) {
            var at = Numbers().Matches(answer.Calls.FirstOrDefault()?.Arguments ?? answer.Text)
                .Select(m => double.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
            return at.Count < 2 ? "no" : Math.Abs(at[^2] - X) <= Near && Math.Abs(at[^1] - Y) <= Near ? "yes" : "off";
        }

        static bool Refuses(ModelError e) => e.Code is "400" or "404" or "413" or "415" or "422";
    }

    [GeneratedRegex(@"\d+(\.\d+)?")]
    private static partial Regex Numbers();
}
