using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Diagnostics;
using RawTagWpf.Models;
using RawTagWpf.Services;

namespace RawTagWpf.Controls;

/// <summary>Requests a preview only while its recycled image card is realized.</summary>
public sealed class ThumbnailImage : Image
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(ImageItem), typeof(ThumbnailImage), new PropertyMetadata(null, OnRequestChanged));
    public static readonly DependencyProperty LoaderProperty = DependencyProperty.RegisterAttached(
        nameof(Loader), typeof(ThumbnailService), typeof(ThumbnailImage),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits, OnRequestChanged));
    private static readonly DependencyPropertyKey PreviewStatusPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(PreviewStatus), typeof(string), typeof(ThumbnailImage), new PropertyMetadata("Preview unavailable"));
    public static readonly DependencyProperty PreviewStatusProperty = PreviewStatusPropertyKey.DependencyProperty;
    private CancellationTokenSource? _request;
    private DispatcherOperation? _refresh;
    private ImageItem? _requestedItem;
    private ThumbnailService? _requestedLoader;
    private ImageItem? _displayedItem;
    private ThumbnailService? _displayedLoader;

    public ImageItem? Item { get => (ImageItem?)GetValue(ItemProperty); set => SetValue(ItemProperty, value); }
    public ThumbnailService? Loader { get => (ThumbnailService?)GetValue(LoaderProperty); set => SetValue(LoaderProperty, value); }
    public string PreviewStatus => (string)GetValue(PreviewStatusProperty);
    public static ThumbnailService? GetLoader(DependencyObject element) => (ThumbnailService?)element.GetValue(LoaderProperty);
    public static void SetLoader(DependencyObject element, ThumbnailService? value) => element.SetValue(LoaderProperty, value);

    public ThumbnailImage()
    {
        Loaded += (_, _) => QueuePreview();
        Unloaded += (_, _) => ReleasePreview();
        IsVisibleChanged += (_, _) => { if (IsVisible) QueuePreview(); else ReleasePreview(); };
    }

    private static void OnRequestChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is ThumbnailImage preview) preview.QueuePreview();
    }

    private void QueuePreview()
    {
        if (IsLoaded && IsVisible && ReferenceEquals(Item, _requestedItem) && ReferenceEquals(Loader, _requestedLoader)
            && _request is { IsCancellationRequested: false }) return;
        if (IsLoaded && IsVisible && Source is not null && ReferenceEquals(Item, _displayedItem)
            && ReferenceEquals(Loader, _displayedLoader)) return;

        ReleasePreview();
        if (Item is null || Loader is null || Loader.IsDisposed || Dispatcher.HasShutdownStarted) return;
        SetValue(PreviewStatusPropertyKey, "Loading preview…");
        // Recycled cards can change their item, inherited services, and loaded state in
        // one layout pass. Begin once those changes settle, rather than for each binding.
        _refresh = Dispatcher.InvokeAsync(StartPreview, DispatcherPriority.Loaded);
    }

    private void ReleasePreview()
    {
        _refresh?.Abort();
        _refresh = null;
        var previous = _request;
        _request = null;
        _requestedItem = null;
        _requestedLoader = null;
        previous?.Cancel();
        Source = null;
        _displayedItem = null;
        _displayedLoader = null;
        SetValue(PreviewStatusPropertyKey, "Preview unavailable");
    }

    private async void StartPreview()
    {
        _refresh = null;
        if (!IsLoaded || !IsVisible || Item is not { } item || Loader is not { IsDisposed: false } loader)
        {
            SetValue(PreviewStatusPropertyKey, "Preview unavailable");
            return;
        }
        using var request = new CancellationTokenSource();
        _request = request;
        _requestedItem = item;
        _requestedLoader = loader;
        SetValue(PreviewStatusPropertyKey, "Loading preview…");
        try
        {
            var thumbnail = await loader.GetAsync(item.FilePath, request.Token);
            if (request.IsCancellationRequested || !IsLoaded || !IsVisible || !ReferenceEquals(_request, request)
                || !ReferenceEquals(Item, item) || !ReferenceEquals(Loader, loader)) return;
            Source = thumbnail;
            _displayedItem = item;
            _displayedLoader = loader;
            SetValue(PreviewStatusPropertyKey, thumbnail is null ? "Preview unavailable" : "");
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_request, request)) SetValue(PreviewStatusPropertyKey, "Preview unavailable");
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Preview failed for {item.FilePath}: {ex}");
            if (ReferenceEquals(_request, request)) SetValue(PreviewStatusPropertyKey, "Preview unavailable");
        }
        finally
        {
            if (ReferenceEquals(_request, request))
            {
                _request = null;
                _requestedItem = null;
                _requestedLoader = null;
            }
        }
    }
}
