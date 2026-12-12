using CommunityToolkit.Mvvm.ComponentModel;

namespace TractorTool.ViewModels;

public abstract class ViewModelBase : ObservableObject
{
    protected static void Synchronize<T>(System.Collections.ObjectModel.ObservableCollection<T> target, IReadOnlyList<T> source)
    {
        // Remove only absent rows, then move/insert. Never Reset the ItemsSource on state changes.
        var retained = source.ToHashSet();
        for (var i = target.Count - 1; i >= 0; i--)
            if (!retained.Contains(target[i])) target.RemoveAt(i);
        for (var i = 0; i < source.Count; i++)
        {
            if (i < target.Count && EqualityComparer<T>.Default.Equals(target[i], source[i])) continue;
            var current = target.IndexOf(source[i]);
            if (current < 0) target.Insert(i, source[i]);
            else target.Move(current, i);
        }
    }
}
