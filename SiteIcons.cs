using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RVDeck;

/// <summary>Icône d'un site, demandée directement à ce site puis gardée dans data\sites.</summary>
public static class SiteIcons
{
    static readonly HttpClient Http = CreateClient();
    static readonly HashSet<string> Tried = new();
    static readonly Dictionary<string, ImageSource> Loaded = new();
    static string Folder => Path.Combine(Store.DataDir, "sites");

    static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(6)
        }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 5_000_000 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) RVDeck/3.0");
        return client;
    }

    static Uri? Address(string url) =>
        Uri.TryCreate(url.Contains("://") ? url : "https://" + url, UriKind.Absolute, out var uri)
        && (uri.Scheme == "http" || uri.Scheme == "https") && uri.Host != "" ? uri : null;

    static string FileOf(Uri uri) => Path.Combine(Folder,
        Regex.Replace(uri.IdnHost.ToLowerInvariant(), "[^a-z0-9.-]", "_") + (uri.IsDefaultPort ? "" : "_" + uri.Port) + ".png");

    public static ImageSource? Cached(string url)
    {
        if (Address(url) is not { } uri) return null;
        var file = FileOf(uri);
        if (Loaded.TryGetValue(file, out var known)) return known;
        if (!File.Exists(file) || KeyFace.LoadImage(file) is not { } image) return null;
        return Loaded[file] = image;
    }

    /// <returns>Vrai si une nouvelle icône vient d'être enregistrée.</returns>
    public static async Task<bool> FetchAsync(string url)
    {
        if (Address(url) is not { } uri || Cached(url) != null || !Tried.Add(FileOf(uri))) return false;
        try
        {
            var best = await Task.Run(() => FindAsync(uri));
            if (best == null) return false;
            Directory.CreateDirectory(Folder);
            var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(best) } };
            using (var file = File.Create(FileOf(uri))) encoder.Save(file);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static async Task<BitmapSource?> FindAsync(Uri uri)
    {
        var candidates = new List<(int Size, Uri Url)>();
        var root = uri;
        try
        {
            using var response = await Http.GetAsync(uri);
            root = response.RequestMessage?.RequestUri ?? uri;
            var html = await response.Content.ReadAsStringAsync();
            foreach (Match tag in Regex.Matches(html, @"<link\b[^>]*>", RegexOptions.IgnoreCase))
            {
                var rel = Attribute(tag.Value, "rel").ToLowerInvariant();
                var href = WebUtility.HtmlDecode(Attribute(tag.Value, "href"));
                if (!rel.Split(' ').Any(r => r is "icon" or "apple-touch-icon" or "apple-touch-icon-precomposed") || href == "") continue;
                if (!Uri.TryCreate(root, href, out var link) || link.Scheme is not ("http" or "https") || link.AbsolutePath.EndsWith(".svg")) continue;
                var size = int.TryParse(Regex.Match(Attribute(tag.Value, "sizes"), @"^\d+").Value, out var s) ? s : rel.Contains("apple") ? 180 : 32;
                candidates.Add((size, link));
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException) { }
        candidates.Add((48, new Uri(root, "/favicon.ico")));
        candidates.Add((47, new Uri(root, "/apple-touch-icon.png")));

        BitmapSource? best = null;
        foreach (var link in candidates.OrderByDescending(c => c.Size).Select(c => c.Url).Distinct().Take(6))
        {
            try
            {
                var frame = Largest(await Http.GetByteArrayAsync(link));
                if (best == null || frame.PixelWidth > best.PixelWidth) best = frame;
                if (best.PixelWidth >= 64) break;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or NotSupportedException or FileFormatException
                or IOException or InvalidOperationException or ArgumentException or OverflowException
                or System.Runtime.InteropServices.COMException) { }
        }
        return best;
    }

    static string Attribute(string tag, string name)
    {
        var match = Regex.Match(tag, $@"\b{name}\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase);
        return match.Groups[1].Value + match.Groups[2].Value + match.Groups[3].Value;
    }

    static BitmapSource Largest(byte[] data)
    {
        var decoder = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames.OrderByDescending(f => f.PixelWidth).ThenByDescending(f => f.Format.BitsPerPixel).First();
        if (frame.PixelWidth > 1024 || frame.PixelHeight > 1024) throw new NotSupportedException();
        var copy = new WriteableBitmap(new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0));
        copy.Freeze();
        return copy;
    }
}
