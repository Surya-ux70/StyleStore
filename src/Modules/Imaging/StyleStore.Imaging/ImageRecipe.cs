using StyleStore.Catalog.Domain;

namespace StyleStore.Imaging;

/// <summary>One size to produce: its name in variant_keys and its width in pixels.</summary>
public sealed record ImageSize(string Name, int Width);

/// <summary>
/// What to make from an upload (LLD section 14): the shape to crop to and the widths to write. Product photos are 4:5 portrait
/// with thumb 200, card 480 and 960, detail 1,200 and zoom 2,000. Desktop banners and article images are 16:9.
/// </summary>
public sealed record ImageRecipe(double AspectRatio, int MinWidth, IReadOnlyList<ImageSize> Sizes)
{
    public const int MinimumWidth = 1200;

    public static readonly ImageRecipe Portrait = new(4.0 / 5.0, MinimumWidth,
    [
        new("thumb", 200), new("card", 480), new("card2x", 960), new("detail", 1200), new("zoom", 2000),
    ]);

    public static readonly ImageRecipe Wide = new(16.0 / 9.0, MinimumWidth,
    [
        new("thumb", 320), new("small", 640), new("medium", 1280), new("large", 1920),
    ]);

    public static ImageRecipe For(MediaPurpose purpose, BannerCrop? crop) => purpose switch
    {
        MediaPurpose.Banner when crop != BannerCrop.Mobile => Wide,
        MediaPurpose.Article => Wide,
        _ => Portrait,
    };
}
