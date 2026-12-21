using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RevitMcp;

/// <summary>Loads embedded PNG ribbon icons (Resources/*.png). Returns null if missing, so the ribbon still works.</summary>
internal static class Icons
{
    static readonly Dictionary<string, ImageSource?> Cache = new();

    public static ImageSource? Get(string name)
    {
        if (Cache.TryGetValue(name, out var cached)) return cached;
        ImageSource? image = null;
        try
        {
            using var stream = typeof(Icons).Assembly.GetManifestResourceStream($"RevitMcp.Resources.{name}.png");
            if (stream != null)
            {
                var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                frame.Freeze();
                image = frame;
            }
        }
        catch (Exception e) { Log.Write($"Icon {name} failed: {e.Message}"); }
        Cache[name] = image;
        return image;
    }
}
