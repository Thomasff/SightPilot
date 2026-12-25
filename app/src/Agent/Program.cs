using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;

namespace SightPilot.Agent;

/// <summary>One program for all the core needs processes of its own for.</summary>
static partial class Program {
    static int Main(string[] args) => args switch {
        [] or ["--host"] => Core.Run(),
        ["--ears", .. var rest] => Voice.Listen.Main(rest),
        ["--ocr", var folder] => Ocr.Main([folder]),
        ["--press", var pid] => Press(uint.Parse(pid)),
        _ => 2,
    };

    /// <summary>Ctrl+C for all on the console of that process. It reaches every program on a console, so one of its own has to
    /// go there. Not Ctrl+Break: PowerShell takes that for a wish to debug and goes on with the next command.</summary>
    static int Press(uint pid) {
        FreeConsole();
        bool there = AttachConsole(pid);
        SetConsoleCtrlHandler(0, true);
        return there && GenerateConsoleCtrlEvent(0, 0) ? 0 : 1;
    }

    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool FreeConsole();
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AttachConsole(uint pid);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetConsoleCtrlHandler(nint handler, [MarshalAs(UnmanagedType.Bool)] bool add);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GenerateConsoleCtrlEvent(uint what, uint group);
}

/// <summary>The core behind the interface: takes what the user does as JSON lines on stdin and tells what happens as JSON lines on
/// stdout, see Host. Everything runs on one Loop, the desktop on one thread of its own. It ends when stdin does.</summary>
public static class Core {
    static readonly Encoding Out = Encoding.GetEncoding("utf-8", new EncoderReplacementFallback("?"), DecoderFallback.ExceptionFallback);   // half an emoji cannot be sent

    /// <summary>Does not return.</summary>
    /// <param name="desktop">null: the real one.</param>
    /// <param name="connect">null: models as the settings say.</param>
    public static int Run(Func<IDesktop>? desktop = null, Connect? connect = null) {
        Stream input = Console.OpenStandardInput(), output = Console.OpenStandardOutput();
        Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true });
        Console.SetOut(Console.Error);   // nothing else may write between the messages
        Windows.AwareOfScaling();
        int code = 0;
        try {
            Loop.Run(() => Serve(input, output, send => new(send, (desktop ?? RealDesktop.Create)(), connect ?? Model.Connector())));
        } catch (Exception e) {
            Console.Error.WriteLine(e);
            code = 1;
        }
        Environment.Exit(code);   // a thread may still be in a system call
        return code;
    }

    internal static async Task Serve(Stream input, Stream output, Func<Action<JsonObject>, Host.Host> make) {
        var turn = new Lock();
        bool ended = false;
        void Send(JsonObject m) {
            byte[] line = Out.GetBytes(PyJson.Write(m) + "\n");
            lock (turn)
                try {
                    output.Write(line);
                    output.Flush();
                } catch (IOException) when (Volatile.Read(ref ended)) { }   // the shell died: what is under way must still be ended
        }
        var loop = Loop.Here;
        var gone = new Signal();
        Host.Host? host = null;
        void Take(byte[] line) {
            try {
                host!.Handle(PyJson.Parse(Out.GetString(line.AsSpan().StartsWith("\ufeff"u8) ? line.AsSpan(3) : line))!.AsObject());
            } catch (Exception e) {   // one bad message must not end the task
                Console.Error.WriteLine(e);
            }
        }
        Voice.Daemon.Start(() => {
            try {
                Lines(input, line => loop.Soon(() => Take(line)));
            } finally {
                Volatile.Write(ref ended, true);
                loop.Soon(gone.Set);   // the shell is gone
            }
        });
        host = make(Send);
        host.Parser.Warm();
        Send(new() { ["type"] = "ready" });
        await gone.Wait();
        await host.Close();
    }

    /// <summary>Gives each line as it comes, the last one also without its end.</summary>
    static void Lines(Stream input, Action<byte[]> take) {
        var buffer = new byte[1 << 16];
        using var line = new MemoryStream();
        for (int n; (n = input.Read(buffer)) > 0;)
            for (var rest = buffer.AsSpan(0, n); !rest.IsEmpty;) {
                int end = rest.IndexOf((byte)'\n');
                line.Write(end < 0 ? rest : rest[..end]);
                if (end < 0) break;
                rest = rest[(end + 1)..];
                take(line.ToArray());
                line.SetLength(0);
            }
        if (line.Length > 0) take(line.ToArray());
    }
}
