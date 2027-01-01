using System.Threading;
using Brutal.Numerics;
using KSA;

namespace KSAEnergyShields;

public readonly record struct PreviewContact(Vehicle Craft, double DistanceMetres, double3 OutwardNormalEcl,
                                             object Token);
public readonly record struct PreviewSweepContact(Vehicle Craft, double Fraction, double3 OutwardNormalEcl,
                                                  object Token);
public readonly record struct PreviewAreaContact(Vehicle Owner, double EntryDistance, double CentreDistance,
                                                double PathEntryDistance, double3 OutwardNormalEcl,
                                                double ProjectedArea, object Token);

public static partial class ShieldPreview
{
	private static readonly Dictionary<string, Func<Vehicle, IShieldHitAnimation>> Animations = new(StringComparer.Ordinal);
	private static readonly List<BubblePreview> Bubbles = [];
	private static BubblePreview[] _pressureBubbles = [];
	internal static IReadOnlyList<BubblePreview> ActiveBubbles => Bubbles;
	internal static BubblePreview[] PressureBubbles => Volatile.Read(ref _pressureBubbles);
	internal static IEnumerable<string> AnimationIds => Animations.Keys;

	internal static BubblePreview? ForCraft(Vehicle craft)
	{
		if (PoweredShields.HasGenerators(craft.Parts)) return null;
		foreach (BubblePreview bubble in Bubbles)
			if (ReferenceEquals(bubble.Craft, craft)) return bubble;
		return null;
	}

	internal static bool Add(BubblePreview bubble)
	{
		if (bubble.Craft.IsDisposed || PoweredShields.HasGenerators(bubble.Craft.Parts) || ForCraft(bubble.Craft) is not null) return false;
		Bubbles.Add(bubble);
		PublishPressureBubbles();
		return true;
	}

	internal static void Remove(BubblePreview bubble)
	{
		if (Bubbles.Remove(bubble)) PublishPressureBubbles();
	}

	internal static void PruneDisposed()
	{
		if (Bubbles.RemoveAll(static bubble => bubble.Craft.IsDisposed || PoweredShields.HasGenerators(bubble.Craft.Parts)) > 0)
			PublishPressureBubbles();
	}

	internal static void Clear()
	{
		Bubbles.Clear();
		PublishPressureBubbles();
	}

	internal static BubblePreview? ForParts(PartTree parts)
	{
		if (PoweredShields.HasGenerators(parts)) return null;
		foreach (BubblePreview bubble in PressureBubbles)
			if (!bubble.Craft.IsDisposed && ReferenceEquals(bubble.Craft.Parts, parts))
				return bubble;
		return null;
	}

	public static IDisposable RegisterHitAnimation(string id, Func<Vehicle, IShieldHitAnimation> factory)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(id);
		ArgumentNullException.ThrowIfNull(factory);
		if (id == ShieldGeneratorProfile.DefaultAnimation) throw new ArgumentException("Reserved animation ID.", nameof(id));
		Animations.Add(id, factory);
		return new AnimationRegistration(id);
	}

	internal static bool HasHitAnimation(string id) => id == ShieldGeneratorProfile.DefaultAnimation || Animations.ContainsKey(id);
	internal static IShieldHitAnimation? CreateHitAnimation(Vehicle craft, string id)
		=> Animations.TryGetValue(id, out var factory) ? factory(craft) : null;

	internal static BubblePreview CreateBubble(Vehicle craft, double3 stretch, string? animationId,
	                                          ShieldColorCurve mainCurve, ShieldColorCurve hitCurve)
	{
		var shape = new ShieldShape(stretch);
		if (animationId is not null && Animations.TryGetValue(animationId, out var factory))
		{
			try
			{
				return new BubblePreview(craft, shape, factory(craft), mainCurve, hitCurve);
			}
			catch (Exception exception)
			{
				Console.WriteLine($"[KSAEnergyShields] Could not create '{animationId}'; using the default: {exception}");
			}
		}
		return new BubblePreview(craft, shape, null, mainCurve, hitCurve);
	}

	private sealed class AnimationRegistration(string id) : IDisposable
	{
		private bool _disposed;

		public void Dispose()
		{
			if (_disposed) return;
			Animations.Remove(id);
			_disposed = true;
		}
	}

	public static IEnumerable<PreviewContact> FindEntries(Vehicle? source, double3 originEcl,
	                                                      double3 unitDirectionEcl, double reachMetres)
	{
		foreach (PreviewContact contact in PoweredEntries(source, originEcl, unitDirectionEcl, reachMetres))
			yield return contact;
		foreach (BubblePreview preview in Bubbles)
		{
			Vehicle craft = preview.Craft;
			if (craft.IsDisposed || PoweredShields.HasGenerators(craft.Parts) || ReferenceEquals(source, craft)) continue;

			doubleQuat asmbToEcl = craft.Asmb2Ego;
			doubleQuat eclToAsmb = asmbToEcl.Inverse();
			double3 fromCentre = eclToAsmb * (originEcl - craft.GetPositionEcl()) - craft.MassToGeometryAsmb;
			double3 directionAsmb = eclToAsmb * unitDirectionEcl;
			for (int i = preview.Layers.Count - 1; i >= 0; i--)
			{
				BubblePreview.Layer layer = preview.Layers[i];
				if (preview.Shape.TryEntry(fromCentre, directionAsmb, preview.Radius(layer), reachMetres,
				                           out double distance, out double3 normalAsmb))
					yield return new PreviewContact(craft, distance, asmbToEcl * normalAsmb,
						new LayerContact(preview, layer));
			}
		}
	}

	public static IEnumerable<PreviewSweepContact> FindSweepEntries(
		Vehicle? source, Vehicle? target, double3 startEcl, double3 stepEcl, double startOffsetSeconds,
		double durationSeconds)
	{
		foreach (PreviewSweepContact contact in PoweredSweepEntries(source, target, startEcl, stepEcl, startOffsetSeconds, durationSeconds))
			yield return contact;
		foreach (BubblePreview preview in Bubbles)
		{
			Vehicle craft = preview.Craft;
			if (craft.IsDisposed || PoweredShields.HasGenerators(craft.Parts) || ReferenceEquals(source, craft)
			    || (target is not null && !ReferenceEquals(target, craft))) continue;

			doubleQuat asmbToEcl = craft.Asmb2Ego;
			doubleQuat eclToAsmb = asmbToEcl.Inverse();
			double3 fromCentre = eclToAsmb * (startEcl - craft.GetPositionEcl()) - craft.MassToGeometryAsmb;
			double3 step = eclToAsmb * stepEcl;
			double3 velocity = eclToAsmb * craft.GetVelocityEcl();
			for (int i = preview.Layers.Count - 1; i >= 0; i--)
			{
				BubblePreview.Layer layer = preview.Layers[i];
				if (preview.Shape.TrySweepEntry(fromCentre, step, velocity, startOffsetSeconds, durationSeconds,
				                                preview.Radius(layer), out double fraction, out double3 normalAsmb))
					yield return new PreviewSweepContact(craft, fraction, asmbToEcl * normalAsmb,
						new LayerContact(preview, layer));
			}
		}
	}

	public static double ProjectedArea(object token, double3 alongEcl)
	{
		if (token is PoweredShields.Contact powered)
			return PoweredProjectedArea(powered, alongEcl);
		if (token is not LayerContact contact || !IsCurrent(contact)) return 0.0;
		BubblePreview preview = contact.Bubble;
		BubblePreview.Layer layer = contact.Layer;
		double length = Math.Sqrt(double3.Dot(alongEcl, alongEcl));
		if (!(length > 0.0)) return 0.0;
		double3 unitAsmb = preview.Craft.Asmb2Ego.Inverse() * (alongEcl / length);
		double3 unstretched = preview.Shape.Unstretch(unitAsmb);
		double radius = preview.Radius(layer);
		return Math.PI * radius * radius * preview.Shape.StretchX * preview.Shape.StretchY * preview.Shape.StretchZ
		       * Math.Sqrt(double3.Dot(unstretched, unstretched));
	}

	public static IEnumerable<PreviewAreaContact> FindAreaEntries(Vehicle receiver, double3 originEcl, double offsetSeconds)
	{
		foreach (PreviewAreaContact contact in PoweredAreaEntries(receiver, originEcl, offsetSeconds))
			yield return contact;
		double3 receiverPosition = receiver.GetPositionEcl() + receiver.GetVelocityEcl() * offsetSeconds;
		double3 path = receiverPosition + receiver.Asmb2Ego * receiver.MassToGeometryAsmb - originEcl;
		double pathLength = Math.Sqrt(double3.Dot(path, path));
		if (!(pathLength > 0.0) || !double.IsFinite(pathLength)) yield break;
		foreach (BubblePreview bubble in Bubbles)
		{
			Vehicle owner = bubble.Craft;
			if (owner.IsDisposed || PoweredShields.HasGenerators(owner.Parts)) continue;
			doubleQuat eclToAsmb = owner.Asmb2Ego.Inverse();
			double3 position = owner.GetPositionEcl() + owner.GetVelocityEcl() * offsetSeconds;
			double3 origin = eclToAsmb * (originEcl - position) - owner.MassToGeometryAsmb;
			double distance = Math.Sqrt(double3.Dot(origin, origin));
			if (!(distance > 0.0) || !double.IsFinite(distance)) continue;
			double3 towardCentre = -origin / distance;
			double3 receiverOffset = eclToAsmb * (receiverPosition - position) - owner.MassToGeometryAsmb;
			double3 towardReceiver = eclToAsmb * (path / pathLength);
			foreach (BubblePreview.Layer layer in bubble.Layers)
			{
				double radius = bubble.Radius(layer);
				if (!bubble.Shape.TryEntry(origin, towardCentre, radius, distance, out double entry, out double3 normal))
					continue;
				double pathEntry = entry;
				if (!ReferenceEquals(receiver, owner))
				{
					if (!bubble.Shape.TryEntry(origin, towardReceiver, radius, pathLength, out pathEntry, out _)
					    || !Encloses(bubble.Shape, radius, receiver, receiverOffset, eclToAsmb))
						continue;
				}
				// The receiver ray orders crossings; the owner ray keeps the sampled load common to all guests.
				var token = new LayerContact(bubble, layer);
				double3 eclDirection = owner.Asmb2Ego * towardCentre;
				yield return new PreviewAreaContact(owner, entry, distance, pathEntry, owner.Asmb2Ego * normal,
					ProjectedArea(token, eclDirection), token);
			}
		}
	}

	private static bool Encloses(ShieldShape shape, double radius, Vehicle receiver, double3 offset, doubleQuat toShell)
	{
		doubleQuat receiverToShell = toShell * receiver.Asmb2Ego;
		double3 centreOfMass = receiver.CenterOfMassAsmb;
		ReadOnlySpan<Part> parts = receiver.Parts.Parts;
		bool hasExterior = false;
		foreach (Part part in parts)
		{
			if (part.IsAttachedInternal) continue;
			var (min, max) = part.BoundingBoxVehicleAsmb;
			hasExterior = true;
			if (!shape.ContainsBox(min - centreOfMass, max - centreOfMass, receiverToShell, offset, radius))
				return false;
		}
		return hasExterior;
	}

	public static double AbsorbArea(object token, Int128 epoch, double incidentJoules, double3 originEcl,
	                               double3 outwardNormalEcl, double offsetSeconds)
	{
		if (token is PoweredShields.Contact powered)
			return PoweredShields.AbsorbContact(powered, epoch, incidentJoules, outwardNormalEcl, true, originEcl, offsetSeconds);
		if (token is not LayerContact contact || !IsCurrent(contact)) return 0.0;
		Vehicle owner = contact.Bubble.Craft;
		doubleQuat toAsmb = owner.Asmb2Ego.Inverse();
		double3 origin = toAsmb * (originEcl - owner.GetPositionEcl() - owner.GetVelocityEcl() * offsetSeconds)
			- owner.MassToGeometryAsmb;
		return contact.Bubble.AbsorbArea(contact.Layer, epoch, incidentJoules, origin, toAsmb * outwardNormalEcl);
	}

	public static double Absorb(object token, Int128 epoch, double incidentJoules, double3 outwardNormalEcl)
		=> Absorb(token, epoch, incidentJoules, outwardNormalEcl, true);

	public static double Absorb(object token, Int128 epoch, double incidentJoules, double3 outwardNormalEcl, bool impulse)
	{
		if (token is PoweredShields.Contact powered)
			return PoweredShields.AbsorbContact(powered, epoch, incidentJoules, outwardNormalEcl, impulse);
		if (token is not LayerContact contact || !IsCurrent(contact)) return 0.0;
		return contact.Bubble.Absorb(contact.Layer, epoch, incidentJoules, outwardNormalEcl);
	}

	private static bool IsCurrent(LayerContact contact)
		=> Bubbles.Contains(contact.Bubble) && !contact.Bubble.Craft.IsDisposed
		   && !PoweredShields.HasGenerators(contact.Bubble.Craft.Parts)
		   && contact.Layer.Index < contact.Bubble.Layers.Count
		   && ReferenceEquals(contact.Bubble.Layers[contact.Layer.Index], contact.Layer);

	private static void PublishPressureBubbles() => Volatile.Write(ref _pressureBubbles, Bubbles.ToArray());

	private readonly record struct LayerContact(BubblePreview Bubble, BubblePreview.Layer Layer);
}
