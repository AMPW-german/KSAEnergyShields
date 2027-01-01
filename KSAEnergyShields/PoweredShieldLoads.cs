using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KSA;
using BatteryModule = KSA.ModuleStateful<KSA.Battery, KSA.BatteryState, KSA.EmptyStruct, KSA.EmptyStruct>;

namespace KSAEnergyShields;

internal static partial class PoweredShields
{
	internal sealed class Contact(Vehicle craft, ModuleStateList topology, Int128 epoch, int index, Guid layerId)
	{
		internal Vehicle Craft { get; } = craft;
		internal ModuleStateList Topology { get; } = topology;
		internal Int128 Epoch { get; } = epoch;
		internal int Index { get; } = index;
		internal Guid LayerId { get; } = layerId;

		// A propagating area effect must recognize the same shell across frames and guest vessels.
		public override bool Equals(object? obj) => obj is Contact other && ReferenceEquals(Craft, other.Craft)
			&& ReferenceEquals(Topology, other.Topology) && LayerId == other.LayerId;
		public override int GetHashCode() => HashCode.Combine(Craft, Topology, LayerId);
	}
	internal readonly record struct ContactGeometry(Contact Token, ShieldShape Shape, double Radius, double3 Centre);

	private sealed class ExternalInterval(Interval interval, ShieldDeferredSupply supply, int topologyVersion)
	{
		internal readonly Interval Interval = interval;
		internal readonly ShieldDeferredSupply Supply = supply;
		internal readonly int TopologyVersion = topologyVersion;
		internal readonly ShieldShape?[] Shapes = new ShieldShape?[interval.Layers.Length];
		internal readonly Patch[]?[] PaidPatches = new Patch[]?[interval.Layers.Length];
		internal readonly List<DeferredHit> Hits = [];
		internal readonly ShieldRadiationWindow Radiation = new();
	}

	private readonly record struct DeferredHit(Guid Layer, double3 Normal, double Work, double Utilization);

	internal static void PrepareDeferred(PartTree tree, ref readonly VehicleUpdateData data, SimStep step)
	{
		if (!(step.DeltaTime > 0) || !Vessels.TryGetValue(tree, out VesselState? state)) return;
		lock (state.ExternalGate)
		{
			Int128 epoch = step.NextTime.Nanoseconds;
			if (state.External?.Interval.Epoch == epoch) return;
			Span<BatteryState> batteries = BatteryModule.TryGetOrCreateFrom(data.Updaters, out var updater)
				? updater.GetNewStates() : [];
			state.LastDeferredDraw = state.LastDeferredShortfall = 0;
			if (state.External is { } previous)
			{
				state.External = null;
				if (ReferenceEquals(previous.Interval.Topology, tree.States)
				    && previous.TopologyVersion == tree.ElectricalCircuits.Version && previous.Interval.Epoch < epoch)
				{
					(state.LastDeferredDraw, state.LastDeferredShortfall) = previous.Supply.Settle(batteries, previous.Interval.Debit);
					if (state.LastDeferredShortfall == 0 && state.Active is { } current && current.Epoch == epoch)
						CommitVisuals(state, current, previous.Hits);
				}
			}

			if (state.Active is not { } interval || interval.Epoch != epoch || !ReferenceEquals(interval.Topology, tree.States)
			    || state.Pending is not { } pending || pending.Epoch != epoch) return;
			Publish(pending.Craft, state, interval);
			if (state.LastDeferredShortfall > 0 || batteries.IsEmpty) return;

			// The solver has finished, but PartTree has not yet applied the writable battery buffers.
			var stored = new double[batteries.Length];
			for (int i = 0; i < stored.Length; i++)
			{
				float charge = batteries[i].Charge.Value();
				stored[i] = float.IsFinite(charge) && charge > 0 ? charge : 0;
			}
			int[][] circuits = interval.Generators.Select(g => g.PowerManager.Batteries.ToArray().Select(b => b.StatesIdx)
				.Where(i => (uint)i < stored.Length).ToArray()).ToArray();
			var activeIds = interval.Layers.Select(l => l.Assignment.Id).ToHashSet();
			foreach (Guid id in state.ExternalGeometry.Keys.Where(id => !activeIds.Contains(id)).ToArray())
				state.ExternalGeometry.Remove(id);
			var external = new ExternalInterval(interval, new ShieldDeferredSupply(stored, circuits), tree.ElectricalCircuits.Version);
			for (int i = 0; i < interval.Layers.Length; i++)
				if (state.Locals.TryGetValue(interval.Layers[i].Assignment.Id, out LocalState? local))
					external.PaidPatches[i] = [.. local.Hits];
			state.External = external;
		}
	}

	internal static (double Pending, double LastPaid, double Shortfall) DeferredReadout(PartTree tree)
	{
		if (!Vessels.TryGetValue(tree, out VesselState? state)) return default;
		lock (state.ExternalGate)
			return (state.External?.Supply.TotalOwed ?? 0, state.LastDeferredDraw, state.LastDeferredShortfall);
	}

	internal static ContactGeometry[] ContactLayers(Vehicle craft)
	{
		if (craft.IsDisposed || Universe.IsPaused() || !Vessels.TryGetValue(craft.Parts, out VesselState? state)) return [];
		Int128 epoch = Universe.GetElapsedTime().Nanoseconds;
		lock (state.ExternalGate)
		{
			if (state.External is not { } account || !Available(craft, account, epoch)) return [];
			Interval interval = account.Interval;
			var result = new List<ContactGeometry>();
			for (int i = 0; i < interval.Layers.Length; i++)
			{
				if (!Online(account, i)) continue;
				var layer = interval.Layers[i];
				double3 axes = layer.Axes;
				Guid id = layer.Assignment.Id;
				if (!state.ExternalGeometry.TryGetValue(id, out LocalState? geometry) || !geometry.Axes.Equals(axes))
					state.ExternalGeometry[id] = geometry = new LocalState(axes);
				var shape = account.Shapes[i] = geometry.Shape;
				result.Add(new ContactGeometry(new Contact(craft, interval.Topology, epoch, i,
					interval.Layers[i].Assignment.Id), shape, axes.X, interval.Centre));
			}
			return [.. result];
		}
	}

	internal static double AbsorbContact(Contact contact, Int128 epoch, double work, double3 normalEcl, bool impulse,
		double3? areaOriginEcl = null, double offset = 0)
	{
		Vehicle craft = contact.Craft;
		if (craft.IsDisposed || Universe.IsPaused() || contact.Epoch != epoch || !Vessels.TryGetValue(craft.Parts, out VesselState? state))
			return 0;
		lock (state.ExternalGate)
		{
			if (state.External is not { } account || !Available(craft, account, epoch)
			    || !ReferenceEquals(contact.Topology, account.Interval.Topology) || !Online(account, contact.Index)) return 0;
			var layer = account.Interval.Layers[contact.Index];
			double3 normal = craft.Asmb2Ego.Inverse() * normalEcl;
			bool local = true;
			if (areaOriginEcl is { } origin && account.Shapes[contact.Index] is { } shape)
			{
				double3 localOrigin = craft.Asmb2Ego.Inverse() * (origin - craft.GetPositionEcl() - craft.GetVelocityEcl() * offset)
					+ craft.CenterOfMassAsmb - account.Interval.Centre;
				Span<ShieldShape.Exposure> samples = stackalloc ShieldShape.Exposure[ShieldShape.ExposureSampleCount];
				var (direction, coverage) = shape.SampleExposure(localOrigin, layer.Axes.X, shape.ParameterFromNormal(normal), samples);
				local = coverage <= layer.Profile.PatchAreaPercent;
				normal = shape.NormalFromParameter(shape.ParameterFromEqualArea(direction));
			}
			double cost = local && account.Shapes[contact.Index] is { } footprint && account.PaidPatches[contact.Index] is { } patches
				? HardeningCost(layer.Profile, footprint, normal, patches, epoch) : 1;
			double paid = Reserve(account, contact.Index, work * cost, impulse, out double utilization);
			if (local && paid > 0 && account.Hits.Count < ShieldHitField.MaximumHits * account.Interval.Layers.Length)
				account.Hits.Add(new DeferredHit(layer.Assignment.Id, normal, paid, utilization));
			return Math.Min(work, paid / cost);
		}
	}

	internal static double RadiationSeconds(Vehicle craft, Int128 epoch, bool onlyUnsampled = false)
	{
		if (!Vessels.TryGetValue(craft.Parts, out VesselState? state)) return 0;
		lock (state.ExternalGate)
			return state.External is { } account && Available(craft, account, epoch) && (!onlyUnsampled || !account.Radiation.Sampled)
				&& Enumerable.Range(0, account.Interval.Layers.Length).Any(i => Online(account, i))
				? account.Interval.Dt : 0;
	}

	internal static double RadiationTransmission(Vehicle craft, Int128 epoch, double total, double covered)
	{
		if (!Vessels.TryGetValue(craft.Parts, out VesselState? state)) return 1;
		lock (state.ExternalGate)
		{
			if (state.External is not { } account || !Available(craft, account, epoch)) return 1;
			return account.Radiation.Sample(total, covered, account.Interval.Layers.Length,
				(i, remaining) =>
			{
				if (!Online(account, i)) return 0;
				double conversion = account.Interval.Layers[i].Profile.RadiationMegajoulesPerSecondPerSievert * 1e6;
				double paid = Reserve(account, i, remaining * conversion, false, out _);
				return paid / conversion;
			});
		}
	}

	private static bool Available(Vehicle craft, ExternalInterval account, Int128 epoch)
		=> epoch == account.Interval.Epoch && ReferenceEquals(craft.Parts.States, account.Interval.Topology)
			&& craft.Parts.ElectricalCircuits.Version == account.TopologyVersion;

	private static bool Online(ExternalInterval account, int index)
	{
		var layer = account.Interval.Power.Layers[index];
		return layer.Status == ShieldPowerInterval.Status.Online
			&& layer.Members.All(i => account.Interval.Generators[i].Enabled);
	}

	private static double Reserve(ExternalInterval account, int index, double work, bool impulse, out double utilization)
		=> account.Interval.Power.Absorb(index, work, impulse, account.Supply.Stored.AsSpan(), account.Supply.Reserve, out utilization);

	private static double HardeningCost(ShieldGeneratorProfile profile, ShieldShape shape, double3 normal, Patch[] patches, Int128 epoch)
	{
		double weight = 0;
		double3 at = shape.ParameterFromNormal(normal);
		foreach (var hit in patches)
		{
			double age = Seconds(epoch, hit.Start);
			if (Seconds(epoch, hit.Latest) > 2 || age < profile.HardeningDelaySeconds) continue;
			double ramp = profile.HardeningRampSeconds == 0 ? 1
				: Math.Clamp((age - profile.HardeningDelaySeconds) / profile.HardeningRampSeconds, 0, 1);
			var stamp = shape.GetPatchStamp(hit.Direction, profile.PatchAreaPercent);
			double falloff = stamp.RadiusSquared < 0 ? 1
				: Math.Max(0, 1 - shape.StampDistanceSquared(stamp.Parameter, at) / stamp.RadiusSquared);
			weight = Math.Max(weight, ramp * falloff);
		}
		return 1 - weight + profile.PatchDamageMultiplier * weight;
	}

	private static void CommitVisuals(VesselState state, Interval interval, List<DeferredHit> hits)
	{
		foreach (var hit in hits)
		{
			var layer = interval.Layers.FirstOrDefault(l => l.Assignment.Id == hit.Layer && l.Error is null);
			if (layer is null) continue;
			LocalState local = GetLocal(state, layer);
			double3 at = local.Shape.EqualAreaDirection(local.Shape.ParameterFromNormal(hit.Normal));
			int index = local.Hits.FindIndex(h => double3.Dot(h.Direction, at) > 0.985);
			var patch = new Patch(at, interval.Epoch, interval.Epoch, hit.Utilization,
				hit.Work, hit.Utilization > 0 ? hit.Work / hit.Utilization : hit.Work);
			if (index >= 0)
				local.Hits[index] = Seconds(interval.Epoch, local.Hits[index].Latest) <= 2
					? patch with { Start = local.Hits[index].Start } : patch;
			else
			{
				if (local.Hits.Count >= ShieldHitField.MaximumHits) local.Hits.RemoveAt(0);
				local.Hits.Add(patch);
			}
		}
	}
}
