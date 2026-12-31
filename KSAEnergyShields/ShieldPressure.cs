namespace KSAEnergyShields;

internal readonly record struct ShieldPressureBudget(
	double DynamicPressurePa,
	double FullAbsorptionJoules,
	double RequestedAbsorptionJoules,
	double RequestedReductionFraction)
{
	internal const double GameplayEnergyCostFactor = 0.01;

	internal static ShieldPressureBudget Create(
		double densityKgPerCubicMetre, double speedMetresPerSecond, double projectedAreaSquareMetres,
		double stepSeconds, double absorptionPercent)
	{
		if (!double.IsFinite(densityKgPerCubicMetre) || !(densityKgPerCubicMetre > 0.0)
		    || !double.IsFinite(speedMetresPerSecond) || !(speedMetresPerSecond > 0.0)
		    || !double.IsFinite(projectedAreaSquareMetres) || !(projectedAreaSquareMetres > 0.0)
		    || !double.IsFinite(stepSeconds) || !(stepSeconds > 0.0))
			return default;

		double reduction = Math.Clamp(double.IsFinite(absorptionPercent) ? absorptionPercent / 100.0 : 0.0, 0.0, 1.0);
		double pressure = 0.5 * densityKgPerCubicMetre * speedMetresPerSecond * speedMetresPerSecond;
		double fullAbsorption = pressure * projectedAreaSquareMetres * speedMetresPerSecond * stepSeconds;
		if (!double.IsFinite(fullAbsorption) || !(fullAbsorption > 0.0))
			return default;

		return new ShieldPressureBudget(pressure, fullAbsorption,
			fullAbsorption * reduction * GameplayEnergyCostFactor, reduction);
	}

	internal double AbsorbedFraction(double absorbedJoules)
		=> FullAbsorptionJoules > 0.0 && double.IsFinite(absorbedJoules)
			? Math.Clamp(absorbedJoules / (FullAbsorptionJoules * GameplayEnergyCostFactor),
				0.0, RequestedReductionFraction)
			: 0.0;

	internal static double DragNewtons(double dynamicPressurePa, double projectedAreaSquareMetres, double absorbedFraction)
	{
		if (!double.IsFinite(dynamicPressurePa) || !(dynamicPressurePa > 0.0)
		    || !double.IsFinite(projectedAreaSquareMetres) || !(projectedAreaSquareMetres > 0.0))
			return 0.0;
		return dynamicPressurePa * projectedAreaSquareMetres
		       * Math.Clamp(double.IsFinite(absorbedFraction) ? absorbedFraction : 0.0, 0.0, 1.0);
	}
}
