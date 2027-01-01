using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using KSA;

namespace KSAEnergyShields;

internal static class ShieldRadiationPass
{
	private const string HarmonyId = "com.kesslersystems.ksaenergyshields.radiation";
	private static Harmony? _harmony;
	private static Func<Vehicle, double, bool, double, DoseRates>? _computeDose;
	private static bool _reportedFailure;
	internal static float MegajoulesPerSecondPerSievert { get; set; } = ShieldRadiationBudget.DefaultMegajoulesPerSecondPerSievert;

	internal static string Install()
	{
		const string Active = "Radiation shielding active.";
		if (_harmony is not null) return Active;
		try
		{
			MethodInfo? compute = AccessTools.DeclaredMethod(typeof(Vehicle), "ComputeCrewDoseRates",
				[typeof(double), typeof(bool), typeof(double)]);
			MethodInfo? credit = AccessTools.DeclaredMethod(typeof(Vehicle), "CreditCrewStats",
				[typeof(double), typeof(double), typeof(bool)]);
			if (compute is null || compute.ReturnType != typeof(DoseRates) || credit is null
			    || AccessTools.DeclaredField(typeof(Vehicle), "_doseTerms")?.FieldType != typeof(List<DoseTerm>))
				return "KSA radiation hooks are unavailable; radiation shielding is disabled.";

			_harmony = new Harmony(HarmonyId);
			_harmony.Patch(compute, postfix: new HarmonyMethod(typeof(ShieldRadiationPass), nameof(ShieldDose)));
			_harmony.Patch(credit, postfix: new HarmonyMethod(typeof(ShieldRadiationPass), nameof(SampleIfNeeded)));
			_computeDose = compute.CreateDelegate<Func<Vehicle, double, bool, double, DoseRates>>();
			return Active;
		}
		catch (Exception exception)
		{
			ReportFailure(exception);
			Remove();
			return "KSA radiation hook failed; see the log.";
		}
	}

	internal static void Remove()
	{
		try
		{
			_harmony?.UnpatchAll(HarmonyId);
		}
		catch (Exception exception)
		{
			ReportFailure(exception);
		}
		_harmony = null;
		_computeDose = null;
	}

	private static void ShieldDose(Vehicle __instance, double seconds, double nowSeconds,
		ref DoseRates __result, List<DoseTerm>? ____doseTerms)
	{
		try
		{
			if (!Universe.Rules.Radiation || ShieldPreview.ForCraft(__instance) is not { } bubble) return;

			Int128 epoch = Universe.GetElapsedTime().Nanoseconds;
			double pending = bubble.PendingRadiationSeconds(epoch);
			double transmission = bubble.RadiationTransmissionAt(epoch);
			if (pending > 0.0 && seconds > 0.0)
			{
				var profile = new DoseProfile(__result.Total, CollectionsMarshal.AsSpan(____doseTerms), 1.0);
				double dose = profile.Integrate(nowSeconds - seconds, nowSeconds).Value();
				double exposedDose = pending >= seconds ? dose
					: profile.Integrate(nowSeconds - pending, nowSeconds).Value();
				transmission = bubble.AbsorbRadiation(epoch,
					ShieldRadiationBudget.Create(dose, exposedDose, MegajoulesPerSecondPerSievert));
			}

			if (transmission >= 1.0) return;
			__result = (__result * transmission) with { StarExposure = __result.StarExposure };
			if (____doseTerms is null) return;
			if (transmission == 0.0)
				____doseTerms.Clear();
			else
				for (int i = 0; i < ____doseTerms.Count; i++)
				{
					DoseTerm term = ____doseTerms[i];
					____doseTerms[i] = term with { Amplitude = term.Amplitude * transmission };
				}
		}
		catch (Exception exception)
		{
			ReportFailure(exception);
		}
	}

	private static void SampleIfNeeded(Vehicle __instance, bool landed)
	{
		try
		{
			if (!Universe.Rules.Radiation || ShieldPreview.ForCraft(__instance) is not { } bubble) return;

			// KSA skips its dose sampler when no crew or avionics need a dose.
			UniverseTime now = Universe.GetElapsedTime();
			double pending = bubble.PendingRadiationSeconds(now.Nanoseconds);
			if (pending > 0.0)
				_computeDose?.Invoke(__instance, pending, landed, now.Seconds());
		}
		catch (Exception exception)
		{
			ReportFailure(exception);
		}
	}

	private static void ReportFailure(Exception exception)
	{
		if (_reportedFailure) return;
		_reportedFailure = true;
		Console.WriteLine($"[KSAEnergyShields] Radiation shielding failed: {exception}");
	}
}
