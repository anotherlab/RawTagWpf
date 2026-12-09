using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using System.Windows.Input;
using Microsoft.Win32;
using RawTagWpf.Models;
using RawTagWpf.Services;

namespace RawTagWpf;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private readonly SettingsService _settingsService;
    private readonly ImageCatalogService _catalog = new();
    private readonly XmpSidecarService _sidecars = new();
    private readonly Action<Uri> _openMap;
    private CancellationTokenSource? _operation;
    private ImageItem? _selectedSource;
    private ImageItem? _activeDestination;
    private bool _isBusy;
    private bool _closing;
    private bool _closeRequested;
    private string _statusText = "Choose your source and destination folders, then refresh each collection.";

    public AppSettings Settings { get; }
    public string[] FilePatterns { get; } = ["*.jpg", "*.jpeg", "*.dng", "*.arw", "*.heic", "*.tif", "*.jpg;*.jpeg;*.heic", "*.*"];
    public IReadOnlyList<double> TimeDifferenceOptions => TimeDifference.HourOptions;
    public IReadOnlyList<int> MatchWindowOptions => MatchWindow.MinuteOptions;
    public int MatchWindowMinutes
    {
        get => Settings.MatchWindowMinutes;
        set
        {
            if (!MatchWindow.IsValid(value) || Settings.MatchWindowMinutes == value) return;
            Settings.MatchWindowMinutes = value;
            OnPropertyChanged();
            SaveSettings();
            if (IsIdle) MatchActiveDestination();
        }
    }
    public double TimeDifferenceHours
    {
        get => Settings.TimeDifferenceHours;
        set
        {
            if (!TimeDifference.IsValid(value) || Settings.TimeDifferenceHours == value) return;
            Settings.TimeDifferenceHours = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SidecarSummary));
            OnPropertyChanged(nameof(UpdateLocationToolTip));
            SaveSettings();
            if (IsIdle) MatchActiveDestination();
        }
    }
    public string SidecarSummary => $"XMP SIDECARS · TIME {TimeDifference.Format(TimeDifferenceHours)}";
    public string UpdateLocationToolTip => $"Copy source EXIF location and destination EXIF time {TimeDifference.Format(TimeDifferenceHours)} to XMP.";
    public ImageCollection SourceImages { get; } = [];
    public ImageCollection DestinationImages { get; } = [];
    public ThumbnailService Thumbnails { get; } = new();
    public ICollectionView SourceView { get; }
    public ICollectionView DestinationView { get; }
    public bool IsBusy => _isBusy;
    public bool IsIdle => !_isBusy;
    public bool CanUpdate => IsIdle && SelectedSource?.ExifLocation?.IsValid == true && destination?.SelectedItems.Count > 0;
    public string SourceCountText => $"{SourceImages.Count:N0} reference photos";
    public string DestinationCountText => $"{((CollectionView)DestinationView).Count:N0} shown · {DestinationImages.Count:N0} total · {destination?.SelectedItems.Count ?? 0:N0} selected";
    public string SourceSelectionDetails => SelectedSource is null ? "Select a reference photo to use its EXIF location."
        : SelectedSource.ExifLocation?.IsValid == true ? $"{SelectedSource.CaptureTimeText} · {SelectedSource.ExifLocation}"
        : "This reference has no valid EXIF location. Choose a photo with a globe.";
    public string StatusText { get => _statusText; private set { _statusText = value; OnPropertyChanged(); } }
    public ImageItem? SelectedSource
    {
        get => _selectedSource;
        set { _selectedSource = value; OnPropertyChanged(); OnPropertyChanged(nameof(CanUpdate)); OnPropertyChanged(nameof(SourceSelectionDetails)); }
    }
    public bool OnlyUnlocated
    {
        get => Settings.OnlyUnlocated;
        set
        {
            Settings.OnlyUnlocated = value;
            DestinationView.Refresh();
            OnPropertyChanged();
            NotifyCounts();
        }
    }

    public bool SelectClosestMatch
    {
        get => Settings.SelectClosestMatch;
        set
        {
            if (Settings.SelectClosestMatch == value) return;
            Settings.SelectClosestMatch = value;
            OnPropertyChanged();
            SaveSettings();
            if (value && IsIdle) MatchActiveDestination();
        }
    }

    public MainWindow() : this(new SettingsService()) { }

    public MainWindow(SettingsService settingsService, Action<Uri>? openMap = null)
    {
        _settingsService = settingsService;
        _openMap = openMap ?? GoogleMapsService.OpenInDefaultBrowser;
        Settings = _settingsService.Load(out var warning);
        SourceView = new ListCollectionView(SourceImages)
        {
            CustomSort = Comparer<ImageItem>.Create((left, right) =>
            {
                var order = (left.OriginalCaptureTime is null).CompareTo(right.OriginalCaptureTime is null);
                if (order == 0) order = Nullable.Compare(left.OriginalCaptureTime, right.OriginalCaptureTime);
                return order != 0 ? order : StringComparer.OrdinalIgnoreCase.Compare(left.FileName, right.FileName);
            })
        };
        DestinationView = CollectionViewSource.GetDefaultView(DestinationImages);
        DestinationView.Filter = item => !OnlyUnlocated || item is ImageItem { HasLocation: false };
        InitializeComponent();
        Closed += (_, _) => Thumbnails.Dispose();
        DataContext = this;
        RestoreWindow();
        if (warning is not null) StatusText = warning;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (System.IO.Directory.Exists(Settings.SourceFolder)) await RefreshAsync(source: true);
        if (!_closing && !_closeRequested && System.IO.Directory.Exists(Settings.DestinationFolder)) await RefreshAsync(source: false);
    }

    private void RestoreWindow()
    {
        Width = double.IsFinite(Settings.Width) ? Math.Clamp(Settings.Width, MinWidth, Math.Max(MinWidth, SystemParameters.VirtualScreenWidth)) : 1280;
        Height = double.IsFinite(Settings.Height) ? Math.Clamp(Settings.Height, MinHeight, Math.Max(MinHeight, SystemParameters.VirtualScreenHeight)) : 820;
        if (Settings.Left is { } left && Settings.Top is { } top && double.IsFinite(left) && double.IsFinite(top))
        {
            // Recenter windows whose monitor was disconnected since the last session.
            if (left + Width > SystemParameters.VirtualScreenLeft + 100 && top + Height > SystemParameters.VirtualScreenTop + 100
                && left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100
                && top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = left;
                Top = top;
            }
        }
        if (Settings.Maximized) WindowState = WindowState.Maximized;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (IsBusy)
        {
            e.Cancel = true;
            _closeRequested = true;
            _operation?.Cancel();
            StatusText = "Finishing the current file before closing…";
            return;
        }
        _closing = true;
        _operation?.Cancel();
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        Settings.Left = bounds.Left;
        Settings.Top = bounds.Top;
        Settings.Width = bounds.Width;
        Settings.Height = bounds.Height;
        Settings.Maximized = WindowState == WindowState.Maximized;
        SaveSettings();
    }

    private void SaveSettings()
    {
        try { _settingsService.Save(Settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (_closing) MessageBox.Show(this, $"Settings could not be saved.\n\n{ex.Message}", "RawTag", MessageBoxButton.OK, MessageBoxImage.Warning);
            else StatusText = $"Settings could not be saved: {ex.Message}";
        }
    }

    private void BrowseSource_Click(object sender, RoutedEventArgs e) => BrowseFolder(true);
    private void BrowseDestination_Click(object sender, RoutedEventArgs e) => BrowseFolder(false);
    private void BrowseFolder(bool source)
    {
        var picker = new OpenFolderDialog { Title = source ? "Choose source location images" : "Choose destination images", Multiselect = false };
        var folder = source ? Settings.SourceFolder : Settings.DestinationFolder;
        if (System.IO.Directory.Exists(folder)) picker.InitialDirectory = folder;
        if (picker.ShowDialog(this) != true) return;
        if (source) Settings.SourceFolder = picker.FolderName;
        else Settings.DestinationFolder = picker.FolderName;
        OnPropertyChanged(nameof(Settings));
        SaveSettings();
    }

    private async void RefreshSource_Click(object sender, RoutedEventArgs e) => await RefreshAsync(true);
    private async void RefreshDestination_Click(object sender, RoutedEventArgs e) => await RefreshAsync(false);
    private async Task RefreshAsync(bool source)
    {
        if (IsBusy || _closing || _closeRequested) return;
        SaveSettings();
        using var cancellation = BeginOperation();
        Thumbnails.Clear();
        var folder = source ? Settings.SourceFolder : Settings.DestinationFolder;
        var pattern = source ? Settings.SourcePattern : Settings.DestinationPattern;
        var progress = new Progress<string>(message => { if (!_closing) StatusText = message; });
        try
        {
            var images = await Task.Run(() => _catalog.Load(folder, pattern, !source, cancellation.Token, progress), cancellation.Token);
            if (_closing) return;
            StatusText = $"Displaying {images.Count:N0} photos; previews load as you scroll.";
            var collection = source ? SourceImages : DestinationImages;
            collection.ReplaceAll(images);
            await Dispatcher.Yield(DispatcherPriority.Background);
            var warningCount = images.Count(i => i.ReadWarning is not null);
            StatusText = $"Loaded {images.Count:N0} {(source ? "reference" : "destination")} photos."
                + (warningCount > 0 ? $" {warningCount:N0} have read/preview warnings; hover a photo for details." : "");
            if (source) MatchActiveDestination();
        }
        catch (OperationCanceledException) { if (!_closing) StatusText = "Loading canceled."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (!_closing) MessageBox.Show(this, ex.Message, "Could not load images", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText = "Could not load images. Check the folder and file pattern, then refresh.";
        }
        finally { EndOperation(); }
    }

    private CancellationTokenSource BeginOperation()
    {
        _operation = new CancellationTokenSource();
        _isBusy = true;
        OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(IsIdle)); OnPropertyChanged(nameof(CanUpdate));
        return _operation;
    }

    private void EndOperation()
    {
        _operation = null;
        _isBusy = false;
        OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(IsIdle));
        NotifyCounts();
        if (_closeRequested) Dispatcher.BeginInvoke(new Action(Close));
    }

    private void Destination_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        NotifyCounts();
        if (_activeDestination is not null && !destination.SelectedItems.Contains(_activeDestination))
            _activeDestination = null;
        if (IsBusy) return;
        if (e.AddedItems.Count == 0)
        {
            if (_activeDestination is null && destination.SelectedItem is ImageItem remaining)
                MatchDestination(remaining);
            return;
        }
        // Bulk selection keeps the active image. A single added item becomes the active image.
        if (e.AddedItems.Count == 1 || _activeDestination is null)
            MatchDestination((ImageItem)e.AddedItems[0]!);
    }

    private static void ClosePhotoPopups(object sender)
    {
        if (sender is not FrameworkElement owner) return;
        if (owner.ToolTip is ToolTip tooltip) tooltip.IsOpen = false;
        if (owner.ContextMenu is { } menu) menu.IsOpen = false;
    }

    private void PhotoCard_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e) => ClosePhotoPopups(sender);
    private void PhotoCard_Unloaded(object sender, RoutedEventArgs e) => ClosePhotoPopups(sender);

    private void ShowLocation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { CommandParameter: ImageItem image }) return;
        var uri = GoogleMapsService.CreateLocationUri(image.Location);
        if (uri is null) return;
        try { _openMap(uri); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"Could not open Google Maps.\n\n{ex.Message}", "Show location", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Destination_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        // Also handle clicks on an already-selected image, or the endpoint of a Shift selection.
        if (IsIdle && e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject element
            && ItemsControl.ContainerFromElement(destination, element) is ListBoxItem { IsSelected: true, DataContext: ImageItem image })
            MatchDestination(image);
    }

    private void Destination_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (IsIdle && e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Space
            && Keyboard.FocusedElement is DependencyObject element
            && ItemsControl.ContainerFromElement(destination, element) is ListBoxItem { IsSelected: true, DataContext: ImageItem image })
            MatchDestination(image);
    }

    private void MatchActiveDestination()
    {
        var image = _activeDestination ?? destination.SelectedItem as ImageItem;
        if (image is not null && destination.SelectedItems.Contains(image)) MatchDestination(image);
    }

    private void MatchDestination(ImageItem image)
    {
        if (_closing || _closeRequested) return;
        _activeDestination = image;
        if (!SelectClosestMatch) return;
        var match = SourceMatchService.FindClosest(SourceImages, image, TimeDifferenceHours, MatchWindowMinutes);
        SelectedSource = match;
        if (match is not null) sourceLocation.ScrollIntoView(match);
    }
    private void NotifyCounts()
    {
        OnPropertyChanged(nameof(SourceCountText)); OnPropertyChanged(nameof(DestinationCountText)); OnPropertyChanged(nameof(CanUpdate));
    }
    private void SelectAll_Click(object sender, RoutedEventArgs e) => destination.SelectAll();
    private void SelectNone_Click(object sender, RoutedEventArgs e) => destination.UnselectAll();
    private void Cancel_Click(object sender, RoutedEventArgs e) { _operation?.Cancel(); StatusText = "Canceling after the current file…"; }

    private async void UpdateLocation_Click(object sender, RoutedEventArgs e)
    {
        if (!CanUpdate || SelectedSource?.ExifLocation is not { } location) return;
        var timeDifferenceHours = TimeDifferenceHours;
        var images = destination.SelectedItems.Cast<ImageItem>().ToArray();
        var collisions = images.GroupBy(i => i.SidecarPath, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToArray();
        if (collisions.Length > 0)
        {
            MessageBox.Show(this, "Some selected images share the same filename with different extensions and would write the same XMP. Select just one image for each name.\n\n"
                + string.Join("\n", collisions.Take(10).Select(g => g.Key)), "Conflicting sidecar names", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SaveSettings();
        using var cancellation = BeginOperation();
        var succeeded = new List<(ImageItem Image, DateTime Time)>();
        var failures = new List<string>();
        var canceled = false;
        var progress = new Progress<string>(message => { if (!_closing) StatusText = message; });
        try
        {
            await Task.Run(() =>
            {
                foreach (var image in images)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    ((IProgress<string>)progress).Report($"Writing XMP {succeeded.Count + failures.Count + 1:N0} of {images.Length:N0} · {image.FileName}");
                    try { succeeded.Add((image, _sidecars.Write(image, location, timeDifferenceHours))); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException
                                               or InvalidOperationException or ArgumentException or OverflowException)
                    { failures.Add($"{image.FileName}: {ex.Message}"); }
                }
            }, cancellation.Token);
        }
        catch (OperationCanceledException) { canceled = true; }
        finally
        {
            foreach (var result in succeeded)
                result.Image.SetDisplayedMetadata(location, result.Time, true, PhotoLocationSource.Xmp);
            DestinationView.Refresh();
            EndOperation();
        }
        if (_closing || _closeRequested) return;
        StatusText = $"Wrote {succeeded.Count:N0} XMP sidecars · {failures.Count:N0} failed"
            + (canceled ? $" · canceled ({images.Length - succeeded.Count - failures.Count:N0} remaining)." : ".")
            + $" Capture time = original EXIF {TimeDifference.Format(timeDifferenceHours)}.";
        if (failures.Count > 0)
            MessageBox.Show(this, string.Join("\n\n", failures.Take(15)) + (failures.Count > 15 ? "\n\nMore failures occurred." : ""),
                "Some XMP files could not be written", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
