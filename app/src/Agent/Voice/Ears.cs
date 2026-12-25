using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Voice;

/// <summary>Finds the voice in sound. Not used by two threads at once.</summary>
public interface IDetector {
    /// <summary>Takes the next Ears.Block samples.</summary>
    Voiced Step(float[] block);
}

/// <summary>Ended and Paused: pieces of speech in samples since the detector was made, those followed by Ears.GapS and by
/// Ears.DraftS of silence.</summary>
public readonly record struct Voiced(bool Talking, IReadOnlyList<(long Start, long Length)> Ended, IReadOnlyList<(long Start, long Length)> Paused);

/// <summary>What is said in the sound. The names on screen help with spelling.</summary>
public delegate string Recognize(float[] sound, IReadOnlyList<string> names);

/// <summary>
/// Listening all the time: when someone starts talking, when they are done, what they said. ears.py of the Python core
/// tells what the events mean; they are the same here, as JSON objects.
/// Threads: Feed() and Mute() are called from one thread (that of Microphone.Run). Each Ears has another that recognizes.
/// The detector is made and used on the first, under the lock. emit is called on either, under the lock, so one event at a
/// time and in order; it must not call back.
/// </summary>
public sealed class Ears {
    public const int Rate = 16000;
    public const int Block = 512;            // what the voice detector takes at a time, 32 ms
    public const double NeedS = 0.15;        // voice this long is someone talking; 0.2 missed a short 停
    public const double GapS = 0.6;          // silence this long ends what is said; more of it may follow (see With)
    public const double DraftS = 0.3;        // silence this long already starts recognizing; what comes out is only shown until GapS is over
    public const double PadS = 0.3;          // of the recording kept on both sides: a bare 停 cut close came back empty
    const double PlainS = 1.0;               // shorter speech goes without names: with them the recognizer may write out the list instead
    const double JoinGapS = 1.5;             // speech after a longer pause is recognized by itself, so what came before need not be done again
    public const int JoinS = 20;             // speech is recognized in parts no longer than this (a slot of the recognizer has 1024 tokens for all)
    const double SameS = 0.1;                // the two detectors may differ by this much about where the same speech starts and ends
    const int ClearDb = -35;                 // louder speech without a word is asked about. A guess: coughs are as loud as words
    internal const double CutS = 0.1;        // speech this close to the start of a recording may have begun before it
    const int CharsPerS = 12;                // nobody talks faster: a longer text is not what was said

    /// <summary>A piece of what was said. Text is null until it is recognized.</summary>
    sealed class Piece(long start, long end) {
        public readonly long Start = start, End = end;
        public volatile string? Text;
    }

    sealed record Part(Piece Piece, float[] Sound, double Seconds, float Db);
    sealed record Job(int Turn, List<Part> Parts, IReadOnlyList<string> Names, bool Draft);

    readonly Func<IDetector> detector;
    readonly Recognize recognize;
    readonly Action<JsonObject> emit;
    readonly object gate = new();
    readonly BlockingCollection<Job> jobs = [];
    int left;
    bool muted;
    IDetector vad;
    List<float[]> blocks = [];    // recent sound
    long first, n;                // the number of its first block, blocks so far
    bool talking;
    List<Piece> pieces = [];      // what was said and not handed over yet
    long? begun;                  // where the speech that has not ended yet started
    Piece? draft;                 // its last piece up to a pause
    volatile int turn;            // bumped by every onset: what is recognized for an earlier one is dropped

    /// <param name="detector">Makes a new one, for the start and after every Mute().</param>
    public Ears(Func<IDetector> detector, Recognize recognize, Action<JsonObject> emit) : this(detector, recognize, emit, Daemon.Start) { }

    internal Ears(Func<IDetector> detector, Recognize recognize, Action<JsonObject> emit, Action<Action> begin) {
        (this.detector, this.recognize, this.emit) = (detector, recognize, emit);
        vad = detector();
        begin(Work);
    }

    /// <summary>Names on screen now.</summary>
    public IReadOnlyList<string> Names { get; set; } = [];

    /// <summary>What is still to be recognized, with what is being recognized.</summary>
    internal int Left => Volatile.Read(ref left);

    void Reset() {
        vad = detector();
        (blocks, first, n) = ([], 0, 0);
        talking = false;
        pieces = [];
        (begun, draft) = (null, null);
    }

    /// <summary>Leaves out what is said from now on, and what is being said.</summary>
    public void Mute(bool on) {
        lock (gate) {
            if (on == muted) return;
            muted = on;
            bool waiting = talking || pieces.Count > 0;
            turn++;
            Reset();
            if (waiting) emit(new JsonObject { ["type"] = "nothing" });
        }
    }

    public void Feed(float[] block) {
        lock (gate) {
            if (muted) return;
            blocks.Add(block);
            n++;
            var (now, ended, paused) = vad.Step(block);
            if (now && !talking) {
                turn++;
                emit(new JsonObject { ["type"] = "onset" });
            }
            foreach (var (start, length) in ended) {
                pieces = With(start, start + length);
                var piece = pieces[^1];
                if (draft is { } d && Math.Abs(d.Start - piece.Start) <= SameS * Rate && Math.Abs(d.End - piece.End) <= SameS * Rate)
                    pieces[^1] = d;   // recognized since the pause, or about to be
                (begun, draft) = (null, null);
            }
            bool done = talking && !now;
            talking = now;
            if (done && pieces.Count > 0) Ask(pieces, false);
            if (now)
                foreach (var (start, length) in paused) {
                    begun ??= Math.Max(start, pieces.Count > 0 ? pieces[^1].End : 0);
                    var all = With(begun.Value, start + length);
                    draft = all[^1];
                    Ask(all, true);
                }
            if (!now && pieces.Count == 0) {
                int more = Math.Max(0, blocks.Count - 2 * Rate / Block);
                first += more;
                blocks.RemoveRange(0, more);
                if (n > 3600.0 * Rate / Block) Reset();   // the detector counts samples in 32 bits
            }
        }
    }

    /// <summary>The pieces with this speech added. Words that follow before the ones ahead were handed over belong to them.
    /// After a short pause they are recognized again as one, since half a sentence is easily misheard.</summary>
    List<Piece> With(long start, long end) {
        if (pieces.Count > 0 && pieces[^1] is var last && start - last.End <= JoinGapS * Rate && end - last.Start <= JoinS * Rate)
            return [.. pieces[..^1], new(last.Start, end)];
        return [.. pieces, new(start, end)];
    }

    void Ask(List<Piece> all, bool draft) {
        var job = new Job(turn, all.ConvertAll(Cut), [.. Names], draft);
        Interlocked.Increment(ref left);
        jobs.Add(job);
    }

    /// <summary>The samples with PadS around, the seconds and loudness of the speech itself.</summary>
    Part Cut(Piece p) {
        float[] Between(long a, long b) {
            (a, b) = (Math.Max(a, first * Block), Math.Min(b, n * Block));
            long i = a / Block;
            long end = (long)Math.Floor((b + Block - 1) / (double)Block);
            var x = Samples.Join(Samples.Slice<float[]>(CollectionsMarshal.AsSpan(blocks), i - first, end - first));
            return Samples.Slice<float>(x, a - i * Block, b - i * Block).ToArray();
        }
        var speech = Between(p.Start, p.End);
        const int pad = (int)(PadS * Rate);
        return new(p, Between(p.Start - pad, p.End + pad), speech.Length / (double)Rate, Samples.Db(speech));
    }

    void Work() {
        while (true) Next();
    }

    /// <summary>Waits for the next job and does it.</summary>
    internal void Next() {
        var job = jobs.Take();
        try {
            if (job.Draft && jobs.Count > 0) return;   // what follows it covers this too
            try {
                foreach (var p in job.Parts) {
                    if (job.Turn != turn) return;
                    p.Piece.Text ??= Spell(recognize, p.Sound, p.Seconds, job.Names);
                }
                Done(job);
            } catch (Exception e) {
                if (!job.Draft) Over(job.Turn, new JsonObject { ["type"] = "error", ["text"] = Lang.Of("识别失败：", "Speech recognition failed: ") + Kind(e) });   // a draft is tried again with the words
            }
        } finally {
            Interlocked.Decrement(ref left);
        }
    }

    void Done(Job job) {
        string text = string.Concat(job.Parts.Select(p => p.Piece.Text));
        if (job.Draft) {
            lock (gate)
                if (text != "" && job.Turn == turn) emit(new JsonObject { ["type"] = "draft", ["text"] = text });
            return;
        }
        bool loud = Samples.Max(job.Parts.Select(p => p.Db)) > ClearDb;
        if (text == "") {
            Over(job.Turn, new JsonObject { ["type"] = loud ? "unclear" : "nothing" });
            return;
        }
        var words = new JsonObject { ["type"] = "words", ["text"] = text };
        if (job.Parts[0].Piece.Start < CutS * Rate) words["cut"] = true;
        Over(job.Turn, words);
    }

    void Over(int turn, JsonObject e) {
        lock (gate) {
            if (turn != this.turn) return;   // the user went on talking, or it was muted
            pieces = [];
            emit(e);
        }
    }

    /// <summary>What Python calls the error, as far as that is one name: all that OSError covers has several here.</summary>
    internal static string Kind(Exception e) => FileErrors.Any(e) || e is SocketException ? "OSError" : e.GetType().Name;

    /// <param name="seconds">How long the speech in it is.</param>
    internal static string Spell(Recognize recognize, float[] sound, double seconds, IReadOnlyList<string> names) {
        string text = recognize(sound, seconds >= PlainS ? names : []);
        return names.Count > 0 && PyText.Len(text) > 5 + CharsPerS * seconds ? recognize(sound, []) : text;
    }

    /// <summary>Pieces no longer than JoinS, cut where it is quietest.</summary>
    internal static List<float[]> Parts(float[] sound) {
        const int most = JoinS * Rate, step = Rate / 10;
        var all = new List<float[]>();
        while (sound.Length > most) {
            var power = new float[most / 2 / step];
            for (int i = 0; i < power.Length; i++) power[i] = Samples.Power(sound.AsSpan(most / 2 + i * step, step));
            int cut = most / 2 + step * Samples.Least(power) + step / 2;
            all.Add(sound[..cut]);
            sound = sound[cut..];
        }
        all.Add(sound);
        return all;
    }
}
