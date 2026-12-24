using Brutal.Numerics;
using Xunit;

namespace KSAEnergyShields;

public sealed class SphereEntryTests
{
	private static readonly double3 Forward = new(1, 0, 0);

	[Fact]
	public void OffCentreBeamFindsEntryPointAndOutwardNormal()
	{
		Assert.True(SphereEntry.TryFind(new double3(-1_000_000, 3, 0), Forward, 5, 1_000_000,
		                                out double distance, out double3 normal));
		Assert.Equal(999_996, distance);
		Assert.Equal(-0.8, normal.X, 12);
		Assert.Equal(0.6, normal.Y, 12);
	}

	[Theory]
	[InlineData(-10, 5, 20)] // Tangent, not an entry.
	[InlineData(-10, 6, 20)]
	[InlineData(-10, 0, 5)] // A hull, cloud, or terrain at this distance takes priority.
	[InlineData(-10, 0, 4)]
	[InlineData(-4, 0, 20)] // Starts inside; its exit is not a hit.
	[InlineData(10, 0, 20)]
	public void BeamDoesNotHitWithoutAnEntryBeforeItsEndpoint(double x, double y, double reach)
	{
		Assert.False(SphereEntry.TryFind(new double3(x, y, 0), Forward, 5, reach, out _, out _));
	}
}
