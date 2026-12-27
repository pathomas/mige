using Mige.Codecs.Common;
using Mige.Core;

namespace Mige.Tests.Core;

public class BatchConverterTests
{
    /// <summary>Blocks each decode until <paramref name="expected"/> run at once, or a timeout says they never will.</summary>
    private sealed class MeetingDecoder(int expected) : IImageDecoder
    {
        private readonly CountdownEvent _arrived = new(expected);
        private int _running, _mostAtOnce;
        public int MostAtOnce => _mostAtOnce;
        public string Name => "Meet";
        public bool CanDecode(string path) => path.EndsWith(".meet");
        public bool CanDecode(ReadOnlySpan<byte> header) => false;

        public DecodedImage Decode(Stream stream)
        {
            int now = Interlocked.Increment(ref _running);
            int most;
            while (now > (most = Volatile.Read(ref _mostAtOnce)) && Interlocked.CompareExchange(ref _mostAtOnce, now, most) != most) { }
            if (!_arrived.IsSet && _arrived.Signal() is false && !_arrived.Wait(TimeSpan.FromSeconds(10)))
                throw new InvalidOperationException("the other conversions did not start");
            Interlocked.Decrement(ref _running);
            return new(1, 1, new byte[3]);
        }
    }

    [Fact]
    public async Task Converts_as_many_items_at_once_as_it_is_allowed_to()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var items = Enumerable.Range(0, 6).Select(i => new BatchWorkItem(Path.Combine(dir, $"{i}.meet"), Path.Combine(dir, $"{i}.png"))).ToList();
            foreach (var item in items) File.WriteAllBytes(item.InputPath, [1]);
            var decoder = new MeetingDecoder(expected: 2);
            var decoders = new DecoderRegistry(); decoders.Register(decoder);
            var encoders = new EncoderRegistry(); encoders.Register(new PngImageEncoder());

            var result = await new BatchConverter(decoders, encoders).ConvertBatchAsync(items, "png", maxDegreeOfParallelism: 2);

            Assert.Empty(result.Failures);
            Assert.Equal(2, decoder.MostAtOnce);
        }
        finally { Directory.Delete(dir, true); }
    }
}
