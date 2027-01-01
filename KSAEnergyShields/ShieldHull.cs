using System.Collections.Generic;
using Brutal.Numerics;

namespace KSAEnergyShields;

internal static partial class ShieldLayerLayout
{
	internal const double Clearance = 0.10;

	internal sealed class Hull
	{
		private readonly List<double3> _extents = [];
		internal double3 Centre { get; }
		internal double Radius { get; }
		internal bool HasExterior => _extents.Count != 0;

		internal Hull(List<(double3 Min, double3 Max)> boxes)
		{
			// KSA returns reversed extrema for parts with no render mesh.
			boxes.RemoveAll(b => !Valid(b.Min.X, b.Max.X) || !Valid(b.Min.Y, b.Max.Y) || !Valid(b.Min.Z, b.Max.Z));
			double3 low = new(double.PositiveInfinity), high = new(double.NegativeInfinity);
			foreach (var (min, max) in boxes)
			{
				low = double3.Min(low, min);
				high = double3.Max(high, max);
			}
			Centre = boxes.Count > 0 ? (low + high) * 0.5 : double3.Zero;
			double radius = 0;
			foreach (var (min, max) in boxes)
			{
				var extent = double3.Max(double3.Abs(min - Centre), double3.Abs(max - Centre));
				_extents.Add(extent);
				radius = Math.Max(radius, Length(extent));
			}
			Radius = radius + Clearance;
		}

		internal double3 Axes(ShieldLayerAssignment a) => new double3(a.X, a.Y, a.Z) * (Radius * a.Size);

		internal bool Fits(double3 axes)
		{
			if (!HasExterior || !(axes.X > Clearance && axes.Y > Clearance && axes.Z > Clearance)
			    || !double.IsFinite(axes.X + axes.Y + axes.Z)) return false;
			foreach (double3 e in _extents)
				if (Length(new double3(e.X / (axes.X - Clearance), e.Y / (axes.Y - Clearance),
					e.Z / (axes.Z - Clearance))) > 1 + 1e-12) return false;
			return true;
		}

		private static double Length(double3 x) => Math.Sqrt(double3.Dot(x, x));
		private static bool Valid(double min, double max) => double.IsFinite(min) && double.IsFinite(max) && min <= max;
	}
}
