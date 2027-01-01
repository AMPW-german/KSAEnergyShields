namespace KSAEnergyShields;

internal readonly record struct ShieldRadiationBudget(double IncidentSieverts, double CoveredSieverts, double JoulesPerSievert)
{
	internal const float DefaultMegajoulesPerSecondPerSievert = 1f;
	private const double ReferenceSeconds = 1.0;
	internal double RequestedJoules => CoveredSieverts * JoulesPerSievert;

	internal static ShieldRadiationBudget Create(double incidentSieverts, double shieldedIntervalSieverts,
	                                             float megajoulesPerSecondPerSievert = DefaultMegajoulesPerSecondPerSievert)
	{
		if (!double.IsFinite(incidentSieverts) || !(incidentSieverts > 0.0) || !double.IsFinite(shieldedIntervalSieverts)
		    || !float.IsFinite(megajoulesPerSecondPerSievert) || !(megajoulesPerSecondPerSievert > 0f))
			return default;

		// A fixed one-second reference converts dose rate to the dose used by the power setting.
		double joulesPerSievert = megajoulesPerSecondPerSievert * 1e6 * ReferenceSeconds;
		double covered = Math.Clamp(shieldedIntervalSieverts, 0.0, incidentSieverts);
		return double.IsFinite(covered * joulesPerSievert) ? new(incidentSieverts, covered, joulesPerSievert) : default;
	}

	internal double Transmission(double unblockedJoules)
		=> IncidentSieverts > 0.0
			? Math.Clamp((IncidentSieverts - CoveredSieverts + unblockedJoules / JoulesPerSievert) / IncidentSieverts, 0.0, 1.0)
			: 1.0;
}
