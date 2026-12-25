using System.Diagnostics;
using Brutal.Numerics;
using KSA;

namespace KSAEnergyShields;

internal sealed class BubblePreview(Vehicle craft, ShieldShape shape, IShieldHitAnimation animation)
{
	internal const int MaxLayers = 4;
	internal const double LayerCapacityJoules = 10e6;
	internal const double LayerPointJoules = 3e6;
	private IShieldHitAnimation _animation = animation;
	private readonly List<Layer> _layers = [];
	private float4 _highlightColour = new(0.08f, 0.42f, 1f, 1f);

	public Vehicle Craft { get; } = craft;
	internal ShieldShape Shape { get; private set; } = shape;
	internal IReadOnlyList<Layer> Layers => _layers;

	internal void SetStretch(double3 stretch) => Shape = new ShieldShape(stretch);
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
		if (absorbed > 0.0)
		{
			long now = Stopwatch.GetTimestamp();
			layer.Hits.Prune(now, HitLifetimeSeconds);
			layer.Hits.Add(areaDirection, absorbed, now);
		}
		return absorbed;
	}

	private double HitLifetimeSeconds { get; set; } = Lifetime(animation);

	private static double Lifetime(IShieldHitAnimation effect)
	{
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
			if (Radius(_layers[i]) > cameraRadius) AddShell(_layers[i]);
		for (int i = 0; i < _layers.Count; i++)
			if (Radius(_layers[i]) <= cameraRadius) AddShell(_layers[i]);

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
					Stopwatch.GetElapsedTime(hit.AtTicks, now).TotalSeconds, _highlightColour);
				int first = canvas.Items.Count;
				try
				{
					_animation.Draw(in frame, canvas);
				}
				catch (Exception exception)
				{
					canvas.Items.RemoveRange(first, canvas.Items.Count - first);
					Console.WriteLine($"[KSAEnergyShields] Hit animation failed; using the default: {exception}");
					_animation = new DefaultShieldHitAnimation();
					HitLifetimeSeconds = Lifetime(_animation);
					_animation.Draw(in frame, canvas);
				}
			}
		}

		void AddShell(Layer layer)
		{
			float4 tint = layer.Reserve.RemainingJoules > 0.0 ? _highlightColour : new float4(0.25f, 0.3f, 0.38f, 1f);
			tint.W = 0.24f;
			canvas.Items.Add(new ShieldSurfacePass.Surface(centreEgo, Radius(layer), axisX, axisY, axisZ,
				new double3(Shape.StretchX, Shape.StretchY, Shape.StretchZ), tint, false));
		}
	}

	internal sealed class Layer(int index, double patchPercent)
	{
		internal int Index { get; } = index;
		internal ShieldReserve Reserve { get; } = new(LayerCapacityJoules, LayerPointJoules, patchPercent);
		internal ShieldHitField Hits { get; } = new();
		internal double3? LastPatchDirection { get; set; }
	}
}
