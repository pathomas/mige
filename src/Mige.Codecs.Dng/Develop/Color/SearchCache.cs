using System.Collections.Concurrent;

namespace Mige.Codecs.Dng.Develop.Color;

/// <summary>
/// The results of searches of the look directories, kept for the life of the process, a search that found nothing
/// included: files installed later are not seen. A search that throws is not kept.
/// </summary>
internal sealed class SearchCache<T>
{
    private readonly ConcurrentDictionary<string, Lazy<T>> _results = new(StringComparer.Ordinal);

    /// <summary>The result for <paramref name="key"/>: one search, however many callers come first; they wait for it.</summary>
    public T Get(string key, Func<T> search)
    {
        // A Lazy in this mode caches an exception, so a failed search's entry is removed (only that one, should a
        // later search have replaced it).
        var lazy = _results.GetOrAdd(key, _ => new Lazy<T>(search, LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            return lazy.Value;
        }
        catch
        {
            _results.TryRemove(new KeyValuePair<string, Lazy<T>>(key, lazy));
            throw;
        }
    }
}
