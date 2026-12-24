using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// The jobs of the stand-in core, and the files they claim to have changed. Nothing is written. A script starts one with
/// { title, do, result?, then?, go?, left? }:
///   do      its steps: { action, ms }, or { question } to wait for an answer
///   result  { text?, files? } for the conversation; a file is { path, op, diff, since? }, where `since` is what the user is
///           said to have changed after that
///   then    asks at the end whether to go on with that, and plays the steps in `go` if the user wants it to
///   left    true: it was not done when the app was closed
/// </summary>
sealed class FakeJobs(Hub hub, Conversations talks, Action<string, JsonArray> play) {
    sealed record Job(JsonObject Shown, JsonObject Script) {
        public CancellationTokenSource Stop { get; } = new();
        public TaskCompletionSource<string>? Answer { get; set; }
        public string State => (string)Shown["state"]!;
        public string In => (string)Shown["conversation"]!;
        public bool Live => State is "working" or "queued" or "asking";
    }

    readonly List<Job> jobs = [];
    readonly Dictionary<string, JsonObject> files = [];
    Task last = Task.CompletedTask;   // one works at a time
    int ids;

    public bool Live => jobs.Any(j => j.Live);

    public JsonObject Event() => new() { ["type"] = "jobs", ["jobs"] = talks.Titled([.. jobs.Select(j => j.Shown.DeepClone())]) };

    void Tell() => hub.Emit(Event());

    public void Start(JsonObject script) {
        var j = new Job(new() {
            ["id"] = $"a{++ids}", ["conversation"] = (string?)talks.Current["id"], ["title"] = (string?)script["title"],
            ["state"] = (bool?)script["left"] == true ? "left" : "queued", ["then"] = (string?)script["then"], ["startedAt"] = Conversations.Now,
        }, script);
        jobs.Add(j);
        if (j.State == "queued") last = Work(j, last);
        else Tell();
    }

    Task Work(Job j, Task before) => hub.Run(async () => {
        Tell();
        await before.WaitAsync(j.Stop.Token);
        j.Shown["state"] = "working";
        foreach (var s in j.Script["do"]!.AsArray()) {
            if ((string?)s!["question"] is { } question) {
                j.Answer = new();
                (j.Shown["state"], j.Shown["question"]) = ("asking", question);
                Tell();
                await j.Answer.Task.WaitAsync(j.Stop.Token);
                j.Shown["state"] = "working";
                j.Shown.Remove("question");
            } else {
                j.Shown["action"] = (string?)s["action"];
                Tell();
                await Task.Delay((int)s["ms"]!, j.Stop.Token);
            }
        }
        if (j.Script["result"] is JsonObject result) {
            var item = Entry("result");
            item["job"] = (string?)j.Shown["id"];
            if (result["text"] is { } text) item["text"] = text.DeepClone();
            if (result["files"] is JsonArray changed) item["files"] = new JsonArray([.. changed.Select(f => Changed(j.In, f!.AsObject()))]);
            talks.Add(item, j.In);
        }
        j.Shown.Remove("action");
        if (j.Script["go"] is null) jobs.Remove(j);
        else j.Shown["state"] = "offer";
        Tell();
    });

    JsonObject Entry(string kind) => new() { ["kind"] = kind, ["id"] = talks.NextId("i"), ["at"] = Conversations.Now };

    JsonObject Changed(string conversation, JsonObject script) {
        JsonObject f = new() { ["id"] = $"f{++ids}", ["path"] = (string?)script["path"], ["op"] = (string?)script["op"], ["state"] = "changed" };
        files[$"{conversation} {f["id"]}"] = new() { ["file"] = f.DeepClone(), ["diff"] = script["diff"]!.DeepClone(), ["since"] = script["since"]?.DeepClone() };
        return f;
    }

    /// <summary>Ends those that are still at it, in one conversation or in all.</summary>
    public void Stop(string? conversation = null) {
        foreach (var j in jobs.Where(j => j.Live && (conversation is null || j.In == conversation)).ToList()) End(j);
    }

    void End(Job j) {
        j.Stop.Cancel();
        jobs.Remove(j);
        var notice = Entry("notice");
        notice["text"] = "已停止：" + (string?)j.Shown["title"];
        talks.Add(notice, j.In);
        Tell();
    }

    public void Forget(string? conversation = null) {
        Stop(conversation);
        jobs.RemoveAll(j => conversation is null || j.In == conversation);
        Tell();
    }

    public JsonNode? Handle(string type, JsonObject m) {
        string of = (string)m["conversation"]!, id = (string)m["id"]!;
        if (type.StartsWith("file.")) return OfFile(type, of, files.GetValueOrDefault($"{of} {id}") ?? throw new UserError("没有这个文件的记录"), m);
        if (jobs.Find(j => j.In == of && (string?)j.Shown["id"] == id) is not { } job) return null;
        switch (type) {
            case "job.answer": job.Answer?.TrySetResult((string)m["text"]!); break;
            case "job.stop": End(job); break;
            case "job.resume" when job.State == "left":
                if (of != (string?)talks.Current["id"]) talks.Open(of);
                job.Shown["state"] = "queued";
                last = Work(job, last);
                break;
            case "job.go" when job.State == "offer":
                bool yes = (bool)m["yes"]!;
                if (yes && of != (string?)talks.Current["id"]) talks.Open(of);
                jobs.Remove(job);
                Tell();
                string then = (string)job.Shown["then"]!;
                if (yes) play("接着" + then, job.Script["go"]!.AsArray());
                else {
                    var notice = Entry("notice");
                    notice["text"] = "先不" + then;
                    talks.Add(notice, of);
                }
                break;
        }
        return null;
    }

    JsonNode OfFile(string type, string of, JsonObject kept, JsonObject m) {
        var f = kept["file"]!;
        if (type == "file.diff") return ((bool?)m["since"] == true ? kept["since"] ?? new JsonArray() : kept["diff"]!).DeepClone();
        bool touched = type == "file.restore" && kept["since"] is not null && (bool?)m["force"] != true;
        if (!touched) {
            f["state"] = type == "file.restore" ? "restored" : "changed";
            JsonArray now = [f.DeepClone()];
            talks.Note(of, now);
            hub.Emit(new() { ["type"] = "files", ["conversation"] = of, ["files"] = now.DeepClone() });
        }
        return new JsonObject { ["state"] = (string?)f["state"], ["touched"] = touched };
    }
}
