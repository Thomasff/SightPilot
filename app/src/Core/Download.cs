using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;

namespace SightPilot.Core;

/// <summary>Gets big files that are known exactly, from whichever source is the faster one. All have the same files, so one can
/// go on where the other stopped, and what is there already is not fetched again.</summary>
/// <param name="folder">Where they go.</param>
/// <param name="sources">Where they lie; the name of a file comes after it.</param>
/// <param name="report">Told what went wrong on the way.</param>
public sealed class Download(string folder, Download.Part[] parts, string[] sources, Action<string> report) : IDisposable {
    public sealed record Part(string Name, long Size, string Hash);

    const int TrialBytes = 4 << 20, Tries = 2;   // tries without getting anything, at each source
    const long Spare = 200L << 20;               // left free on the disk
    static readonly TimeSpan Trial = TimeSpan.FromSeconds(6), Silence = TimeSpan.FromSeconds(15), Patience = TimeSpan.FromMinutes(2);
    const double Slow = 100_000;                 // bytes a second; worth trying the other source after Patience

    readonly HttpClient http = Client();
    Action<bool>? waits;
    bool waiting;
    long got = -1;   // counted while it runs, for whoever tells; -1: look at the files

    static HttpClient Client() {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SightPilot");
        return http;
    }

    public Part[] Parts => parts;
    public long Total => parts.Sum(p => p.Size);
    public long Got => Interlocked.Read(ref got) is >= 0 and var n ? n : There();
    public bool Complete => parts.All(Has);

    public string Folder => folder;
    public string At(Part p) => Path.Combine(folder, p.Name);
    public string Unfinished(Part p) => At(p) + ".part";

    static long Length(string path) => new FileInfo(path) is { Exists: true } f ? f.Length : 0;

    /// <summary>A file only gets its name once it was checked.</summary>
    bool Has(Part p) => Length(At(p)) == p.Size;

    long There() => parts.Sum(p => Has(p) ? p.Size : Math.Min(p.Size, Length(Unfinished(p))));

    public void Delete() {
        if (Directory.Exists(folder))
            foreach (var p in parts) {
                File.Delete(At(p));
                File.Delete(Unfinished(p));
            }
    }

    /// <summary>What is left on the disk of a folder; null if that cannot be told.</summary>
    public static long? Free(string folder) {
        try {
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) {
            return null;
        }
    }

    /// <summary>Throws a <see cref="UserError"/> if the disk of a folder has no room for so many bytes and some more.</summary>
    public static void Room(string folder, long bytes) {
        if (Free(folder) < bytes + Spare)
            throw new UserError(string.Format(Texts.DownloadNoRoom, Path.GetPathRoot(Path.GetFullPath(folder)), Math.Ceiling((bytes + Spare) / 1e8) / 10));
    }

    static async Task<string> Hash(string path, CancellationToken cancel) {
        using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancel));
    }

    /// <summary>What tells these files from others of the same size; null while one is missing or still being written.</summary>
    public string? Mark() {
        if (!Complete) return null;
        try {
            foreach (var p in parts) File.OpenRead(At(p)).Dispose();   // refused as long as someone writes it
            return string.Join('|', parts.Select(p => File.GetLastWriteTimeUtc(At(p)).Ticks));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return null;
        }
    }

    /// <summary>All files are there and are what they should be. For files that others may have put there or changed.</summary>
    public async Task<bool> Right(CancellationToken cancel) {
        foreach (var p in parts)
            if (!Has(p) || await Hash(At(p), cancel) != p.Hash) return false;
        return true;
    }

    /// <summary>Takes whatever is missing. Throws a <see cref="UserError"/> if that does not work.</summary>
    /// <param name="turn">Told true when a file is there and is being checked, false after that.</param>
    /// <param name="wait">Told true when no source can be reached, and false when it goes on: then it tries until that works.
    /// Without it, it gives up.</param>
    public async Task Run(Action<bool> turn, CancellationToken cancel, Action<bool>? wait = null) {
        waits = wait;
        Interlocked.Exchange(ref got, There());
        try {
            await Get(turn, cancel);
        } finally {
            Interlocked.Exchange(ref got, -1);
            waiting = false;
        }
    }

    async Task Get(Action<bool> turn, CancellationToken cancel) {
        Directory.CreateDirectory(folder);
        Room(folder, Total - There());
        var missing = parts.Where(p => !Has(p)).ToList();
        if (missing.Count == 0) return;
        var order = new Queue<string>(await Ordered(missing[0], cancel));
        foreach (var p in missing)
            for (bool again = false; !await Take(p, order, turn, cancel); again = true)
                if (again) throw new UserError(Texts.DownloadWrong);
    }

    /// <summary>The sources, the fastest first: each sends a piece at the same time.</summary>
    async Task<List<string>> Ordered(Part p, CancellationToken cancel) {
        using var over = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        over.CancelAfter(Trial);
        var bytes = new long[sources.Length];
        await Task.WhenAll(sources.Select(async (source, i) => {
            try {
                long most = Math.Min(TrialBytes, p.Size);
                using var ask = new HttpRequestMessage(HttpMethod.Get, source + p.Name) { Headers = { Range = new(0, most - 1) } };
                using var answer = await http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, over.Token);
                answer.EnsureSuccessStatusCode();
                using var from = await answer.Content.ReadAsStreamAsync(over.Token);
                var buffer = new byte[1 << 16];
                for (int n; bytes[i] < most && (n = await from.ReadAsync(buffer, over.Token)) > 0;) bytes[i] += n;
                if (bytes[i] >= most) over.Cancel();   // it won
            } catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException) { }
        }));
        cancel.ThrowIfCancellationRequested();
        return [.. sources.Zip(bytes).OrderByDescending(x => x.Second).Select(x => x.First)];
    }

    /// <summary>Gets one file, from the next source whenever one fails. False if it is not what it should be.</summary>
    async Task<bool> Take(Part p, Queue<string> order, Action<bool> turn, CancellationToken cancel) {
        for (int failed = 0, gone = 0; ;) {
            long before = Length(Unfinished(p));
            if (before == p.Size) break;
            if (before > p.Size) File.Delete(Unfinished(p));
            try {
                await Read(order.Peek(), p, cancel);
            } catch (Exception e) when (e is HttpRequestException or HttpIOException or TimeoutException) {
                if (!waiting) report($"download from {new Uri(order.Peek()).Host}: {e.Message}");
                gone = e is HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized } ? gone + 1 : 0;
            }
            long now = Length(Unfinished(p));
            if (now == p.Size) break;
            order.Enqueue(order.Dequeue());
            failed = now > before ? 0 : failed + 1;
            if (gone >= Tries * order.Count) throw new UserError(Texts.DownloadGone);
            if (waits is null) {
                if (failed >= Tries * order.Count) throw new UserError(Texts.DownloadUnreached);
            } else if (failed >= order.Count && !waiting) waits(waiting = true);
            await Task.Delay(Math.Min(failed * 500, 5000), cancel);
        }
        turn(true);
        bool right = await Hash(Unfinished(p), cancel) == p.Hash;
        if (right) File.Move(Unfinished(p), At(p), overwrite: true);
        else File.Delete(Unfinished(p));
        Interlocked.Exchange(ref got, There());
        turn(false);
        return right;
    }

    /// <summary>Goes on with a file until it is complete. TimeoutException if nothing comes any more, or so little that the other
    /// source may do better.</summary>
    async Task Read(string source, Part p, CancellationToken cancel) {
        using var silent = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        try {
            silent.CancelAfter(Silence);
            long at = Length(Unfinished(p));
            using var ask = new HttpRequestMessage(HttpMethod.Get, source + p.Name);
            if (at > 0) ask.Headers.Range = new(at, null);
            using var answer = await http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, silent.Token);
            answer.EnsureSuccessStatusCode();
            var range = answer.Content.Headers.ContentRange;
            if (answer.StatusCode != HttpStatusCode.PartialContent) at = 0;   // it sends all of it
            else if (range?.From != at) throw new HttpRequestException("another piece than asked for");
            if ((range?.Length ?? answer.Content.Headers.ContentLength) is { } size && size != p.Size) throw new HttpRequestException($"{size} bytes instead of {p.Size}");
            using var from = await answer.Content.ReadAsStreamAsync(silent.Token);
            using var to = new FileStream(Unfinished(p), FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 1 << 20);
            to.SetLength(at);
            to.Seek(at, SeekOrigin.Begin);
            Interlocked.Exchange(ref got, There());
            var buffer = new byte[1 << 17];
            var (since, lately) = (Stopwatch.StartNew(), 0L);
            while (at < p.Size) {
                silent.CancelAfter(Silence);
                int n;
                try {
                    n = await from.ReadAsync(buffer, silent.Token);
                } catch (IOException e) when (e is not HttpIOException) {
                    throw new HttpRequestException(e.Message, e);   // the network's, not the disk's
                }
                if (n == 0) throw new HttpRequestException("it ended early");
                if (waiting) waits!(waiting = false);
                n = (int)Math.Min(n, p.Size - at);
                await to.WriteAsync(buffer.AsMemory(0, n), cancel);
                at += n;
                lately += n;
                Interlocked.Add(ref got, n);
                if (since.Elapsed < Patience) continue;
                if (lately / since.Elapsed.TotalSeconds < Slow) throw new TimeoutException("too slow");
                since.Restart();
                lately = 0;
            }
        } catch (OperationCanceledException) when (!cancel.IsCancellationRequested) {
            throw new TimeoutException("no answer");
        }
    }

    public void Dispose() => http.Dispose();
}
