using System.IO;
using System.Xml.Serialization;
using Brutal.Numerics;
using Xunit;

namespace KSAEnergyShields;

public class ShieldGeneratorTests
{
	[Fact]
	public void MeshlessPartDoesNotPreventAnIndependentLayerFromDrawingUpkeep()
	{
		var hull = new ShieldLayerLayout.Hull([
			(new double3(5, -1, -1), new double3(9, 1, 1)),
			(new double3(double.MaxValue), new double3(double.MinValue)),
		]);
		double3 axes = hull.Axes(new ShieldLayerAssignment());
		var ledger = new ShieldPowerInterval(1, [new(true, 800, 1000)], 1);
		double[] battery = [1000];
		ledger.Maintain([new([0], 2 * ShieldShape.SurfaceArea(axes), hull.Fits(axes))], battery.AsSpan(), Draw);

		Assert.Equal(new double3(7, 0, 0), hull.Centre);
		Assert.Equal(ShieldPowerInterval.Status.Online, ledger.Layers[0].Status);
		Assert.Equal(1000 - 8 * Math.PI * Math.Pow(Math.Sqrt(6) + 0.10, 2), battery[0], 8);
	}

	[Fact]
	public void DeferredLoadsShareTheSettledCapAndTheSameCircuitBalance()
	{
		var ledger = new ShieldPowerInterval(0.02, [new(true, 1000, 1), new(true, 1000, 1)], 2);
		double[] initial = [1000, 1000];
		ledger.Maintain([new([0, 1], 300, true), new([1], 150, true)], initial.AsSpan(), Draw);
		ledger.Absorb(0, 15, false, initial.AsSpan(), Draw, out _);

		var supply = new ShieldDeferredSupply([9], [[0], [0]]);
		Assert.Equal(7, ledger.Absorb(1, 7, true, supply.Stored.AsSpan(), supply.Reserve, out _), 8);
		Assert.Equal(2, ledger.Absorb(0, 999, false, supply.Stored.AsSpan(), supply.Reserve, out _), 8);
		Assert.Equal(9, supply.TotalOwed, 8);
		Assert.Equal(0, ledger.Absorb(0, 999, true, supply.Stored.AsSpan(), supply.Reserve, out _), 8);
	}

	[Fact]
	public void DeferredSettlementChargesTheNextBatteryOnlyOnceAndReportsShortfall()
	{
		var supply = new ShieldDeferredSupply([5, 3], [[0, 1], [1]]);
		Assert.Equal(6, supply.Reserve(supply.Stored.AsSpan(), 0, 6).Joules);
		Assert.Equal(2, supply.Reserve(supply.Stored.AsSpan(), 1, 5).Joules);
		double[] next = [4, 2];
		Assert.Equal((6d, 2d), supply.Settle(next.AsSpan(), Draw));
		Assert.Equal((0d, 0d), supply.Settle(next.AsSpan(), Draw));
		Assert.Equal(0, supply.TotalOwed);
		Assert.Equal(0, supply.Reserve(supply.Stored.AsSpan(), 0, 1).Joules);
	}

	[Fact]
	public void RadiationChargesOnlyDoseCoveredByThisIntervalAndStillReachingEachLayer()
	{
		double[] seen = new double[3];
		double transmission = ShieldRadiationBudget.LayeredTransmission(10, 6, 3, (layer, remaining) =>
		{
			seen[layer] = remaining;
			double joulesPerSievert = layer == 0 ? 2 : 4;
			return Math.Min(remaining, 8 / joulesPerSievert);
		});
		Assert.Equal(new[] { 6d, 2d, 0d }, seen);
		Assert.Equal(0.4, transmission, 8);
	}

	[Fact]
	public void RepeatedRadiationReadsDoNotPayAgainOrShieldEarlierDose()
	{
		var window = new ShieldRadiationWindow();
		Assert.Equal(0.5, window.Sample(2, 2, 1, (_, _) => 1));
		Assert.Equal(0.9, window.Sample(10, 2, 1, (_, _) => throw new InvalidOperationException()), 8);
		Assert.Equal(0.9, window.Sample(10, 4, 1, (_, _) => throw new InvalidOperationException()), 8);
		Assert.Equal(1, window.Sample(10, 0, 1, (_, _) => throw new InvalidOperationException()));
	}

	[Fact]
	public void UpkeepUsesSurfaceAreaAndScalesWithTheSquareOfSize()
	{
		Assert.Equal(402.12386, 2 * ShieldShape.SurfaceArea(new double3(4)), 5);
		var axes = new double3(2, 1, 1);
		double e = Math.Sqrt(0.75);
		double spheroidArea = 2 * Math.PI * (1 + 2 * Math.Asin(e) / e);
		Assert.InRange(ShieldShape.SurfaceArea(axes), spheroidArea * 0.99, spheroidArea * 1.01);
		Assert.Equal(9 * ShieldShape.SurfaceArea(axes), ShieldShape.SurfaceArea(axes * 3), 8);
	}

	[Fact]
	public void LayerOrderRejectsCrossingOnOneAxisEvenWhenAreaIsGreater()
	{
		var inner = new double3(2, 1, 1);
		var crossed = new double3(10, 0.9, 10);
		Assert.True(ShieldShape.SurfaceArea(crossed) > ShieldShape.SurfaceArea(inner));
		Assert.False(ShieldShape.Clears(crossed, inner, 0.10));
		Assert.False(ShieldShape.Clears(new double3(3, 1.05, 2), inner, 0.10));
		Assert.True(ShieldShape.Clears(new double3(3, 1.2, 2), inner, 0.10));
		Assert.False(ShieldShape.Clears(inner, new double3(3, 1.2, 2), 0.10));
	}

	[Fact]
	public void SavedGroupUsesItsProfileRatherThanTheRemainingMembersDefault()
	{
		var original = new ShieldLayerAssignment
		{
			Id = Guid.NewGuid(), Group = true, Order = 3, Size = 1.25, PatchAreaOverride = 17,
			GroupDefaults = new ShieldGeneratorProfile { HitAnimationId = "Owner.Effect", IdleWattsPerSquareMetre = 3 },
		};
		var serializer = new XmlSerializer(typeof(ShieldLayerAssignment));
		using var xml = new StringWriter();
		serializer.Serialize(xml, original);
		var loaded = Assert.IsType<ShieldLayerAssignment>(serializer.Deserialize(new StringReader(xml.ToString())));
		Assert.Equal(original.Id, loaded.Id);
		Assert.Equal(3, loaded.Order);
		Assert.Equal(1.25, loaded.Size);
		var memberDefaults = new ShieldGeneratorProfile { HitAnimationId = "Other.Effect", IdleWattsPerSquareMetre = 6 };
		var effective = loaded.EffectiveProfile(memberDefaults);
		Assert.Equal("Owner.Effect", effective.HitAnimationId);
		Assert.Equal(3, effective.IdleWattsPerSquareMetre);
		Assert.Equal(17, effective.PatchAreaPercent);
		Assert.Equal(5, (loaded with { PatchAreaOverride = -1 }).EffectiveProfile(memberDefaults).PatchAreaPercent);
	}

	[Fact]
	public void SharedUpkeepIsProportionalAndLoadUsesEachPaidMultiplier()
	{
		var power = new ShieldPowerInterval(1, [new(true, 800, 500), new(true, 6000, 1000)], 1);
		double[] supply = [2000, 20_000];
		power.Maintain([new([0, 1], 4000, true)], supply.AsSpan(), Draw);
		Assert.Equal(470.588235, power.Layers[0].Shares[0].Paid, 6);
		Assert.Equal(3529.411765, power.Layers[0].Shares[1].Paid, 6);
		double delivered = power.Absorb(0, 5_000_000, false, supply.AsSpan(), Draw, out double use);
		Assert.Equal(2_635_294.117647, delivered, 6);
		Assert.Equal(1, use, 10);
		Assert.Equal(800, power.Drawn(0), 8);
		Assert.Equal(6000, power.Drawn(1), 8);
	}

	[Fact]
	public void SharedAndIndependentSlotsUseOneLedgerEvenWhenAnUpkeepFails()
	{
		var power = new ShieldPowerInterval(1, [new(true, 1000, 1), new(true, 1000, 1)], 3);
		double[] supply = [1000, 1000];
		power.Maintain([new([0, 0, 1], 1200, true), new([0], 300, true), new([0], 200, true)], supply.AsSpan(), Draw);
		Assert.Equal(2, power.Layers[0].Shares.Length);
		Assert.Equal(ShieldPowerInterval.Status.Online, power.Layers[1].Status);
		Assert.Equal(ShieldPowerInterval.Status.InsufficientCapacity, power.Layers[2].Status);
		Assert.Equal(100, power.Absorb(1, 1000, false, supply.AsSpan(), Draw, out _));
		Assert.Equal(400, power.Absorb(0, 1000, false, supply.AsSpan(), Draw, out _));
		Assert.Equal(0, power.Absorb(2, 1000, false, supply.AsSpan(), Draw, out _));
		Assert.All(supply, joules => Assert.Equal(0, joules));
	}

	[Fact]
	public void BrownoutReportsPartialDrawAndOffOrLostMemberDoesNotPay()
	{
		var power = new ShieldPowerInterval(1, [new(false, 800, 1), new(true, 1200, 1)], 2);
		double[] supply = [100, 50];
		power.Maintain([new([0], 100, true), new([0, 1], 100, true)], supply.AsSpan(), Draw);
		Assert.Equal(ShieldPowerInterval.Status.Off, power.Layers[0].Status);
		Assert.Equal(ShieldPowerInterval.Status.Brownout, power.Layers[1].Status);
		Assert.Equal(50, power.Layers[1].Maintenance);
		Assert.Equal(100, power.Layers[1].Shares[0].Requested);
		Assert.Equal(100, supply[0]);
		Assert.Equal(0, power.Absorb(1, 20, false, supply.AsSpan(), Draw, out _));
	}

	[Fact]
	public void LoadRedistributesAfterOneCircuitRunsOutWithoutAveragingMultipliers()
	{
		var power = new ShieldPowerInterval(1, [new(true, 300, 2), new(true, 300, 1)], 1);
		double[] supply = [70, 300];
		power.Maintain([new([0, 1], 100, true)], supply.AsSpan(), Draw);
		Assert.Equal(200, power.Absorb(0, 200, false, supply.AsSpan(), Draw, out _), 8);
		Assert.Equal(70, power.Drawn(0), 8);
		Assert.Equal(210, power.Drawn(1), 8);
	}

	[Fact]
	public void GroupStaysOnlineWithOneMemberOnlyIfItsCapacityExceedsUpkeep()
	{
		var power = new ShieldPowerInterval(1, [new(false, 100, 1), new(true, 300, 1)], 2);
		double[] supply = [100, 500];
		power.Maintain([new([0, 1], 300, true), new([0, 1], 250, true)], supply.AsSpan(), Draw);
		Assert.Equal(ShieldPowerInterval.Status.InsufficientCapacity, power.Layers[0].Status);
		Assert.Equal(ShieldPowerInterval.Status.Online, power.Layers[1].Status);
		Assert.Equal(250, power.Drawn(1));
		Assert.Equal(0, power.Drawn(0));
	}

	[Theory]
	[InlineData(0.005, 2)]
	[InlineData(0.020, 8)]
	[InlineData(8, 8)]
	public void ImpulseAllowanceIsSharedAcrossContactsAndLayers(double dt, double expected)
	{
		var power = new ShieldPowerInterval(dt, [new(true, 800, 1)], 2);
		double[] supply = [20_000];
		power.Maintain([new([0], 200, true), new([0], 200, true)], supply.AsSpan(), Draw);
		double first = power.Absorb(0, expected * 0.5, true, supply.AsSpan(), Draw, out _);
		double second = power.Absorb(1, 20_000, true, supply.AsSpan(), Draw, out _);
		Assert.Equal(expected, first + second, 8);
		Assert.Equal(0, power.Absorb(0, 20_000, true, supply.AsSpan(), Draw, out _), 8);
		Assert.Equal(400 * dt - expected, power.Absorb(1, 20_000, false, supply.AsSpan(), Draw, out _), 8);
	}

	[Fact]
	public void IdleHeadroomDoesNotBankAndContinuousDrawIsInvariantUnderSplit()
	{
		double Run(double dt, int steps)
		{
			double[] supply = [2000];
			for (int i = 0; i <= steps; i++)
			{
				var power = new ShieldPowerInterval(dt, [new(true, 800, 2)], 1);
				power.Maintain([new([0], 400, true)], supply.AsSpan(), Draw);
				if (i != 0) Assert.Equal(800 * dt,
					power.Absorb(0, 50_000, false, supply.AsSpan(), Draw, out _), 8);
			}
			return 2000 - supply[0] - 400 * dt;
		}
		Assert.Equal(800, Run(1, 1), 8);
		Assert.Equal(Run(1, 1), Run(0.125, 8), 8);
	}

	[Fact]
	public void ProductionCurveAcceptsStartAlphaAndRejectsInvalidPoints()
	{
		const string xml = """
			<ShieldGeneratorProfile HitAnimationId="KSAEnergyShields.Default">
				<HitColorCurve><Point X="0" A="0.4" /><Point X="0.5" A="1" /><Point X="1" A="0" /></HitColorCurve>
			</ShieldGeneratorProfile>
			""";
		var serializer = new XmlSerializer(typeof(ShieldGeneratorProfile));
		var profile = Assert.IsType<ShieldGeneratorProfile>(serializer.Deserialize(new StringReader(xml)));
		profile.Validate();
		Assert.Equal(0.4f, profile.Hit(0).W, 6);
		Assert.Equal(0.7f, profile.Hit(0.25).W, 6);
		Assert.Equal(0.30f, profile.Main(1).W, 6);
		Assert.Equal(2, profile.IdleWattsPerSquareMetre);
		profile.HitColorCurve![1].X = 0;
		Assert.Throws<InvalidOperationException>(profile.Validate);
		profile.HitColorCurve[1].X = 0.5f;
		profile.HitColorCurve[0].B = float.NaN;
		Assert.Throws<InvalidOperationException>(profile.Validate);
	}

	private static ShieldPowerInterval.Payment Draw(Span<double> supply, int index, double requested)
	{
		double paid = Math.Min(supply[index], requested);
		supply[index] -= paid;
		return new ShieldPowerInterval.Payment(paid, paid == requested);
	}
}
