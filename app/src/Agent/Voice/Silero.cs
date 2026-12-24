using System.Runtime.InteropServices;

namespace SightPilot.Agent.Voice;

/// <summary>Silero VAD in sherpa-onnx, the library and settings of the Python core. Two of it: one waits Ears.GapS of silence
/// for the end of speech, the other Ears.DraftS.</summary>
public sealed unsafe partial class Silero : IDetector, IDisposable {
    // Its own C# package is not used: it gives the path in the code page of Windows, which the library does not find with 模型 in
    // it, and does not tell that there is no detector then. It would only never hear a voice.
    const string Library = "sherpa-onnx-c-api";

    nint full, brief;

    /// <param name="path">The model.</param>
    public Silero(string path) {
        try {
            (full, brief) = (Make(path, Ears.GapS), Make(path, Ears.DraftS));
        } catch {
            Dispose();
            throw;
        }
    }

    static nint Make(string path, double gap) {
        nint model = Marshal.StringToCoTaskMemUTF8(path), cpu = Marshal.StringToCoTaskMemUTF8("cpu");
        try {
            var config = new Config {   // but for the times these are what Python has if nothing is said
                Silero = new() { Path = model, Threshold = 0.5f, MinSilence = (float)gap, MinSpeech = (float)Ears.NeedS, Window = Ears.Block, MaxSpeech = Ears.JoinS },
                Rate = Ears.Rate, Threads = 1, Provider = cpu,
                Ten = new() { Threshold = 0.5f, MinSilence = 0.5f, MinSpeech = 0.25f, Window = 256, MaxSpeech = 20 },
            };
            nint made = Create(&config, 2 * Ears.JoinS);
            return made != 0 ? made : throw new InvalidOperationException($"no voice detector from {path}");   // why is on stderr
        } finally {
            Marshal.FreeCoTaskMem(model);
            Marshal.FreeCoTaskMem(cpu);
        }
    }

    public Voiced Step(float[] block) {
        ObjectDisposedException.ThrowIf(full == 0, this);
        var (ended, paused) = (Take(full, block), Take(brief, block));
        return new(Detected(full) != 0, ended, paused);
    }

    static List<(long, long)> Take(nint vad, float[] block) {
        Accept(vad, block, block.Length);
        var found = new List<(long, long)>();
        while (Empty(vad) == 0) {
            var piece = Front(vad);
            found.Add((piece->Start, piece->Count));
            DestroyPiece(piece);
            Pop(vad);
        }
        return found;
    }

    public void Dispose() {
        if (full != 0) Destroy(full);
        if (brief != 0) Destroy(brief);
        (full, brief) = (0, 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Model {   // SherpaOnnxSileroVadModelConfig, SherpaOnnxTenVadModelConfig
        public nint Path;
        public float Threshold, MinSilence, MinSpeech;
        public int Window;
        public float MaxSpeech;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Config {   // SherpaOnnxVadModelConfig
        public Model Silero;
        public int Rate, Threads;
        public nint Provider;
        public int Debug;
        public Model Ten;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Piece {   // SherpaOnnxSpeechSegment
        public long Start;
        public float* Samples;
        public int Count;
    }

    [LibraryImport(Library, EntryPoint = "SherpaOnnxCreateVoiceActivityDetector")] private static partial nint Create(Config* config, float seconds);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxDestroyVoiceActivityDetector")] private static partial void Destroy(nint vad);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxVoiceActivityDetectorAcceptWaveform")] private static partial void Accept(nint vad, float[] samples, int n);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxVoiceActivityDetectorEmpty")] private static partial int Empty(nint vad);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxVoiceActivityDetectorDetected")] private static partial int Detected(nint vad);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxVoiceActivityDetectorPop")] private static partial void Pop(nint vad);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxVoiceActivityDetectorFront")] private static partial Piece* Front(nint vad);
    [LibraryImport(Library, EntryPoint = "SherpaOnnxDestroySpeechSegment")] private static partial void DestroyPiece(Piece* piece);
}
