using System.Reflection;
using System.Reflection.Emit;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace KSAEnergyShields;

internal static class ShieldPressurePass
{
	private const string HarmonyId = "com.kesslersystems.ksaenergyshields.dynamicpressure";
	[ThreadStatic] private static StepContext? _activeStep;
	[ThreadStatic] private static (VehicleUpdateState Owner, SimStep Step)? _resourceStep;
	internal static bool PoweredPressureAvailable { get; private set; }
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
			InstallResourceScope();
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
		_resourceStep = null;
		PoweredPressureAvailable = false;
	}

	private static void InstallResourceScope()
	{
		try
		{
			MethodInfo target = AccessTools.DeclaredMethod(typeof(PhysicsBubble), "RunUnconstrainedVehicleStep")
				?? throw new MissingMethodException("PhysicsBubble.RunUnconstrainedVehicleStep");
			_harmony!.Patch(target,
				prefix: new HarmonyMethod(typeof(ShieldPressurePass), nameof(CaptureScope)),
				transpiler: new HarmonyMethod(typeof(ShieldPressurePass), nameof(EnterScope)),
				finalizer: new HarmonyMethod(typeof(ShieldPressurePass), nameof(RestoreScope)));
			_harmony.Patch(AccessTools.DeclaredMethod(typeof(PhysicsBubble), "IngestStepKinematicMeasurements"),
				prefix: new HarmonyMethod(typeof(ShieldPressurePass), nameof(SavePeak)),
				postfix: new HarmonyMethod(typeof(ShieldPressurePass), nameof(SetPaidPeak)));
			PoweredPressureAvailable = true;
		}
		catch (Exception exception)
		{
			Console.WriteLine($"[KSAEnergyShields] Powered pressure unavailable: {exception}");
		}
	}

	private static void CaptureScope(out (VehicleUpdateState, SimStep)? __state) => __state = _resourceStep;

	private static IEnumerable<CodeInstruction> EnterScope(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
	{
		Type job = __originalMethod.GetParameters()[0].ParameterType.GetElementType()
			?? throw new InvalidOperationException("KSA integration job signature changed.");
		FieldInfo list = AccessTools.Field(typeof(PhysicsBubble), "_vehicleStates");
		FieldInfo index = AccessTools.Field(job, "VehicleIdx");
		FieldInfo step = AccessTools.Field(job, "SubStep");
		if (list?.FieldType != typeof(List<VehicleUpdateState>) || index?.FieldType != typeof(int)
		    || step?.FieldType != typeof(SimStep))
			throw new InvalidOperationException("KSA integration job fields changed.");

		// Module updates and integration can run on different workers; bind the owner at the job, not its caller.
		yield return new CodeInstruction(OpCodes.Ldarg_0);
		yield return new CodeInstruction(OpCodes.Ldfld, list);
		yield return new CodeInstruction(OpCodes.Ldarg_1);
		yield return new CodeInstruction(OpCodes.Ldfld, index);
		yield return new CodeInstruction(OpCodes.Callvirt, AccessTools.PropertyGetter(typeof(List<VehicleUpdateState>), "Item"));
		yield return new CodeInstruction(OpCodes.Ldarg_1);
		yield return new CodeInstruction(OpCodes.Ldfld, step);
		yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ShieldPressurePass), nameof(BindScope)));
		foreach (CodeInstruction instruction in instructions) yield return instruction;
	}

	private static void BindScope(VehicleUpdateState owner, SimStep step) => _resourceStep = (owner, step);
	private static void RestoreScope((VehicleUpdateState, SimStep)? __state) => _resourceStep = __state;

	private static void SavePeak(VehicleUpdateState vehicleState, out double __state)
		=> __state = vehicleState.PeakDynamicPressure;

	private static void SetPaidPeak(VehicleUpdateState vehicleState, ReadOnlyPhysicsStates states, double __state)
	{
		if (!PoweredPressureAvailable || _resourceStep is not { } scope || !ReferenceEquals(scope.Owner, vehicleState)
		    || PoweredShields.PaidPressure(vehicleState.ReadOnlyVehicle.Parts, scope.Step) is not { } paid) return;
		double speedSquared = states.ComputeSurfaceVelocityBub().LengthSquared();
		double ocean = states.Environment.OceanVolume > 0 ? states.Environment.OceanDensity : 0;
		double effectiveDensity = Math.Max(ocean, states.Environment.AtmosphericDensity * (1 - paid.Fraction));
		vehicleState.PeakDynamicPressure = Math.Max(__state, 0.5 * effectiveDensity * speedSquared);
	}

	private static void BeginStep(ref PhysicsStates __instance, double dt, PartTree parts, out StepContext? __state)
	{
		__state = _activeStep;
		_activeStep = null;
		try
		{
			if (PoweredShields.HasGenerators(parts))
			{
				if (!PoweredPressureAvailable || _resourceStep is not { } resource
				    || !ReferenceEquals(resource.Owner.ReadOnlyVehicle.Parts, parts)
				    || resource.Step.DeltaTime != dt) return;
				float3 velocity = __instance.ComputeAirVelocityBody();
				var paid = PoweredShields.AbsorbPressure(resource.Owner, resource.Step, __instance.Environment.AtmosphericDensity,
					new double3(velocity.X, velocity.Y, velocity.Z));
				_activeStep = new StepContext(parts, null, Universe.GetNextSimStep().NextTime.Nanoseconds,
					paid?.Fraction ?? 0, paid);
				return;
			}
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
			double residual = pressure * (1.0 - step.AbsorbedFraction);
			if (step.Bubble is { } preview) preview.RecordEffectiveDynamicPressure(step.Epoch, residual);
			if (step.AbsorbedFraction <= 0.0) return;
			double drag = step.Bubble is { } bubble
				? ShieldPressureBudget.DragNewtons(pressure, bubble.PressureProjectedArea(direction), step.AbsorbedFraction)
				: step.Paid!.Layers.Sum(layer => ShieldPressureBudget.DragNewtons(pressure,
					layer.Shape.ProjectedArea(direction, layer.Radius), layer.Fraction));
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
			if (bubble is not null && bubble.TryGetEffectivePeakPressure(frame.NextTime.Nanoseconds, out double pressure))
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

	private sealed record StepContext(PartTree Parts, BubblePreview? Bubble, Int128 Epoch, double AbsorbedFraction,
		PoweredShields.PressureResult? Paid = null);
	private readonly record struct ForceSnapshot(double3 Force, double3 Torque);
}
