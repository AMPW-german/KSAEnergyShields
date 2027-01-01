using Xunit;

namespace KSAEnergyShields;

public class ShieldRadiationTests
{
	[Fact]
	public void FullyFundedDoseHasZeroTransmission()
	{
		var reserve = new ShieldReserve(10e6, 3e6, 100.0);
		var budget = ShieldRadiationBudget.Create(4.0, 4.0);

		ShieldLoad load = reserve.AbsorbDistributed(0, budget.RequestedJoules);

		Assert.Equal(4e6, load.Spent);
		Assert.Equal(6e6, reserve.RemainingJoules);
		Assert.Equal(3e6, reserve.FreshPointRemaining);
		Assert.Equal(0.0, budget.Transmission(budget.RequestedJoules - load.Blocked));
	}

	[Fact]
	public void DoseBeyondTheStackReservePassesThrough()
	{
		var outer = new ShieldReserve(10e6, 3e6, 5.0);
		var inner = new ShieldReserve(10e6, 3e6, 5.0);
		var budget = ShieldRadiationBudget.Create(25.0, 25.0);

		double remaining = budget.RequestedJoules - outer.AbsorbDistributed(0, budget.RequestedJoules).Blocked;
		remaining -= inner.AbsorbDistributed(0, remaining).Blocked;

		Assert.Equal(0.0, outer.RemainingJoules);
		Assert.Equal(0.0, inner.RemainingJoules);
		Assert.Equal(0.2, budget.Transmission(remaining), 12);
	}

	[Fact]
	public void SpawningMidIntervalDoesNotBlockOrChargeForEarlierExposure()
	{
		var budget = ShieldRadiationBudget.Create(2.0, 0.5);

		Assert.Equal(0.5e6, budget.RequestedJoules);
		Assert.Equal(0.75, budget.Transmission(0.0));
	}

	[Fact]
	public void ConfiguredPowerScalesWithExposureNotTheNumberOfUpdates()
	{
		const float power = 2.5f;
		double full = ShieldRadiationBudget.Create(0.001, 0.001, power).RequestedJoules;
		double first = ShieldRadiationBudget.Create(0.0002, 0.0002, power).RequestedJoules;
		double second = ShieldRadiationBudget.Create(0.0008, 0.0008, power).RequestedJoules;

		Assert.Equal(2500.0, full, 9);
		Assert.Equal(full, first + second, 9);
	}

	[Theory]
	[InlineData(0.0)]
	[InlineData(double.NaN)]
	[InlineData(double.PositiveInfinity)]
	public void NoValidDoseDoesNotRequestCharge(double dose)
	{
		Assert.Equal(0.0, ShieldRadiationBudget.Create(dose, dose).RequestedJoules);
	}
}
