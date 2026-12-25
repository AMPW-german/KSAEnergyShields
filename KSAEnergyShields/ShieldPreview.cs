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
	internal static BubblePreview? Active { get; set; }
	internal static IEnumerable<string> AnimationIds => Animations.Keys;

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
		if (Active is not { } preview || preview.Craft.IsDisposed || ReferenceEquals(source, preview.Craft))
			yield break;

		Vehicle craft = preview.Craft;
		doubleQuat asmbToEcl = craft.Asmb2Ego;
		doubleQuat eclToAsmb = asmbToEcl.Inverse();
		double3 fromCentre = eclToAsmb * (originEcl - craft.GetPositionEcl()) - craft.MassToGeometryAsmb;
		double3 directionAsmb = eclToAsmb * unitDirectionEcl;
		for (int i = preview.Layers.Count - 1; i >= 0; i--)
		{
			BubblePreview.Layer layer = preview.Layers[i];
			if (preview.Shape.TryEntry(fromCentre, directionAsmb, preview.Radius(layer), reachMetres,
			                           out double distance, out double3 normalAsmb))
				yield return new PreviewContact(craft, distance, asmbToEcl * normalAsmb, layer);
		}
	}

	public static IEnumerable<PreviewSweepContact> FindSweepEntries(
		Vehicle? source, Vehicle? target, double3 startEcl, double3 stepEcl, double startOffsetSeconds,
		double durationSeconds)
	{
		if (Active is not { } preview || preview.Craft.IsDisposed || ReferenceEquals(source, preview.Craft)
		    || (target is not null && !ReferenceEquals(target, preview.Craft)))
			yield break;

		Vehicle craft = preview.Craft;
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
				yield return new PreviewSweepContact(craft, fraction, asmbToEcl * normalAsmb, layer);
		}
	}

	public static double ProjectedArea(object token, double3 alongEcl)
	{
		if (Active is not { } preview || token is not BubblePreview.Layer layer) return 0.0;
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
		if (Active is not { } preview || preview.Craft.IsDisposed || token is not BubblePreview.Layer layer
		    || layer.Index >= preview.Layers.Count || !ReferenceEquals(preview.Layers[layer.Index], layer))
			return 0.0;

		return preview.Absorb(layer, epoch, incidentJoules, outwardNormalEcl);
	}
}
