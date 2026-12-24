using Brutal.Numerics;

namespace KSAEnergyShields;

internal static class SphereEntry
{
	internal static bool TryFind(double3 fromCentre, double3 unitDirection, double radius, double reach,
	                             out double distance, out double3 outwardNormal)
	{
		distance = default;
		outwardNormal = default;

		double axisDistance = -double3.Dot(fromCentre, unitDirection);
		if (axisDistance <= 0.0) return false;

		// In the plane of closest approach, the offset remains small even for a long-range beam.
		double3 perpendicular = fromCentre + unitDirection * axisDistance;
		double halfChordSquared = radius * radius - double3.Dot(perpendicular, perpendicular);
		if (!(halfChordSquared > 0.0)) return false;

		double halfChord = Math.Sqrt(halfChordSquared);
		double entry = axisDistance - halfChord;
		if (!(entry >= 0.0 && entry < reach)) return false;

		distance = entry;
		outwardNormal = (perpendicular - unitDirection * halfChord) / radius;
		return true;
	}
}
