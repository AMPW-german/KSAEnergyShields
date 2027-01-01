using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Brutal.Numerics;
using Core;
using KSA;
using BatteryModule = KSA.ModuleStateful<KSA.Battery, KSA.BatteryState, KSA.EmptyStruct, KSA.EmptyStruct>;

namespace KSAEnergyShields;

internal static partial class PoweredShields
{
	internal static readonly object SettingsGate = new();
	private static readonly ConditionalWeakTable<PartTree, VesselState> Vessels = new();

	internal sealed record Surface(ShieldLayerLayout.Layer Layer, ShieldPowerInterval.Status Status,
		double DrawWatts, double HeadroomWatts, double RequestedWork, double DeliveredWork,
		float4 MainColour, float4 Colour, PatchView[] Patches, MemberView[] Members);
	internal readonly record struct MemberView(ShieldGenerator Generator, double RequestedWatts, double PaidWatts, double TotalWatts);
	internal readonly record struct PatchView(double3 Parameter, double Extent, double Utilization,
		double Work, double Age, double ReferenceWork);
	internal sealed record Snapshot(Vehicle Craft, ModuleStateList Topology, Int128 Epoch, double3 Centre, Surface[] Surfaces);
	internal readonly record struct PressureLayer(ShieldShape Shape, double Radius, double Fraction);
	internal sealed record PressureResult(double Fraction, PressureLayer[] Layers);

	private sealed class VesselState
	{
		internal readonly object ExternalGate = new();
		internal ExternalInterval? External;
		internal readonly Dictionary<Guid, LocalState> ExternalGeometry = [];
		internal double LastDeferredDraw, LastDeferredShortfall;
		internal Interval? Active;
		internal Snapshot? Pending;
		internal Snapshot? Published;
		internal ShieldLayerLayout.Hull? Hull;
		internal readonly Dictionary<Guid, LocalState> Locals = [];
	}

	private sealed record Interval(Int128 Epoch, double Dt, ModuleStateList Topology, double3 Centre, ShieldGenerator[] Generators,
		ShieldLayerLayout.Layer[] Layers, ShieldPowerInterval Power, ShieldPowerInterval.Debit<BatteryState> Debit)
	{
		internal bool PressureSettled;
		internal PressureResult? Pressure;
	}

	private sealed class LocalState(double3 axes)
	{
		internal readonly double3 Axes = axes;
		internal readonly ShieldShape Shape = new(axes / axes.X);
		internal readonly List<Patch> Hits = [];
	}

	private sealed record Patch(double3 Direction, Int128 Start, Int128 Latest, double Stress, double Work, double ReferenceWork);

	internal static bool HasGenerators(PartTree parts) => !parts.Modules.Get<ShieldGenerator>().IsEmpty;
	internal static void Clear() => Vessels.Clear();

	internal static void Maintain(VehicleUpdateState owner, SimStep step)
	{
		Vehicle craft = owner.ReadOnlyVehicle;
		PartTree tree = craft.Parts;
		if (!HasGenerators(tree) || !double.IsFinite(step.DeltaTime) || !(step.DeltaTime > 0)) return;
		VesselState state = Vessels.GetOrCreateValue(tree);
		Int128 epoch = step.NextTime.Nanoseconds;
		if (state.Active is { } previous && ReferenceEquals(previous.Topology, tree.States))
		{
			if (previous.Epoch == epoch) return;
			if (previous.Epoch > epoch) state.Locals.Clear();
		}
		else
		{
			state.Locals.Clear();
			state.Hull = null;
		}
		ShieldGenerator[] generators = tree.Modules.Get<ShieldGenerator>().ToArray();
		if (state.Hull is not { HasExterior: true }) state.Hull = ShieldLayerLayout.FitHull(tree);
		ShieldLayerLayout.Hull hull = state.Hull;
		ShieldLayerLayout.Layer[] layers;
		ShieldPowerInterval.Generator[] inputs;
		lock (SettingsGate)
		{
			layers = ShieldLayerLayout.Build(generators, hull);
			inputs = generators.Select(g => new ShieldPowerInterval.Generator(g.Enabled, g.Watts, g.Multiplier)).ToArray();
		}

		var power = new ShieldPowerInterval(step.DeltaTime, inputs, layers.Length);
		ShieldPowerInterval.Demand[] demands = layers.Select(l => new ShieldPowerInterval.Demand(
			l.Slots.Select(s => Array.IndexOf(generators, s.Generator)).ToArray(), l.Upkeep, l.Error is null)).ToArray();
		ShieldPowerInterval.Payment Debit(Span<BatteryState> states, int generator, double requested)
		{
			if (states.IsEmpty) return default;
			float amount = (float)requested;
			if (amount > requested) amount = float.BitDecrement(amount);
			if (!(amount > 0)) return default;
			bool full = generators[generator].PowerManager.Consume(states, new Joules(amount), out Joules actual);
			return new ShieldPowerInterval.Payment(actual.Value(), full);
		}
		Span<BatteryState> batteries = BatteryModule.TryGetOrCreateFrom(owner.UpdateData.Updaters, out var updater)
			? updater.GetNewStates() : [];
		power.Maintain(demands, batteries, Debit);
		var interval = new Interval(epoch, step.DeltaTime, tree.States, hull.Centre, generators, layers, power, Debit);
		state.Active = interval;
		var current = layers.Select(l => l.Assignment.Id).ToHashSet();
		foreach (Guid id in state.Locals.Keys.Where(id => !current.Contains(id)).ToArray()) state.Locals.Remove(id);
		Publish(craft, state, interval);
	}

	internal static PressureResult? AbsorbPressure(VehicleUpdateState owner, SimStep step, double density, double3 air)
	{
		Vehicle craft = owner.ReadOnlyVehicle;
		if (!Vessels.TryGetValue(craft.Parts, out VesselState? state) || state.Active is not { } interval
		    || interval.Epoch != step.NextTime.Nanoseconds || !ReferenceEquals(interval.Topology, craft.Parts.States)) return null;
		if (interval.PressureSettled) return interval.Pressure;
		interval.PressureSettled = true;
		double speed = Math.Sqrt(double3.Dot(air, air));
		if (!(speed > 0) || !BatteryModule.TryGetOrCreateFrom(owner.UpdateData.Updaters, out var updater)) return null;
		Span<BatteryState> batteries = updater.GetNewStates();
		double3 direction = air / speed;
		double remaining = 1;
		var drag = new List<PressureLayer>();
		for (int i = 0; i < interval.Layers.Length && remaining > 0; i++)
		{
			ShieldLayerLayout.Layer layer = interval.Layers[i];
			if (interval.Power.Layers[i].Status != ShieldPowerInterval.Status.Online
			    || !(layer.Profile.DynamicPressureAbsorptionPercent > 0)) continue;
			LocalState local = GetLocal(state, layer);
			double area = local.Shape.ProjectedArea(direction, layer.Axes.X);
			var budget = ShieldPressureBudget.Create(density * remaining, speed, area, interval.Dt,
				layer.Profile.DynamicPressureAbsorptionPercent);
			if (!(budget.RequestedAbsorptionJoules > 0)) continue;
			double3 at = local.Shape.EqualAreaDirection(local.Shape.ParameterFromNormal(direction));
			int patch = -1;
			double coverage = 0;
			double3 parameter = local.Shape.ParameterFromEqualArea(at);
			for (int h = 0; h < local.Hits.Count; h++)
			{
				var stamp = local.Shape.GetPatchStamp(local.Hits[h].Direction, layer.Profile.PatchAreaPercent);
				double weight = stamp.RadiusSquared < 0 ? 1 : Math.Max(0,
					1 - local.Shape.StampDistanceSquared(stamp.Parameter, parameter) / stamp.RadiusSquared);
				if (weight > coverage) { coverage = weight; patch = h; }
			}
			Patch? prior = patch >= 0 ? local.Hits[patch] : null;
			bool continuous = prior is not null && Seconds(interval.Epoch, prior.Latest) - interval.Dt <= 2;
			double age = continuous ? Seconds(interval.Epoch, prior!.Start) : 0;
			double ramp = !continuous || age < layer.Profile.HardeningDelaySeconds ? 0 : layer.Profile.HardeningRampSeconds == 0 ? 1
				: Math.Clamp((age - layer.Profile.HardeningDelaySeconds) / layer.Profile.HardeningRampSeconds, 0, 1);
			double discountWeight = ramp * coverage;
			double cost = 1 - discountWeight + layer.Profile.PatchDamageMultiplier * discountWeight;
			double work = interval.Power.Absorb(i, budget.RequestedAbsorptionJoules * cost, false, batteries,
				interval.Debit, out double utilization);
			if (!(work > 0)) continue;
			double fraction = remaining * budget.AbsorbedFraction(work / cost);
			remaining -= fraction;
			drag.Add(new PressureLayer(local.Shape, layer.Axes.X, fraction));
			var hit = new Patch(prior?.Direction ?? at, continuous ? prior!.Start : interval.Epoch,
				interval.Epoch, utilization, work, utilization > 0 ? work / utilization : work);
			if (patch >= 0) local.Hits[patch] = hit;
			else
			{
				if (local.Hits.Count >= ShieldHitField.MaximumHits) local.Hits.RemoveAt(0);
				local.Hits.Add(hit);
			}
		}
		if (drag.Count == 0) return null;
		Publish(craft, state, interval);
		return interval.Pressure = new PressureResult(1 - remaining, [.. drag]);
	}

	internal static PressureResult? PaidPressure(PartTree tree, SimStep step)
		=> Vessels.TryGetValue(tree, out VesselState? state) && state.Active is { } interval
			&& interval.Epoch == step.NextTime.Nanoseconds && ReferenceEquals(interval.Topology, tree.States) ? interval.Pressure : null;

	internal static Snapshot? Read(PartTree tree)
		=> Vessels.TryGetValue(tree, out VesselState? state) && Volatile.Read(ref state.Published) is { } snapshot
			&& ReferenceEquals(snapshot.Topology, tree.States) ? snapshot : null;

	internal static void Settle(Int128 epoch)
	{
		// KSA can run the next solver while rendering the last applied frame.
		foreach (var (tree, state) in Vessels)
		{
			if (Volatile.Read(ref state.Pending) is { } next && next.Epoch <= epoch && ReferenceEquals(tree.States, next.Topology))
				Volatile.Write(ref state.Published, next);
			else if (state.Published is { } previous && previous.Epoch > epoch)
				Volatile.Write(ref state.Published, null);
		}
	}

	internal static IEnumerable<Snapshot> Snapshots()
	{
		foreach (var (tree, _) in Vessels)
			if (Read(tree) is { } snapshot && !snapshot.Craft.IsDisposed && ReferenceEquals(tree, snapshot.Craft.Parts))
				yield return snapshot;
	}

	private static LocalState GetLocal(VesselState state, ShieldLayerLayout.Layer layer)
	{
		Guid id = layer.Assignment.Id;
		if (!state.Locals.TryGetValue(id, out LocalState? local) || !local.Axes.Equals(layer.Axes))
			state.Locals[id] = local = new LocalState(layer.Axes);
		return local;
	}

	private static void Publish(Vehicle craft, VesselState state, Interval interval)
	{
		var surfaces = new Surface[interval.Layers.Length];
		for (int i = 0; i < surfaces.Length; i++)
		{
			ShieldLayerLayout.Layer layer = interval.Layers[i];
			ShieldPowerInterval.Layer paid = interval.Power.Layers[i];
			double headroom = paid.Status == ShieldPowerInterval.Status.Online
				? paid.Members.Sum(interval.Power.Remaining) : 0;
			double allowance = headroom + paid.Used;
			double max = allowance + paid.Maintenance;
			float4 main = layer.Profile.Main(ShieldPowerInterval.Ratio(headroom, max));
			float4 colour = ShieldColorCurve.Blend(main,
				layer.Profile.Hit(ShieldPowerInterval.Ratio(paid.Used, allowance)));
			var patches = new List<PatchView>();
			if (paid.Status == ShieldPowerInterval.Status.Online && state.Locals.ContainsKey(layer.Assignment.Id))
			{
				LocalState local = GetLocal(state, layer);
				foreach (Patch hit in local.Hits)
				{
					double age = Seconds(interval.Epoch, hit.Latest);
					double stress = hit.Stress * Math.Pow(0.5, Math.Max(0, age - layer.Profile.PatchRecoveryDelaySeconds) / 8);
					if (stress < 0.001) continue;
					ShieldShape.PatchStamp stamp = local.Shape.GetPatchStamp(hit.Direction, layer.Profile.PatchAreaPercent);
					patches.Add(new PatchView(stamp.Parameter, stamp.RadiusSquared, stress, hit.Work, age, hit.ReferenceWork));
				}
			}
			var members = paid.Shares.Select(s => new MemberView(interval.Generators[s.Generator], s.Requested / interval.Dt,
				s.Paid / interval.Dt, interval.Power.Drawn(s.Generator) / interval.Dt)).ToArray();
			surfaces[i] = new Surface(layer, paid.Status, (paid.Maintenance + paid.Used) / interval.Dt,
				headroom / interval.Dt, paid.RequestedWork, paid.DeliveredWork, main, colour, [.. patches], members);
		}
		Volatile.Write(ref state.Pending, new Snapshot(craft, interval.Topology, interval.Epoch, interval.Centre, surfaces));
	}

	private static double Seconds(Int128 now, Int128 previous) => Math.Max(0, (double)(now - previous) / 1e9);
}
