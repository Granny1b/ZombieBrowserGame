using System.Text;
using Game.Net;
using NUnit.Framework;

namespace Game.Tests.EditMode
{
    /// <summary><see cref="InputQueueStats"/>: the per-client input-queue depth histogram and drop counter of the server stats.</summary>
    public sealed class InputQueueStatsTests
    {
        [Test]
        public void Histogram_CountsDepths_WithPercentilesAndMax()
        {
            var stats = new InputQueueStats();
            for (var i = 0; i < 90; i++)
            {
                stats.RecordDepth(2);
            }

            for (var i = 0; i < 9; i++)
            {
                stats.RecordDepth(5);
            }

            stats.RecordDepth(40); // deeper than the cap: the last bucket

            Assert.That(stats.Samples, Is.EqualTo(100));
            Assert.That(stats.Count(2), Is.EqualTo(90));
            Assert.That(stats.Count(InputQueueStats.Buckets - 1), Is.EqualTo(1));
            Assert.That(stats.Percentile(0.5), Is.EqualTo(2));
            Assert.That(stats.Percentile(0.99), Is.EqualTo(5));
            Assert.That(stats.Max, Is.EqualTo(40));
        }

        [Test]
        public void Drops_AreGapsInTheSimulatedInputTicks()
        {
            var stats = new InputQueueStats();
            stats.RecordSimulated(100);
            stats.RecordSimulated(101);
            stats.RecordSimulated(104); // 102 and 103 never ran
            stats.RecordSimulated(103); // a late one after a newer one: not a gap, no going back
            stats.RecordSimulated(105);
            Assert.That(stats.DroppedInterval, Is.EqualTo(2));
            Assert.That(stats.DroppedTotal, Is.EqualTo(2));

            stats.ResetInterval();
            stats.RecordSimulated(110);
            Assert.That(stats.DroppedInterval, Is.EqualTo(4));
            Assert.That(stats.DroppedTotal, Is.EqualTo(6));
            Assert.That(stats.Samples, Is.EqualTo(0));

            stats.Reset();
            stats.RecordSimulated(500);
            Assert.That(stats.DroppedTotal, Is.EqualTo(0), "the first input after a reset is no gap");
        }

        [Test]
        public void Json_ListsTheHistogramWithoutTrailingZeros()
        {
            var stats = new InputQueueStats();
            stats.RecordDepth(0);
            stats.RecordDepth(1);
            stats.RecordDepth(1);
            stats.RecordDepth(3);
            stats.RecordSimulated(1);
            stats.RecordSimulated(3);
            stats.RecordCatchUp(1, false);
            stats.RecordCatchUp(0, true);
            stats.RecordCatchUp(0, false);
            var json = new StringBuilder();
            stats.AppendJson(json);
            Assert.That(json.ToString(),
                Is.EqualTo("{\"n\":4,\"p50\":1,\"p99\":3,\"max\":3,\"hist\":[1,2,0,1],\"dropped\":1,\"droppedTotal\":1," +
                           "\"caughtUp\":1,\"caughtUpTotal\":1,\"throttled\":1,\"throttledTotal\":1}"));

            var empty = new StringBuilder();
            new InputQueueStats().AppendJson(empty);
            Assert.That(empty.ToString(),
                Is.EqualTo("{\"n\":0,\"p50\":0,\"p99\":0,\"max\":0,\"hist\":[0],\"dropped\":0,\"droppedTotal\":0," +
                           "\"caughtUp\":0,\"caughtUpTotal\":0,\"throttled\":0,\"throttledTotal\":0}"));
        }

        [Test]
        public void CatchUpCounters_KeepTotals_AcrossIntervals_AndResetWithThePlayer()
        {
            var stats = new InputQueueStats();
            stats.RecordCatchUp(1, false);
            stats.RecordCatchUp(1, false);
            stats.RecordCatchUp(0, true);
            Assert.That(stats.CaughtUpInterval, Is.EqualTo(2));
            Assert.That(stats.ThrottledInterval, Is.EqualTo(1));

            stats.ResetInterval();
            stats.RecordCatchUp(1, false);
            Assert.That(stats.CaughtUpInterval, Is.EqualTo(1));
            Assert.That(stats.ThrottledInterval, Is.EqualTo(0));
            Assert.That(stats.CaughtUpTotal, Is.EqualTo(3));
            Assert.That(stats.ThrottledTotal, Is.EqualTo(1));

            stats.Reset();
            Assert.That(stats.CaughtUpTotal, Is.EqualTo(0));
            Assert.That(stats.ThrottledTotal, Is.EqualTo(0));
        }
    }
}
