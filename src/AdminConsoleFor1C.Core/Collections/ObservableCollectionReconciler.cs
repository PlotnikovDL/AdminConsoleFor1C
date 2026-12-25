using System.Collections.ObjectModel;

namespace AdminConsoleFor1C.Core.Collections;

public static class ObservableCollectionReconciler
{
    public static bool SyncByKey<T, TKey>(
        ObservableCollection<T> target,
        IReadOnlyList<T> desired,
        Func<T, TKey> keySelector,
        Func<T, T, bool>? hasSameContent = null,
        IEqualityComparer<TKey>? keyComparer = null)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(keySelector);

        hasSameContent ??= EqualityComparer<T>.Default.Equals;
        keyComparer ??= EqualityComparer<TKey>.Default;

        if (desired.Count == 0)
        {
            if (target.Count == 0)
                return false;

            target.Clear();
            return true;
        }

        if (target.Count == desired.Count)
        {
            var allSame = true;
            for (var i = 0; i < desired.Count; i++)
            {
                if (!keyComparer.Equals(keySelector(target[i]), keySelector(desired[i]))
                    || !hasSameContent(target[i], desired[i]))
                {
                    allSame = false;
                    break;
                }
            }

            if (allSame)
                return false;
        }

        var desiredCounts = new Dictionary<TKey, int>(desired.Count, keyComparer);
        for (var i = 0; i < desired.Count; i++)
        {
            var key = keySelector(desired[i]);
            desiredCounts[key] = desiredCounts.TryGetValue(key, out var count) ? count + 1 : 1;
        }

        if (target.Count > 0)
        {
            var keep = new bool[target.Count];
            for (var i = 0; i < target.Count; i++)
            {
                var key = keySelector(target[i]);
                if (desiredCounts.TryGetValue(key, out var remaining) && remaining > 0)
                {
                    keep[i] = true;
                    desiredCounts[key] = remaining - 1;
                }
            }

            for (var i = target.Count - 1; i >= 0; i--)
            {
                if (!keep[i])
                    target.RemoveAt(i);
            }
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var want = desired[i];
            var wantKey = keySelector(want);

            if (i < target.Count && keyComparer.Equals(keySelector(target[i]), wantKey))
            {
                if (!hasSameContent(target[i], want))
                    target[i] = want;
                continue;
            }

            var existingIndex = -1;
            for (var j = i + 1; j < target.Count; j++)
            {
                if (keyComparer.Equals(keySelector(target[j]), wantKey))
                {
                    existingIndex = j;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                target.Move(existingIndex, i);
                if (!hasSameContent(target[i], want))
                    target[i] = want;
            }
            else
            {
                target.Insert(i, want);
            }
        }

        for (var i = target.Count - 1; i >= desired.Count; i--)
            target.RemoveAt(i);

        return true;
    }

    public static bool SyncSequence<T>(
        ObservableCollection<T> target,
        IReadOnlyList<T> desired,
        Func<T, T, bool>? hasSameContent = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(desired);

        hasSameContent ??= EqualityComparer<T>.Default.Equals;

        if (desired.Count == 0)
        {
            if (target.Count == 0)
                return false;

            target.Clear();
            return true;
        }

        if (target.Count == desired.Count)
        {
            var allSame = true;
            for (var i = 0; i < desired.Count; i++)
            {
                if (!hasSameContent(target[i], desired[i]))
                {
                    allSame = false;
                    break;
                }
            }

            if (allSame)
                return false;
        }

        var commonCount = Math.Min(target.Count, desired.Count);
        for (var i = 0; i < commonCount; i++)
        {
            if (!hasSameContent(target[i], desired[i]))
                target[i] = desired[i];
        }

        for (var i = target.Count - 1; i >= desired.Count; i--)
            target.RemoveAt(i);

        for (var i = target.Count; i < desired.Count; i++)
            target.Add(desired[i]);

        return true;
    }
}
