using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KSA;

namespace KSAEnergyShields;

public static partial class ShieldPreview
{
	private static IEnumerable<Vehicle> PoweredCraft() => PoweredShields.Snapshots().Select(s => s.Craft)
		.OrderBy(v => v.Id, StringComparer.Ordinal);

	private static IEnumerable<PreviewContact> PoweredEntries(Vehicle? source, double3 origin, double3 direction, double reach)
	{
		foreach (Vehicle craft in PoweredCraft())
		{
			if (ReferenceEquals(craft, source)) continue;
			doubleQuat rotation = craft.Asmb2Ego;
			doubleQuat local = rotation.Inverse();
			double3 fromAsmb = local * (origin - craft.GetPositionEcl()) + craft.CenterOfMassAsmb;
			double3 directionAsmb = local * direction;
			foreach (var shell in PoweredShields.ContactLayers(craft))
				if (shell.Shape.TryEntry(fromAsmb - shell.Centre, directionAsmb, shell.Radius, reach, out double distance, out double3 normal))
					yield return new PreviewContact(craft, distance, rotation * normal, shell.Token);
		}
	}

	private static IEnumerable<PreviewSweepContact> PoweredSweepEntries(Vehicle? source, Vehicle? target, double3 origin,
		double3 step, double offset, double duration)
	{
		foreach (Vehicle craft in PoweredCraft())
		{
			if (ReferenceEquals(craft, source) || (target is not null && !ReferenceEquals(craft, target))) continue;
			doubleQuat rotation = craft.Asmb2Ego;
			doubleQuat local = rotation.Inverse();
			double3 fromAsmb = local * (origin - craft.GetPositionEcl()) + craft.CenterOfMassAsmb;
			double3 stepAsmb = local * step;
			double3 delta = local * craft.GetVelocityEcl();
			foreach (var shell in PoweredShields.ContactLayers(craft))
				if (shell.Shape.TrySweepEntry(fromAsmb - shell.Centre, stepAsmb, delta, offset, duration,
					shell.Radius, out double fraction, out double3 normal))
					yield return new PreviewSweepContact(craft, fraction, rotation * normal, shell.Token);
		}
	}

	private static IEnumerable<PreviewAreaContact> PoweredAreaEntries(Vehicle receiver, double3 origin, double offset)
	{
		double3 receiverPosition = receiver.GetPositionEcl() + receiver.GetVelocityEcl() * offset;
		double3 path = receiverPosition + receiver.Asmb2Ego * receiver.MassToGeometryAsmb - origin;
		double length = Math.Sqrt(double3.Dot(path, path));
		if (!double.IsFinite(length) || !(length > 0)) yield break;
		foreach (Vehicle craft in PoweredCraft())
		{
			doubleQuat rotation = craft.Asmb2Ego;
			doubleQuat local = rotation.Inverse();
			double3 position = craft.GetPositionEcl() + craft.GetVelocityEcl() * offset;
			double3 fromAsmb = local * (origin - position) + craft.CenterOfMassAsmb;
			double3 receiverAsmb = local * (receiverPosition - position) + craft.CenterOfMassAsmb;
			double3 towardReceiver = local * (path / length);
			foreach (var shell in PoweredShields.ContactLayers(craft))
			{
				double3 from = fromAsmb - shell.Centre;
				double distance = Math.Sqrt(double3.Dot(from, from));
				if (!double.IsFinite(distance) || !(distance > 0)) continue;
				double3 towardCentre = -from / distance;
				if (!shell.Shape.TryEntry(from, towardCentre, shell.Radius, distance, out double entry, out double3 normal))
					continue;
				double pathEntry = entry;
				if (!ReferenceEquals(craft, receiver)
				    && (!shell.Shape.TryEntry(from, towardReceiver, shell.Radius, length, out pathEntry, out _)
				        || !Encloses(shell.Shape, shell.Radius, receiver, receiverAsmb - shell.Centre, local))) continue;
				yield return new PreviewAreaContact(craft, entry, distance, pathEntry, rotation * normal,
					shell.Shape.ProjectedArea(towardCentre, shell.Radius), shell.Token);
			}
		}
	}

	private static double PoweredProjectedArea(PoweredShields.Contact contact, double3 along)
	{
		double length = Math.Sqrt(double3.Dot(along, along));
		if (!double.IsFinite(length) || !(length > 0)) return 0;
		foreach (var shell in PoweredShields.ContactLayers(contact.Craft))
			if (shell.Token.Epoch == contact.Epoch && shell.Token.Equals(contact))
				return shell.Shape.ProjectedArea(contact.Craft.Asmb2Ego.Inverse() * (along / length), shell.Radius);
		return 0;
	}
}
