using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace RVDeck;

/// <summary>Anime les .gif sur les touches. Les images sont préparées une seule fois, hors de l'interface.</summary>
public static class GifAnime
{
    /// <param name="Ends">Fin de chaque image, en millisecondes depuis le début.</param>
    sealed record Gif(BitmapSource[] Frames, int[] Ends);

    const long MaxMemory = 48_000_000;
    static readonly Dictionary<string, Task<Gif?>> Cache = new();

    /// <summary>Fait défiler les images tant que l'élément est à l'écran. Sans effet pour une image fixe.</summary>
    public static async void Play(FrameworkElement host, string path, Action<ImageSource> show)
    {
        if (!IsGif(path)) return;
        if (!Cache.TryGetValue(path, out var task)) Cache[path] = task = Task.Run(() => Read(path));
        if (await task is not { } gif) return;

        var current = -1;
        var timer = new DispatcherTimer(DispatcherPriority.Background);
        void Next()
        {
            // l'horloge est commune : redessiner la page ne relance pas l'animation au début
            var time = (int)(Environment.TickCount64 % gif.Ends[^1]);
            var index = Array.FindIndex(gif.Ends, end => time < end);
            if (host.IsVisible && index != current) show(gif.Frames[current = index]);
            timer.Interval = TimeSpan.FromMilliseconds(host.IsVisible ? Math.Max(15, gif.Ends[index] - time) : 500);
        }
        timer.Tick += (_, _) => Next();
        host.Loaded += (_, _) => { Next(); timer.Start(); };
        host.Unloaded += (_, _) => timer.Stop();
        if (host.IsLoaded) { Next(); timer.Start(); }
    }

    public static bool IsGif(string path) => Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase);

    // ---- Vignettes de la bibliothèque ----

    static readonly Dictionary<string, Task<ImageSource?>> Thumbnails = new();
    static readonly SemaphoreSlim OneAtATime = new(1);

    /// <summary>Petite image d'un gif. Beaucoup d'animations commencent par une image vide : on en prend une où l'on voit quelque chose.</summary>
    public static Task<ImageSource?> ThumbnailAsync(string path)
    {
        if (!Thumbnails.TryGetValue(path, out var task)) Thumbnails[path] = task = Task.Run(async () =>
        {
            await OneAtATime.WaitAsync();
            try { return ReadThumbnail(path) ?? KeyFace.LoadImage(path); }
            finally { OneAtATime.Release(); }
        });
        return task;
    }

    static ImageSource? ReadThumbnail(string path)
    {
        try
        {
            var (width, height, parts) = Parse(File.ReadAllBytes(path));
            var canvas = new byte[width * height * 4];
            byte[]? best = null;
            var bestSeen = 0;
            for (var i = 0; i <= parts.Count / 2 && i < parts.Count; i++)
            {
                var part = parts[i];
                var before = part.Disposal == 3 ? (byte[])canvas.Clone() : null;
                Paint(canvas, width, height, part, Unpack(part));
                if (i == 0 || i == parts.Count / 4 || i == parts.Count / 2)
                {
                    var seen = 0;
                    for (var at = 3; at < canvas.Length; at += 4) if (canvas[at] != 0) seen++;
                    if (seen > bestSeen) (best, bestSeen) = ((byte[])canvas.Clone(), seen);
                    // La première image suffit si elle montre déjà quelque chose.
                    if (i == 0 && seen > width * height / 10) break;
                }
                if (part.Disposal == 2) Paint(canvas, width, height, part, null);
                else if (before != null) canvas = before;
            }
            return best == null ? null : Shrink(BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, best, width * 4), Math.Min(1, 72.0 / Math.Min(width, height)));
        }
        catch (Exception e) when (Unreadable(e)) { return null; }
    }

    static bool Unreadable(Exception e) => e is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException
        or InvalidOperationException or IndexOutOfRangeException or OverflowException or OutOfMemoryException
        or System.Runtime.InteropServices.COMException;

    static Gif? Read(string path)
    {
        try
        {
            var (width, height, parts) = Parse(File.ReadAllBytes(path));
            if (parts.Count < 2) return null;

            // assez grand pour une touche, sans dépasser la mémoire prévue pour les très longs gifs
            var scale = Math.Min(1, 256.0 / Math.Min(width, height));
            scale = Math.Min(scale, Math.Sqrt(MaxMemory / (4.0 * width * height * parts.Count)));

            var canvas = new byte[width * height * 4];
            var frames = new BitmapSource[parts.Count];
            var ends = new int[parts.Count];
            var time = 0;
            for (var i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                var pixels = Unpack(part);
                var before = part.Disposal == 3 ? (byte[])canvas.Clone() : null;
                Paint(canvas, width, height, part, pixels);
                frames[i] = Shrink(BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, canvas, width * 4), scale);
                ends[i] = time += part.Delay < 20 ? 100 : part.Delay;   // comme les navigateurs
                if (part.Disposal == 2) Paint(canvas, width, height, part, null);
                else if (before != null) canvas = before;
            }
            return new Gif(frames, ends);
        }
        catch (Exception e) when (Unreadable(e))
        {
            return null;   // la première image reste affichée
        }
    }

    // ---- Format GIF ----
    // Lu ici plutôt qu'avec le décodeur de Windows : il ne recompose pas les images et se trompe parfois de couleurs en parallèle.

    /// <param name="Colors">Position de la palette (rouge, vert, bleu) dans le fichier.</param>
    /// <param name="Clear">Couleur transparente, ou -1.</param>
    sealed record Part(byte[] File, int Left, int Top, int Width, int Height, int Colors, int ColorCount, int Clear, int Delay, int Disposal, bool Interlaced, int Bits, byte[] Data);

    static (int Width, int Height, List<Part> Parts) Parse(byte[] file)
    {
        int Word(int at) => file[at] | file[at + 1] << 8;
        if (file.Length < 13 || file[0] != 'G' || file[1] != 'I' || file[2] != 'F') throw new NotSupportedException();
        int width = Word(6), height = Word(8);
        if (width == 0 || height == 0 || (long)width * height > 16_000_000) throw new NotSupportedException();
        int shared = 13, sharedCount = (file[10] & 0x80) != 0 ? 2 << (file[10] & 7) : 0, p = 13 + sharedCount * 3;
        int delay = 0, disposal = 0, clear = -1;
        var parts = new List<Part>();
        try
        {
            while (file[p] != 0x3B)
            {
                if (file[p] == 0x21)
                {
                    if (file[p + 1] == 0xF9)
                    {
                        disposal = file[p + 3] >> 2 & 7;
                        delay = Word(p + 4) * 10;
                        clear = (file[p + 3] & 1) != 0 ? file[p + 6] : -1;
                    }
                    for (p += 2; file[p] != 0; p += file[p] + 1) { }
                    p++;
                }
                else if (file[p] == 0x2C)
                {
                    int flags = file[p + 9], colors = shared, count = sharedCount, start = p;
                    p += 10;
                    if ((flags & 0x80) != 0) { colors = p; count = 2 << (flags & 7); p += count * 3; }
                    int bits = file[p++];
                    using var data = new MemoryStream();
                    for (; file[p] != 0; p += file[p] + 1) data.Write(file, p + 1, file[p]);
                    p++;
                    parts.Add(new Part(file, Word(start + 1), Word(start + 3), Word(start + 5), Word(start + 7), colors, count, clear, delay, disposal, (flags & 0x40) != 0, bits, data.ToArray()));
                    delay = 0; disposal = 0; clear = -1;
                }
                else break;
            }
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException) { }   // fichier coupé : on garde ce qui est lisible
        return (width, height, parts);
    }

    /// <summary>Décompresse une image (LZW) : un numéro de couleur par point.</summary>
    static byte[] Unpack(Part part)
    {
        if ((long)part.Width * part.Height > 16_000_000 || part.Bits is < 1 or > 8) throw new NotSupportedException();
        var pixels = new byte[part.Width * part.Height];
        if (part.Clear >= 0) Array.Fill(pixels, (byte)part.Clear);
        var prefix = new int[4096];
        var suffix = new byte[4096];
        var stack = new byte[4097];
        int reset = 1 << part.Bits, end = reset + 1, next = end + 1, size = part.Bits + 1, previous = -1, first = 0, done = 0, buffer = 0, held = 0;
        for (var i = 0; i < reset; i++) suffix[i] = (byte)i;
        foreach (var value in part.Data)
        {
            buffer |= value << held;
            held += 8;
            while (held >= size)
            {
                var code = buffer & (1 << size) - 1;
                buffer >>= size;
                held -= size;
                if (code == reset) { size = part.Bits + 1; next = end + 1; previous = -1; continue; }
                if (code == end || code > next || previous < 0 && code >= reset || done >= pixels.Length) return pixels;
                int depth = 0, walk = code;
                if (code == next) { stack[depth++] = (byte)first; walk = previous; }
                for (; walk >= reset; walk = prefix[walk]) stack[depth++] = suffix[walk];
                stack[depth++] = (byte)(first = suffix[walk]);
                while (depth > 0 && done < pixels.Length) pixels[done++] = stack[--depth];
                if (previous >= 0 && next < 4096)
                {
                    prefix[next] = previous;
                    suffix[next++] = (byte)first;
                    if (next == 1 << size && size < 12) size++;
                }
                previous = code;
            }
        }
        return pixels;
    }

    /// <summary>Pose une image sur le fond, en gardant ce qui est sous les points transparents ; sans image, efface sa zone.</summary>
    static void Paint(byte[] canvas, int width, int height, Part part, byte[]? pixels)
    {
        var rows = Enumerable.Range(0, part.Height);
        if (part.Interlaced) rows = rows.Where(y => y % 8 == 0).Concat(rows.Where(y => y % 8 == 4)).Concat(rows.Where(y => y % 4 == 2)).Concat(rows.Where(y => y % 2 == 1)).ToList();
        var from = 0;
        foreach (var y in rows)
        {
            for (var x = 0; x < part.Width; x++, from++)
            {
                if (part.Top + y >= height || part.Left + x >= width) continue;
                var to = ((part.Top + y) * width + part.Left + x) * 4;
                if (pixels == null) { Array.Clear(canvas, to, 4); continue; }
                int color = pixels[from];
                if (color == part.Clear || color >= part.ColorCount) continue;
                var at = part.Colors + color * 3;
                canvas[to] = part.File[at + 2]; canvas[to + 1] = part.File[at + 1]; canvas[to + 2] = part.File[at]; canvas[to + 3] = 255;
            }
        }
    }

    static BitmapSource Shrink(BitmapSource image, double scale)
    {
        if (scale < 1) image = new WriteableBitmap(new TransformedBitmap(image, new ScaleTransform(scale, scale)));
        image.Freeze();
        return image;
    }
}
