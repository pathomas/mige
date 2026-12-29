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

    /// <summary>Holds as many images as the first byte says, and with <paramref name="pair"/> decodes two files at once.</summary>
    private sealed class SeveralDecoder(bool pair = false) : IMultiImageDecoder
    {
        private readonly Barrier _pair = new(pair ? 2 : 1);
        public string Name => "Several";
        public bool CanDecode(string path) => true;
        public bool CanDecode(ReadOnlySpan<byte> header) => false;
        public DecodedImage Decode(Stream stream) => new(1, 1, new byte[3]);

        public int DecodeAll(Stream stream, DecodeContext context, Action<int, int, DecodedImage> onImage)
        {
            int count = stream.ReadByte();
            Assert.True(_pair.SignalAndWait(TimeSpan.FromSeconds(10)), "the other conversion did not start");
            for (int i = 1; i <= count; i++) onImage(i, count, new(1, 1, new byte[3]));
            return count;
        }
    }

    private string At(string name) => Path.Combine(_dir, name);

    private Task<BatchResult> ConvertAllImages(SeveralDecoder decoder, int jobs, params (string Input, byte Images, string Output)[] files)
    {
        foreach (var file in files) File.WriteAllBytes(At(file.Input), [file.Images]);
        var decoders = new DecoderRegistry(); decoders.Register(decoder);
        var encoders = new EncoderRegistry(); encoders.Register(new PngImageEncoder());
        return new BatchConverter(decoders, encoders).ConvertBatchAsync(
            [.. files.Select(file => new BatchWorkItem(At(file.Input), At(file.Output)))], "png",
            maxDegreeOfParallelism: jobs, allImages: true);
    }

    private string[] Pngs() => [.. Directory.GetFiles(_dir, "*.png").Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal)];

    // The item with the numbered names comes first, so the planned name is not on disk yet.
    [Theory]
    [InlineData("a-1.png")]
    [InlineData("A-2.png")]
    public async Task A_numbered_name_never_takes_the_planned_name_of_another_item(string planned)
    {
        var result = await ConvertAllImages(new(), 1, ("a.x", 2, "a.png"), ("b.x", 1, planned), ("c.x", 2, "c.png"));

        var failure = Assert.Single(result.Failures);
        Assert.Equal(At("a.x"), failure.Item.InputPath);
        Assert.Contains($"-{planned[2]}.png' already exists or belongs to another file", failure.Error.Message);
        Assert.Equal(new[] { planned, "c-1.png", "c-2.png" }, Pngs());
    }

    // Two outputs that differ only in case are one file on most systems.
    [Fact]
    public async Task Of_two_items_at_once_with_the_same_numbered_names_one_fails()
    {
        for (int round = 0; round < 20; round++)
        {
            var result = await ConvertAllImages(new(pair: true), 2, ("a.x", 3, "a.png"), ("b.x", 3, "A.png"));

            Assert.IsType<MigeConversionException>(Assert.Single(result.Failures).Error);
            Assert.Equal(3, Pngs().Length);
            foreach (string png in Pngs()) File.Delete(At(png));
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
