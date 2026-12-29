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

	[Fact]
	public void DistantHitsKeepDistinctMarkers()
	{
		var field = new ShieldHitField();
		field.Add(new double3(1, 0, 0), 1e6, 10);
		field.Add(new double3(0, 1, 0), 1e6, 20);

		Assert.Equal(2, field.Hits.Count);
	}

	[Fact]
	public void RepeatHitsRefreshTheirOwnPatchWithoutMovingAnotherPatch()
	{
		var reserve = new ShieldReserve(10e6, 3e6, 5);
		var field = new ShieldHitField();
		double3 front = new(1, 0, 0);
		double3 nearby = new(Math.Cos(0.1), Math.Sin(0.1), 0);
		field.Add(front, 2e6, 10, reserve);
		field.Add(nearby, 1e6, 20, reserve);
		field.Add(nearby, 1e6, 30, reserve);

		Assert.Collection(field.Hits,
			hit => Assert.Equal(new ShieldHitField.Hit(front, 2e6, 10), hit),
			hit => Assert.Equal(new ShieldHitField.Hit(nearby, 2e6, 30), hit));
	}

	[Fact]
	public void ExhaustedPatchSurvivesMarkerExpiryUntilRecoveryStarts()
	{
		var reserve = new ShieldReserve(10e6, 3e6, 5);
		var field = new ShieldHitField();
		double3 front = new(1, 0, 0);
		field.Add(front, reserve.Absorb(0, front, 3e6), 0, reserve);
		long expired = 61 * System.Diagnostics.Stopwatch.Frequency;

		field.Prune(expired, 60, reserve);
		Assert.Single(field.Hits);

		reserve.Advance(3_000_000_000);
		field.Prune(expired, 60, reserve);
		Assert.Empty(field.Hits);
	}

	[Fact]
	public void ShallowHitsCannotEvictAnExhaustedPatch()
	{
		var reserve = new ShieldReserve(30e6, 3e6, 1);
		var field = new ShieldHitField();
		double3 front = new(1, 0, 0);
		reserve.Absorb(0, front, 2.9e6);
		field.Add(front, reserve.Absorb(0, front, 1e6), 0, reserve);
		for (int i = 0; i < ShieldHitField.MaximumHits; i++)
		{
			double angle = i * (2.0 * Math.PI / ShieldHitField.MaximumHits);
			double3 rim = new(0, Math.Cos(angle), Math.Sin(angle));
			field.Add(rim, reserve.Absorb(0, rim, 0.2e6), i + 1, reserve);
		}

		Assert.Equal(ShieldHitField.MaximumHits, field.Hits.Count);
		Assert.Contains(field.Hits, hit => hit.AreaDirection.Equals(front));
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
