using System.Text;

namespace SightPilot.Core;

public static class Files {
    static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>Replaces a file in one step, so a crash leaves either the old or the new one. On the disk first: else the
    /// name may be there after a power cut and the text not.</summary>
    public static void Write(string path, string text) {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        try {
            using (var f = File.Create(temp)) {
                f.Write(Utf8.GetBytes(text));
                f.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        } catch {
            File.Delete(temp);
            throw;
        }
    }

    /// <summary>The first folder at or above <paramref name="start"/> that holds <paramref name="name"/>.</summary>
    public static string? FindAbove(string start, string name) {
        for (var d = new DirectoryInfo(start); d is not null; d = d.Parent)
            if (Path.Exists(Path.Combine(d.FullName, name))) return d.FullName;
        return null;
    }
}
