using Brutal.Numerics;

namespace KSAEnergyShields;

internal sealed class ShieldReserve(double totalJoules, double pointJoules, double patchPercent,
                                    double localRecoveryDelaySeconds = ShieldReserve.DefaultLocalRecoveryDelaySeconds)
{
	internal const double RechargeJoulesPerSecond = 0.5e6;
	internal const double RechargeDelaySeconds = 2.0;
	internal const double DefaultLocalRecoveryDelaySeconds = 2.0;
	internal const double LocalRecoveryHalfLifeSeconds = 8.0;
	private const int SurfaceSampleCount = 2048;
	private static readonly double3[] SurfaceSamples = CreateSurfaceSamples();

	private readonly double[] _localDebt = new double[SurfaceSampleCount];
	private readonly Int128[] _localLastAbsorptionEpoch = new Int128[SurfaceSampleCount];
	private readonly double _patchCutoff = 1.0 - 2.0 * (patchPercent / 100.0);
	private Int128? _lastEpoch;
	private Int128? _lastAbsorptionEpoch;

	internal double TotalJoules { get; } = totalJoules;
	internal double PointJoules { get; } = pointJoules;
	internal double PatchPercent { get; } = patchPercent;
	internal double LocalRecoveryDelaySeconds { get; } = localRecoveryDelaySeconds;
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
	{
		if (!double.IsFinite(incidentJoules) || !(incidentJoules > 0.0)
		    || (_lastEpoch is { } last && epoch < last))
			return 0.0;

		Advance(epoch);
		if (RemainingJoules <= 0.0) return 0.0;

		Span<int> patch = stackalloc int[SurfaceSampleCount];
		(double debt, int count) = Patch(unitDirection, patch);
		double absorbed = Math.Min(incidentJoules, AvailableAtPoint(debt));
		if (!(absorbed > 0.0) || count == 0) return 0.0;

		double share = absorbed / count;
		for (int i = 0; i < count; i++)
		{
			_localDebt[patch[i]] += share;
			_localLastAbsorptionEpoch[patch[i]] = epoch;
		}

		RemainingJoules -= absorbed;
		_lastAbsorptionEpoch = epoch;
		return absorbed;
	}

	private (double Debt, int Count) Patch(double3 direction, Span<int> indices)
	{
		int count = 0;
		double debt = 0.0;
		for (int i = 0; i < SurfaceSamples.Length; i++)
		{
			if (double3.Dot(direction, SurfaceSamples[i]) < _patchCutoff) continue;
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
