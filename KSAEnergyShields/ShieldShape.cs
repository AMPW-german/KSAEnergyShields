using Brutal.Numerics;

namespace KSAEnergyShields;

internal sealed class ShieldShape
{
	private readonly double _eccentricity;
	private readonly double _poleArea;

	internal ShieldShape(double stretchX)
	{
		StretchX = stretchX;
		_eccentricity = Math.Sqrt(1.0 - 1.0 / (stretchX * stretchX));
		_poleArea = AxialArea(1.0);
	}

	internal double StretchX { get; }

	internal double3 Stretch(double3 point) => new(point.X * StretchX, point.Y, point.Z);
	internal double3 SurfacePoint(double3 parameter, double radius) => Stretch(parameter * radius);
	private double3 Unstretch(double3 point) => new(point.X / StretchX, point.Y, point.Z);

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

	internal double3 ParameterFromNormal(double3 normal) => Unit(Stretch(normal));
	internal double3 NormalFromParameter(double3 parameter) => Unit(Unstretch(parameter));

	internal double3 ParameterFromEqualArea(double3 direction)
	{
		if (StretchX == 1.0) return direction;
		if (direction.Y == 0.0 && direction.Z == 0.0)
			return new double3(Math.CopySign(1.0, direction.X), 0, 0);

		double target = Math.Clamp(direction.X, -1.0, 1.0) * _poleArea;
		double lo = -1.0, hi = 1.0;
		for (int i = 0; i < 52; i++)
		{
			double mid = (lo + hi) * 0.5;
			if (AxialArea(mid) < target) lo = mid;
			else hi = mid;
		}

		double x = (lo + hi) * 0.5;
		double transverse = Math.Sqrt(direction.Y * direction.Y + direction.Z * direction.Z);
		double radial = Math.Sqrt(1.0 - x * x);
		return new double3(x, direction.Y * radial / transverse, direction.Z * radial / transverse);
	}

	internal double3 EqualAreaDirection(double3 parameter)
	{
		if (StretchX == 1.0) return parameter;
		double transverseSquared = parameter.Y * parameter.Y + parameter.Z * parameter.Z;
		if (transverseSquared == 0.0) return new double3(Math.CopySign(1.0, parameter.X), 0, 0);

		// Preserve azimuth; remap axial latitude by the fraction of surface between axial bands.
		double x = Math.Clamp(AxialArea(Math.Clamp(parameter.X, -1.0, 1.0)) / _poleArea, -1.0, 1.0);
		double transverseScale = Math.Sqrt((1.0 - x * x) / transverseSquared);
		return new double3(x, parameter.Y * transverseScale, parameter.Z * transverseScale);
	}

	private double AxialArea(double x)
	{
		if (_eccentricity == 0.0) return x;
		double eX = _eccentricity * x;
		return 0.5 * (x * Math.Sqrt(1.0 - eX * eX) + Math.Asin(eX) / _eccentricity);
	}

	private static double Length(double3 vector) => Math.Sqrt(double3.Dot(vector, vector));
	private static double3 Unit(double3 vector) => vector / Length(vector);
}
