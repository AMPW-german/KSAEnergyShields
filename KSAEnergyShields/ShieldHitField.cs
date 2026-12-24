using System.Collections.Generic;
using Brutal.Numerics;

namespace KSAEnergyShields;

internal sealed class ShieldHitField
{
	internal readonly record struct Hit(double3 AreaDirection, double EnergyJoules, long AtTicks);

	private const double MergeCosine = 0.9393727128473789;
	private const int MaximumHits = 12;
	private readonly List<Hit> _hits = [];

	internal IReadOnlyList<Hit> Hits => _hits;

	internal static double MarkerRadius(double shieldRadius, double energyJoules, double pointJoules)
	{
		double energyScale = Math.Sqrt(energyJoules / pointJoules);
		double baseRadius = Math.Max(0.04, shieldRadius * 0.008);
		return Math.Min(baseRadius + shieldRadius * 0.012 * energyScale, shieldRadius * 0.1);
	}

	internal void Add(double3 areaDirection, double energyJoules, long atTicks)
	{
		if (!(energyJoules > 0.0) || !double.IsFinite(energyJoules)) return;
		areaDirection = Unit(areaDirection);

		for (int i = 0; i < _hits.Count; i++)
		{
			Hit old = _hits[i];
			if (double3.Dot(old.AreaDirection, areaDirection) < MergeCosine) continue;

			double energy = Math.Min(old.EnergyJoules + energyJoules, 50e6);
			double3 centre = Unit(old.AreaDirection * old.EnergyJoules + areaDirection * energyJoules);
			_hits[i] = new Hit(centre, energy, Math.Max(old.AtTicks, atTicks));
			return;
		}

		if (_hits.Count == MaximumHits)
		{
			int faintest = 0;
			for (int i = 1; i < _hits.Count; i++)
				if (_hits[i].EnergyJoules < _hits[faintest].EnergyJoules) faintest = i;
			_hits.RemoveAt(faintest);
		}

		_hits.Add(new Hit(areaDirection, Math.Min(energyJoules, 50e6), atTicks));
	}

	internal void Prune(long nowTicks, double lifetimeSeconds)
	{
		long lifetime = (long)(lifetimeSeconds * System.Diagnostics.Stopwatch.Frequency);
		_hits.RemoveAll(hit => nowTicks - hit.AtTicks > lifetime);
	}

	private static double3 Unit(double3 value) => value / Math.Sqrt(double3.Dot(value, value));
}
