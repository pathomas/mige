namespace Mige.Codecs.Dng.Develop.Post;

/// <summary>
/// Float planes lent within one render, so that the post steps' temporaries are allocated once rather than
/// once per step. A scope holds at most two returned planes, of any lengths; one returned beyond that is
/// dropped. It belongs to the thread that opened it; a rent with no scope on the current thread
/// (a <see cref="Parallel"/> worker, or no render) simply allocates, and its return does nothing.
/// </summary>
/// <remarks>
/// Only a temporary that never leaves its method may be lent: never one that is returned, kept in a result or
/// captured by a lambda that outlives the method, since the next rent would overwrite it. A rented array holds
/// whatever its last user left, so every element must be written before it is read; that is what keeps the
/// renders the same to the bit.
/// </remarks>
internal sealed class PlaneScratch : IDisposable
{
    // The most planes a scope holds idle, of all lengths together. Unlimited, a scope kept every plane until the
    // render ended, and a batch of 61.6 MP files typically peaked about 1.8 GB higher than with no lending; 2 took
    // most of that back at no cost in time (docs/develop-fit-memory-2026-12.md, "Batch-mode peak with PlaneScratch").
    // Those batches converted one file at a time (a bug, since fixed); with files that overlap it was not measured.
    // One limit for all lengths works because every post step after the crop rents planes of one length, a value per
    // pixel (CropStep runs first and rents nothing). A step that rented another size could fill the limit with
    // planes the others cannot use, and lose the reuse.
    private const int MaxIdle = 2;

    [ThreadStatic] private static PlaneScratch? t_current;

    private readonly PlaneScratch? _outer;
    private bool _disposed;
    // The returned arrays, by length, and the same arrays as a set, to catch a second return.
    private readonly Dictionary<int, Stack<float[]>> _free = [];
    private readonly HashSet<float[]> _held = new(ReferenceEqualityComparer.Instance);

    private PlaneScratch(PlaneScratch? outer) => _outer = outer;

    /// <summary>Opens a scope on the current thread; it replaces any open one until it is disposed.</summary>
    public static PlaneScratch Enter() => t_current = new PlaneScratch(t_current);

    /// <summary>An array of exactly <paramref name="length"/>, with undefined contents.</summary>
    public static float[] Rent(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (t_current is { } scope && scope._free.TryGetValue(length, out var stack) && stack.TryPop(out var array))
        {
            scope._held.Remove(array);
            return array;
        }

        return GC.AllocateUninitializedArray<float>(length);
    }

    /// <summary>
    /// Gives <paramref name="array"/> to the current thread's scope. With none, or when the scope is full, does
    /// nothing, and the array is left to the garbage collector.
    /// </summary>
    /// <exception cref="InvalidOperationException">The scope already holds it.</exception>
    public static void Return(float[] array)
    {
        ArgumentNullException.ThrowIfNull(array);
        if (t_current is not { } scope) return;
        if (scope._held.Contains(array)) throw new InvalidOperationException("the array was returned twice");
        if (scope._held.Count >= MaxIdle) return;

        scope._held.Add(array);

        if (!scope._free.TryGetValue(array.Length, out var stack)) scope._free[array.Length] = stack = new Stack<float[]>();
        stack.Push(array);
    }

    /// <summary>
    /// Drops the arrays the scope holds and restores the scope it replaced. Scopes close last in, first out, on
    /// the thread that opened them; a second call does nothing.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The scope is open but is not the current thread's current one. It stays open, and nothing changes.
    /// </exception>
    public void Dispose()
    {
        if (_disposed) return;
        if (t_current != this) throw new InvalidOperationException("the scope was disposed out of order");

        _disposed = true;
        _free.Clear();
        _held.Clear();
        t_current = _outer;
    }
}
