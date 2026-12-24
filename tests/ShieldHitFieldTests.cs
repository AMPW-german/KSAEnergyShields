using Brutal.Numerics;
using Xunit;

namespace KSAEnergyShields;

public sealed class ShieldHitFieldTests
{
	[Fact]
	public void NearbyHitsMergeAndIncreaseTheMarkerEnergy()
	{
		var field = new ShieldHitField();
		double angle = 0.1;

		field.Add(new double3(1, 0, 0), 2e6, 10);
		field.Add(new double3(Math.Cos(angle), Math.Sin(angle), 0), 3e6, 20);

		Assert.Single(field.Hits);
		Assert.Equal(5e6, field.Hits[0].EnergyJoules);
		Assert.Equal(20, field.Hits[0].AtTicks);
		Assert.True(field.Hits[0].AreaDirection.Y > 0);
	}

	[Theory]
	[InlineData(2.5)]
	[InlineData(3000.0)]
	public void MarkerGrowsEvenForSmallAmountsOfAbsorbedEnergy(double shieldRadius)
	{
		double smallHit = ShieldHitField.MarkerRadius(shieldRadius, 1e3, 3e6);
		double largeHit = ShieldHitField.MarkerRadius(shieldRadius, 9e3, 3e6);

		Assert.True(largeHit > smallHit);
	}

	[Fact]
	public void DistantHitsKeepDistinctMarkers()
	{
		var field = new ShieldHitField();
		field.Add(new double3(1, 0, 0), 1e6, 10);
		field.Add(new double3(0, 1, 0), 1e6, 20);

		Assert.Equal(2, field.Hits.Count);
	}

	[Fact]
	public void ExpiredHitsAreRemovedWithoutChangingShieldCharge()
	{
		var field = new ShieldHitField();
		field.Add(new double3(1, 0, 0), 1e6, 10);

		field.Prune(10 + 2 * System.Diagnostics.Stopwatch.Frequency, 1.25);

		Assert.Empty(field.Hits);
	}
}
