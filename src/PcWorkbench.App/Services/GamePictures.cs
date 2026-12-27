using System.IO;
using System.Windows.Media.Imaging;

namespace PcWorkbench.App.Services;

/// <summary>Pictures the user chose for game cards: small copies in PcWorkbench's own folder, so the original can be moved or deleted.</summary>
public sealed class GamePictures(string folder)
{
    public string Folder => folder;

    public static string DefaultFolder => Path.Combine(Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } dir
        ? dir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench"), "game-pictures");

    /// <summary>The full path of a saved picture; null when it's missing or the name isn't a plain file name.</summary>
    public string? Find(string? name) =>
        name is { Length: > 0 } && Path.GetFileName(name) == name && File.Exists(Path.Combine(folder, name)) ? Path.Combine(folder, name) : null;

    /// <summary>Saves a copy no wider than a card needs and returns its name. Throws when the file isn't a picture.</summary>
    public string Add(string source)
    {
        BitmapFrame original;
        using (var s = File.OpenRead(source))
            original = BitmapDecoder.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        double scale = Math.Min(1, 640.0 / Math.Min(original.PixelWidth, original.PixelHeight * 2.0));
        BitmapSource small = scale < 1 ? new TransformedBitmap(original, new System.Windows.Media.ScaleTransform(scale, scale)) : original;
        Directory.CreateDirectory(folder);
        string name = Guid.NewGuid().ToString("N") + ".png";
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(small));
        using (var f = File.Create(Path.Combine(folder, name))) encoder.Save(f);
        return name;
    }

    public void Remove(string? name)
    {
        try { if (Find(name) is { } file) File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
