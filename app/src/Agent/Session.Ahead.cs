using System.Text.Json.Nodes;

namespace SightPilot.Agent;

// Typing a text while the model still writes it, with the steps before it in the same reply.
public sealed partial class Session {
    /// <summary>What was begun of a reply before all of it was there. None of that may be done twice, so whoever drops the reply tells
    /// what was done.</summary>
    /// <param name="Listed">Whether its steps are a list.</param>
    sealed record Ahead(Writing Text, List<JsonObject> Steps, bool Listed, int V) {
        public Round Round { get; } = new();
        public Task Run { get; set; } = Task.CompletedTask;
    }

    Ahead? ahead;

    /// <summary>Whether to begin with a reply that is written up to the text of a type action: only if nothing in it so far and nothing
    /// going on could keep these steps from being done once all of it is there.</summary>
    bool MayBegin(string layer, Writing w, int v) {
        var so = w.So!;
        if (Interrupted(v) is not null || Typing || Shared is not null || Left || Stuck || Actions >= MaxActions || Overdue() is not null) return false;
        if (((string[])["ignored", "report", "agent", "mark"]).Any(k => Replies.Truthy(so[k]))) return false;
        if (layer == "slow" && !Replies.ValidSlow(so) && !KeepsPlan(so)) return false;
        if (StepsBegun(so) is not { Count: > 0 and <= MaxBatch } steps || steps[^1] != w.Step || Verb(w.Step) != "type") return false;
        var verbs = Chained();
        return steps.TrueForAll(a => Verb(a) is { } verb && verbs.Contains(verb) && !Conditional(a) && !Replies.Truthy(a["report"]));
    }

    static List<JsonObject>? StepsBegun(JsonObject so) => so.ContainsKey("do") ? [so] : Replies.StepsOf(so["act"]);

    /// <param name="severed">Set once it went wrong: what else the model writes is of no use then.</param>
    void Begin(Writing w, int v, Signal severed) {
        var begun = ahead = new(w, StepsBegun(w.So!)!, w.So!["act"] is JsonArray, v);
        begun.Run = Fly();

        async Task Fly() {
            await Task.Yield();   // the rest of the piece comes first
            var (r, steps) = (begun.Round, begun.Steps);
            Ex.Writing = w;
            try {
                if (begun.Listed) await Ex.Begin(steps);
                await Proceed(r, steps, v);
                if (begun.Listed) Ex.Finish();
            } finally {
                Ex.Writing = null;
                if (!w.Whole || r.Over) {
                    w.Close(r.Cut ?? r.Last.Note);
                    severed.Set();
                }
            }
        }
    }

    /// <summary>Lets go of a reply that will not be written to its end or is not wanted any more, and tells what was done of it.</summary>
    async Task Sever(Ahead begun, string layer, int v, string why) {
        begun.Text.Close(why);
        await begun.Run;
        string raw = begun.Text.Cut();
        Emit("severed", ("layer", layer), ("v", v), ("raw", raw));
        Add("assistant", raw);
        await Land();
    }

    /// <summary>Tells what was done of a reply of which nothing more is to be done, if that was not told yet.</summary>
    async Task Land() {
        if (ahead is not { } begun) return;
        ahead = null;
        if (Status is not null) return;
        string? next = NeedSlow;
        await Conclude(begun.Round, begun.Listed, begun.Steps.Count, begun.V);
        if (!string.IsNullOrEmpty(next) && !Stuck) NeedSlow = next;   // why the reply was dropped counts for more
    }
}
