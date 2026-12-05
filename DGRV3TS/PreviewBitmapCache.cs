using DGRV3TS.Core;

namespace DGRV3TS;

/// <summary>Owns one decoded image and, for automatic sprite framing, its alpha bounds.</summary>
internal sealed class PreviewBitmapCache : IDisposable
{
    private PreviewFileVersion version;
    private Bitmap? image;
    private SpriteRegion? visibleBounds;

    public (Bitmap Image, SpriteRegion Bounds) Get(string path, bool measureBounds = false)
    {
        var currentVersion = PreviewFileVersion.Read(path);
        if (image is null || version != currentVersion)
        {
            Clear();
            image = MediaAssets.LoadImage(path);
            version = currentVersion;
        }
        if (measureBounds) visibleBounds ??= MediaAssets.VisibleBounds(image);
        return (image, visibleBounds.GetValueOrDefault());
    }

    public void Clear()
    {
        image?.Dispose();
        image = null;
        visibleBounds = null;
    }

    public void Dispose() => Clear();
}
