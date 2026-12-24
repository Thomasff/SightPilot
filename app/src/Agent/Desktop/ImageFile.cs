using System.Runtime.InteropServices;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Desktop;

/// <summary>PIL.UnidentifiedImageError: the file holds no picture, or a damaged one.</summary>
public sealed class NoPicture(Exception? why = null) : IOException("no picture", why);

/// <summary>Reads picture files through what Windows has for it (WIC), as Image.open(path).convert("RGB") does with Pillow.</summary>
public static partial class ImageFile {
    const long MostPixels = 178956970;   // where Pillow takes a file for an attack

    /// <summary>The first picture of the file, whatever was see-through in it left as its color. A FileErrors.Any if it cannot be read.</summary>
    public static unsafe Picture Load(string path) {
        byte[] file = FileText.Bytes(path);
        nint stream = 0;
        var held = new List<object>();
        T Hold<T>(T o) where T : class {
            held.Add(o);
            return o;
        }
        try {
            stream = SHCreateMemStream(file, (uint)file.Length);
            var factory = Hold((IFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(new("cacaf262-9370-4615-a13b-9f5539da4c0a"), true)!)!);
            var source = Hold(Hold(factory.CreateDecoderFromStream(stream, 0, 0)).GetFrame(0));
            source.GetSize(out uint w, out uint h);
            if ((long)w * h > MostPixels) throw new NoPicture();
            var plain = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc90c");   // GUID_WICPixelFormat24bppBGR
            Marshal.ThrowExceptionForHR(WICConvertBitmapSource(plain, source, out var made));
            Hold(made);
            int stride = ((int)w * 3 + 3) & ~3;
            var row = new byte[stride];
            var img = new Picture((int)w, (int)h, new byte[w * h * 4]);
            for (int y = 0; y < h; y++) {
                int[] at = [0, y, (int)w, 1];
                fixed (byte* p = row) fixed (int* line = at) made.CopyPixels((nint)line, (uint)stride, (uint)stride, (nint)p);
                var to = img.Row(y);
                for (int x = 0; x < w; x++) (to[4 * x], to[4 * x + 1], to[4 * x + 2]) = (row[3 * x], row[3 * x + 1], row[3 * x + 2]);
            }
            return img;
        } catch (Exception e) when (e is COMException or ArgumentException or OverflowException or InvalidCastException) {
            throw new NoPicture(e);
        } finally {
            foreach (object o in held) Marshal.ReleaseComObject(o);
            if (stream != 0) Marshal.Release(stream);
        }
    }

    [LibraryImport("shlwapi")] private static partial nint SHCreateMemStream(byte[] data, uint size);
    [DllImport("windowscodecs")] static extern int WICConvertBitmapSource(in Guid format, ISource from, out ISource made);

    // Members up to the ones used, in their order.

    [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFactory {
        void _0();   // CreateDecoderFromFilename
        IDecoder CreateDecoderFromStream(nint stream, nint vendor, int options);
    }

    [ComImport, Guid("9edde9e7-8dee-47ea-99df-e6faf2ed44bf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDecoder {
        void _0();   // QueryCapability
        void _1();   // Initialize
        void _2();   // GetContainerFormat
        void _3();   // GetDecoderInfo
        void _4();   // CopyPalette
        void _5();   // GetMetadataQueryReader
        void _6();   // GetPreview
        void _7();   // GetColorContexts
        void _8();   // GetThumbnail
        void _9();   // GetFrameCount
        ISource GetFrame(int index);
    }

    [ComImport, Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISource {
        void GetSize(out uint width, out uint height);
        void _1();   // GetPixelFormat
        void _2();   // GetResolution
        void _3();   // CopyPalette
        void CopyPixels(nint part, uint stride, uint size, nint to);
    }
}
