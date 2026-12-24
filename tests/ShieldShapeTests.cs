using Brutal.Numerics;
using Xunit;

namespace KSAEnergyShields;

public sealed class ShieldShapeTests
{
	[Fact]
	public void OvalCanInterceptBeforeAnObstacleThatHidesTheSphere()
	{
		var sphere = new ShieldShape(1);
		var oval = new ShieldShape(2);
		double3 origin = new(-20, 0, 0);
		double3 along = new(1, 0, 0);

		Assert.False(sphere.TryEntry(origin, along, 5, 12, out _, out _));
		Assert.True(oval.TryEntry(origin, along, 5, 12, out double distance, out double3 normal));
		Assert.Equal(10, distance, 12);
		Assert.Equal(-1, normal.X, 12);
		Assert.False(oval.TryEntry(origin, along, 5, 9, out _, out _));
	}

	[Fact]
	public void OffAxisOvalHitHasTheCorrectNormalAndMarkerPosition()
	{
		var oval = new ShieldShape(2);
		double3 origin = new(6, -20, 0);
		double3 along = new(0, 1, 0);

		Assert.True(oval.TryEntry(origin, along, 5, 30, out double distance, out double3 normal));
		Assert.Equal(16, distance, 12);
		Assert.Equal(-3.0 / 8.0, normal.X / normal.Y, 12);
		double3 marker = oval.Stretch(oval.ParameterFromNormal(normal) * 5);
		Assert.Equal(6, marker.X, 12);
		Assert.Equal(-4, marker.Y, 12);
	}

	[Fact]
	public void NestedOvalStillReportsAnInnerEntryWhenTheRayStartsBetweenLayers()
	{
		var oval = new ShieldShape(3);
		double3 origin = new(-14, 0, 0);
		double3 along = new(1, 0, 0);

		Assert.False(oval.TryEntry(origin, along, 5, 20, out _, out _));
		Assert.True(oval.TryEntry(origin, along, 4, 20, out double distance, out _));
		Assert.Equal(2, distance, 12);
	}

	[Theory]
	[InlineData(1, 0.55)]
	[InlineData(2, -0.35)]
	[InlineData(4, 0.8)]
	public void PatchCoordinatesPreserveTheSurfaceAreaOfAnAxialBand(double stretch, double x)
	{
		var shape = new ShieldShape(stretch);
		double3 mapped = shape.EqualAreaDirection(new double3(x, Math.Sqrt(1 - x * x), 0));

		Assert.Equal(BandArea(x, stretch) / BandArea(1.0, stretch), mapped.X, 7);
		Assert.Equal(1, double3.Dot(mapped, mapped), 12);
	}

	[Theory]
	[InlineData(1, -0.73)]
	[InlineData(2, 0.2)]
	[InlineData(4, 0.91)]
	public void EqualAreaDirectionMapsBackToTheSameSurfacePoint(double stretch, double x)
	{
		var shape = new ShieldShape(stretch);
		double3 parameter = new(x, Math.Sqrt(1 - x * x), 0);

		double3 mapped = shape.ParameterFromEqualArea(shape.EqualAreaDirection(parameter));

		Assert.Equal(parameter.X, mapped.X, 11);
		Assert.Equal(parameter.Y, mapped.Y, 11);
	}

	private static double BandArea(double x, double stretch)
	{
		const int slices = 10_000;
		double area = 0.0;
		for (int i = 0; i < slices; i++)
		{
			// Integrate the surface of revolution from the equator, independently of the area map.
			double axial = x * (i + 0.5) / slices;
			double radius = Math.Sqrt(1 - axial * axial);
			double axialSlope = -axial / radius;
			area += radius * Math.Sqrt(stretch * stretch + axialSlope * axialSlope);
		}
		return area * x / slices;
	}
}
