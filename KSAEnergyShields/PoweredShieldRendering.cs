using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using KSA;

namespace KSAEnergyShields;

internal static class PoweredShieldRendering
{
	private sealed class Effects
	{
		internal readonly Dictionary<Guid, Effect> Layers = [];
	}

	private sealed record Effect(string Id, IShieldHitAnimation? Animation);
	private static readonly ConditionalWeakTable<Vehicle, Effects> Animations = new();
	private static readonly HashSet<string> Reported = new(StringComparer.Ordinal);

	internal static bool FellBack(Vehicle? vehicle, Guid layer, string id) => vehicle is not null
		&& Animations.TryGetValue(vehicle, out Effects? effects) && effects.Layers.TryGetValue(layer, out Effect? effect)
		&& effect.Id == id && id != ShieldGeneratorProfile.DefaultAnimation && effect.Animation is null;

	internal static void Clear()
	{
		Animations.Clear();
		Reported.Clear();
	}

	internal static void Collect(Camera camera, ShieldSurfacePass.Canvas canvas)
	{
		foreach (PoweredShields.Snapshot snapshot in PoweredShields.Snapshots())
		{
			Vehicle craft = snapshot.Craft;
			double4x4 pose = craft.GetMatrixAsmb2Ego(camera);
			double3 centre = snapshot.Centre.Transform(pose);
			if (!double.IsFinite(centre.X + centre.Y + centre.Z)) continue;
			doubleQuat rotation = craft.Asmb2Ego;
			double3 x = rotation * new double3(1, 0, 0), y = rotation * new double3(0, 1, 0), z = rotation * new double3(0, 0, 1);
			Dictionary<Guid, Effect> effects = Animations.GetOrCreateValue(craft).Layers;
			var current = snapshot.Surfaces.Select(s => s.Layer.Assignment.Id).ToHashSet();
			foreach (Guid id in effects.Keys.Where(id => !current.Contains(id)).ToArray()) effects.Remove(id);
			for (int i = snapshot.Surfaces.Length - 1; i >= 0; i--)
			{
				var surface = snapshot.Surfaces[i];
				if (surface.Status != ShieldPowerInterval.Status.Online || surface.Members.Any(member => !member.Generator.Enabled))
					continue;
				var layer = surface.Layer;
				Guid id = layer.Assignment.Id;
				if (!effects.TryGetValue(id, out Effect? effect) || effect.Id != layer.Profile.HitAnimationId)
				{
					string animation = layer.Profile.HitAnimationId;
					effect = new Effect(animation, Resolve(craft, animation));
					effects[id] = effect;
				}
				double radius = layer.Axes.X;
				double3 stretch = layer.Axes / radius;
				bool sphere = stretch.X == stretch.Y && stretch.Y == stretch.Z;
				int first = canvas.Zones.Count;
				if (effect.Animation is { } custom)
				{
					int firstMarker = canvas.Items.Count;
					try
					{
						foreach (var patch in surface.Patches)
						{
							if (patch.Age > custom.LifetimeSeconds) continue;
							double3 d = patch.Parameter;
							double3 point = snapshot.Centre + new double3(d.X * layer.Axes.X, d.Y * layer.Axes.Y, d.Z * layer.Axes.Z);
							double3 normal = new(d.X / stretch.X, d.Y / stretch.Y, d.Z / stretch.Z);
							normal /= Math.Sqrt(double3.Dot(normal, normal));
							var frame = new ShieldHitFrame(craft, i, point, point.Transform(pose), rotation * normal,
								radius, patch.Work, patch.ReferenceWork, patch.Age, layer.Profile.Hit(patch.Utilization));
							custom.Draw(in frame, canvas);
						}
					}
					catch (Exception exception)
					{
						canvas.Items.RemoveRange(firstMarker, canvas.Items.Count - firstMarker);
						effects[id] = effect = effect with { Animation = null };
						Report(effect.Id, exception);
					}
				}
				if (effect.Animation is null)
					foreach (var patch in surface.Patches)
					{
						double3 direction = rotation * patch.Parameter;
						double extent = patch.Extent < 0 ? double3.Dot(stretch, stretch) / 3 : patch.Extent;
						float4 colour = ShieldColorCurve.Blend(surface.MainColour, layer.Profile.Hit(patch.Utilization));
						canvas.Zones.Add(new ShieldSurfacePass.Zone(new float4((float)direction.X, (float)direction.Y,
							(float)direction.Z, (float)extent), colour));
					}
				canvas.Items.Add(new ShieldSurfacePass.Surface(centre, radius, x, y, z, stretch, surface.Colour,
					false, first, canvas.Zones.Count - first, (float)(layer.Profile.PatchAreaPercent / 100) * (sphere ? 1 : -1)));
			}
		}
	}

	private static IShieldHitAnimation? Resolve(Vehicle craft, string id)
	{
		if (id == ShieldGeneratorProfile.DefaultAnimation) return null;
		try
		{
			if (ShieldPreview.CreateHitAnimation(craft, id) is { } animation) return animation;
			Report(id, null);
		}
		catch (Exception exception) { Report(id, exception); }
		return null;
	}

	private static void Report(string id, Exception? exception)
	{
		if (Reported.Add(id))
			Console.WriteLine($"[KSAEnergyShields] Animation '{id}' unavailable; using {ShieldGeneratorProfile.DefaultAnimation}. {exception?.Message}");
	}
}
