using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;

namespace NebulaLauncher.App.Controls;

// A scene rebuild may recreate controls, but must not replace a known icon with
// its placeholder while the Shell worker revalidates the underlying resource.
internal sealed class DecodedApplicationIconCache<TKey>(int maximumEntries = 512, long maximumPixels = 16 * 1024 * 1024)
    where TKey : notnull
{
    private sealed record Entry(TKey Key, byte[] Digest, BitmapSource Image)
    {
        internal long Pixels => (long)Image.PixelWidth * Image.PixelHeight;
    }

    private readonly Dictionary<TKey, LinkedListNode<Entry>> _entries = [];
    private readonly LinkedList<Entry> _recent = [];
    private long _pixels;

    internal BitmapSource? TryGet(TKey key)
    {
        if (!_entries.TryGetValue(key, out var node)) return null;
        _recent.Remove(node);
        _recent.AddLast(node);
        return node.Value.Image;
    }

    internal BitmapSource GetOrDecode(TKey key, byte[] bytes)
    {
        var digest = SHA256.HashData(bytes);
        if (_entries.TryGetValue(key, out var previous) && digest.AsSpan().SequenceEqual(previous.Value.Digest))
            return TryGet(key)!;

        using var stream = new MemoryStream(bytes);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();

        Remove(key);
        var entry = new Entry(key, digest, image);
        // Bound decoded memory as well as identity count. Oversized resources may
        // still be displayed, but cannot evict the entire cache on every refresh.
        if (maximumEntries <= 0 || entry.Pixels > maximumPixels) return image;
        while (_recent.First is { } oldest &&
               (_entries.Count >= maximumEntries || _pixels + entry.Pixels > maximumPixels))
            Remove(oldest.Value.Key);
        _entries.Add(key, _recent.AddLast(entry));
        _pixels += entry.Pixels;
        return image;
    }

    internal void Remove(TKey key)
    {
        if (!_entries.Remove(key, out var node)) return;
        _recent.Remove(node);
        _pixels -= node.Value.Pixels;
    }
}
