using System.Collections.Concurrent;

namespace Mige.Codecs.Dng.Develop.Color;

/// <summary>
/// The results of searches of the look directories, kept for the life of the process: files installed later are not
/// seen. A search that throws is not kept, nor is a result the caller does not want kept.
/// </summary>
internal sealed class SearchCache<T>
{
    private readonly ConcurrentDictionary<string, Lazy<T>> _results = new(StringComparer.Ordinal);

    /// <summary>The result for <paramref name="key"/>: one search, however many callers come first; they wait for it.</summary>
    /// <param name="keep">Whether to keep a result; null keeps every one. Callers already waiting get it either way.</param>
    public T Get(string key, Func<T> search, Func<T, bool>? keep = null)
    {
        var lazy = _results.GetOrAdd(key, _ => new Lazy<T>(search, LazyThreadSafetyMode.ExecutionAndPublication));
        bool kept = false;
        try
        {
            T result = lazy.Value;
            kept = keep is null || keep(result);
            return result;
        }
        finally
        {
            // A Lazy in this mode caches an exception too. Only this entry goes, should a later search have replaced it.
            if (!kept) _results.TryRemove(new KeyValuePair<string, Lazy<T>>(key, lazy));
        }
    }
}
