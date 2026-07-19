using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Pulse.Core.Collections
{
    /// <summary>
    /// Observable collection that replaces a projection with one Reset notification.
    /// Stable item instances are intentionally supplied by the caller.
    /// </summary>
    public sealed class BulkObservableCollection<T> : ObservableCollection<T>
    {
        public event Action Replacing;
        public event Action Replaced;

        public void ReplaceAll(IEnumerable<T> items)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));

            var replacement = items as IList<T> ?? new List<T>(items);
            if (HasSameItems(replacement)) return;

            Replacing?.Invoke();
            Items.Clear();
            for (int i = 0; i < replacement.Count; i++)
                Items.Add(replacement[i]);

            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                NotifyCollectionChangedAction.Reset));
            Replaced?.Invoke();
        }

        private bool HasSameItems(IList<T> replacement)
        {
            if (Count != replacement.Count) return false;
            var comparer = EqualityComparer<T>.Default;
            for (int i = 0; i < replacement.Count; i++)
            {
                if (!comparer.Equals(this[i], replacement[i])) return false;
            }
            return true;
        }
    }
}
