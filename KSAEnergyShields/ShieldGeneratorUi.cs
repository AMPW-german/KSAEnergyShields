using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace KSAEnergyShields;

internal static class ShieldGeneratorUi
{
	private sealed class Drafts
	{
		internal readonly Dictionary<int, Draft> Slots = [];
	}

	private sealed record Draft(ShieldLayerAssignment Source, float Size, float X, float Y, float Z, int Position)
	{
		internal string? Error;
		internal bool Split;
	}

	private static readonly ConditionalWeakTable<ShieldGenerator, Drafts> Edits = new();

	internal static void Draw(Part part)
	{
		if (part.Tree is not { } tree || part.SubtreeModules.Get<ShieldGenerator>().IsEmpty) return;
		lock (PoweredShields.SettingsGate)
		{
			PoweredShields.Snapshot? snapshot = PoweredShields.Read(tree);
			var hull = ShieldLayerLayout.FitHull(tree);
			ShieldLayerLayout.Layer[] layers = ShieldLayerLayout.Build(tree.Modules.Get<ShieldGenerator>().ToArray(), hull);
			foreach (ShieldGenerator generator in part.SubtreeModules.Get<ShieldGenerator>())
			{
				ImGui.PushID(generator.InstanceId.ToString());
				if (ImGui.CollapsingHeader("Shield generator", ImGuiTreeNodeFlags.DefaultOpen))
				{
					ImGui.Checkbox("Enabled", ref generator.Enabled);
					ImGui.Text($"Electrical cap: {generator.Watts:0.##} W");
					ImGui.TextDisabled(ShieldPressurePass.PoweredPressureAvailable
						? "Aerodynamic pressure paid in unconstrained flight." : "Powered pressure hook unavailable.");
					var (pending, lastPaid, shortfall) = PoweredShields.DeferredReadout(tree);
					ImGui.TextDisabled($"Vessel deferred draw: {pending:0.###} J reserved; {lastPaid:0.###} J paid at last commit.");
					if (shortfall > 0) ImGui.TextWrapped($"Deferred brownout: {shortfall:0.###} J unpaid. Radiation and combat protection suspended this interval.");
					for (int i = 0; i < generator.Slots.Length; i++)
					{
						ImGui.PushID(i);
						DrawSlot(generator, i, layers, hull, snapshot);
						ImGui.PopID();
					}
				}
				ImGui.PopID();
			}
		}
	}

	private static void DrawSlot(ShieldGenerator generator, int index, ShieldLayerLayout.Layer[] layers,
		ShieldLayerLayout.Hull hull, PoweredShields.Snapshot? snapshot)
	{
		var slot = new ShieldLayerLayout.Slot(generator, index);
		ShieldLayerAssignment assignment = slot.Assignment;
		int position = Array.FindIndex(layers, l => l.Assignment.Id == assignment.Id);
		if (position < 0) return;
		var layer = layers[position];
		PoweredShields.Surface? status = snapshot?.Surfaces.FirstOrDefault(s => s.Layer.Assignment.Id == assignment.Id);
		string label = status?.Status switch
		{
			ShieldPowerInterval.Status.InsufficientCapacity => "Insufficient generator capacity",
			ShieldPowerInterval.Status.InvalidGeometry => "Invalid geometry",
			ShieldPowerInterval.Status.Brownout => "Brownout",
			ShieldPowerInterval.Status.Online => $"Online, {status.DrawWatts:0.0} W drawn",
			_ => layer.Slots.Any(s => s.Generator.Enabled) ? "Waiting for powered simulation step" : "Off",
		};
		if (!ImGui.CollapsingHeader($"Slot {index + 1}: layer {position + 1} (outside first) - {label}###layer"))
		{
			if (layer.Error is { } reason) ImGui.TextWrapped(reason);
			return;
		}
		if (status?.Status == ShieldPowerInterval.Status.Brownout)
			ImGui.TextWrapped("Upkeep went unpaid. Check for charged batteries on the generator's electrical circuit.");
		var drafts = Edits.GetOrCreateValue(generator).Slots;
		if (!drafts.TryGetValue(index, out Draft? draft) || !ReferenceEquals(draft.Source, assignment))
			drafts[index] = draft = new Draft(assignment, (float)assignment.Size, (float)assignment.X,
				(float)assignment.Y, (float)assignment.Z, position + 1);

		if (ImGui.BeginCombo("Layer target", assignment.Group ? $"Group {position + 1}" : "Independent"))
		{
			if (ImGui.Selectable("Independent", !assignment.Group) && assignment.Group)
			{
				double outer = layers.Where(l => l != layer || layer.Slots.Length > 1)
					.Select(l => Math.Max(l.Axes.X, Math.Max(l.Axes.Y, l.Axes.Z))).DefaultIfEmpty(hull.Radius).Max();
				double size = (outer + ShieldLayerLayout.Clearance * 1.02) / hull.Radius;
				drafts[index] = draft = new Draft(assignment, (float)size, 1, 1, 1, 1) { Split = true };
			}
			if (!assignment.Group && ImGui.Selectable("Create group"))
				Write(layer, assignment with { Group = true, GroupDefaults = generator.Defaults });
			foreach (var target in layers.Where(l => l.Assignment.Group && l.Assignment.Id != assignment.Id))
			{
				if (!ImGui.Selectable($"Join group {Array.IndexOf(layers, target) + 1}##{target.Assignment.Id}")) continue;
				if (generator.Slots.Any(s => s.Id == target.Assignment.Id))
					draft.Error = "This generator already contributes to that group.";
				else slot.Assignment = target.Assignment;
			}
			ImGui.EndCombo();
		}
		if (!ReferenceEquals(slot.Assignment, assignment)) return;

		if (draft.Split)
		{
			ImGui.TextDisabled("Draft: make only this slot independent.");
			if (ImGui.Button("Cancel independent draft"))
			{
				drafts.Remove(index);
				return;
			}
		}
		float sizeDraft = draft.Size, x = draft.X, y = draft.Y, z = draft.Z;
		int order = draft.Position;
		bool changed = ImGui.InputFloat("Bubble size", ref sizeDraft);
		changed |= ImGui.InputFloat("Stretch X", ref x);
		changed |= ImGui.InputFloat("Stretch Y", ref y);
		changed |= ImGui.InputFloat("Stretch Z", ref z);
		changed |= ImGui.InputInt("Outside-to-inside position", ref order);
		int maxPosition = layers.Length + (draft.Split && layer.Slots.Length > 1 ? 1 : 0);
		if (changed)
			drafts[index] = draft = new Draft(assignment, sizeDraft, x, y, z, Math.Clamp(order, 1, maxPosition))
				{ Split = draft.Split };
		var candidate = (draft.Split ? new ShieldLayerAssignment { Id = assignment.Id } : assignment)
			with { Size = draft.Size, X = draft.X, Y = draft.Y, Z = draft.Z };
		double3 axes = hull.Axes(candidate);
		double area = ShieldShape.SurfaceArea(axes);
		double idleRate = draft.Split ? generator.Defaults.IdleWattsPerSquareMetre : layer.Profile.IdleWattsPerSquareMetre;
		if (candidate.ValidShape && double.IsFinite(area))
			ImGui.Text($"Radii {axes.X:0.00} x {axes.Y:0.00} x {axes.Z:0.00} m; {area:0.0} m2; upkeep {area * idleRate:0.0} W");
		if (ImGui.Button("Apply geometry and order"))
		{
			ShieldLayerLayout.Layer[] other = layers.Where(l => l != layer || (draft.Split && layer.Slots.Length > 1)).ToArray();
			int at = Math.Clamp(draft.Position - 1, 0, other.Length);
			draft.Error = !candidate.ValidShape || !double.IsFinite(area * idleRate) || !hull.Fits(axes)
				? "Radii must be finite and enclose the hull with clearance." : null;
			for (int i = 0; draft.Error is null && i < other.Length; i++)
			{
				if (i < at && !ShieldLayerLayout.Outside(other[i].Axes, axes))
					draft.Error = $"Every radius must be at least 0.10 m smaller than outer layer {i + 1}.";
				if (i >= at && !ShieldLayerLayout.Outside(axes, other[i].Axes))
					draft.Error = $"Every radius must be at least 0.10 m larger than inner layer {i + 2}.";
			}
			if (draft.Error is null)
			{
				if (!draft.Split && at == position) Write(layer, candidate);
				else
				{
					for (int i = 0; i < other.Length; i++) Write(other[i], other[i].Assignment with { Order = i < at ? i : i + 1 });
					if (draft.Split) slot.Assignment = candidate with { Id = Guid.NewGuid(), Order = at };
					else Write(layer, candidate with { Order = at });
				}
				return;
			}
		}
		if (draft.Error is { } error) ImGui.TextWrapped(error);
		if (layer.Error is { } invalid) ImGui.TextWrapped(invalid);
		if (draft.Split) return;

		float patch = (float)layer.Profile.PatchAreaPercent, pressure = (float)layer.Profile.DynamicPressureAbsorptionPercent;
		bool changedPatch = ImGui.SliderFloat("Patch area (%)", ref patch, 1, 100);
		bool changedPressure = ImGui.SliderFloat("Dynamic pressure absorption (%)", ref pressure, 0, 100);
		if (changedPatch || changedPressure)
			Write(layer, assignment with { PatchAreaOverride = changedPatch ? patch : assignment.PatchAreaOverride,
				PressureOverride = changedPressure ? pressure : assignment.PressureOverride });
		if (ImGui.Button(assignment.Group ? "Reset to group defaults" : "Reset to part defaults"))
			Write(layer, assignment with { PatchAreaOverride = -1, PressureOverride = -1 });

		string animation = layer.Profile.HitAnimationId;
		if (!ShieldPreview.HasHitAnimation(animation) || PoweredShieldRendering.FellBack(snapshot?.Craft, assignment.Id, animation))
			ImGui.TextDisabled($"Animation '{animation}' unavailable; using built-in effect.");
		if (status is not null)
		{
			ImGui.TextDisabled($"{status.DrawWatts:0.0} W drawn; {status.HeadroomWatts:0.0} W load headroom (shared across slots)");
			if (status.RequestedWork > 0)
				ImGui.TextDisabled($"Last interval: {status.DeliveredWork:0.0} / {status.RequestedWork:0.0} shield J paid");
		}
		double enabledCap = layer.Slots.Where(s => s.Generator.Enabled).Sum(s => s.Generator.Watts);
		foreach (var member in layer.Slots)
		{
			var share = status?.Members.FirstOrDefault(s => ReferenceEquals(s.Generator, member.Generator));
			double expected = member.Generator.Enabled && enabledCap > 0 ? area * layer.Profile.IdleWattsPerSquareMetre * member.Generator.Watts / enabledCap : 0;
			ImGui.TextDisabled($"{member.Generator.Parent.DisplayName} (slot {member.Index + 1}): " +
				$"{expected:0.0} W proposed, {share?.RequestedWatts ?? 0:0.0} requested, {share?.PaidWatts ?? 0:0.0} paid upkeep" +
				$"; {share?.TotalWatts ?? 0:0.0} W total generator draw");
		}
	}

	private static void Write(ShieldLayerLayout.Layer layer, ShieldLayerAssignment assignment)
	{
		var edited = assignment with { Revision = assignment.Revision + 1, EditId = Guid.NewGuid() };
		foreach (var slot in layer.Slots) slot.Generator.Slots[slot.Index] = edited;
	}
}
