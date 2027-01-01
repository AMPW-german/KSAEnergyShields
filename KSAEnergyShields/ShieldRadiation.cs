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

	internal static double LayeredTransmission(double total, double covered, int layers, Func<int, double, double> block)
	{
		if (!double.IsFinite(total) || !(total > 0) || !double.IsFinite(covered) || !(covered > 0)) return 1;
		double exposed = Math.Min(total, covered);
		double remaining = exposed;
		for (int i = 0; i < layers && remaining > 0; i++)
		{
			double blocked = block(i, remaining);
			if (double.IsFinite(blocked)) remaining -= Math.Clamp(blocked, 0, remaining);
		}
		return Math.Clamp(1 - (exposed - remaining) / total, 0, 1);
	}
}

internal sealed class ShieldRadiationWindow
{
	internal bool Sampled { get; private set; }
	private double _blockedFraction;
	private double _blockedDose;

	internal double Sample(double total, double covered, int layers, Func<int, double, double> block)
	{
		if (!double.IsFinite(total) || !(total > 0) || !double.IsFinite(covered) || !(covered > 0)) return 1;
		double exposed = Math.Min(total, covered);
		if (!Sampled)
		{
			_blockedFraction = 1 - ShieldRadiationBudget.LayeredTransmission(exposed, exposed, layers, block);
			_blockedDose = exposed * _blockedFraction;
			Sampled = true;
		}
		return 1 - Math.Min(exposed * _blockedFraction, _blockedDose) / total;
	}
}
