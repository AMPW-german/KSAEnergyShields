using System.Reflection;
using System.Linq;
using System.Xml.Serialization;
using HarmonyLib;
using KSA;

namespace KSAEnergyShields;

internal static class ShieldGeneratorHooks
{
	private const string Id = "ampw.ksaenergyshields.generators";
	private static Harmony? _harmony;

	internal static void Install()
	{
		_harmony = new Harmony(Id);
		Patch(AccessTools.Method(typeof(XmlHelper), nameof(XmlHelper.BuildAttributeOverrides)), nameof(RegisterXml));
		Patch(AccessTools.DeclaredMethod(typeof(ModLibrary).Assembly.GetType("KSA.GameContentTags", true), "Build"), nameof(RegisterContent));
		RegisterXml(XmlHelper.AttributeOverrides);
		Patch(AccessTools.Method(typeof(ModuleList), nameof(ModuleList.CreateModules)), nameof(CreateModules));
		Patch(AccessTools.Method(typeof(VehicleUpdateState), nameof(VehicleUpdateState.UpdateModules)), nameof(Update));
		_harmony.Patch(AccessTools.Method(typeof(PartTree), nameof(PartTree.UpdateFromTaskResults)),
			prefix: new HarmonyMethod(typeof(ShieldGeneratorHooks), nameof(BeforePartCommit)));
		Patch(AccessTools.Method(typeof(Universe), nameof(Universe.ApplyVehicleSolvers)), nameof(Settle));
		Patch(AccessTools.Method(typeof(Part), nameof(Part.DrawPartInfo)), nameof(Draw));
	}

	internal static void Remove()
	{
		_harmony?.UnpatchAll(Id);
		_harmony = null;
		PoweredShields.Clear();
	}

	private static void Patch(MethodInfo? target, string postfix) => _harmony!.Patch(
		target ?? throw new MissingMethodException(postfix), postfix: new HarmonyMethod(typeof(ShieldGeneratorHooks), postfix));

	private static void RegisterContent(ContentTagTable __result) => RegisterXml(__result.Overrides);

	internal static void RegisterXml(XmlAttributeOverrides __result)
	{
		const string Member = "Components";
		XmlAttributes? templates = __result[typeof(PartTemplate), Member];
		if (templates is null)
		{
			templates = new XmlAttributes { XmlArray = new XmlArrayAttribute(Member) };
			__result.Add(typeof(PartTemplate), Member, templates);
		}
		if (!templates.XmlArrayItems.Cast<XmlArrayItemAttribute>().Any(item => item.Type == typeof(ShieldGenerator.Template)))
			templates.XmlArrayItems.Add(new XmlArrayItemAttribute("ShieldGenerator", typeof(ShieldGenerator.Template)));

		XmlAttributes? saves = __result[typeof(PartInstance), Member];
		if (saves is null) __result.Add(typeof(PartInstance), Member, saves = new XmlAttributes());
		foreach (XmlElementAttribute item in saves.XmlElements)
			if (item.Type == typeof(ShieldGenerator.SaveData)) return;
		saves.XmlElements.Add(new XmlElementAttribute("ShieldGeneratorData", typeof(ShieldGenerator.SaveData)));
	}

	private static void CreateModules(Part part, PartTemplate template) => ShieldGenerator.Create(part, template);
	private static void Update(VehicleUpdateState __instance, SimStep step) => PoweredShields.Maintain(__instance, step);
	private static void BeforePartCommit(PartTree __instance, ref readonly VehicleUpdateData updateData)
		=> PoweredShields.PrepareDeferred(__instance, in updateData, Universe.GetNextSimStep());
	private static void Settle() => PoweredShields.Settle(Universe.GetElapsedTime().Nanoseconds);
	private static void Draw(Part __instance) => ShieldGeneratorUi.Draw(__instance);
}
