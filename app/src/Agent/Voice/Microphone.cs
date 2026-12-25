using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Agent.Voice;

/// <summary>
/// Both uses of the microphone, listening and holding to talk. It is open only while one of them needs it. The orders are
/// those of ears.py and one more: "done" ends at once what was let go and is still recorded on, for the user holds again.
/// It also tells more: "silent" when only zeros come while listening, and with an error "talk", if it is the end of a talk:
/// the "number" of that one among all orders to talk, and "recorded" if it only was not recognized and the microphone works.
/// Threads: Order(), Sound() and End() may be called from any, and only put things in one queue; everything happens in
/// order on the thread in Run(): opening and closing the source, Ears.Feed() and Mute(), Others, warm. What was said while
/// held is recognized on a thread of its own each time, one after the other, but beside that of Ears, so recognize and emit
/// must bear two at once.
/// </summary>
/// <param name="source">Opens the microphone. The stream gives the action blocks of Ears.Block samples, each an array of
/// its own, from whatever thread, until it is disposed of. What it throws is told to the user.</param>
/// <param name="others">Made on the thread in Run().</param>
/// <param name="warm">Gets the recognizer ready and computes the names ahead, without waiting for it.</param>
public sealed class Microphone(Func<Action<float[]>, IDisposable> source, Func<IDetector> detector, Recognize recognize, Action<JsonObject> emit,
                               Func<Others>? others = null, Action<IReadOnlyList<string>>? warm = null) {
    const int CutDb = 20;           // nor did a talk begin in quiet if its start is no fainter than this below its loudest part (see Ears.CutS)
    const double BeforeS = 0.3;     // with the microphone open anyway a talk has this much from before the key: many speak as they press it
    const int NearS = 2;            // a talk that did not follow by then does not come any more
    const double TailS = 0.25;      // recorded on after the user lets go: the last sound is still on its way
    const int ZeroS = 10;           // a microphone that works always has some noise: nothing but zeros for so long is one that is muted
    const int LevelBlocks = 3;      // one level for this many blocks, 0.1 s
    const int LookBlocks = 3;       // and one look at who else records
    const int FaintDb = -50, FullDb = -15;   // shown as 0 and 1

    static readonly int Before = (int)Math.Round(BeforeS * Ears.Rate / Ears.Block), Tail = (int)Math.Round(TailS * Ears.Rate / Ears.Block);

    readonly BlockingCollection<object?> inbox = [];   // orders, sound, null for the end
    int left;
    IDisposable? stream;
    Ears? ears;
    bool listening, told, muted;
    List<float[]>? held;            // blocks recorded since the user holds
    int? more;                      // how many more after they let go
    List<float[]>? near;            // blocks recorded since the user may be about to hold
    readonly Queue<float[]> recent = new();   // the newest blocks
    IReadOnlyList<string> names = [];
    Others? beside;
    string? other;                  // the name of the program that records beside us
    long n;                         // blocks while listening
    int zeros;                      // how many of the newest while listening were nothing but zeros
    bool silent;                    // it was told that only those come
    int talks;                      // orders to talk so far
    Task written = Task.CompletedTask;   // when the last talk is recognized

    internal int SilentMs = 2000;
    internal Action<Action> Begin = Daemon.Start;
    /// <summary>What was put in the queue and is not done yet.</summary>
    internal int Left => Volatile.Read(ref left);
    internal Ears? Listener => ears;

    public void Order(JsonObject order) => Put(order);
    public void Sound(float[] block) => Put(block);
    /// <summary>The other end is gone: do not stay on the microphone.</summary>
    public void End() => Put(null);

    void Put(object? m) {
        Interlocked.Increment(ref left);
        inbox.Add(m);
    }

    /// <summary>Until End(). What nobody expects goes to the caller, and the microphone is closed all the same: the process
    /// ends with it in Python.</summary>
    public void Run() {
        try {
            Prepare();
            while (true) {
                if (!inbox.TryTake(out var m, stream is null ? Timeout.Infinite : SilentMs)) {
                    Silent();
                    continue;
                }
                try {
                    if (m is null) break;
                    Do(m);
                } finally {
                    Interlocked.Decrement(ref left);
                }
            }
        } finally {
            stream?.Dispose();
        }
    }

    internal void Prepare() => beside = others?.Invoke();

    internal void Silent() => Fail(Lang.Of("麦克风没有声音传来，可能被拔掉了", "No sound comes from the microphone, it may have been unplugged"));

    internal void Do(object m) {
        if (m is JsonObject order) Obey(order);
        else if (stream is not null) Hear((float[])m);
    }

    void Obey(JsonObject m) {
        if (m.TryGetPropertyValue("names", out var given)) names = Names.Fit(given!.AsArray().Select(x => x!.GetValue<string>()));
        if (m.TryGetPropertyValue("mute", out var mute)) muted = True(mute);
        if (m.TryGetPropertyValue("listen", out var listen)) listening = True(listen);
        if (True(m["anyway"]) && beside is not null) {
            beside.Allow();
            Look();
        }
        if (True(m["warm"])) warm?.Invoke(names);   // it is about to be needed for the first time
        if (True(m["done"]) && held is not null && more is not null) Finish();
        if (m.TryGetPropertyValue("near", out var soon)) near = True(soon) ? [.. recent] : null;
        if (True(m["talk"])) {
            talks++;
            (held, near, more) = (near is { Count: > 0 } ? near : [.. recent], null, null);
        } else if (m.ContainsKey("talk") && held is not null) {
            if (True(m["cancel"])) held = null;
            else more = Tail;
        }
        Settle();
    }

    /// <summary>bool(value)</summary>
    static bool True(JsonNode? value) => value switch {
        null => false,
        JsonObject o => o.Count > 0,
        JsonArray a => a.Count > 0,
        _ => value.GetValueKind() switch {
            JsonValueKind.True => true,
            JsonValueKind.Number => value.GetValue<double>() != 0,
            JsonValueKind.String => value.GetValue<string>() != "",
            _ => false,
        },
    };

    void Settle() {
        bool need = listening || held is not null || near is not null;
        if (listening && !told) other = null;
        if (need) warm?.Invoke(names);
        if (!listening) (zeros, silent) = (0, false);
        if (listening) ears ??= new Ears(detector, recognize, emit, Begin);
        if (ears is not null) {
            ears.Names = names;
            ears.Mute(muted || !listening || held is not null || other is not null);
        }
        if (need && stream is null) {
            try {
                stream = source(Sound);
            } catch (Exception e) {
                Fail(Lang.Of("打不开麦克风：", "Cannot open the microphone: ") + e.Message);
                return;
            }
        } else if (!need && stream is not null) {
            stream.Dispose();
            stream = null;
            recent.Clear();
        }
        if (listening && !told) emit(new JsonObject { ["type"] = "ready" });
        told = listening;
    }

    void Fail(string text) {
        stream?.Dispose();
        var error = new JsonObject { ["type"] = "error", ["text"] = text };
        if (held is not null) error["talk"] = new JsonObject { ["number"] = talks };
        (stream, held, near) = (null, null, null);
        recent.Clear();
        listening = told = false;
        (zeros, silent) = (0, false);
        ears?.Mute(true);
        emit(error);
    }

    void Look() {
        string? now = beside!.Look(n * Ears.Block / (double)Ears.Rate);
        if (now == other) return;
        other = now;
        emit(new JsonObject { ["type"] = "others", ["app"] = now });
        Settle();
    }

    /// <summary>Tells when nothing but zeros has come for a while, and when that is over.</summary>
    void Zeros(float[] block) {
        zeros = block.AsSpan().ContainsAnyExcept(0f) ? 0 : zeros + 1;
        bool now = zeros > 0 && (silent || (long)zeros * Ears.Block >= ZeroS * Ears.Rate);
        if (now == silent) return;
        silent = now;
        emit(new JsonObject { ["type"] = "silent", ["on"] = now });
    }

    void Hear(float[] block) {
        if (listening) Zeros(block);
        recent.Enqueue(block);
        if (recent.Count > Before) recent.Dequeue();
        if (listening && beside is not null && ++n % LookBlocks == 0) Look();
        if (near is not null) {
            near.Add(block);
            if (near.Count * Ears.Block > NearS * Ears.Rate) {
                near = null;
                Settle();
            }
        }
        if (held is null) {
            ears?.Feed(block);
            return;
        }
        held.Add(block);
        if (more is null) {
            if (held.Count % LevelBlocks != 0) return;
            float db = Samples.Db(Samples.Join(CollectionsMarshal.AsSpan(held)[^LevelBlocks..]));
            float level = Math.Clamp((db - FaintDb) / (FullDb - FaintDb), 0f, 1f);
            emit(new JsonObject { ["type"] = "level", ["level"] = PyText.Round(level, 2) });
            return;
        }
        if (--more > 0) return;
        Finish();
        Settle();
    }

    /// <summary>Has what was held recognized. The texts come in the order it was said.</summary>
    void Finish() {
        // There may be no sound yet: opening the microphone takes longer than a short press.
        var (sound, with, number) = (held!.Count > 0 ? Samples.Join(CollectionsMarshal.AsSpan(held)) : [], names, talks);
        held = null;
        recent.Clear();   // it is not to come in twice
        var (before, done) = (written, new TaskCompletionSource());
        written = done.Task;
        Begin(() => {
            before.Wait();
            try {
                Write(sound, with, number);
            } finally {
                done.SetResult();
            }
        });
    }

    void Write(float[] sound, IReadOnlyList<string> names, int number) {
        try {
            string text = sound.Length == 0 ? "" : string.Concat(Ears.Parts(sound).ConvertAll(x => Ears.Spell(recognize, x, x.Length / (double)Ears.Rate, names)));
            var said = new JsonObject { ["type"] = "text", ["text"] = text };
            if (text != "" && Cut(sound)) said["cut"] = true;
            emit(said);
        } catch (Exception e) {
            emit(new JsonObject { ["type"] = "error", ["text"] = Lang.Of("识别失败：", "Speech recognition failed: ") + Ears.Kind(e), ["talk"] = new JsonObject { ["number"] = number, ["recorded"] = true } });
        }
    }

    /// <summary>Whether someone was already talking as the recording began. By loudness: the voice detector mostly misses it.</summary>
    internal static bool Cut(float[] sound) {
        const int step = (int)(Ears.CutS * Ears.Rate);
        var db = new List<float>();
        for (int i = 0; i + step <= sound.Length; i += step) db.Add(Samples.Db(sound.AsSpan(i, step)));
        return db.Count > 0 && db[0] > Samples.Max(db) - CutDb;
    }
}
