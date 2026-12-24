#pragma warning disable CS9113, CS9124   // an outline so far; goes once it is written
using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>How a task runs commands: toolkit.Shell. Runs: those of the whole app; Owner: the conversation. Review: whether they are
/// reviewed, as opposed to each being asked about. Out: the folder for output too long to be told, or null.</summary>
public sealed record Shell(Runs Runs, Reviewer Reviewer, string? Owner, Func<bool> Review, string? Out = null);

/// <summary>Runs commands and tells of them: toolkit.Commands, there a base class of both the executor and a job's tools.</summary>
/// <param name="who">"" for the main agent, else the id of the job: each hears only of the commands it started.</param>
/// <param name="most">Characters of a command's output told.</param>
/// <param name="personal">Text that never goes to the model.</param>
/// <param name="rules">The user's rules as told to the reviewer of commands.</param>
public class CommandRunner(string who, int most, Tools? tools, Shell? shell, IAsk ui, IReadOnlyList<string> personal, Func<string> rules) {
    public const int MainChars = 4000, JobChars = FileText.OutChars;
    public const string RunDoc = "";

    public string Who => who;
    public Tools? Tools => tools;
    public Shell? Shell => shell;
    /// <summary>R.WAIT_S and WAIT_RUN_S; tests are in more of a hurry.</summary>
    internal double WaitS = Runs.WaitS, WaitRunS = 600;

    public Task<(bool Ok, string Note, JsonObject Info)> Run(JsonObject a, IReadOnlyList<string> words, Func<bool, Task<bool>> mayStart, Func<bool> stopped, Func<bool>? leave = null) =>
        throw new NotImplementedException();
    public List<Run> OwnRuns() => throw new NotImplementedException();
    public Task LetGo() => throw new NotImplementedException();
    public string Result(Run run, int? most = null) => throw new NotImplementedException();
    public string UnderWay() => throw new NotImplementedException();
    public string News() => throw new NotImplementedException();
    /// <summary>The command an action names, or what is wrong with it.</summary>
    public (Run? Run, string Wrong) FindRun(JsonObject a) => throw new NotImplementedException();
    public Task<Waited> WaitRun(JsonObject a, Func<bool> stopped) => throw new NotImplementedException();
}

/// <summary>What a job needs of the tools it works with; tests stand in for it.</summary>
public interface IKit {
    JsonArray Schemas { get; }
    /// <summary>What it read must be read again before it is written. The skills among the files are returned, to stay in the context.</summary>
    string Compacted(IReadOnlyList<string> files);
    /// <summary>args: null where the model wrote no JSON object.</summary>
    Task<(bool Ok, string Text, IReadOnlyList<string> Pictures)> Call(string name, JsonObject? args, Worker worker, Func<bool, Task<bool>> mayStart, Func<bool> stopped);
    string UnderWay();
    Task LetGo();
}

/// <summary>toolkit.Toolkit</summary>
public sealed class Toolkit(string who, Tools tools, Shell shell, IAsk ui, IReadOnlyList<string> personal, Func<string> rules, Skills? skills = null)
    : CommandRunner(who, JobChars, tools, shell, ui, personal, rules), IKit {
    public JsonArray Schemas => throw new NotImplementedException();
    public string Compacted(IReadOnlyList<string> files) => throw new NotImplementedException();
    public Task<(bool Ok, string Text, IReadOnlyList<string> Pictures)> Call(string name, JsonObject? args, Worker worker, Func<bool, Task<bool>> mayStart, Func<bool> stopped) =>
        throw new NotImplementedException();
}
