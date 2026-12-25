using Brutal.Numerics;
using KSA;

namespace KSAEnergyShields;

public readonly record struct PreviewContact(Vehicle Craft, double DistanceMetres, double3 OutwardNormalEcl,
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

	public static IEnumerable<PreviewContact> FindEntries(Vehicle source, double3 originEcl,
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

	public static double Absorb(object token, Int128 epoch, double incidentJoules, double3 outwardNormalEcl)
	{
		if (Active is not { } preview || preview.Craft.IsDisposed || token is not BubblePreview.Layer layer
		    || layer.Index >= preview.Layers.Count || !ReferenceEquals(preview.Layers[layer.Index], layer))
			return 0.0;

		return preview.Absorb(layer, epoch, incidentJoules, outwardNormalEcl);
	}
}
