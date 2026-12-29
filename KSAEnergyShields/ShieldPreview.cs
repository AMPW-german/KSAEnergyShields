using Brutal.Numerics;
using KSA;

namespace KSAEnergyShields;

public readonly record struct PreviewContact(Vehicle Craft, double DistanceMetres, double3 OutwardNormalEcl,
                                             object Token);
public readonly record struct PreviewSweepContact(Vehicle Craft, double Fraction, double3 OutwardNormalEcl,
                                                  object Token);

public static class ShieldPreview
{
	private static readonly Dictionary<string, Func<Vehicle, IShieldHitAnimation>> Animations = new(StringComparer.Ordinal);
	private static readonly List<BubblePreview> Bubbles = [];
	internal static IReadOnlyList<BubblePreview> ActiveBubbles => Bubbles;
	internal static IEnumerable<string> AnimationIds => Animations.Keys;

	internal static BubblePreview? ForCraft(Vehicle craft)
	{
		foreach (BubblePreview bubble in Bubbles)
			if (ReferenceEquals(bubble.Craft, craft)) return bubble;
		return null;
	}

	internal static bool Add(BubblePreview bubble)
	{
		if (bubble.Craft.IsDisposed || ForCraft(bubble.Craft) is not null) return false;
		Bubbles.Add(bubble);
		return true;
	}

	internal static void Remove(BubblePreview bubble) => Bubbles.Remove(bubble);

	internal static void PruneDisposed() => Bubbles.RemoveAll(static bubble => bubble.Craft.IsDisposed);

	internal static void Clear() => Bubbles.Clear();

	public static IDisposable RegisterHitAnimation(string id, Func<Vehicle, IShieldHitAnimation> factory)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(id);
		ArgumentNullException.ThrowIfNull(factory);
		Animations.Add(id, factory);
		return new AnimationRegistration(id);
	}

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
		foreach (BubblePreview preview in Bubbles)
		{
			Vehicle craft = preview.Craft;
			if (craft.IsDisposed || ReferenceEquals(source, craft)) continue;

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
		foreach (BubblePreview preview in Bubbles)
		{
			Vehicle craft = preview.Craft;
			if (craft.IsDisposed || ReferenceEquals(source, craft)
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

	public static double Absorb(object token, Int128 epoch, double incidentJoules, double3 outwardNormalEcl)
	{
		if (token is not LayerContact contact || !IsCurrent(contact)) return 0.0;
		return contact.Bubble.Absorb(contact.Layer, epoch, incidentJoules, outwardNormalEcl);
	}

	private static bool IsCurrent(LayerContact contact)
		=> Bubbles.Contains(contact.Bubble) && !contact.Bubble.Craft.IsDisposed
		   && contact.Layer.Index < contact.Bubble.Layers.Count
		   && ReferenceEquals(contact.Bubble.Layers[contact.Layer.Index], contact.Layer);

	private readonly record struct LayerContact(BubblePreview Bubble, BubblePreview.Layer Layer);
}
