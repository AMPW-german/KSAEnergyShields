using System.Diagnostics;
using Brutal.Numerics;
using KSA;

namespace KSAEnergyShields;

internal sealed class BubblePreview(Vehicle craft, ShieldShape shape, IShieldHitAnimation? animation,
                                    ShieldColorCurve mainCurve, ShieldColorCurve hitCurve)
{
	internal const int MaxLayers = 4;
	internal const double LayerCapacityJoules = 10e6;
	internal const double LayerPointJoules = 3e6;
	private IShieldHitAnimation? _animation = animation;
	private readonly List<Layer> _layers = [];

	public Vehicle Craft { get; } = craft;
	internal ShieldShape Shape { get; private set; } = shape;
	internal IReadOnlyList<Layer> Layers => _layers;

	internal void SetStretch(double3 stretch) => Shape = new ShieldShape(stretch);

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
		if (absorbed > 0.0)
		{
			long now = Stopwatch.GetTimestamp();
			layer.Hits.Prune(now, HitLifetimeSeconds);
			layer.Hits.Add(areaDirection, absorbed, now);
		}
		return absorbed;
	}

	private double HitLifetimeSeconds { get; set; } = Lifetime(animation);

	private static double Lifetime(IShieldHitAnimation? effect)
	{
		if (effect is null) return 60.0;
		double seconds = effect.LifetimeSeconds;
		return double.IsFinite(seconds) && seconds > 0.0 ? Math.Min(seconds, 60.0) : 1.25;
	}

	internal void CollectSurfaces(Camera camera, ShieldSurfacePass.Canvas canvas)
	{
		double4x4 pose = Craft.GetMatrixAsmb2Ego(camera);
		double3 centre = Craft.CenterOfMassAsmb + Craft.MassToGeometryAsmb;
		double3 centreEgo = centre.Transform(pose);
		if (!double.IsFinite(centreEgo.X + centreEgo.Y + centreEgo.Z))
			return;

		doubleQuat egoToAsmb = Craft.Asmb2Ego.Inverse();
		double3 centreInSphere = Craft.Asmb2Ego * Shape.Unstretch(egoToAsmb * centreEgo);
		double3 axisX = Craft.Asmb2Ego * new double3(1, 0, 0);
		double3 axisY = Craft.Asmb2Ego * new double3(0, 1, 0);
		double3 axisZ = Craft.Asmb2Ego * new double3(0, 0, 1);
		double cameraRadius = Math.Sqrt(double3.Dot(centreInSphere, centreInSphere));
		long now = Stopwatch.GetTimestamp();

		// Enclosing layers exit beyond any entry into an inner layer on the same ray.
		for (int i = _layers.Count - 1; i >= 0; i--)
			if (Radius(_layers[i]) > cameraRadius) AddLayer(_layers[i]);
		for (int i = 0; i < _layers.Count; i++)
			if (Radius(_layers[i]) <= cameraRadius) AddLayer(_layers[i]);

		if (_animation is { } custom)
			DrawCustomHits(custom);

		void AddLayer(Layer layer)
		{
			int first = canvas.Zones.Count;
			if (_animation is null)
			{
				layer.Hits.Prune(now, HitLifetimeSeconds);
				float cutoff = (float)(1.0 - 2.0 * layer.Reserve.PatchPercent / 100.0);
				Span<(double Charge, ShieldSurfacePass.Zone Zone)> zones =
					stackalloc (double, ShieldSurfacePass.Zone)[layer.Hits.Hits.Count];
				int i = 0;
				foreach (ShieldHitField.Hit hit in layer.Hits.Hits)
				{
					double charge = layer.Reserve.LocalStress(hit.AreaDirection);
					double3 direction = Craft.Asmb2Ego * Shape.ParameterFromEqualArea(hit.AreaDirection);
					zones[i++] = (charge, new ShieldSurfacePass.Zone(
						new float4((float)direction.X, (float)direction.Y, (float)direction.Z, cutoff), ColourAt(charge)));
				}
				zones.Sort(static (left, right) => left.Charge.CompareTo(right.Charge));
				foreach (var zone in zones)
					canvas.Zones.Add(zone.Zone);
			}

			canvas.Items.Add(new ShieldSurfacePass.Surface(centreEgo, Radius(layer), axisX, axisY, axisZ,
				new double3(Shape.StretchX, Shape.StretchY, Shape.StretchZ),
				ColourAt(layer.Reserve.TotalStress), false, first, canvas.Zones.Count - first));
		}

		void DrawCustomHits(IShieldHitAnimation effect)
		{
			float4 highlight = mainCurve.Sample(1f);
			highlight.W = 1f;
			int first = canvas.Items.Count;
			try
			{
				foreach (Layer layer in _layers)
				{
					double radius = Radius(layer);
					layer.Hits.Prune(now, HitLifetimeSeconds);
					foreach (ShieldHitField.Hit hit in layer.Hits.Hits)
					{
						double3 parameter = Shape.ParameterFromEqualArea(hit.AreaDirection);
						double3 pointAsmb = centre + Shape.SurfacePoint(parameter, radius);
						var frame = new ShieldHitFrame(Craft, layer.Index, pointAsmb, pointAsmb.Transform(pose),
							Craft.Asmb2Ego * Shape.NormalFromParameter(parameter), radius, hit.EnergyJoules, LayerPointJoules,
							Stopwatch.GetElapsedTime(hit.AtTicks, now).TotalSeconds, highlight);
						effect.Draw(in frame, canvas);
					}
				}
			}
			catch (Exception exception)
			{
				canvas.Items.RemoveRange(first, canvas.Items.Count - first);
				Console.WriteLine($"[KSAEnergyShields] Hit animation failed; using the default: {exception}");
				_animation = null;
				HitLifetimeSeconds = Lifetime(null);
			}
		}
	}

	private float4 ColourAt(double charge)
		=> ShieldColorCurve.Blend(mainCurve.Sample((float)charge), hitCurve.Sample((float)charge));

	internal sealed class Layer(int index, double patchPercent)
	{
		internal int Index { get; } = index;
		internal ShieldReserve Reserve { get; } = new(LayerCapacityJoules, LayerPointJoules, patchPercent);
		internal ShieldHitField Hits { get; } = new();
		internal double3? LastPatchDirection { get; set; }
	}
}
