using System.Collections.Generic;
using Brutal.Numerics;

namespace KSAEnergyShields;

internal readonly record struct ShieldHardening(double Delay, double Ramp, double Multiplier)
{
	internal static readonly ShieldHardening Default = new(0.5, 0.5, 0.75);
}

internal readonly record struct ShieldLoad(double Blocked, double Spent);

internal sealed class ShieldReserve(double totalJoules, double pointJoules, double patchPercent,
                                    double localRecoveryDelaySeconds = ShieldReserve.DefaultLocalRecoveryDelaySeconds,
                                    ShieldHardening? hardening = null)
{
	internal const double RechargeJoulesPerSecond = 0.5e6;
	internal const double RechargeDelaySeconds = 2.0;
	internal const double DefaultLocalRecoveryDelaySeconds = 2.0;
	internal const double LocalRecoveryHalfLifeSeconds = 8.0;
	private const int SurfaceSampleCount = 2048;
	private static readonly double3[] SurfaceSamples = CreateSurfaceSamples();

	private readonly double[] _localDebt = new double[SurfaceSampleCount];
	private readonly Int128[] _localLastAbsorptionEpoch = new Int128[SurfaceSampleCount];
	private Int128? _lastEpoch;
	private Int128? _lastAbsorptionEpoch;
	private readonly List<Zone> _zones = [];
	private const double HardeningIdleSeconds = 2.0;
	private readonly record struct Zone(double3 Centre, Int128 Started, Int128 LastHit);
	private readonly record struct ActiveZone(ShieldShape.PatchStamp Stamp, double Ramp);

	internal double TotalJoules { get; } = totalJoules;
	internal double PointJoules { get; } = pointJoules;
	internal double PatchPercent { get; } = patchPercent;
	private double PatchCutoff { get; } = 1.0 - 2.0 * (patchPercent / 100.0);
	internal double LocalRecoveryDelaySeconds { get; } = localRecoveryDelaySeconds;
	internal ShieldHardening Hardening { get; } = hardening ?? ShieldHardening.Default;
	internal double RemainingJoules { get; private set; } = totalJoules;
	internal double TotalStress => Math.Clamp(RemainingJoules / TotalJoules, 0.0, 1.0);

	internal void Advance(Int128 epoch)
	{
		if (_lastEpoch is not { } before)
		{
			_lastEpoch = epoch;
			return;
		}

		if (epoch <= before) return;
		_lastEpoch = epoch;
		_zones.RemoveAll(zone => Seconds(epoch - zone.LastHit) >= HardeningIdleSeconds);
		if (_lastAbsorptionEpoch is not { } lastHit) return;

		double elapsed = Seconds(epoch - before);
		double fullStepRecovery = Math.Pow(0.5, elapsed / LocalRecoveryHalfLifeSeconds);
		for (int i = 0; i < _localDebt.Length; i++)
		{
			if (_localDebt[i] == 0.0) continue;
			double sinceReady = Seconds(epoch - _localLastAbsorptionEpoch[i]) - LocalRecoveryDelaySeconds;
			if (sinceReady > 0.0)
				_localDebt[i] *= sinceReady >= elapsed
					? fullStepRecovery : Math.Pow(0.5, sinceReady / LocalRecoveryHalfLifeSeconds);
		}

		Int128 readyAt = lastHit + (Int128)(RechargeDelaySeconds * 1e9);
		Int128 rechargeFrom = before > readyAt ? before : readyAt;
		if (epoch > rechargeFrom)
			RemainingJoules = Math.Min(TotalJoules, RemainingJoules + Seconds(epoch - rechargeFrom) * RechargeJoulesPerSecond);
	}

	internal double LocalRemaining(double3 unitDirection)
	{
		(double debt, _) = Patch(unitDirection, default);
		return AvailableAtPoint(debt);
	}

	internal double FreshPointRemaining => AvailableAtPoint(0.0);

	private double AvailableAtPoint(double debt)
		=> Math.Min(RemainingJoules, Math.Max(0.0, PointJoules - debt));

	internal double LocalStress(double3 unitDirection)
	{
		double fraction = LocalRemaining(unitDirection) / PointJoules;
		// Splitting and summing patch debt can leave positive roundoff at exhaustion.
		return fraction <= 1e-12 ? 0.0 : Math.Min(fraction, 1.0);
	}

	internal double Absorb(Int128 epoch, double3 unitDirection, double incidentJoules)
		=> Absorb(epoch, unitDirection, incidentJoules, null, 0.0, default).Blocked;

	internal ShieldLoad AbsorbDistributed(Int128 epoch, double incidentJoules)
	{
		if (!double.IsFinite(incidentJoules) || !(incidentJoules > 0.0)
		    || (_lastEpoch is { } last && epoch < last))
			return default;

		Advance(epoch);
		return Spend(epoch, incidentJoules, 1.0, RemainingJoules);
	}

	internal ShieldLoad Absorb(Int128 epoch, double3 unitDirection, double incidentJoules,
	                           ShieldShape? shape, double coverage, ReadOnlySpan<ShieldShape.Exposure> exposure)
	{
		if (!double.IsFinite(incidentJoules) || !(incidentJoules > 0.0)
		    || (_lastEpoch is { } last && epoch < last))
			return default;

		Advance(epoch);
		if (RemainingJoules <= 0.0) return default;

		double weight = 0.0;
		int zone = -1;
		if (shape is not null && _zones.Count > 0)
		{
			Span<ActiveZone> activeZones = _zones.Count <= 64 ? stackalloc ActiveZone[_zones.Count] : new ActiveZone[_zones.Count];
			for (int i = 0; i < activeZones.Length; i++)
			{
				Zone active = _zones[i];
				double age = Seconds(epoch - active.Started);
				double ramp = age < Hardening.Delay ? 0.0 : Hardening.Ramp == 0.0 ? 1.0
					: Math.Clamp((age - Hardening.Delay) / Hardening.Ramp, 0.0, 1.0);
				activeZones[i] = new ActiveZone(shape.GetPatchStamp(active.Centre, PatchPercent), ramp);
			}
			double3 centre = shape.ParameterFromEqualArea(unitDirection);
			weight = HardeningWeight(shape, activeZones, centre, out zone);
			if (!exposure.IsEmpty)
			{
				double sum = 0.0, total = 0.0;
				foreach (ShieldShape.Exposure sample in exposure)
				{
					if (!(sample.Weight > 0.0)) continue;
					sum += sample.Weight * HardeningWeight(shape, activeZones, sample.Parameter, out _);
					total += sample.Weight;
				}
				if (total > 0.0) weight = sum / total;
			}
		}
		double cost = 1.0 - (1.0 - Hardening.Multiplier) * weight;
		if (coverage > PatchPercent)
			return Spend(epoch, incidentJoules, cost, RemainingJoules);

		Span<int> patch = stackalloc int[SurfaceSampleCount];
		(double debt, int count) = Patch(unitDirection, patch);
		if (count == 0) return default;
		ShieldLoad load = Spend(epoch, incidentJoules, cost, AvailableAtPoint(debt));
		if (!(load.Blocked > 0.0)) return default;

		double share = load.Spent / count;
		for (int i = 0; i < count; i++)
		{
			_localDebt[patch[i]] += share;
			_localLastAbsorptionEpoch[patch[i]] = epoch;
		}

		if (shape is not null && Hardening.Multiplier < 1.0)
		{
			if (zone < 0) _zones.Add(new Zone(unitDirection, epoch, epoch));
			else _zones[zone] = _zones[zone] with { LastHit = epoch };
		}
		return load;
	}

	private ShieldLoad Spend(Int128 epoch, double incident, double cost, double available)
	{
		if (!(available > 0.0)) return default;
		double spent = Math.Min(available, incident * cost);
		double blocked = cost == 0.0 ? incident : Math.Min(incident, available / cost);
		RemainingJoules -= spent;
		_lastAbsorptionEpoch = epoch;
		return new ShieldLoad(blocked, spent);
	}

	private double HardeningWeight(ShieldShape shape, ReadOnlySpan<ActiveZone> activeZones, double3 parameter, out int nearest)
	{
		double strongest = 0.0, bestOverlap = 0.0;
		nearest = -1;
		for (int i = 0; i < activeZones.Length; i++)
		{
			ActiveZone active = activeZones[i];
			double overlap = shape.StampWeight(active.Stamp, parameter, PatchPercent / 100.0);
			if (overlap > bestOverlap)
			{
				bestOverlap = overlap;
				nearest = i;
			}
			strongest = Math.Max(strongest, overlap * active.Ramp);
		}
		return strongest;
	}

	private (double Debt, int Count) Patch(double3 direction, Span<int> indices)
	{
		int count = 0;
		double debt = 0.0;
		for (int i = 0; i < SurfaceSamples.Length; i++)
		{
			if (double3.Dot(direction, SurfaceSamples[i]) < PatchCutoff) continue;
			if (!indices.IsEmpty) indices[count] = i;
			count++;
			debt += _localDebt[i];
		}
		return (debt, count);
	}

	private static double3[] CreateSurfaceSamples()
	{
		// Equal-area samples let cap size be a fraction of the sphere, without a seam or polar bias.
		double3[] samples = new double3[SurfaceSampleCount];
		double goldenAngle = Math.PI * (3.0 - Math.Sqrt(5.0));
		for (int i = 0; i < samples.Length; i++)
		{
			double z = 1.0 - 2.0 * (i + 0.5) / samples.Length;
			double xy = Math.Sqrt(1.0 - z * z);
			double angle = i * goldenAngle;
			samples[i] = new double3(xy * Math.Cos(angle), xy * Math.Sin(angle), z);
		}
		return samples;
	}

	private static double Seconds(Int128 nanoseconds) => (double)nanoseconds / 1e9;
}
