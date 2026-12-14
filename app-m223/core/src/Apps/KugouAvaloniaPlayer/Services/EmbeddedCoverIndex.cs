using System;
using System.Collections.Generic;

namespace KugouAvaloniaPlayer.Services;

// Guarded by the loader lock. Evict keys only, as visible rows may still own the images.
internal sealed class EmbeddedCoverIndex<T>(int capacity) where T : class
{
    private readonly int limit = Math.Max(1, capacity);
    private readonly LinkedList<string> recent = new();
    private readonly Dictionary<string, (WeakReference<T> Image, LinkedListNode<string> Node)> entries =
        new(StringComparer.Ordinal);

    internal int Count => entries.Count;

    internal bool TryGet(string key, out T? image)
    {
        image = null;
        if (!entries.TryGetValue(key, out var item)) return false;
        recent.Remove(item.Node);
        if (!item.Image.TryGetTarget(out image))
        {
            entries.Remove(key);
            return false;
        }
        recent.AddLast(item.Node);
        return true;
    }

    internal void Put(string key, T image)
    {
        if (entries.Remove(key, out var prior)) recent.Remove(prior.Node);
        if (entries.Count == limit)
        {
            entries.Remove(recent.First!.Value);
            recent.RemoveFirst();
        }
        entries.Add(key, (new WeakReference<T>(image), recent.AddLast(key)));
    }

    internal void Clear()
    {
        entries.Clear();
        recent.Clear();
    }
}
