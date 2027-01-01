using System.Diagnostics;
using System.Threading;
using Brutal.Numerics;
using KSA;

namespace KSAEnergyShields;

internal sealed class BubblePreview(Vehicle craft, ShieldShape shape, IShieldHitAnimation? animation,
                                    ShieldColorCurve mainCurve, ShieldColorCurve hitCurve)
{
	internal const int MaxLayers = 8;
    internal const double LayerCapacityJoules = 10e6;
    internal const double LayerPointJoules = 3e6;
    private IShieldHitAnimation? _animation = animation;
	private readonly object _pressureGate = new();
	private readonly List<Layer> _layers = [];
	private float _dynamicPressureAbsorptionPercent;
	private Int128? _effectivePressureEpoch;
	private double _effectivePeakPressurePa;
	private Int128? _radiationEpoch;
	private RadiationReadout _radiation = new(0.0, 0.0, 1.0);

	public Vehicle Craft { get; } = craft;
	internal ShieldShape Shape { get; private set; } = shape;
	internal IReadOnlyList<Layer> Layers => _layers;
	internal float DynamicPressureAbsorptionPercent => Volatile.Read(ref _dynamicPressureAbsorptionPercent);
	internal PressureReadout LastPressureReadout
	{
		get
		{
			lock (_pressureGate) return _lastPressureReadout;
		}
	}
	private PressureReadout _lastPressureReadout;
	internal RadiationReadout LastRadiationReadout
	{
		get
		{
			lock (_pressureGate) return _radiation;
		}
	}

	internal void SetStretch(double3 stretch)
	{
		lock (_pressureGate) Shape = new ShieldShape(stretch);
	}

	internal void SetDynamicPressureAbsorptionPercent(float percent)
		=> Volatile.Write(ref _dynamicPressureAbsorptionPercent,
			float.IsFinite(percent) ? Math.Clamp(percent, 0f, 100f) : 0f);

	internal void AddLayer(double patchPercent, double localRecoveryDelaySeconds, ShieldHardening hardening, Int128 epoch)
	{
		lock (_pressureGate)
		{
			if (_layers.Count >= MaxLayers) return;
			var layer = new Layer(_layers.Count, patchPercent, localRecoveryDelaySeconds, hardening);
			layer.Reserve.Advance(epoch);
			_layers.Add(layer);
			_radiationEpoch ??= epoch;
		}
	}

	internal void Advance(Int128 epoch)
	{
		lock (_pressureGate)
			foreach (Layer layer in _layers)
				lock (layer.Sync)
					layer.Reserve.Advance(epoch);
	}

	internal double Radius(Layer layer)
		=> Math.Max(double.IsFinite(Craft.MeanRadius) ? Craft.MeanRadius : 0.0, 2.0) * (1.25 + layer.Index * 0.2);

	internal double PressureProjectedArea(double3 unitFlowDirection)
	{
		lock (_pressureGate)
			return _layers.Count == 0 ? 0.0 : Shape.ProjectedArea(unitFlowDirection, Radius(_layers[^1]));
	}

	internal void RecordEffectiveDynamicPressure(Int128 epoch, double pressurePa)
	{
		if (!double.IsFinite(pressurePa) || pressurePa < 0.0) return;
		lock (_pressureGate)
		{
			if (_effectivePressureEpoch != epoch)
			{
				_effectivePressureEpoch = epoch;
				_effectivePeakPressurePa = 0.0;
			}
			_effectivePeakPressurePa = Math.Max(_effectivePeakPressurePa, pressurePa);
		}
	}

	internal bool TryGetEffectivePeakPressure(Int128 epoch, out double pressurePa)
	{
		lock (_pressureGate)
		{
			pressurePa = _effectivePeakPressurePa;
			return _effectivePressureEpoch == epoch;
		}
	}

	internal void RecordPressureReadout(double density, double speed, double area, double dt,
	                                  double requestedJoules, double absorbedJoules)
	{
		lock (_pressureGate)
			_lastPressureReadout = new PressureReadout(density, speed, area, dt, requestedJoules, absorbedJoules);
	}

	internal double AbsorbDynamicPressure(Int128 epoch, double incidentJoules, double3 unitFlowDirection)
	{
		if (!double.IsFinite(incidentJoules) || !(incidentJoules > 0.0)) return 0.0;
		lock (_pressureGate)
		{
			double absorbed = 0.0;
			double remaining = incidentJoules;
			for (int i = _layers.Count - 1; i >= 0 && remaining > 0.0; i--)
			{
				Layer layer = _layers[i];
				lock (layer.Sync)
				{
					ShieldLoad load = layer.Reserve.Absorb(epoch, unitFlowDirection, remaining, null, 100.0, default);
					layer.LastLoad = load;
					layer.LastCoverage = 100.0;
					absorbed += load.Blocked;
					remaining -= load.Blocked;
				}
			}
			return absorbed;
		}
	}

	internal double PendingRadiationSeconds(Int128 epoch)
	{
		lock (_pressureGate)
			return _radiationEpoch is { } previous && epoch > previous ? (double)(epoch - previous) / 1e9 : 0.0;
	}

	internal double RadiationTransmissionAt(Int128 epoch)
	{
		lock (_pressureGate)
			return _radiationEpoch == epoch ? _radiation.Transmission : 1.0;
	}

	internal double AbsorbRadiation(Int128 epoch, ShieldRadiationBudget budget)
	{
		lock (_pressureGate)
		{
			if (_radiationEpoch is not { } previous || epoch <= previous)
				return _radiationEpoch == epoch ? _radiation.Transmission : 1.0;

			double remaining = budget.RequestedJoules;
			double absorbed = 0.0;
			for (int i = _layers.Count - 1; i >= 0 && remaining > 0.0; i--)
			{
				Layer layer = _layers[i];
				lock (layer.Sync)
				{
					double blocked = layer.Reserve.AbsorbDistributed(epoch, remaining).Blocked;
					absorbed += blocked;
					remaining -= blocked;
				}
			}

			_radiationEpoch = epoch;
			double transmission = budget.Transmission(remaining);
			_radiation = new RadiationReadout(budget.RequestedJoules, absorbed, transmission);
			return transmission;
		}
	}

	internal readonly record struct RadiationReadout(double RequestedJoules, double AbsorbedJoules, double Transmission);

	internal double Absorb(Layer layer, Int128 epoch, double incidentJoules, double3 outwardNormalEcl)
	{
		double3 normalAsmb = Craft.Asmb2Ego.Inverse() * outwardNormalEcl;
		double3 parameter = Shape.ParameterFromNormal(normalAsmb);
		double3 areaDirection = Shape.EqualAreaDirection(parameter);
		return ApplyLoad(layer, epoch, incidentJoules, areaDirection, 0.0, default);
	}

	internal double AbsorbArea(Layer layer, Int128 epoch, double incidentJoules, double3 originAsmb, double3 entryNormalAsmb)
	{
		Span<ShieldShape.Exposure> exposure = stackalloc ShieldShape.Exposure[ShieldShape.ExposureSampleCount];
		var (direction, percent) = Shape.SampleExposure(originAsmb, Radius(layer),
			Shape.ParameterFromNormal(entryNormalAsmb), exposure);
		return ApplyLoad(layer, epoch, incidentJoules, direction, percent, exposure);
	}

	private double ApplyLoad(Layer layer, Int128 epoch, double incidentJoules, double3 areaDirection,
	                         double coverage, ReadOnlySpan<ShieldShape.Exposure> exposure)
	{
		lock (layer.Sync)
		{
			ShieldLoad load = layer.Reserve.Absorb(epoch, areaDirection, incidentJoules, Shape, coverage, exposure);
			layer.LastLoad = load;
			layer.LastCoverage = coverage;
			if (coverage <= layer.Reserve.PatchPercent)
			{
				layer.LastPatchDirection = areaDirection;
				if (load.Blocked > 0.0)
				{
					long now = Stopwatch.GetTimestamp();
					ShieldReserve? patchReserve = _animation is null ? layer.Reserve : null;
					layer.Hits.Prune(now, HitLifetimeSeconds, patchReserve);
					layer.Hits.Add(areaDirection, load.Blocked, now, patchReserve);
				}
			}
			return load.Blocked;
		}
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

		double3 axisX = Craft.Asmb2Ego * new double3(1, 0, 0);
		double3 axisY = Craft.Asmb2Ego * new double3(0, 1, 0);
		double3 axisZ = Craft.Asmb2Ego * new double3(0, 0, 1);
		long now = Stopwatch.GetTimestamp();

		foreach (Layer layer in _layers)
			lock (layer.Sync)
				AddLayer(layer);

		if (_animation is { } custom)
			DrawCustomHits(custom);

		void AddLayer(Layer layer)
		{
			int first = canvas.Zones.Count;
			if (_animation is null)
			{
				layer.Hits.Prune(now, HitLifetimeSeconds, layer.Reserve);
				Span<(double Charge, ShieldSurfacePass.Zone Zone)> zones =
					stackalloc (double, ShieldSurfacePass.Zone)[layer.Hits.Hits.Count];
				int i = 0;
				foreach (ShieldHitField.Hit hit in layer.Hits.Hits)
				{
					double charge = layer.Reserve.LocalStress(hit.AreaDirection);
					bool depleted = charge == 0.0;
					ShieldShape.PatchStamp stamp = Shape.GetPatchStamp(hit.AreaDirection, layer.Reserve.PatchPercent);
					double extent = !depleted && stamp.RadiusSquared < 0.0 ? Shape.FullPatchScaleSquared : stamp.RadiusSquared;
					double3 direction = Craft.Asmb2Ego * stamp.Parameter;
					float4 colour = depleted ? new float4(0f, 0f, 0f, -1f) : ColourAt(charge);
					zones[i++] = (charge, new ShieldSurfacePass.Zone(
						new float4((float)direction.X, (float)direction.Y, (float)direction.Z, (float)extent), colour));
				}
				// A tint tie keeps the more depleted contact.
				zones.Sort(static (left, right) => left.Charge.CompareTo(right.Charge));
				foreach (var zone in zones)
					canvas.Zones.Add(zone.Zone);
			}

			canvas.Items.Add(new ShieldSurfacePass.Surface(centreEgo, Radius(layer), axisX, axisY, axisZ,
				new double3(Shape.StretchX, Shape.StretchY, Shape.StretchZ),
				ColourAt(layer.Reserve.TotalStress), false, first, canvas.Zones.Count - first,
				(float)(layer.Reserve.PatchPercent / 100.0) * (Shape.IsSpherical ? 1f : -1f)));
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
					ShieldHitField.Hit[] hits;
					lock (layer.Sync)
					{
						layer.Hits.Prune(now, HitLifetimeSeconds);
						hits = layer.Hits.Hits.ToArray();
					}
					foreach (ShieldHitField.Hit hit in hits)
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

	internal float SurfaceOpacity(Layer layer, double3 areaDirection)
	{
		lock (layer.Sync)
		{
			double charge = _animation is null ? layer.Reserve.LocalStress(areaDirection) : layer.Reserve.TotalStress;
			if (_animation is null && charge == 0.0) return 0f;
			return Math.Clamp(ColourAt(charge).W, 0f, 1f);
		}
	}

	internal sealed class Layer(int index, double patchPercent, double localRecoveryDelaySeconds, ShieldHardening hardening)
	{
		internal object Sync { get; } = new();
		internal int Index { get; } = index;
		internal ShieldReserve Reserve { get; } = new(LayerCapacityJoules, LayerPointJoules, patchPercent, localRecoveryDelaySeconds, hardening);
		internal ShieldHitField Hits { get; } = new();
		internal double3? LastPatchDirection { get; set; }
		internal ShieldLoad LastLoad { get; set; }
		internal double LastCoverage { get; set; }
	}

	internal readonly record struct PressureReadout(
		double Density, double Speed, double Area, double Dt, double RequestedJoules, double AbsorbedJoules);
}
