using NUnit.Framework;
using QuantConnect.Lean.Platform.Api;
namespace QuantConnect.Lean.Platform.Tests;
[TestFixture]
public sealed class PlatformOverviewProviderTests
{
    [Test]
    public void Overview_DisablesTradingUntilIntegrationsAreConfigured()
    {
        var overview = new PlatformOverviewProvider().GetOverview();
        Assert.That(overview.TradingEnabled, Is.False);
        Assert.That(overview.EngineStatus, Is.EqualTo("not-connected"));
        Assert.That(overview.DataProvider, Is.EqualTo("not-configured"));
        Assert.That(overview.Brokerage, Is.EqualTo("not-configured"));
    }
    [Test]
    public void Overview_UsesPaperAsTheDefaultExecutionMode()
    {
        var overview = new PlatformOverviewProvider().GetOverview();
        Assert.That(overview.ExecutionMode, Is.EqualTo("paper"));
    }
    [Test]
    public void Overview_IncludesUtcTimestamp()
    {
        var before = DateTimeOffset.UtcNow;
        var overview = new PlatformOverviewProvider().GetOverview();
        var after = DateTimeOffset.UtcNow;
        Assert.That(overview.AsOfUtc, Is.InRange(before, after));
        Assert.That(overview.AsOfUtc.Offset, Is.EqualTo(TimeSpan.Zero));
    }
}
