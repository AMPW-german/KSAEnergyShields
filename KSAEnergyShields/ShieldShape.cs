using System.Collections.Generic;
using Brutal.Numerics;

namespace KSAEnergyShields;

internal sealed class ShieldShape
{
	private const int AxialSteps = 1024;
	private const int AzimuthSteps = 256;
	private const int StampSampleCount = 4096;
	private const int StampCacheLimit = 256;
	private static readonly double[] AzimuthCosSquared = CreateAzimuthSquares(cosine: true);
	private static readonly double[] AzimuthSinSquared = CreateAzimuthSquares(cosine: false);
	private readonly double[] _axialCdf;
	private readonly double[] _axialDensity;
	private readonly double[] _azimuthCdf;
	private readonly Dictionary<(double3 Direction, double Percent), PatchStamp> _stamps = [];
	private double3[]? _stampSamples;

	internal readonly record struct PatchStamp(double3 Parameter, double RadiusSquared);
	internal readonly record struct Exposure(double3 Parameter, double Weight);
	internal const int ExposureSampleCount = StampSampleCount;

	internal ShieldShape(double3 stretch)
	{
		StretchX = stretch.X;
		StretchY = stretch.Y;
		StretchZ = stretch.Z;
		if (stretch.X == stretch.Y && stretch.Y == stretch.Z)
		{
			_axialCdf = [];
			_axialDensity = [];
			_azimuthCdf = [];
		}
		else
		{
			(_axialCdf, _axialDensity, _azimuthCdf) = BuildAreaTables();
		}
	}

	internal double StretchX { get; }
	internal double StretchY { get; }
	internal double StretchZ { get; }
	internal bool IsSpherical => _axialCdf.Length == 0;

	internal double3 Stretch(double3 point) => new(point.X * StretchX, point.Y * StretchY, point.Z * StretchZ);
	internal double3 SurfacePoint(double3 parameter, double radius) => Stretch(parameter * radius);
	internal double3 Unstretch(double3 point) => new(point.X / StretchX, point.Y / StretchY, point.Z / StretchZ);

	internal static bool Clears(double3 outer, double3 inner, double clearance)
		=> outer.X >= inner.X + clearance && outer.Y >= inner.Y + clearance && outer.Z >= inner.Z + clearance;

	internal static double SurfaceArea(double3 axes)
	{
		if (axes.X == axes.Y && axes.Y == axes.Z) return 4 * Math.PI * axes.X * axes.X;
		const double p = 1.6075;
		return 4 * Math.PI * Math.Pow((Math.Pow(axes.X * axes.Y, p) + Math.Pow(axes.X * axes.Z, p)
			+ Math.Pow(axes.Y * axes.Z, p)) / 3, 1 / p);
	}

	internal double ProjectedArea(double3 unitDirection, double radius)
	{
		if (!double.IsFinite(radius) || !(radius > 0.0)
		    || !double.IsFinite(unitDirection.X + unitDirection.Y + unitDirection.Z))
			return 0.0;
		double3 local = Unstretch(unitDirection);
		return Math.PI * radius * radius * StretchX * StretchY * StretchZ
		       * Math.Sqrt(double3.Dot(local, local));
	}

	internal bool TryEntry(double3 fromCentre, double3 unitDirection, double radius, double reach,
	                       out double distance, out double3 normal)
	{
		distance = default;
		normal = default;
		double3 travel = Unstretch(unitDirection);
		double scale = Length(travel);
		if (!(scale > 0.0) ||
		    !SphereEntry.TryFind(Unstretch(fromCentre), travel / scale, radius, reach * scale,
		                         out double scaledDistance, out double3 parameter))
			return false;

		distance = scaledDistance / scale;
		normal = NormalFromParameter(parameter);
		return true;
	}

	internal bool TryFirstBoundary(double3 fromCentre, double3 unitDirection, double radius, double reach,
	                               out double distance, out double3 normal)
	{
		distance = default;
		normal = default;
		double3 origin = Unstretch(fromCentre);
		double3 direction = Unstretch(unitDirection);
		double a = double3.Dot(direction, direction);
		double b = double3.Dot(origin, direction);
		double c = double3.Dot(origin, origin) - radius * radius;
		double discriminant = b * b - a * c;
		if (!(a > 0.0 && discriminant > 0.0)) return false;

		double root = Math.Sqrt(discriminant);
		double first = (-b - root) / a;
		double second = (-b + root) / a;
		double hit = first >= 0.0 ? first : second;
		if (!(hit >= 0.0 && hit < reach) || !double.IsFinite(hit)) return false;

		distance = hit;
		normal = NormalFromParameter(Unit(Unstretch(fromCentre + unitDirection * hit)));
		return true;
	}

	internal bool TrySweepEntry(double3 fromCentreAtSample, double3 step, double3 craftVelocity,
	                           double startOffsetSeconds, double durationSeconds, double radius,
	                           out double fraction, out double3 normal)
	{
		fraction = default;
		normal = default;
		double3 relativeStep = step - craftVelocity * durationSeconds;
		double length = Length(relativeStep);
		if (!(length > 0.0) || !double.IsFinite(length)) return false;
		double3 fromCentre = fromCentreAtSample - craftVelocity * startOffsetSeconds;
		if (!TryEntry(fromCentre, relativeStep / length, radius, length, out double distance, out normal))
			return false;

		fraction = distance / length;
		return true;
	}

	internal double3 ParameterFromNormal(double3 normal) => Unit(Stretch(normal));
	internal double3 NormalFromParameter(double3 parameter) => Unit(Unstretch(parameter));

	internal double FullPatchScaleSquared => (StretchX * StretchX + StretchY * StretchY + StretchZ * StretchZ) / 3.0;

	internal PatchStamp GetPatchStamp(double3 areaDirection, double percent)
	{
		if (percent >= 100.0) return new PatchStamp(ParameterFromEqualArea(areaDirection), -1.0);
		double fraction = percent / 100.0;
		if (IsSpherical)
			return new PatchStamp(areaDirection, StretchX * StretchX * fraction / (1.0 - fraction));

		var key = (areaDirection, percent);
		if (_stamps.TryGetValue(key, out PatchStamp stamp)) return stamp;

		double3 centre = ParameterFromEqualArea(areaDirection);
		double3[] samples = _stampSamples ??= CreateStampSamples();
		Span<double> distances = stackalloc double[StampSampleCount];
		for (int i = 0; i < samples.Length; i++)
			distances[i] = StampDistanceSquared(centre, samples[i]);
		distances.Sort();
		int inside = Math.Clamp((int)Math.Round(fraction * samples.Length), 1, samples.Length - 1);
		stamp = new PatchStamp(centre, 0.5 * (distances[inside - 1] + distances[inside]));
		if (_stamps.Count >= StampCacheLimit) _stamps.Clear();
		_stamps.Add(key, stamp);
		return stamp;
	}

	internal double StampDistanceSquared(double3 centre, double3 parameter)
	{
		// Stretch the stereo projection so both texture axes use the same physical units.
		double alignment = double3.Dot(centre, parameter);
		double scale = 1.0 + alignment;
		if (scale <= 0.0) return double.PositiveInfinity;
		double3 offset = Stretch(parameter - alignment * centre) / scale;
		return double3.Dot(offset, offset);
	}

	internal double StampWeight(PatchStamp stamp, double3 parameter, double patchFraction)
	{
		double distanceSquared = StampDistanceSquared(stamp.Parameter, parameter);
		double t;
		if (stamp.RadiusSquared < 0.0)
			t = FullPatchScaleSquared / (FullPatchScaleSquared + distanceSquared);
		else
		{
			if (distanceSquared >= stamp.RadiusSquared) return 0.0;
			// Match the radial hit-tint profile in ShieldSurface.comp.
			double projectedFraction = distanceSquared / stamp.RadiusSquared;
			t = 1.0 - projectedFraction;
			if (IsSpherical)
				t *= (1.0 - patchFraction) / (1.0 - patchFraction + patchFraction * projectedFraction);
		}
		return t * t * (3.0 - 2.0 * t);
	}

	internal bool ContainsBox(double3 min, double3 max, doubleQuat axes, double3 offset, double radius)
	{
		for (int corner = 0; corner < 8; corner++)
		{
			var point = new double3((corner & 1) == 0 ? min.X : max.X, (corner & 2) == 0 ? min.Y : max.Y,
				(corner & 4) == 0 ? min.Z : max.Z);
			double3 unscaled = Unstretch(offset + axes * point);
			if (!(double3.Dot(unscaled, unscaled) <= radius * radius)) return false;
		}
		return true;
	}

	internal (double3 Direction, double Percent) SampleExposure(double3 origin, double radius,
	                                                            double3 entry, Span<Exposure> exposure)
	{
		// Give contact bursts a finite gameplay footprint even when the entry offset is sub-sample.
		double range = Length(Unstretch(origin));
		double minimumRange = 1.02 * radius;
		if (range > 0.0 && range < minimumRange) origin *= minimumRange / range;
		double3[] samples = _stampSamples ??= CreateStampSamples();
		double strongest = 0.0;
		for (int i = 0; i < samples.Length; i++)
		{
			double3 parameter = samples[i];
			double3 toward = origin - SurfacePoint(parameter, radius);
			double distance = Length(toward);
			double facing = distance > 0.0 ? double3.Dot(NormalFromParameter(parameter), toward / distance) : 0.0;
			double weight = Math.Max(0.0, facing);
			exposure[i] = new Exposure(parameter, weight);
			strongest = Math.Max(strongest, weight);
		}

		if (!(strongest > 0.0))
		{
			exposure[0] = new Exposure(entry, 1.0);
			exposure[1..].Clear();
			return (EqualAreaDirection(entry), 0.0);
		}

		int count = 0;
		double3 centre = default;
		for (int i = 0; i < samples.Length; i++)
		{
			Exposure sample = exposure[i];
			if (sample.Weight < strongest * 0.01)
			{
				exposure[i] = default;
				continue;
			}
			count++;
			centre += sample.Parameter * sample.Weight;
		}
		return (EqualAreaDirection(Length(centre) > 0.0 ? Unit(centre) : entry), 100.0 * count / samples.Length);
	}

	private double3[] CreateStampSamples()
	{
		// Each equal-area sample contributes the same surface area to the radius fit.
		double3[] samples = new double3[StampSampleCount];
		double goldenAngle = Math.PI * (3.0 - Math.Sqrt(5.0));
		for (int i = 0; i < samples.Length; i++)
		{
			double x = 1.0 - 2.0 * (i + 0.5) / samples.Length;
			double radial = Math.Sqrt(1.0 - x * x);
			double angle = i * goldenAngle;
			samples[i] = ParameterFromEqualArea(new double3(x, radial * Math.Cos(angle), radial * Math.Sin(angle)));
		}
		return samples;
	}

	internal double3 ParameterFromEqualArea(double3 direction)
	{
		if (_axialCdf.Length == 0) return direction;
		double equalAreaX = Math.Clamp(direction.X, -1.0, 1.0);
		if (direction.Y == 0.0 && direction.Z == 0.0)
			return new double3(Math.CopySign(1.0, direction.X), 0, 0);

		double x = InvertAxialCdf((equalAreaX + 1.0) * 0.5);
		double azimuthFraction = AzimuthFraction(direction.Y, direction.Z);
		double azimuth = InvertAzimuthCdf(x, azimuthFraction);
		double radial = Math.Sqrt(Math.Max(0.0, 1.0 - x * x));
		return new double3(x, radial * Math.Cos(azimuth), radial * Math.Sin(azimuth));
	}

	internal double3 EqualAreaDirection(double3 parameter)
	{
		if (_axialCdf.Length == 0) return parameter;
		double transverseSquared = parameter.Y * parameter.Y + parameter.Z * parameter.Z;
		if (transverseSquared == 0.0) return new double3(Math.CopySign(1.0, parameter.X), 0, 0);

		double x = Math.Clamp(parameter.X, -1.0, 1.0);
		double equalAreaX = 2.0 * AxialCdfAt(x) - 1.0;
		double azimuthFraction = AzimuthCdfAt(x, AzimuthFraction(parameter.Y, parameter.Z));
		double azimuth = azimuthFraction * (2.0 * Math.PI);
		double radial = Math.Sqrt(Math.Max(0.0, 1.0 - equalAreaX * equalAreaX));
		return new double3(equalAreaX, radial * Math.Cos(azimuth), radial * Math.Sin(azimuth));
	}

	private (double[] Axial, double[] Density, double[] Azimuth) BuildAreaTables()
	{
		double[] axialDensity = new double[AxialSteps + 1];
		double[] azimuthCdf = new double[(AxialSteps + 1) * (AzimuthSteps + 1)];
		double azimuthStep = 2.0 * Math.PI / AzimuthSteps;

		for (int i = 0; i <= AxialSteps; i++)
		{
			double x = -1.0 + 2.0 * i / AxialSteps;
			int offset = i * (AzimuthSteps + 1);
			double previousDensity = AreaDensity(x, 0);
			double rowArea = 0.0;
			for (int j = 1; j <= AzimuthSteps; j++)
			{
				double density = AreaDensity(x, j);
				rowArea += (previousDensity + density) * (0.5 * azimuthStep);
				azimuthCdf[offset + j] = rowArea;
				previousDensity = density;
			}

			axialDensity[i] = rowArea;
			for (int j = 1; j <= AzimuthSteps; j++)
				azimuthCdf[offset + j] /= rowArea;
		}

		double[] axialCdf = new double[AxialSteps + 1];
		double axialStep = 2.0 / AxialSteps;
		for (int i = 1; i <= AxialSteps; i++)
		{
			double midpointDensity = IntegratedAzimuthDensity(-1.0 + (i - 0.5) * axialStep);
			axialCdf[i] = axialCdf[i - 1]
			              + (axialDensity[i - 1] + 4.0 * midpointDensity + axialDensity[i]) * (axialStep / 6.0);
		}
		double totalArea = axialCdf[AxialSteps];
		for (int i = 1; i <= AxialSteps; i++)
			axialCdf[i] /= totalArea;
		for (int i = 0; i <= AxialSteps; i++)
			axialDensity[i] /= totalArea;

		return (axialCdf, axialDensity, azimuthCdf);
	}

	private double IntegratedAzimuthDensity(double x)
	{
		double azimuthStep = 2.0 * Math.PI / AzimuthSteps;
		double previousDensity = AreaDensity(x, 0);
		double area = 0.0;
		for (int j = 1; j <= AzimuthSteps; j++)
		{
			double density = AreaDensity(x, j);
			area += (previousDensity + density) * (0.5 * azimuthStep);
			previousDensity = density;
		}
		return area;
	}

	private double AreaDensity(double x, int azimuthIndex)
	{
		double radialSquared = 1.0 - x * x;
		double xx = StretchX * StretchX, yy = StretchY * StretchY, zz = StretchZ * StretchZ;
		return Math.Sqrt(yy * zz * x * x
		                 + xx * radialSquared * (zz * AzimuthCosSquared[azimuthIndex]
		                                         + yy * AzimuthSinSquared[azimuthIndex]));
	}

	private static double[] CreateAzimuthSquares(bool cosine)
	{
		double[] squares = new double[AzimuthSteps + 1];
		for (int i = 0; i <= AzimuthSteps; i++)
		{
			double angle = 2.0 * Math.PI * i / AzimuthSteps;
			double value = cosine ? Math.Cos(angle) : Math.Sin(angle);
			squares[i] = value * value;
		}
		return squares;
	}

	private double AxialCdfAt(double x)
	{
		double position = (x + 1.0) * 0.5 * AxialSteps;
		int lower = Math.Min((int)position, AxialSteps - 1);
		double fraction = position - lower;
		double fractionSquared = fraction * fraction;
		double fractionCubed = fractionSquared * fraction;
		double h00 = 2.0 * fractionCubed - 3.0 * fractionSquared + 1.0;
		double h10 = fractionCubed - 2.0 * fractionSquared + fraction;
		double h01 = -2.0 * fractionCubed + 3.0 * fractionSquared;
		double h11 = fractionCubed - fractionSquared;
		double step = 2.0 / AxialSteps;
		double cdf0 = _axialCdf[lower], cdf1 = _axialCdf[lower + 1];
		double secant = (cdf1 - cdf0) / step;
		double slope0 = _axialDensity[lower], slope1 = _axialDensity[lower + 1];
		double alpha = slope0 / secant, beta = slope1 / secant;
		double magnitude = alpha * alpha + beta * beta;
		if (magnitude > 9.0)
		{
			double scale = 3.0 / Math.Sqrt(magnitude);
			slope0 = scale * alpha * secant;
			slope1 = scale * beta * secant;
		}
		return h00 * cdf0 + h10 * step * slope0 + h01 * cdf1 + h11 * step * slope1;
	}

	private double InvertAxialCdf(double target)
	{
		int lower = FindLowerIndex(_axialCdf, target);
		double lo = 0.0, hi = 1.0;
		for (int i = 0; i < 32; i++)
		{
			double fraction = (lo + hi) * 0.5;
			double x = -1.0 + 2.0 * (lower + fraction) / AxialSteps;
			if (AxialCdfAt(x) < target) lo = fraction;
			else hi = fraction;
		}
		return -1.0 + 2.0 * (lower + (lo + hi) * 0.5) / AxialSteps;
	}

	private double AzimuthCdfAt(double x, double azimuthFraction)
	{
		double position = (x + 1.0) * 0.5 * AxialSteps;
		int lower = Math.Min((int)position, AxialSteps - 1);
		double fraction = position - lower;
		int rowA = lower * (AzimuthSteps + 1);
		int rowB = rowA + AzimuthSteps + 1;
		double azimuthPosition = azimuthFraction * AzimuthSteps;
		int azimuthIndex = Math.Min((int)azimuthPosition, AzimuthSteps - 1);
		double azimuthBlend = azimuthPosition - azimuthIndex;
		double cdfA = Lerp(_azimuthCdf[rowA + azimuthIndex], _azimuthCdf[rowA + azimuthIndex + 1], azimuthBlend);
		double cdfB = Lerp(_azimuthCdf[rowB + azimuthIndex], _azimuthCdf[rowB + azimuthIndex + 1], azimuthBlend);
		return Lerp(cdfA, cdfB, fraction);
	}

	private double InvertAzimuthCdf(double x, double target)
	{
		int lower = 0, upper = AzimuthSteps;
		while (upper - lower > 1)
		{
			int middle = (lower + upper) / 2;
			if (AzimuthCdfAt(x, (double)middle / AzimuthSteps) < target) lower = middle;
			else upper = middle;
		}

		double cdfLower = AzimuthCdfAt(x, (double)lower / AzimuthSteps);
		double cdfUpper = AzimuthCdfAt(x, (double)upper / AzimuthSteps);
		double fraction = (target - cdfLower) / (cdfUpper - cdfLower);
		return (lower + fraction) * (2.0 * Math.PI / AzimuthSteps);
	}

	private static double AzimuthFraction(double y, double z)
	{
		double azimuth = Math.Atan2(z, y) / (2.0 * Math.PI);
		return azimuth < 0.0 ? azimuth + 1.0 : azimuth;
	}

	private static int FindLowerIndex(double[] cdf, double target)
	{
		int lower = 0, upper = cdf.Length - 1;
		while (upper - lower > 1)
		{
			int middle = (lower + upper) / 2;
			if (cdf[middle] < target) lower = middle;
			else upper = middle;
		}
		return lower;
	}

	private static double Lerp(double a, double b, double fraction) => a + (b - a) * fraction;
	private static double Length(double3 vector) => Math.Sqrt(double3.Dot(vector, vector));
	private static double3 Unit(double3 vector) => vector / Length(vector);
}
