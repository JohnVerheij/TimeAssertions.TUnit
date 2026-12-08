using System.Threading;
using System.Threading.Tasks;
using TimeAssertions.Analyzers;

namespace TimeAssertions.Tests.Analyzers;

/// <summary>Tests for <see cref="WallClockReadAnalyzer"/> (<c>TIMEA003</c>, info).</summary>
[Category("Smoke")]
[Timeout(30_000)]
internal sealed class WallClockReadAnalyzerTests
{
    /// <summary>Each property that reads the wall clock is reported.</summary>
    [Test]
    public Task WallClockReads_AreInfo(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new WallClockReadAnalyzer(), [AnalyzerHarness.Usings + """
            public class Reads
            {
                public DateTimeOffset Stamp => {|TIMEA003:DateTimeOffset.UtcNow|};

                [Test]
                public void Test()
                {
                    _ = {|TIMEA003:DateTime.Now|};
                    _ = {|TIMEA003:DateTime.UtcNow|}.AddSeconds(5);
                    _ = {|TIMEA003:DateTime.Today|};
                    _ = {|TIMEA003:DateTimeOffset.Now|};
                    _ = new FakeTimeProvider({|TIMEA003:DateTimeOffset.UtcNow|});
                }
            }
            """], cancellationToken);

    /// <summary>A <see langword="nameof"/>, a read of a <c>TimeProvider</c>, the monotonic clock and other members of the
    /// date types are left alone.</summary>
    [Test]
    public Task OtherReads_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new WallClockReadAnalyzer(), [AnalyzerHarness.Usings + """
            public class Reads
            {
                [Test]
                public void Test(DateTimeOffset someDate)
                {
                    _ = nameof(DateTime.UtcNow);
                    _ = TimeProvider.System.GetUtcNow();
                    _ = Stopwatch.GetTimestamp();
                    _ = Environment.TickCount64;
                    _ = someDate.Year;
                    _ = DateTimeOffset.MaxValue;
                }
            }
            """], cancellationToken);

    /// <summary>The message names the property.</summary>
    [Test]
    public async Task Message_NamesTheProperty(CancellationToken cancellationToken)
    {
        var diagnostics = await AnalyzerHarness.DiagnosticsAsync(new WallClockReadAnalyzer(), """
            public class C
            {
                public System.DateTime Now() => System.DateTime.UtcNow;
            }
            """, cancellationToken);

        await Assert.That(diagnostics).HasSingleItem();
        await Assert.That(diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture)).IsEqualTo(
            "'DateTime.UtcNow' reads the wall clock: read the time from a TimeProvider (the fake clock in a unit test, TimeProvider.System where the test talks to a real system)");
    }
}
