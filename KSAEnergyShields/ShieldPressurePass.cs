using System.Reflection;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace KSAEnergyShields;

internal static class ShieldPressurePass
{
	private const string HarmonyId = "com.kesslersystems.ksaenergyshields.dynamicpressure";
	[ThreadStatic] private static StepContext? _activeStep;
	private static Harmony? _harmony;
	private static bool _reportedFailure;

	internal static string Install()
	{
		if (_harmony is not null) return "Dynamic-pressure shielding and structural pressure limits active.";
		try
		{
			MethodInfo? verlet = AccessTools.Method(typeof(PhysicsStates), nameof(PhysicsStates.IntegrateVelocityVerlet));
			MethodInfo? rk8 = AccessTools.Method(typeof(PhysicsStates), nameof(PhysicsStates.IntegrateRk8));
			MethodInfo? derivatives = AccessTools.Method(typeof(PhysicsStates), nameof(PhysicsStates.ComputeDerivatives),
				[typeof(BubbleOrigin).MakeByRefType(), typeof(KinematicStates).MakeByRefType(),
				 typeof(VehicleProperties).MakeByRefType(), typeof(PhysicsEnvironment).MakeByRefType(),
				 typeof(double), typeof(double), typeof(double3), typeof(double3),
				 typeof(ReadOnlySpan<ActiveNozzle>), typeof(ReadOnlySpan<ActiveChute>), typeof(PartTree)]);
			MethodInfo? drag = AccessTools.Method(typeof(PhysicsStates), "ComputeDrag");
			MethodInfo? aero = AccessTools.Method(typeof(PhysicsStates), "ComputeAerodynamicLoads");
			MethodInfo? structuralFailure = AccessTools.Method(typeof(PhysicsBubble), "DetectStructuralFailure");
			if (verlet is null || rk8 is null || derivatives is null || drag is null || aero is null
			    || structuralFailure is null)
				return "KSA aerodynamic hooks are unavailable; dynamic-pressure shielding is disabled.";

			const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;
			_harmony = new Harmony(HarmonyId);
			var begin = new HarmonyMethod(typeof(ShieldPressurePass).GetMethod(nameof(BeginStep), PrivateStatic)!);
			var finish = new HarmonyMethod(typeof(ShieldPressurePass).GetMethod(nameof(FinishStep), PrivateStatic)!);
			_harmony.Patch(verlet, prefix: begin, finalizer: finish);
			_harmony.Patch(rk8, prefix: begin, finalizer: finish);
			_harmony.Patch(derivatives, postfix: new HarmonyMethod(
				typeof(ShieldPressurePass).GetMethod(nameof(AddShieldDrag), PrivateStatic)!));
			var capture = new HarmonyMethod(typeof(ShieldPressurePass).GetMethod(nameof(CaptureForces), PrivateStatic)!);
			var scale = new HarmonyMethod(typeof(ShieldPressurePass).GetMethod(nameof(ScaleAeroForces), PrivateStatic)!);
			_harmony.Patch(drag, prefix: capture, postfix: scale);
			_harmony.Patch(aero, prefix: capture, postfix: scale);
			_harmony.Patch(structuralFailure, prefix: new HarmonyMethod(
				typeof(ShieldPressurePass).GetMethod(nameof(ShieldStructuralPeak), PrivateStatic)!));
			return "Dynamic-pressure shielding and structural pressure limits active.";
		}
		catch (Exception exception)
		{
			_harmony?.UnpatchAll(HarmonyId);
			_harmony = null;
			Console.WriteLine($"[KSAEnergyShields] Could not install dynamic-pressure shielding: {exception}");
			return "KSA aerodynamic hook failed; see the log.";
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
			Console.WriteLine($"[KSAEnergyShields] Could not remove dynamic-pressure shielding: {exception}");
		}
		_harmony = null;
		_activeStep = null;
	}

	private static void BeginStep(ref PhysicsStates __instance, double dt, PartTree parts, out StepContext? __state)
	{
		__state = _activeStep;
		_activeStep = null;
		try
		{
			BubblePreview? bubble = ShieldPreview.ForParts(parts);
			if (bubble is null || !(dt > 0.0) || bubble.DynamicPressureAbsorptionPercent <= 0f) return;

			// RK derivative stages share one reserve debit per integration interval.
			float3 flow = __instance.ComputeAirVelocityBody();
			double3 air = new(flow.X, flow.Y, flow.Z);
			double speed = Length(air);
			if (!(speed > 0.0)) return;

			double3 direction = air / speed;
			double area = bubble.PressureProjectedArea(direction);
			double density = __instance.Environment.AtmosphericDensity;
			ShieldPressureBudget budget = ShieldPressureBudget.Create(density,
				speed, area, dt, bubble.DynamicPressureAbsorptionPercent);
			if (!(budget.RequestedAbsorptionJoules > 0.0)) return;

			Int128 epoch = Universe.GetNextSimStep().NextTime.Nanoseconds;
			double absorbed = bubble.AbsorbDynamicPressure(epoch, budget.RequestedAbsorptionJoules, direction);
			bubble.RecordPressureReadout(density, speed, area, dt, budget.RequestedAbsorptionJoules, absorbed);
			double fraction = budget.AbsorbedFraction(absorbed);
			_activeStep = new StepContext(parts, bubble, epoch, fraction);
		}
		catch (Exception exception)
		{
			ReportFailure(exception);
		}
	}

	private static Exception? FinishStep(Exception? __exception, StepContext? __state)
	{
		_activeStep = __state;
		return __exception;
	}

	private static void CaptureForces(ref Disturbances disturbances, out ForceSnapshot __state)
		=> __state = new ForceSnapshot(disturbances.ForceBody, disturbances.TorqueBody);

	private static void ScaleAeroForces(ref Disturbances disturbances, ForceSnapshot __state)
	{
		try
		{
			if (_activeStep is not { } step || step.AbsorbedFraction <= 0.0) return;
			double absorbed = step.AbsorbedFraction;
			disturbances.AddForceBody(double3.Zero, -(disturbances.ForceBody - __state.Force) * absorbed);
			disturbances.AddPureTorqueBody(-(disturbances.TorqueBody - __state.Torque) * absorbed);
		}
		catch (Exception exception)
		{
			ReportFailure(exception);
		}
	}

	private static void AddShieldDrag(ref BubbleOrigin origin, ref KinematicStates kinematic,
		ref PhysicsEnvironment environment, PartTree parts, ref Disturbances __result)
	{
		try
		{
			if (_activeStep is not { } step || !ReferenceEquals(step.Parts, parts))
				return;

			float3 flow = PhysicsStates.ComputeAirVelocityBody(in origin, in kinematic, in environment);
			double3 air = new(flow.X, flow.Y, flow.Z);
			double speed = Length(air);
			if (!(speed > 0.0)) return;

			double3 direction = air / speed;
			double pressure = 0.5 * environment.AtmosphericDensity * speed * speed;
			step.Bubble.RecordEffectiveDynamicPressure(step.Epoch, pressure * (1.0 - step.AbsorbedFraction));
			if (step.AbsorbedFraction <= 0.0) return;
			double area = step.Bubble.PressureProjectedArea(direction);
			double drag = ShieldPressureBudget.DragNewtons(pressure, area, step.AbsorbedFraction);
			if (double.IsFinite(drag) && drag > 0.0)
				__result.AddForceBody(double3.Zero, -direction * drag);
		}
		catch (Exception exception)
		{
			ReportFailure(exception);
		}
	}

	private static void ShieldStructuralPeak(VehicleUpdateState vehicleState, SimStep frame)
	{
		try
		{
			BubblePreview? bubble = ShieldPreview.ForParts(vehicleState.ReadOnlyVehicle.Parts);
			if (bubble is not null
			    && bubble.TryGetEffectivePeakPressure(frame.NextTime.Nanoseconds, out double pressure))
				vehicleState.PeakDynamicPressure = Math.Min(vehicleState.PeakDynamicPressure, pressure);
		}
		catch (Exception exception)
		{
			ReportFailure(exception);
		}
	}

	private static double Length(double3 value) => Math.Sqrt(double3.Dot(value, value));

	private static void ReportFailure(Exception exception)
	{
		if (_reportedFailure) return;
		_reportedFailure = true;
		Console.WriteLine($"[KSAEnergyShields] Dynamic-pressure shielding failed: {exception}");
	}

	private sealed record StepContext(PartTree Parts, BubblePreview Bubble, Int128 Epoch, double AbsorbedFraction);
	private readonly record struct ForceSnapshot(double3 Force, double3 Torque);
}
