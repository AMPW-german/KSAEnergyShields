using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KSA;

namespace KSAEnergyShields;

internal static partial class ShieldLayerLayout
{
	internal readonly record struct Slot(ShieldGenerator Generator, int Index)
	{
		internal ShieldLayerAssignment Assignment { get => Generator.Slots[Index]; set => Generator.Slots[Index] = value; }
	}

	internal sealed record Layer(ShieldLayerAssignment Assignment, ShieldGeneratorProfile Profile, Slot[] Slots,
		double3 Axes, double Area, string? Error)
	{
		internal double Upkeep => Area * Profile.IdleWattsPerSquareMetre;
	}

	internal static Hull FitHull(PartTree tree)
	{
		var boxes = new List<(double3 Min, double3 Max)>(tree.Parts.Length);
		foreach (Part part in tree.Parts)
			if (!part.IsAttachedInternal) boxes.Add(part.BoundingBoxVehicleAsmb);
		return new Hull(boxes);
	}

	internal static Layer[] Build(ShieldGenerator[] generators, Hull hull)
	{
		var slots = new List<Slot>();
		var ids = new HashSet<(ShieldGenerator, Guid)>();
		var independent = new HashSet<Guid>();
		var groupIds = generators.SelectMany(g => g.Slots).Where(a => a.Group && a.GroupDefaults is not null)
			.Select(a => a.Id).ToHashSet();
		foreach (ShieldGenerator generator in generators)
			for (int i = 0; i < generator.Slots.Length; i++)
			{
				var slot = new Slot(generator, i);
				ShieldLayerAssignment a = slot.Assignment;
				if (!a.ValidShape || (a.Group && a.GroupDefaults is null)
				    || (!a.Group && (groupIds.Contains(a.Id) || !independent.Add(a.Id))) || !ids.Add((generator, a.Id)))
					slot.Assignment = new ShieldLayerAssignment();
				slots.Add(slot);
			}

		double outer = hull.Radius;
		int order = 0;
		foreach (Slot slot in slots)
		{
			if (slot.Assignment.Id == Guid.Empty) continue;
			double3 axes = hull.Axes(slot.Assignment);
			outer = Math.Max(outer, Math.Max(axes.X, Math.Max(axes.Y, axes.Z)));
			order = Math.Min(order, slot.Assignment.Order);
		}
		bool any = slots.Any(s => s.Assignment.Id != Guid.Empty);
		foreach (Slot slot in slots)
		{
			if (slot.Assignment.Id != Guid.Empty) continue;
			if (any) { outer += Clearance * 1.01; order--; }
			slot.Assignment = new ShieldLayerAssignment { Id = Guid.NewGuid(), Size = outer / hull.Radius, Order = order };
			any = true;
		}

		Layer[] layers = slots.GroupBy(slot => slot.Assignment.Id).Select(group =>
		{
			Slot[] members = group.ToArray();
			Slot latest = members.OrderByDescending(s => s.Assignment.Revision)
				.ThenByDescending(s => s.Assignment.EditId).First();
			ShieldLayerAssignment assignment = latest.Assignment;
			foreach (Slot member in members) member.Assignment = assignment;
			var profile = assignment.EffectiveProfile(latest.Generator.Defaults);
			double3 axes = hull.Axes(assignment);
			double area = ShieldShape.SurfaceArea(axes);
			return new Layer(assignment, profile, members, axes, area,
				!hull.HasExterior ? "No exterior mesh bounds available."
				: hull.Fits(axes) && double.IsFinite(area * profile.IdleWattsPerSquareMetre)
					? null : "Increase the radii to enclose the hull with clearance.");
		}).OrderBy(layer => layer.Assignment.Order).ThenBy(layer => layer.Assignment.Id).ToArray();

		for (int i = 0; i < layers.Length; i++)
			for (int j = i + 1; j < layers.Length; j++)
			{
				if (Outside(layers[i].Axes, layers[j].Axes)) continue;
				layers[i] = layers[i] with { Error = layers[i].Error ?? $"Must exceed layer {j + 1} on all axes." };
				layers[j] = layers[j] with { Error = layers[j].Error ?? $"Must fit inside layer {i + 1} on all axes." };
			}
		return layers;
	}

	internal static bool Outside(double3 outer, double3 inner)
		=> ShieldShape.Clears(outer, inner, Clearance);

}
