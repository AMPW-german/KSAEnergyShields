using Brutal.Numerics;
using KSA;

namespace KSAEnergyShields;

public readonly record struct PreviewContact(Vehicle Craft, double DistanceMetres, double3 OutwardNormalEcl,
                                             object Token);

/// <summary>The preview-only boundary used by the optional combat adapter.</summary>
public static class ShieldPreview
{
	internal static BubblePreview? Active { get; set; }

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
