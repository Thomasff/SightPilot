using SightPilot.Agent.Work;

namespace SightPilot.Agent.Desktop;

/// <summary>PIL.UnidentifiedImageError: the file holds no picture, or one too large to open.</summary>
public sealed class NoPicture(Exception? why = null) : IOException("no picture", why);

/// <summary>Reads picture files as Image.open(path).convert("RGB") does with Pillow.</summary>
public static class ImageFile {
    /// <summary>The first picture of the file, whatever was see-through in it left as its color. A FileErrors.Any if it cannot be read.</summary>
    public static Picture Load(string path) => Load(FileText.Bytes(path));

    internal static Picture Load(byte[] file) {
        PictureFile.Pixels img;
        try {
            PictureFile.Header head;
            try {
                head = PictureFile.Look(file);
            } catch (InvalidDataException e) when (!(PictureFile.IsJpeg(file) && e.Message == PictureFile.Cut || PictureFile.IsWebp(file))) {   // Pillow knows those two by their first bytes
                throw new NoPicture(e);
            }
            img = PictureFile.Read(file, head);
        } catch (DecompressionBombError e) {
            throw new NoPicture(e);
        } catch (InvalidDataException e) {   // it begins as one, but is damaged
            throw new IOException(e.Message, e);
        }
        var to = new byte[img.Width * img.Height * 4];
        for (int i = 0, o = 0; o < to.Length; i += img.Channels, o += 4) (to[o], to[o + 1], to[o + 2]) = (img.Data[i + 2], img.Data[i + 1], img.Data[i]);
        return new(img.Width, img.Height, to);
    }
}
