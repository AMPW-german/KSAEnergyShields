using Brutal.Numerics;
using Xunit;

namespace KSAEnergyShields;

public sealed class ShieldReserveTests
{
	private const double Mj = 1e6;
	private const long Second = 1_000_000_000;
	private static readonly double3 Front = new(1, 0, 0);
	private static readonly double3 Side = new(0, 1, 0);

	[Fact]
	public void PointLimitLetsEnergyThroughWhileTheTotalReserveStillHasCharge()
	{
		var reserve = new ShieldReserve(10 * Mj, 3 * Mj, 5);

		Assert.Equal(3 * Mj, reserve.Absorb(0, Front, 4 * Mj));
		Assert.Equal(0, reserve.Absorb(0, Front, Mj), 6);
		Assert.Equal(7 * Mj, reserve.RemainingJoules, 6);
		Assert.Equal(2 * Mj, reserve.Absorb(0, Side, 2 * Mj));
	}

	[Fact]
	public void HalfPointReserveRemainsHalfVisible()
	{
		var reserve = new ShieldReserve(10 * Mj, 3 * Mj, 5);

		reserve.Absorb(0, Front, 1.5 * Mj);

		Assert.Equal(1.5 * Mj, reserve.LocalRemaining(Front), 6);
		Assert.Equal(0.5, reserve.LocalStress(Front), 6);
	}

	[Fact]
	public void ExhaustedPatchHasZeroVisualChargeDespitePositiveRoundoff()
	{
		var reserve = new ShieldReserve(10 * Mj, 3 * Mj, 5);

		reserve.Absorb(0, Front, 3 * Mj);

		Assert.True(reserve.LocalRemaining(Front) > 0.0);
		Assert.Equal(0.0, reserve.LocalStress(Front));
	}

	[Fact]
	public void HalfTotalReserveHasHalfLayerStress()
	{
		var reserve = new ShieldReserve(10 * Mj, 3 * Mj, 5);

		reserve.Absorb(0, Front, 3 * Mj);
		reserve.Absorb(0, Side, 2 * Mj);

		Assert.Equal(0.5, reserve.TotalStress, 6);
	}

	[Fact]
	public void SpreadOutHitsCanExhaustTheTotalReserve()
	{
		var reserve = new ShieldReserve(5 * Mj, 3 * Mj, 5);

		Assert.Equal(3 * Mj, reserve.Absorb(0, Front, 3 * Mj));
		Assert.Equal(2 * Mj, reserve.LocalRemaining(Side));
		Assert.Equal(2 * Mj, reserve.Absorb(0, Side, 3 * Mj));
		Assert.Equal(0, reserve.LocalRemaining(-Front));
		Assert.Equal(0, reserve.LocalStress(-Front));
		Assert.Equal(0, reserve.Absorb(0, -Front, Mj));
	}

	[Fact]
	public void LayerCapDoesNotAddOrEraseDepletionWhenLayerRecharges()
	{
		var reserve = new ShieldReserve(10 * Mj, 6 * Mj, 5, localRecoveryDelaySeconds: 100);
		reserve.Absorb(0, Front, Mj);
		reserve.Absorb(0, Side, 6 * Mj);
		Assert.Equal(3 * Mj, reserve.LocalRemaining(Front));
		Assert.Equal(3 * Mj, reserve.LocalRemaining(-Front));
		Assert.Equal(0.5, reserve.LocalStress(-Front));

		reserve.Advance(8 * Second);

		Assert.Equal(5 * Mj, reserve.LocalRemaining(Front), 6);
		Assert.Equal(6 * Mj, reserve.LocalRemaining(-Front));
	}

	[Fact]
	public void NearbyHitsShareDepletionAndWiderPatchesReachFarther()
	{
		var narrow = new ShieldReserve(10 * Mj, 3 * Mj, 1);
		var wide = new ShieldReserve(10 * Mj, 3 * Mj, 10);
		double angle = double.DegreesToRadians(28);
		double3 offset = new(Math.Cos(angle), Math.Sin(angle), 0);
		double3 close = new(Math.Cos(0.03), Math.Sin(0.03), 0);

		narrow.Absorb(0, Front, 3 * Mj);
		wide.Absorb(0, Front, 3 * Mj);

		Assert.Equal(3 * Mj, narrow.LocalRemaining(offset));
		Assert.InRange(wide.LocalRemaining(offset), 0, 2.5 * Mj);
		Assert.InRange(narrow.LocalRemaining(close), 0, Mj);
	}

	[Fact]
	public void EachLayerKeepsItsOwnReserveAtTheSameContactDirection()
	{
		var outer = new ShieldReserve(10 * Mj, 3 * Mj, 5);
		var inner = new ShieldReserve(10 * Mj, 3 * Mj, 5);

		double remainder = 4 * Mj - outer.Absorb(0, Front, 4 * Mj);
		Assert.Equal(Mj, inner.Absorb(0, Front, remainder));
		Assert.Equal(7 * Mj, outer.RemainingJoules);
		Assert.Equal(9 * Mj, inner.RemainingJoules);
	}

	[Fact]
	public void RecoveryUsesSimulationTimeAndOnlyThePartOfAStepAfterTheDelay()
	{
		// A full-surface patch splits debt exactly, so the rejected hit cannot spend floating-point residue.
		var reserve = new ShieldReserve(10 * Mj, 3 * Mj, 100, localRecoveryDelaySeconds: 4);
		reserve.Absorb(Second, Front, 3 * Mj);
		reserve.Advance(Second);
		Assert.Equal(7 * Mj, reserve.RemainingJoules);
		Assert.Equal(0, reserve.LocalRemaining(Front), 6);

		Assert.Equal(0, reserve.Absorb(3 * Second, Front, Mj), 6);
		reserve.Advance(4 * Second);
		Assert.Equal(7.5 * Mj, reserve.RemainingJoules);
		Assert.Equal(0, reserve.LocalRemaining(Front), 6);

		reserve.Advance(13 * Second);
		Assert.Equal(10 * Mj, reserve.RemainingJoules);
		Assert.Equal(1.5 * Mj, reserve.LocalRemaining(Front), 6);
	}

	[Fact]
	public void ZeroLocalDelayRecoversImmediately()
	{
		var reserve = new ShieldReserve(10 * Mj, 3 * Mj, 5, localRecoveryDelaySeconds: 0);
		reserve.Absorb(0, Front, 3 * Mj);

		reserve.Advance(8 * Second);

		Assert.Equal(1.5 * Mj, reserve.LocalRemaining(Front), 6);
	}

	[Fact]
	public void SecondHitRestartsDelayOnlyWhereThePatchesOverlap()
	{
		var overlapping = new ShieldReserve(10 * Mj, 3 * Mj, 10);
		var separate = new ShieldReserve(10 * Mj, 3 * Mj, 10);
		double angle = double.DegreesToRadians(30);
		double3 nearby = new(Math.Cos(angle), Math.Sin(angle), 0);
		overlapping.Absorb(0, Front, Mj);
		separate.Absorb(0, Front, Mj);
		overlapping.Absorb(8 * Second, nearby, Mj);
		separate.Absorb(8 * Second, -Front, Mj);
		double overlappingBefore = overlapping.LocalRemaining(Front);
		double separateBefore = separate.LocalRemaining(Front);

		overlapping.Advance(10 * Second);
		separate.Advance(10 * Second);

		double overlapRecovery = overlapping.LocalRemaining(Front) - overlappingBefore;
		double separateRecovery = separate.LocalRemaining(Front) - separateBefore;
		Assert.True(overlapRecovery > 0.0);
		Assert.True(overlapRecovery < separateRecovery);
		Assert.Equal(Mj * (Math.Pow(0.5, 6.0 / 8.0) - 0.5), separateRecovery, 6);
	}

	[Fact]
	public void HardeningUsesSimulationTimeWithoutRestartingOnRepeatedHits()
	{
		var shape = new ShieldShape(new double3(1, 1, 1));
		var reserve = new ShieldReserve(10 * Mj, 6 * Mj, 5);

		Assert.Equal(new ShieldLoad(Mj, Mj), Hit(0));
		Assert.Equal(new ShieldLoad(Mj, Mj), Hit(0));
		Assert.Equal(new ShieldLoad(Mj, Mj), Hit(Second / 2));
		Assert.Equal(new ShieldLoad(Mj, 0.875 * Mj), Hit(3 * Second / 4));
		Assert.Equal(new ShieldLoad(Mj, 0.75 * Mj), Hit(Second));

		ShieldLoad Hit(long epoch) => reserve.Absorb(epoch, Front, Mj, shape, 0.0, default);
	}

	[Fact]
	public void BroadLoadUsesLayerCapacityAndOnlyGetsDiscountWhereItOverlaps()
	{
		var shape = new ShieldShape(new double3(1, 1, 1));
		var reserve = new ShieldReserve(10 * Mj, 3 * Mj, 5, localRecoveryDelaySeconds: 10);
		reserve.Absorb(0, Front, Mj, shape, 0.0, default);
		ShieldShape.Exposure[] load = [new(Front, 1.0), new(Side, 1.0)];

		ShieldLoad broad = reserve.Absorb(Second, Front, 4 * Mj, shape, 30.0, load);

		Assert.Equal(new ShieldLoad(4 * Mj, 3.5 * Mj), broad);
		Assert.Equal(2 * Mj, reserve.LocalRemaining(Front), 6);
		Assert.Equal(3 * Mj, reserve.LocalRemaining(Side), 6);
		Assert.Equal(new ShieldLoad(Mj, Mj), reserve.Absorb(2 * Second, Front, Mj, shape, 0.0, default));
	}

	[Fact]
	public void BroadOverflowLeavesOnlyUnblockedEnergyForTheNextLayer()
	{
		var shape = new ShieldShape(new double3(1, 1, 1));
		var outer = new ShieldReserve(3 * Mj, Mj, 5);
		var inner = new ShieldReserve(3 * Mj, Mj, 5);
		ShieldLoad outside = outer.Absorb(0, Front, 5 * Mj, shape, 40.0, default);
		ShieldLoad inside = inner.Absorb(0, Front, 5 * Mj - outside.Blocked, shape, 40.0, default);

		Assert.Equal(new ShieldLoad(3 * Mj, 3 * Mj), outside);
		Assert.Equal(new ShieldLoad(2 * Mj, 2 * Mj), inside);
		Assert.Equal(Mj, inner.LocalRemaining(Front));
	}

	[Fact]
	public void ZeroHardeningTimingsStillRequireAZoneWithAvailableLocalReserve()
	{
		var shape = new ShieldShape(new double3(1, 1, 1));
		var reserve = new ShieldReserve(10 * Mj, 2 * Mj, 100, hardening: new ShieldHardening(0, 0, 0.5));

		Assert.Equal(new ShieldLoad(Mj, Mj), reserve.Absorb(0, Front, Mj, shape, 0.0, default));
		Assert.Equal(new ShieldLoad(2 * Mj, Mj), reserve.Absorb(0, Front, 4 * Mj, shape, 0.0, default));
		Assert.Equal(default, reserve.Absorb(0, Front, Mj, shape, 0.0, default));
	}

	[Fact]
	public void FacingFootprintIsBroaderFarAwayThanAtTheSurface()
	{
		var shape = new ShieldShape(new double3(2, 1, 1));
		var samples = new ShieldShape.Exposure[ShieldShape.ExposureSampleCount];

		var near = shape.SampleExposure(Front * 2.0001, 1.0, Front, samples);
		var far = shape.SampleExposure(Front * 2000.0, 1.0, Front, samples);

		Assert.InRange(near.Percent, 0.1, 5.0);
		Assert.InRange(far.Percent, 45.0, 51.0);
		Assert.True(double3.Dot(far.Direction, Front) > 0.99);
	}

	[Fact]
	public void StretchedStampFeathersWithSmoothstepRatherThanLinearWeight()
	{
		var shape = new ShieldShape(new double3(2, 1, 3));
		var stamp = shape.GetPatchStamp(Front, 5.0);
		double distance = Math.Sqrt(0.85 * stamp.RadiusSquared);
		double squared = distance * distance;
		var feather = new double3((1.0 - squared) / (1.0 + squared), 2.0 * distance / (1.0 + squared), 0.0);

		Assert.Equal(1.0, shape.StampWeight(stamp, Front), 6);
		Assert.Equal(0.84375, shape.StampWeight(stamp, feather), 6);
		Assert.Equal(0.0, shape.StampWeight(stamp, -Front), 6);
	}

	[Fact]
	public void AGuestIsCoveredOnlyWhenItsEntireBoundsAreInsideTheStretchedLayer()
	{
		var shape = new ShieldShape(new double3(2, 1, 1));
		var half = new double3(0.5, 0.2, 0.2);

		Assert.True(shape.ContainsBox(-half, half, doubleQuat.Identity, new double3(1.25, 0, 0), 1.0));
		Assert.False(shape.ContainsBox(-half, half, doubleQuat.Identity, new double3(1.6, 0, 0), 1.0));
	}
}
