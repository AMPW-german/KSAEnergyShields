using System.Linq;
using System.Xml.Serialization;
using Core;
using KSA;

namespace KSAEnergyShields;

public sealed class ShieldGenerator : ModuleStateful<ShieldGenerator, EmptyStruct, EmptyStruct, EmptyStruct>, IFlowManagerHost
{
	[XmlType(TypeName = "ShieldGenerator")]
	public sealed class Template : TemplateDataBase
	{
		[XmlAttribute] public string HitAnimationId { get => Profile.HitAnimationId; set => Profile.HitAnimationId = value; }
		[XmlAttribute] public double IdleWattsPerSquareMetre { get => Profile.IdleWattsPerSquareMetre; set => Profile.IdleWattsPerSquareMetre = value; }
		[XmlAttribute] public double RadiationMegajoulesPerSecondPerSievert { get => Profile.RadiationMegajoulesPerSecondPerSievert; set => Profile.RadiationMegajoulesPerSecondPerSievert = value; }
		[XmlAttribute] public double PatchRecoveryDelaySeconds { get => Profile.PatchRecoveryDelaySeconds; set => Profile.PatchRecoveryDelaySeconds = value; }
		[XmlAttribute] public double HardeningDelaySeconds { get => Profile.HardeningDelaySeconds; set => Profile.HardeningDelaySeconds = value; }
		[XmlAttribute] public double HardeningRampSeconds { get => Profile.HardeningRampSeconds; set => Profile.HardeningRampSeconds = value; }
		[XmlAttribute] public double PatchDamageMultiplier { get => Profile.PatchDamageMultiplier; set => Profile.PatchDamageMultiplier = value; }
		[XmlAttribute] public double PatchAreaPercent { get => Profile.PatchAreaPercent; set => Profile.PatchAreaPercent = value; }
		[XmlAttribute] public double DynamicPressureAbsorptionPercent { get => Profile.DynamicPressureAbsorptionPercent; set => Profile.DynamicPressureAbsorptionPercent = value; }
		[XmlArrayItem("Point")] public ShieldCurvePoint[]? MainColorCurve { get => Profile.MainColorCurve; set => Profile.MainColorCurve = value; }
		[XmlArrayItem("Point")] public ShieldCurvePoint[]? HitColorCurve { get => Profile.HitColorCurve; set => Profile.HitColorCurve = value; }
		[XmlAttribute] public int BubbleCount { get; set; } = 1;
		[XmlElement] public PowerReference MaxPower = new(0);
		[XmlAttribute] public double ElectricToShieldMultiplier { get; set; } = 1000;

		internal ShieldGeneratorProfile Profile { get; } = new();

		public override void OnDataLoad(Mod mod)
		{
			MaxPower.OnDataLoad(mod);
			Validate();
		}

		internal void Validate()
		{
			ShieldGeneratorProfile.Check(BubbleCount, 1, int.MaxValue, nameof(BubbleCount));
			ShieldGeneratorProfile.Check((double)MaxPower, float.Epsilon, float.MaxValue, nameof(MaxPower));
			ShieldGeneratorProfile.Check(ElectricToShieldMultiplier, double.Epsilon, double.MaxValue, nameof(ElectricToShieldMultiplier));
			Profile.Validate();
		}
	}

	[XmlType(TypeName = "ShieldGeneratorData")]
	public sealed class SaveData : SaveDataBase
	{
		[XmlAttribute] public bool Enabled { get; set; }
		[XmlElement("Slot")] public ShieldLayerAssignment[] Slots { get; set; } = [];
		public override void OnDataLoad(Mod mod) { }
	}

	private ShieldGenerator(Part part, Template template) : base(template.Key)
	{
		Defaults = template.Profile;
		Watts = (double)template.MaxPower;
		Multiplier = template.ElectricToShieldMultiplier;
		Slots = Enumerable.Range(0, template.BubbleCount).Select(_ => new ShieldLayerAssignment()).ToArray();
		PowerManager = new PowerManager(part);
	}

	internal bool Enabled;
	internal ShieldLayerAssignment[] Slots { get; }
	internal ShieldGeneratorProfile Defaults { get; }
	internal double Watts { get; }
	internal double Multiplier { get; }
	public PowerManager PowerManager { get; private set; }

	internal static void Create(Part part, PartTemplate template)
	{
		foreach (Template definition in template.Components.OfType<Template>())
		{
			definition.Validate();
			part.Modules.Add(new ShieldGenerator(part, definition) { Parent = part });
		}
	}

	public override void CreateStates(out EmptyStruct state, out EmptyStruct fxState) => state = fxState = default;

	public override SaveDataBase GetSaveData(ref uint localRunningId, ModuleStateList states)
	{
		lock (PoweredShields.SettingsGate)
		{
			if (Slots.Any(s => s.Id == Guid.Empty) && Parent.FullPart.Tree is { } tree)
				ShieldLayerLayout.Build(tree.Modules.Get<ShieldGenerator>().ToArray(), ShieldLayerLayout.FitHull(tree));
			return new SaveData { LocalInstanceId = localRunningId++, InstanceOf = TemplateId, Enabled = Enabled, Slots = [.. Slots] };
		}
	}

	public override void ApplySaveData(SaveDataBase saveDataBase, ModuleStateList states)
	{
		var data = (SaveData)saveDataBase;
		lock (PoweredShields.SettingsGate)
		{
			Enabled = data.Enabled;
			for (int i = 0; i < Slots.Length; i++)
			{
				var slot = i < data.Slots.Length && data.Slots[i] is { } restored ? restored : new ShieldLayerAssignment();
				slot.EffectiveProfile(Defaults).Validate();
				slot.GroupDefaults?.Validate();
				Slots[i] = slot;
			}
		}
	}

	public void RecreateManager(PartTree tree)
	{
		bool show = PowerManager.ShowFlow;
		PowerManager.Dispose();
		PowerManager = new PowerManager(Parent) { ShowFlow = show };
	}

	public void OnDrawUi(IViewport viewport, ref readonly Brutal.Numerics.double4x4 matrix)
		=> PowerManager.OnDrawUi(viewport, in matrix);
}
