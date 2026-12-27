using System.Collections.Concurrent;
using Mige.Codecs.Common;
using Mige.Core;

namespace Mige.Tests.Core;

public sealed class BatchConverterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>
    /// Holds each decode until a second one runs, so with two workers and an even number of items each worker
    /// gets one of every two. Fails when no second one comes (after a timeout, once). An input whose first byte is
    /// 0 fails after the meeting.
    /// </summary>
    private sealed class MeetingDecoder(Action? onMeeting = null) : IImageDecoder
    {
        private readonly Barrier _pair = new(2, _ => onMeeting?.Invoke());
        private volatile bool _alone;
        private int _running, _mostAtOnce, _decodes;
        public int MostAtOnce => _mostAtOnce;
        public int Decodes => _decodes;
        public string Name => "Meet";
        public bool CanDecode(string path) => path.EndsWith(".meet");
        public bool CanDecode(ReadOnlySpan<byte> header) => false;

        public DecodedImage Decode(Stream stream)
        {
            Interlocked.Increment(ref _decodes);
            int now = Interlocked.Increment(ref _running);
            try
            {
                int most;
                while (now > (most = Volatile.Read(ref _mostAtOnce)) && Interlocked.CompareExchange(ref _mostAtOnce, now, most) != most) { }
                if (_alone || !_pair.SignalAndWait(TimeSpan.FromSeconds(10)))
                {
                    _alone = true;
                    throw new InvalidOperationException("the other conversion did not start");
                }
                if (stream.ReadByte() == 0) throw new InvalidDataException("bad input");
                return new(1, 1, new byte[3]);
            }
            finally { Interlocked.Decrement(ref _running); }
        }
    }

    private sealed class Recorder : IProgress<BatchProgressEvent>
    {
        public ConcurrentBag<BatchProgressEvent> Events { get; } = [];
        public void Report(BatchProgressEvent value) => Events.Add(value);
    }

    /// <summary>Writes <paramref name="count"/> inputs, of which the first <paramref name="bad"/> fail to decode.</summary>
    private List<BatchWorkItem> Items(int count, int bad = 0)
    {
        var items = Enumerable.Range(0, count).Select(i => new BatchWorkItem(Path.Combine(_dir, $"{i}.meet"), Path.Combine(_dir, $"{i}.png"))).ToList();
        for (int i = 0; i < count; i++) File.WriteAllBytes(items[i].InputPath, [(byte)(i < bad ? 0 : 1)]);
        return items;
    }

    private static Task<BatchResult> ConvertTwoAtOnce(
        MeetingDecoder decoder, List<BatchWorkItem> items, IProgress<BatchProgressEvent>? progress = null, CancellationToken token = default)
    {
        var decoders = new DecoderRegistry(); decoders.Register(decoder);
        var encoders = new EncoderRegistry(); encoders.Register(new PngImageEncoder());
        return new BatchConverter(decoders, encoders).ConvertBatchAsync(
            items, "png", maxDegreeOfParallelism: 2, progress: progress, cancellationToken: token);
    }

    [Fact]
    public async Task Converts_as_many_items_at_once_as_it_is_allowed_to()
    {
        var decoder = new MeetingDecoder();
        var result = await ConvertTwoAtOnce(decoder, Items(6));

        Assert.Empty(result.Failures);
        Assert.Equal(2, decoder.MostAtOnce);
    }

    [Fact]
    public async Task Records_the_failures_of_every_worker_and_counts_each_item_once()
    {
        var items = Items(8, bad: 4);
        var progress = new Recorder();
        var result = await ConvertTwoAtOnce(new MeetingDecoder(), items, progress);

        Assert.Equal(items.Take(4).ToHashSet(), result.Failures.Select(f => f.Item).ToHashSet());
        Assert.Equal(4, result.Failures.Count);
        Assert.All(result.Failures, f => Assert.IsType<InvalidDataException>(f.Error));
        Assert.Equal(4, result.Succeeded);
        Assert.All(items.Skip(4), i => Assert.True(File.Exists(i.OutputPath)));

        Assert.Equal(Enumerable.Range(1, 8), progress.Events.Select(e => e.Completed).Order());
        Assert.Equal(items.ToHashSet(), progress.Events.Select(e => e.Item).ToHashSet());
        Assert.Equal(items.Take(4).ToHashSet(), progress.Events.Where(e => !e.Success).Select(e => e.Item).ToHashSet());
    }

    [Fact]
    public async Task Cancelling_finishes_the_items_under_way_and_starts_no_more()
    {
        var items = Items(6);
        using var cancel = new CancellationTokenSource();
        var decoder = new MeetingDecoder(onMeeting: cancel.Cancel); // while both workers are in their first item
        var progress = new Recorder();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ConvertTwoAtOnce(decoder, items, progress, cancel.Token));

        Assert.Equal(2, decoder.Decodes);
        Assert.Equal(items.Take(2).ToHashSet(), progress.Events.Select(e => e.Item).ToHashSet());
        Assert.All(items, i => Assert.Equal(items.IndexOf(i) < 2, File.Exists(i.OutputPath)));
    }
}
