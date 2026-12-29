using System.Collections.Generic;
using Brutal.Numerics;

namespace KSAEnergyShields;

internal sealed class ShieldHitField
{
	internal readonly record struct Hit(double3 AreaDirection, double EnergyJoules, long AtTicks);

	private const double MergeCosine = 0.9393727128473789;
	internal const int MaximumHits = 12;
	private readonly List<Hit> _hits = [];

	internal IReadOnlyList<Hit> Hits => _hits;

	internal void Add(double3 areaDirection, double energyJoules, long atTicks, ShieldReserve? patchReserve = null)
	{
		if (!(energyJoules > 0.0) || !double.IsFinite(energyJoules)) return;
		if (patchReserve is null) areaDirection = Unit(areaDirection);

		for (int i = 0; i < _hits.Count; i++)
		{
			Hit old = _hits[i];
			// Only animation markers can move: patch colours sample the reserve at the contact.
			if (patchReserve is null
				? double3.Dot(old.AreaDirection, areaDirection) < MergeCosine
				: !old.AreaDirection.Equals(areaDirection)) continue;

			double energy = Math.Min(old.EnergyJoules + energyJoules, 50e6);
			double3 centre = patchReserve is null
				? Unit(old.AreaDirection * old.EnergyJoules + areaDirection * energyJoules) : old.AreaDirection;
			_hits[i] = new Hit(centre, energy, Math.Max(old.AtTicks, atTicks));
			return;
		}

		if (_hits.Count == MaximumHits)
		{
			int faintest = 0;
			double Score(Hit hit) => patchReserve is null ? hit.EnergyJoules : 1.0 - patchReserve.LocalStress(hit.AreaDirection);
			double score = Score(_hits[0]);
			for (int i = 1; i < _hits.Count; i++)
			{
				double candidate = Score(_hits[i]);
				if (candidate >= score) continue;
				faintest = i;
				score = candidate;
			}
			if (patchReserve is not null && 1.0 - patchReserve.LocalStress(areaDirection) < score) return;
			_hits.RemoveAt(faintest);
		}

		_hits.Add(new Hit(areaDirection, Math.Min(energyJoules, 50e6), atTicks));
	}

	internal void Prune(long nowTicks, double lifetimeSeconds, ShieldReserve? patchReserve = null)
	{
		long lifetime = (long)(lifetimeSeconds * System.Diagnostics.Stopwatch.Frequency);
		_hits.RemoveAll(hit => nowTicks - hit.AtTicks > lifetime
			&& (patchReserve is null || patchReserve.LocalStress(hit.AreaDirection) > 0.0));
	}

	private static double3 Unit(double3 value) => value / Math.Sqrt(double3.Dot(value, value));
}
