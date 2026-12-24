using System.Diagnostics;
using Brutal.Numerics;
using KSA;

namespace KSAEnergyShields;

internal sealed class BubblePreview(Vehicle craft, ShieldShape shape)
{
	internal const int MaxLayers = 4;
	internal const double LayerCapacityJoules = 10e6;
	internal const double LayerPointJoules = 3e6;
	private const double HitLifetimeSeconds = 1.25;
	private readonly List<Layer> _layers = [];
	private float4 _highlightColour = new(0.08f, 0.42f, 1f, 1f);

	public Vehicle Craft { get; } = craft;
	internal ShieldShape Shape { get; private set; } = shape;
	internal IReadOnlyList<Layer> Layers => _layers;

	internal void SetStretch(double stretchX) => Shape = new ShieldShape(stretchX);
	internal void SetHighlightColour(float4 colour) => _highlightColour = colour;

	internal void AddLayer(double patchPercent, Int128 epoch)
	{
		if (_layers.Count >= MaxLayers) return;
		var layer = new Layer(_layers.Count, patchPercent);
		layer.Reserve.Advance(epoch);
		_layers.Add(layer);
	}

	internal void Advance(Int128 epoch)
	{
		foreach (Layer layer in _layers) layer.Reserve.Advance(epoch);
	}

	internal double Radius(Layer layer)
		=> Math.Max(double.IsFinite(Craft.MeanRadius) ? Craft.MeanRadius : 0.0, 2.0) * (1.25 + layer.Index * 0.2);

	internal double Absorb(Layer layer, Int128 epoch, double incidentJoules, double3 outwardNormalEcl)
	{
		double3 normalAsmb = Craft.Asmb2Ego.Inverse() * outwardNormalEcl;
		double3 parameter = Shape.ParameterFromNormal(normalAsmb);
		double3 areaDirection = Shape.EqualAreaDirection(parameter);
		double absorbed = layer.Reserve.Absorb(epoch, areaDirection, incidentJoules);
		layer.LastPatchDirection = areaDirection;
		if (absorbed > 0.0) layer.Hits.Add(areaDirection, absorbed, Stopwatch.GetTimestamp());
		return absorbed;
	}

	public void Draw()
	{
		if (Program.GetMainCamera() is not { } camera || Program.GizmosRenderer is not { } renderer)
			return;

		double4x4 pose = Craft.GetMatrixAsmb2Ego(camera);
		double3 centre = Craft.CenterOfMassAsmb + Craft.MassToGeometryAsmb;
		double3 centreEgo = centre.Transform(pose);
		if (!double.IsFinite(centreEgo.X + centreEgo.Y + centreEgo.Z))
			return;

		foreach (Layer layer in _layers)
		{
			double radius = Radius(layer);
			DrawLayer(layer, radius);
			layer.Hits.Prune(Stopwatch.GetTimestamp(), HitLifetimeSeconds);
			foreach (ShieldHitField.Hit hit in layer.Hits.Hits)
				DrawHit(hit, radius);
		}

		void DrawLayer(Layer layer, double radius)
		{
			float4 tint = LayerTint(layer);
			if (Shape.StretchX == 1.0)
				renderer.DrawSphere(centreEgo, (float)radius, new float4(tint.X, tint.Y, tint.Z, 0.045f));

			doubleQuat eclToAsmb = Craft.Asmb2Ego.Inverse();
			double3 rightAsmb = eclToAsmb * camera.GetRightEcl();
			double3 upAsmb = eclToAsmb * camera.GetUpEcl();
			double3 edgeParameter = Shape.ParameterFromNormal(rightAsmb);
			double3 edgeEgo = (centre + Shape.SurfacePoint(edgeParameter, radius)).Transform(pose);
			float2 centreScreen = camera.EgoToScreen(centreEgo, ignoreBehind: true);
			float2 edgeScreen = camera.EgoToScreen(edgeEgo, ignoreBehind: true);
			double screenRadius = Math.Sqrt(
				(edgeScreen.X - centreScreen.X) * (edgeScreen.X - centreScreen.X)
				+ (edgeScreen.Y - centreScreen.Y) * (edgeScreen.Y - centreScreen.Y));
			int segments = SegmentCount(screenRadius);
			float4 edgeColour = new(tint.X, tint.Y, tint.Z, 0.35f);

			DrawRing(rightAsmb, upAsmb);
			DrawRing(new double3(1, 0, 0), new double3(0, 1, 0));
			DrawRing(new double3(1, 0, 0), new double3(0, 0, 1));
			DrawRing(new double3(0, 1, 0), new double3(0, 0, 1));

			void DrawRing(double3 axisA, double3 axisB)
			{
				double3 previous = SurfacePoint(axisA, axisB, 0.0);
				for (int i = 1; i <= segments; i++)
				{
					double angle = Math.Tau * i / segments;
					double3 next = SurfacePoint(axisA, axisB, angle);
					renderer.DrawLine(previous, next, edgeColour);
					previous = next;
				}
			}

			double3 SurfacePoint(double3 axisA, double3 axisB, double angle)
			{
				double3 normal = axisA * Math.Cos(angle) + axisB * Math.Sin(angle);
				double3 parameter = Shape.ParameterFromNormal(normal);
				return (centre + Shape.SurfacePoint(parameter, radius)).Transform(pose);
			}
		}

		void DrawHit(ShieldHitField.Hit hit, double radius)
		{
			double age = Stopwatch.GetElapsedTime(hit.AtTicks).TotalSeconds;
			if (age > HitLifetimeSeconds) return;

			double3 parameter = Shape.ParameterFromEqualArea(hit.AreaDirection);
			double3 pointEgo = (centre + Shape.SurfacePoint(parameter, radius)).Transform(pose);
			float markerRadius = (float)ShieldHitField.MarkerRadius(radius, hit.EnergyJoules, LayerPointJoules);
			float alpha = (float)Math.Exp(-age / 0.48);
			renderer.DrawSphere(pointEgo, markerRadius,
				new float4(_highlightColour.X, _highlightColour.Y, _highlightColour.Z, alpha));
		}

		float4 LayerTint(Layer layer)
		{
			if (layer.Reserve.RemainingJoules > 0.0) return _highlightColour;
			return new float4(0.25f, 0.3f, 0.38f, 1f);
		}
	}

	private static int SegmentCount(double projectedRadius)
	{
		if (!double.IsFinite(projectedRadius) || projectedRadius <= 0.0) return 24;
		double required = Math.PI * Math.Sqrt(projectedRadius / 0.5);
		return required >= 512.0 ? 512 : Math.Max(24, (int)Math.Ceiling(required));
	}

	internal sealed class Layer(int index, double patchPercent)
	{
		internal int Index { get; } = index;
		internal ShieldReserve Reserve { get; } = new(LayerCapacityJoules, LayerPointJoules, patchPercent);
		internal ShieldHitField Hits { get; } = new();
		internal double3? LastPatchDirection { get; set; }
	}
}
