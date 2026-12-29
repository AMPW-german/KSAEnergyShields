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
}
