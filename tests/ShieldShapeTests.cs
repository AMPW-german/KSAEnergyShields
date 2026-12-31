using Brutal.Numerics;
using Xunit;

namespace KSAEnergyShields;

public sealed class ShieldShapeTests
{
	[Fact]
	public void OvalCanInterceptBeforeAnObstacleThatHidesTheSphere()
	{
		var sphere = new ShieldShape(new double3(1, 1, 1));
		var oval = new ShieldShape(new double3(2, 1, 1));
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
		var oval = new ShieldShape(new double3(2, 1, 1));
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
		var oval = new ShieldShape(new double3(3, 1, 1));
		double3 origin = new(-14, 0, 0);
		double3 along = new(1, 0, 0);

		Assert.False(oval.TryEntry(origin, along, 5, 20, out _, out _));
		Assert.True(oval.TryEntry(origin, along, 4, 20, out double distance, out _));
		Assert.Equal(2, distance, 12);
	}

	[Fact]
	public void FirstBoundaryFindsNearSurfaceOrExitAndHonoursReach()
	{
		var sphere = new ShieldShape(new double3(1, 1, 1));

		Assert.True(sphere.TryFirstBoundary(new double3(-5, 0, 0), new double3(1, 0, 0), 2, 10,
			out double entry, out double3 entryNormal));
		Assert.Equal(3, entry, 12);
		Assert.Equal(-1, entryNormal.X, 12);

		Assert.True(sphere.TryFirstBoundary(double3.Zero, new double3(1, 0, 0), 2, 10,
			out double exit, out double3 exitNormal));
		Assert.Equal(2, exit, 12);
		Assert.Equal(1, exitNormal.X, 12);
		Assert.False(sphere.TryFirstBoundary(new double3(-5, 0, 0), new double3(1, 0, 0), 2, 2.9,
			out _, out _));
	}

	[Fact]
	public void FirstBoundaryUsesTheEllipsoidStretchForAnInsideRay()
	{
		var oval = new ShieldShape(new double3(2, 1, 1));

		Assert.True(oval.TryFirstBoundary(double3.Zero, new double3(1, 0, 0), 2, 10,
			out double distance, out double3 normal));
		Assert.Equal(4, distance, 12);
		Assert.Equal(1, normal.X, 12);
	}

	[Fact]
	public void ProjectileSweepRemovesCraftDriftAtBothEndsOfTheSubstep()
	{
		var oval = new ShieldShape(new double3(2, 1, 1));
		var start = new double3(-616, 0, 0);
		var step = new double3(616, 0, 0);
		var carrier = new double3(29_800, 0, 0);

		Assert.True(oval.TrySweepEntry(start, step, carrier, -0.02, 0.02, 5,
		                              out double fraction, out double3 normal));
		Assert.Equal(0.5, fraction, 12);
		Assert.Equal(-1, normal.X, 12);
	}

	[Theory]
	[InlineData(1, 0.55)]
	[InlineData(2, -0.35)]
	[InlineData(4, 0.8)]
	public void PatchCoordinatesPreserveTheSurfaceAreaOfAnAxialBand(double stretch, double x)
	{
		var shape = new ShieldShape(new double3(stretch, 1, 1));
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
		var shape = new ShieldShape(new double3(stretch, 1, 1));
		double3 parameter = new(x, Math.Sqrt(1 - x * x), 0);

		double3 mapped = shape.ParameterFromEqualArea(shape.EqualAreaDirection(parameter));

		Assert.Equal(parameter.X, mapped.X, 11);
		Assert.Equal(parameter.Y, mapped.Y, 11);
	}

	[Theory]
	[InlineData(2.1, 0.8, 1.4, 0.37, 1.23)]
	[InlineData(0.7, 1.8, 2.4, -0.42, 4.1)]
	public void TriaxialPatchCoordinatesFollowAxialAndAzimuthalSurfaceArea(
		double stretchX, double stretchY, double stretchZ, double x, double azimuth)
	{
		var shape = new ShieldShape(new double3(stretchX, stretchY, stretchZ));
		double radial = Math.Sqrt(1 - x * x);
		double3 parameter = new(x, radial * Math.Cos(azimuth), radial * Math.Sin(azimuth));

		double3 mapped = shape.EqualAreaDirection(parameter);
		double expectedX = 2.0 * AxialAreaFraction(x, stretchX, stretchY, stretchZ) - 1.0;
		double expectedAzimuth = AzimuthAreaFraction(x, azimuth, stretchX, stretchY, stretchZ);

		Assert.Equal(expectedX, mapped.X, 4);
		Assert.Equal(expectedAzimuth, AzimuthFraction(mapped.Y, mapped.Z), 4);
		Assert.Equal(1, double3.Dot(mapped, mapped), 12);
	}

	[Theory]
	[InlineData(2.1, 0.8, 1.4, 0.37, 1.23)]
	[InlineData(0.7, 1.8, 2.4, -0.42, 4.1)]
	public void TriaxialEqualAreaMappingRoundTrips(
		double stretchX, double stretchY, double stretchZ, double x, double azimuth)
	{
		var shape = new ShieldShape(new double3(stretchX, stretchY, stretchZ));
		double radial = Math.Sqrt(1 - x * x);
		double3 parameter = new(x, radial * Math.Cos(azimuth), radial * Math.Sin(azimuth));

		double3 mapped = shape.ParameterFromEqualArea(shape.EqualAreaDirection(parameter));

		Assert.Equal(parameter.X, mapped.X, 10);
		Assert.Equal(parameter.Y, mapped.Y, 10);
		Assert.Equal(parameter.Z, mapped.Z, 10);
	}

	[Fact]
	public void EqualAreaMappingIsIdentityForUniformScaling()
	{
		var shape = new ShieldShape(new double3(2.0, 2.0, 2.0));
		double3 direction = new(0.3, -0.4, Math.Sqrt(0.75));

		Assert.Equal(direction, shape.EqualAreaDirection(direction));
		Assert.Equal(direction, shape.ParameterFromEqualArea(direction));
	}

	[Theory]
	[InlineData(1, 1, 1, 1, 10, Math.PI * 100)]
	[InlineData(2, 1, 1, 1, 10, Math.PI * 100)]
	[InlineData(1, 2, 3, 0, 10, Math.PI * 300)]
	public void ProjectedAreaMatchesTheEllipsoidCrossSection(
		double stretchX, double stretchY, double stretchZ, double directionX, double radius, double expected)
	{
		var shape = new ShieldShape(new double3(stretchX, stretchY, stretchZ));

		Assert.Equal(expected, shape.ProjectedArea(new double3(directionX, Math.Sqrt(1.0 - directionX * directionX), 0.0), radius), 9);
	}

	[Theory]
	[InlineData(1, 32, 64, 0.5)]
	[InlineData(64, 32, 1, 0.5)]
	[InlineData(1, 32, 64, 0.2)]
	[InlineData(64, 1, 32, 0.8)]
	public void RoundStampCoversApproximatelyTheRequestedAreaOnThinShields(double x, double y, double z, double fraction)
	{
		var shape = new ShieldShape(new double3(x, y, z));
		double3 hit = shape.EqualAreaDirection(new double3(0.6, 0.8 * Math.Cos(0.7), 0.8 * Math.Sin(0.7)));
		ShieldShape.PatchStamp stamp = shape.GetPatchStamp(hit, 100.0 * fraction);
		double total = 0.0, covered = 0.0;
		const int rows = 320, columns = 512;
		for (int i = 0; i < rows; i++)
		{
			double axial = 2.0 * (i + 0.5) / rows - 1.0;
			double radial = Math.Sqrt(1.0 - axial * axial);
			for (int j = 0; j < columns; j++)
			{
				double azimuth = Math.Tau * (j + 0.5) / columns;
				double area = SurfaceDensity(axial, azimuth, x, y, z);
				total += area;
				double3 parameter = new(axial, radial * Math.Cos(azimuth), radial * Math.Sin(azimuth));
				if (shape.StampDistanceSquared(stamp.Parameter, parameter) <= stamp.RadiusSquared)
					covered += area;
			}
		}

		Assert.InRange(covered / total, fraction - 0.008, fraction + 0.008);
	}

	[Fact]
	public void StampRadiusIsCircularInStretchedTextureCoordinates()
	{
		var shape = new ShieldShape(new double3(1, 32, 64));
		double3 centre = new(1, 0, 0);
		double radiusSquared = shape.GetPatchStamp(centre, 50.0).RadiusSquared;
		double radius = Math.Sqrt(radiusSquared);
		for (int i = 0; i < 16; i++)
		{
			double angle = Math.Tau * i / 16;
			double3 tangent = shape.Unstretch(new double3(0, radius * Math.Cos(angle), radius * Math.Sin(angle)));
			double square = double3.Dot(tangent, tangent);
			double3 rim = ((1.0 - square) * centre + 2.0 * tangent) / (1.0 + square);
			Assert.InRange(shape.StampDistanceSquared(centre, rim) / radiusSquared, 1.0 - 1e-10, 1.0 + 1e-10);
		}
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

	private static double AxialAreaFraction(double x, double stretchX, double stretchY, double stretchZ)
		=> IntegrateArea(-1.0, x, stretchX, stretchY, stretchZ)
		   / IntegrateArea(-1.0, 1.0, stretchX, stretchY, stretchZ);

	private static double AzimuthAreaFraction(double x, double azimuth, double stretchX, double stretchY, double stretchZ)
		=> IntegrateAzimuth(0.0, azimuth, x, stretchX, stretchY, stretchZ)
		   / IntegrateAzimuth(0.0, 2.0 * Math.PI, x, stretchX, stretchY, stretchZ);

	private static double IntegrateArea(double x0, double x1, double stretchX, double stretchY, double stretchZ)
	{
		const int xSlices = 384;
		const int azimuthSlices = 192;
		double xStep = (x1 - x0) / xSlices;
		double azimuthStep = 2.0 * Math.PI / azimuthSlices;
		double area = 0.0;
		for (int i = 0; i < xSlices; i++)
		{
			double x = x0 + (i + 0.5) * xStep;
			for (int j = 0; j < azimuthSlices; j++)
			{
				double azimuth = (j + 0.5) * azimuthStep;
				area += SurfaceDensity(x, azimuth, stretchX, stretchY, stretchZ);
			}
		}
		return area * xStep * azimuthStep;
	}

	private static double IntegrateAzimuth(
		double phi0, double phi1, double x, double stretchX, double stretchY, double stretchZ)
	{
		const int slices = 4096;
		double step = (phi1 - phi0) / slices;
		double area = 0.0;
		for (int i = 0; i < slices; i++)
			area += SurfaceDensity(x, phi0 + (i + 0.5) * step, stretchX, stretchY, stretchZ);
		return area * step;
	}

	private static double SurfaceDensity(double x, double azimuth, double stretchX, double stretchY, double stretchZ)
	{
		double radialSquared = 1.0 - x * x;
		double sin = Math.Sin(azimuth), cos = Math.Cos(azimuth);
		double xx = stretchX * stretchX, yy = stretchY * stretchY, zz = stretchZ * stretchZ;
		return Math.Sqrt(yy * zz * x * x + xx * radialSquared * (zz * cos * cos + yy * sin * sin));
	}

	private static double AzimuthFraction(double y, double z)
	{
		double fraction = Math.Atan2(z, y) / (2.0 * Math.PI);
		return fraction < 0.0 ? fraction + 1.0 : fraction;
	}
}
