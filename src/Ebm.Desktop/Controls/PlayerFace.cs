using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Ebm.Desktop.Controls;

/// <summary>
/// A player's face (docs/PLAYER_MODEL.md "Face image"): the image at <see cref="Url"/> (a URL, or a path in the game's
/// data folder), scaled to fit the frame whole, never cropped, on the placeholder colour. Faces are 3:4 portraits, so
/// frames of that shape (e.g. 72 × 96) show them without bars.
/// While the image loads, and whenever the URL is missing, unreachable or not an image, a placeholder shows the
/// player's initials (or a person glyph). Remote images load asynchronously; results, failures included, are kept for
/// the session so lists do not download or retry the same address again.
/// </summary>
public sealed class PlayerFace : Border
{
    public static readonly DependencyProperty UrlProperty = DependencyProperty.Register(
        nameof(Url), typeof(string), typeof(PlayerFace), new PropertyMetadata(null, (d, _) => ((PlayerFace)d).Update()));

    public static readonly DependencyProperty InitialsProperty = DependencyProperty.Register(
        nameof(Initials), typeof(string), typeof(PlayerFace), new PropertyMetadata(null, (d, _) => ((PlayerFace)d).Update()));

    /// <summary>Decoded height of the images; faces are shown at most this tall without blurring.</summary>
    private const int DecodePixelHeight = 256;

    /// <summary>The cache is cleared when it grows past this many addresses.</summary>
    private const int MaxCachedImages = 600;

    private const string PersonGlyph = "";

    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly Dictionary<string, BitmapSource?> Cache = new(StringComparer.Ordinal);
    private static readonly Brush PlaceholderBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xE2, 0xE5, 0xEB)));
    private static readonly Brush PlaceholderText = Frozen(new SolidColorBrush(Color.FromRgb(0x67, 0x72, 0x85)));

    private readonly TextBlock _placeholder = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        FontWeight = FontWeights.SemiBold,
        Foreground = PlaceholderText,
    };

    private readonly Image _photo = new() { Stretch = Stretch.Uniform };

    static PlayerFace()
    {
        // Defaults, not local values: a size set in XAML inside a template ranks below a local value set here.
        WidthProperty.OverrideMetadata(typeof(PlayerFace), new FrameworkPropertyMetadata(72.0));
        HeightProperty.OverrideMetadata(typeof(PlayerFace), new FrameworkPropertyMetadata(96.0));
        CornerRadiusProperty.OverrideMetadata(typeof(PlayerFace), new FrameworkPropertyMetadata(new CornerRadius(6)));
        BackgroundProperty.OverrideMetadata(typeof(PlayerFace), new FrameworkPropertyMetadata(PlaceholderBrush));
    }

    public PlayerFace()
    {
        var content = new Grid();
        content.Children.Add(_photo);
        content.Children.Add(_placeholder);
        Child = content;
        SizeChanged += (_, _) => _placeholder.FontSize = Math.Max(8, Math.Min(ActualWidth, ActualHeight) * 0.42);

        // Rounded corners for the photo too (a Border does not clip its child).
        content.SizeChanged += (_, e) => content.Clip = new RectangleGeometry(new Rect(e.NewSize), CornerRadius.TopLeft, CornerRadius.TopLeft);
        Update();
    }

    /// <summary>Absolute http, https or file URL, or a path relative to <see cref="DataFolder"/>; <c>null</c> or blank shows the placeholder.</summary>
    public string? Url
    {
        get => (string?)GetValue(UrlProperty);
        set => SetValue(UrlProperty, value);
    }

    /// <summary>Shown by the placeholder, e.g. "JM".</summary>
    public string? Initials
    {
        get => (string?)GetValue(InitialsProperty);
        set => SetValue(InitialsProperty, value);
    }

    private void Update()
    {
        var url = Url?.Trim();
        if (url is null || Resolve(url) is not { } uri)
        {
            Show(null);
            return;
        }

        if (Cache.TryGetValue(url, out var cached))
        {
            Show(cached);
            return;
        }

        Show(null);
        BitmapImage image;
        try
        {
            image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // Reads the whole image, then releases the file or connection.
            image.DecodePixelHeight = DecodePixelHeight;
            image.UriSource = uri;
            image.EndInit();
        }
        catch (Exception ex) when (IsLoadFailure(ex))
        {
            Remember(url, null);
            return;
        }

        if (!image.IsDownloading)
        {
            Completed(url, image);
            return;
        }

        image.DownloadCompleted += (_, _) => Completed(url, image);
        image.DownloadFailed += (_, _) => Completed(url, null);
        image.DecodeFailed += (_, _) => Completed(url, null);
    }

    private void Completed(string url, BitmapImage? image)
    {
        if (image is not null)
        {
            try
            {
                image.Freeze();
            }
            catch (InvalidOperationException)
            {
                image = null;
            }
        }

        Remember(url, image);

        // Another URL may have been set while this one was downloading.
        if (string.Equals(Url?.Trim(), url, StringComparison.Ordinal))
        {
            Show(image);
        }
    }

    /// <summary>The game's data folder: faces given as relative paths are read from here.</summary>
    public static string DataFolder { get; set; } = Path.Combine(AppContext.BaseDirectory, "data");

    /// <summary>The address to load: an absolute http, https or file URL, or a path relative to <see cref="DataFolder"/>.</summary>
    public static Uri? Resolve(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute))
        {
            return absolute.Scheme is "http" or "https" or "file" ? absolute : null;
        }

        var root = Path.GetFullPath(DataFolder) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, url.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? new Uri(full, UriKind.Absolute) : null;
    }

    private void Show(BitmapSource? image)
    {
        _photo.Source = image;
        if (string.IsNullOrWhiteSpace(Initials))
        {
            _placeholder.FontFamily = IconFont;
        }
        else
        {
            _placeholder.ClearValue(TextBlock.FontFamilyProperty);
        }

        _placeholder.Text = image is not null ? null : string.IsNullOrWhiteSpace(Initials) ? PersonGlyph : Initials;
    }

    private static void Remember(string url, BitmapSource? image)
    {
        if (Cache.Count >= MaxCachedImages)
        {
            Cache.Clear();
        }

        Cache[url] = image;
    }

    private static bool IsLoadFailure(Exception ex) =>
        ex is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or System.Net.WebException or FileFormatException;

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}
