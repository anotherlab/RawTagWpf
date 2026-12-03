using System.Windows.Media.Imaging;

namespace RawTagWpf.Services;

/// <summary>One background decoder and a bounded LRU cache shared by both image grids.</summary>
public sealed class ThumbnailService : IDisposable
{
    private sealed record Entry(string Path, BitmapSource? Image);
    private readonly object _sync = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<Entry> _recent = new();
    private readonly SemaphoreSlim _decoder = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Func<string, BitmapSource?> _decode;
    private int _generation;
    private bool _disposed;

    public int Capacity { get; }
    public int CachedCount { get { lock (_sync) return _cache.Count; } }
    public bool IsDisposed { get { lock (_sync) return _disposed; } }

    public ThumbnailService(int capacity = 64, Func<string, BitmapSource?>? decode = null)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
        _decode = decode ?? new ImageCatalogService().LoadThumbnail;
    }

    public async Task<BitmapSource?> GetAsync(string path, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        var token = linked.Token;
        token.ThrowIfCancellationRequested();
        lock (_sync)
        {
            if (TryGet(path, out var cached)) return cached;
        }

        await _decoder.WaitAsync(token).ConfigureAwait(false);
        try
        {
            int generation;
            lock (_sync)
            {
                if (TryGet(path, out var cached)) return cached;
                generation = _generation;
            }
            var image = await Task.Run(() => _decode(path), token).ConfigureAwait(false);
            lock (_sync)
            {
                if (generation == _generation && !_disposed)
                {
                    _cache[path] = _recent.AddFirst(new Entry(path, image));
                    while (_cache.Count > Capacity)
                    {
                        _cache.Remove(_recent.Last!.Value.Path);
                        _recent.RemoveLast();
                    }
                }
            }
            // Native decoding cannot be interrupted once it starts. Keep its finished result
            // even if the requesting card was recycled, so scrolling back does not redo it.
            token.ThrowIfCancellationRequested();
            return image;
        }
        finally { _decoder.Release(); }
    }

    // Must be called under _sync. Failed decodes are cached too, avoiding repeated codec work.
    private bool TryGet(string path, out BitmapSource? image)
    {
        if (_cache.TryGetValue(path, out var node))
        {
            _recent.Remove(node);
            _recent.AddFirst(node);
            image = node.Value.Image;
            return true;
        }
        image = null;
        return false;
    }

    public void Clear()
    {
        lock (_sync) { _generation++; _cache.Clear(); _recent.Clear(); }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _shutdown.Cancel();
        Clear();
        // A decoder already in native WIC code may still be finishing. Its finally block
        // owns releasing the semaphore; do not dispose synchronization objects underneath it.
    }
}
