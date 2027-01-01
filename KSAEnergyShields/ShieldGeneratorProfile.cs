using System.Linq;
using System.Xml.Serialization;
using Brutal.Numerics;

namespace KSAEnergyShields;

public sealed record ShieldGeneratorProfile
{
	public const string DefaultAnimation = "KSAEnergyShields.Default";
	[XmlAttribute] public string HitAnimationId { get; set; } = "";
	[XmlAttribute] public double IdleWattsPerSquareMetre { get; set; } = 2;
	[XmlAttribute] public double RadiationMegajoulesPerSecondPerSievert { get; set; } = 1;
	[XmlAttribute] public double PatchRecoveryDelaySeconds { get; set; } = 2;
	[XmlAttribute] public double HardeningDelaySeconds { get; set; } = 0.5;
	[XmlAttribute] public double HardeningRampSeconds { get; set; } = 0.5;
	[XmlAttribute] public double PatchDamageMultiplier { get; set; } = 0.75;
	[XmlAttribute] public double PatchAreaPercent { get; set; } = 5;
	[XmlAttribute] public double DynamicPressureAbsorptionPercent { get; set; }
	[XmlArrayItem("Point")] public ShieldCurvePoint[]? MainColorCurve { get; set; }
	[XmlArrayItem("Point")] public ShieldCurvePoint[]? HitColorCurve { get; set; }

	internal void Validate()
	{
		if (string.IsNullOrWhiteSpace(HitAnimationId)) throw new InvalidOperationException("ShieldGenerator requires HitAnimationId.");
		Check(IdleWattsPerSquareMetre, double.Epsilon, double.MaxValue, nameof(IdleWattsPerSquareMetre));
		Check(RadiationMegajoulesPerSecondPerSievert, double.Epsilon, double.MaxValue, nameof(RadiationMegajoulesPerSecondPerSievert));
		Check(PatchRecoveryDelaySeconds, 0, double.MaxValue, nameof(PatchRecoveryDelaySeconds));
		Check(HardeningDelaySeconds, 0, double.MaxValue, nameof(HardeningDelaySeconds));
		Check(HardeningRampSeconds, 0, double.MaxValue, nameof(HardeningRampSeconds));
		Check(PatchDamageMultiplier, double.Epsilon, 1, nameof(PatchDamageMultiplier));
		Check(PatchAreaPercent, 1, 100, nameof(PatchAreaPercent));
		Check(DynamicPressureAbsorptionPercent, 0, 100, nameof(DynamicPressureAbsorptionPercent));
		ValidateCurve(MainColorCurve, nameof(MainColorCurve));
		ValidateCurve(HitColorCurve, nameof(HitColorCurve));
	}

	internal float4 Main(double value) => Sample(MainColorCurve ?? MainDefault, value);
	internal float4 Hit(double value) => Sample(HitColorCurve ?? HitDefault, value);

	internal static void Check(double value, double min, double max, string name)
	{
		if (!double.IsFinite(value) || value < min || value > max)
			throw new InvalidOperationException($"Invalid ShieldGenerator {name}: {value}.");
	}

	private static readonly ShieldCurvePoint[] MainDefault =
	[
		new() { X = 0, R = 0.08f, G = 0.45f, B = 1 },
		new() { X = 1, R = 0.08f, G = 0.45f, B = 1, A = 0.30f },
	];
	private static readonly ShieldCurvePoint[] HitDefault =
	[
		new() { X = 0, R = 1, G = 0.42f, B = 0.08f },
		new() { X = 0.90f, R = 1, G = 0.42f, B = 0.08f, A = 1 },
		new() { X = 1, R = 1, G = 0.42f, B = 0.08f },
	];

	private static void ValidateCurve(ShieldCurvePoint[]? points, string name)
	{
		if (points is null) return;
		if (points.Length < 2 || points[0].X != 0 || points[^1].X != 1
		    || points.Where((point, i) => i > 0 && !(point.X > points[i - 1].X)).Any())
			throw new InvalidOperationException($"ShieldGenerator {name} needs strictly ascending points from 0 to 1.");
		foreach (ShieldCurvePoint point in points)
			foreach (float channel in new[] { point.R, point.G, point.B, point.A })
				Check(channel, 0, 1, name);
	}

	private static float4 Sample(ShieldCurvePoint[] points, double input)
	{
		float x = double.IsFinite(input) ? (float)Math.Clamp(input, 0, 1) : 0;
		for (int i = 1; i < points.Length; i++)
			if (x <= points[i].X)
			{
				ShieldCurvePoint a = points[i - 1], b = points[i];
				float t = (x - a.X) / (b.X - a.X);
				return a.Colour * (1 - t) + b.Colour * t;
			}
		return points[^1].Colour;
	}
}

public sealed class ShieldCurvePoint
{
	[XmlAttribute] public float X { get; set; }
	[XmlAttribute] public float R { get; set; }
	[XmlAttribute] public float G { get; set; }
	[XmlAttribute] public float B { get; set; }
	[XmlAttribute] public float A { get; set; }
	internal float4 Colour => new(R, G, B, A);
}

public sealed record ShieldLayerAssignment
{
	[XmlAttribute] public Guid Id { get; set; }
	[XmlAttribute] public bool Group { get; set; }
	[XmlAttribute] public int Order { get; set; }
	[XmlAttribute] public long Revision { get; set; }
	[XmlAttribute] public Guid EditId { get; set; }
	[XmlAttribute] public double Size { get; set; } = 1;
	[XmlAttribute] public double X { get; set; } = 1;
	[XmlAttribute] public double Y { get; set; } = 1;
	[XmlAttribute] public double Z { get; set; } = 1;
	public ShieldGeneratorProfile? GroupDefaults { get; set; }
	[XmlAttribute] public double PatchAreaOverride { get; set; } = -1;
	[XmlAttribute] public double PressureOverride { get; set; } = -1;

	internal bool ValidShape => Id != Guid.Empty && double.IsFinite(Size) && Size > 0
		&& double.IsFinite(X) && X > 0 && double.IsFinite(Y) && Y > 0 && double.IsFinite(Z) && Z > 0;

	internal ShieldGeneratorProfile EffectiveProfile(ShieldGeneratorProfile defaults)
	{
		ShieldGeneratorProfile basis = GroupDefaults ?? defaults;
		return basis with
		{
			PatchAreaPercent = PatchAreaOverride < 0 ? basis.PatchAreaPercent : PatchAreaOverride,
			DynamicPressureAbsorptionPercent = PressureOverride < 0 ? basis.DynamicPressureAbsorptionPercent : PressureOverride,
		};
	}
}
