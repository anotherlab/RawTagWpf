using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace RawTagWpf.Models;

public sealed class ImageCollection : ObservableCollection<ImageItem>
{
    public void ReplaceAll(IEnumerable<ImageItem> images)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var image in images) Items.Add(image);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
