using Brutal.Numerics;
using Xunit;

namespace KSAEnergyShields;

public sealed class ShieldColorCurveTests
{
	[Fact]
	public void SamplesInterpolateAllChannelsOnBothSidesOfAKnot()
	{
		var curve = new ShieldColorCurve(new(0f, new float4(1f, 0f, 0f, 0f)),
			new(0.25f, new float4(0f, 1f, 0f, 1f)), new(1f, new float4(0f, 0f, 1f, 0.5f)));

		Assert.Equal(new float4(0.5f, 0.5f, 0f, 0.5f), curve.Sample(0.125f));
		Assert.Equal(new float4(0f, 1f, 0f, 1f), curve.Sample(0.25f));
		Assert.Equal(new float4(0f, 0.5f, 0.5f, 0.75f), curve.Sample(0.625f));
	}

	[Fact]
	public void NewPointPreservesTheCurveAndRemovingItRestoresTheSegmentCount()
	{
		ShieldColorCurve curve = ShieldColorCurve.CreateMain();
		float4 before = curve.Sample(0.75f);
		curve.AddPoint();

		Assert.Equal(3, curve.Points.Count);
		Assert.Equal(0.5f, curve.Points[1].Charge);
		Assert.Equal(before.W, curve.Sample(0.75f).W, 6);
		curve.Edit(1, 1f, new float4(0f, 1f, 0f, 1f));
		Assert.True(curve.Points[1].Charge < curve.Points[2].Charge);
		curve.RemovePoint(0);
		curve.RemovePoint(1);
		Assert.Equal(2, curve.Points.Count);
		Assert.Equal(before, curve.Sample(0.75f));
	}

	[Fact]
	public void AlphaWeightsOfHalfAndOneProduceOneThirdAndTwoThirdsOfTheColour()
	{
		float4 main = new(1f, 0f, 0f, 0.5f);
		float4 hit = new(0f, 0f, 1f, 1f);
		float4 result = ShieldColorCurve.Blend(main, hit);

		Assert.Equal(1f / 3f, result.X, 6);
		Assert.Equal(2f / 3f, result.Z, 6);
		Assert.Equal(1f, result.W);
		Assert.Equal(result, ShieldColorCurve.Blend(hit, main));
	}

	[Fact]
	public void PartialAlphasAddWithoutChangingTheNormalizedColorWeights()
	{
		float4 result = ShieldColorCurve.Blend(new float4(1f, 0f, 0f, 0.25f), new float4(0f, 0f, 1f, 0.5f));

		Assert.Equal(1f / 3f, result.X, 6);
		Assert.Equal(2f / 3f, result.Z, 6);
		Assert.Equal(0.75f, result.W);
	}

	[Fact]
	public void DefaultCurvesLeaveEmptyClearAndPeakAtTenPercent()
	{
		ShieldColorCurve main = ShieldColorCurve.CreateMain();
		ShieldColorCurve hit = ShieldColorCurve.CreateHit();

		Assert.Equal(default(float4), ShieldColorCurve.Blend(main.Sample(0f), hit.Sample(0f)));
		Assert.Equal(0.5f, hit.Sample(0.05f).W, 6);
		Assert.Equal(1f, hit.Sample(0.1f).W);
		Assert.Equal(0.5f, hit.Sample(0.55f).W, 6);
		Assert.Equal(main.Sample(1f), ShieldColorCurve.Blend(main.Sample(1f), hit.Sample(1f)));
		Assert.Equal(0.3f, main.Sample(1f).W);
	}

	[Fact]
	public void EditingEmptyColourCannotMakeItOpaque()
	{
		ShieldColorCurve curve = ShieldColorCurve.CreateMain();

		curve.Edit(0, 0f, new float4(1f, 0.5f, 0f, 1f));

		Assert.Equal(new float4(1f, 0.5f, 0f, 0f), curve.Sample(0f));
	}
}
