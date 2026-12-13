using Caddy.Statistics;
using Xunit;

namespace Caddy.Tests;

public class BatchSplitTests
{
    [Fact]
    public void Failure_halves_until_the_floor_and_success_grows_back_to_the_max()
    {
        var max = 1 << 20;
        var b = max;
        for (var i = 0; i < 20; i++) b = AccessLogReader.NextBatch(b, max, failed: true);
        Assert.Equal(AccessLogReader.MinBatch, b);
        Assert.Equal(max / 2, AccessLogReader.NextBatch(max, max, failed: true));
        for (var i = 0; i < 20; i++) b = AccessLogReader.NextBatch(b, max, failed: false);
        Assert.Equal(max, b);
    }
}
