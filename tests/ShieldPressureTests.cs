using Xunit;

namespace KSAEnergyShields;

public sealed class ShieldPressureTests
{
	[Fact]
	public void EnergyCostIsDiscountedWhileDragUsesTheFullReduction()
	{
		ShieldPressureBudget half = ShieldPressureBudget.Create(1.2, 100.0, 4.0, 0.5, 50.0);

		Assert.Equal(6000.0, half.DynamicPressurePa);
		Assert.Equal(1_200_000.0, half.FullAbsorptionJoules);
		Assert.Equal(6000.0, half.RequestedAbsorptionJoules);
		Assert.Equal(0.5, half.AbsorbedFraction(half.RequestedAbsorptionJoules));
		Assert.Equal(half.RequestedAbsorptionJoules,
			ShieldPressureBudget.DragNewtons(half.DynamicPressurePa, 4.0, 0.5) * 100.0 * 0.5
			* ShieldPressureBudget.GameplayEnergyCostFactor);
	}

	[Theory]
	[InlineData(5.0, 1.2)]
	[InlineData(200.0, 76_800.0)]
	public void PressureEnergyTracksTheCubicSpeedCostAndGameBalanceFactor(double speed, double expectedJoules)
	{
		ShieldPressureBudget budget = ShieldPressureBudget.Create(1.2, speed, 80.0, 0.02, 100.0);

		Assert.Equal(expectedJoules, budget.RequestedAbsorptionJoules, 9);
	}

	[Theory]
	[InlineData(-5.0, 0.0)]
	[InlineData(0.0, 0.0)]
	[InlineData(1.0, 0.01)]
	[InlineData(100.0, 1.0)]
	[InlineData(125.0, 1.0)]
	public void AbsorptionPercentageIsClampedBetweenZeroAndOne(double percent, double expectedFraction)
	{
		ShieldPressureBudget budget = ShieldPressureBudget.Create(1.0, 20.0, 3.0, 2.0, percent);

		Assert.Equal(expectedFraction, budget.AbsorbedFraction(budget.RequestedAbsorptionJoules), 12);
	}

	[Fact]
	public void EmptyOrInvalidAtmosphericInputsCannotCreateAnAbsorptionLoad()
	{
		Assert.Equal(default, ShieldPressureBudget.Create(0.0, 100.0, 4.0, 0.5, 100.0));
		Assert.Equal(default, ShieldPressureBudget.Create(1.0, 100.0, 4.0, 0.0, 100.0));
		Assert.Equal(default, ShieldPressureBudget.Create(1.0, 100.0, double.NaN, 0.5, 100.0));
	}

	[Fact]
	public void InsufficientAbsorptionTransmitsTheUnabsorbedPressure()
	{
		ShieldPressureBudget budget = ShieldPressureBudget.Create(1.0, 20.0, 3.0, 2.0, 100.0);
		double fraction = budget.AbsorbedFraction(budget.RequestedAbsorptionJoules * 0.25);

		Assert.Equal(0.25, fraction, 12);
		Assert.Equal(0.75, 1.0 - fraction, 12);
		Assert.Equal(budget.DynamicPressurePa * 3.0 * 0.25,
			ShieldPressureBudget.DragNewtons(budget.DynamicPressurePa, 3.0, fraction), 10);
	}
}
