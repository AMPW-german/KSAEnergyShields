using System.Reflection;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Core;
using HarmonyLib;
using KSA;
using KSA.Rendering;
using RenderCore;

namespace KSAEnergyShields;

internal static class ShieldSurfacePass
{
	private const string HarmonyId = "ampw.ksaenergyshields.surface";
	private const int GroupSize = 8;
	private const int InitialZonesPerFrame = BubblePreview.MaxLayers * ShieldHitField.MaximumHits;
	private static readonly Canvas Surfaces = new();
	// KSA keeps plume depth on its three internal exhaust-rendering passes.
	private static readonly FieldInfo? ExhaustRendererField = typeof(Program).GetField("_volumetricExhaustRenderer",
		BindingFlags.NonPublic | BindingFlags.Static);
	private static readonly FieldInfo? ExhaustPassesField = typeof(Program).Assembly
		.GetType("KSA.VolumetricExhaustRenderer")?.GetField("_renderingPasses", BindingFlags.NonPublic | BindingFlags.Instance);
	private static readonly FieldInfo? ExhaustInstanceCountField = typeof(Program).Assembly
		.GetType("KSA.VolumetricExhaustRenderer")?.GetField("_instanceCount", BindingFlags.NonPublic | BindingFlags.Instance);
	private static readonly MethodInfo? FindMaxExhaustPass = typeof(Program).Assembly
		.GetType("KSA.VolumetricExhaustRenderer")?.GetMethod("FindMaxPassToRender", BindingFlags.NonPublic | BindingFlags.Instance);
	private static readonly FieldInfo? PlumeDepthField = typeof(Program).Assembly
		.GetType("KSA.VolumetricExhaustRenderer+ExhaustRenderingPass")?
		.GetField("_plumeDepthTarget", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
	private static readonly PropertyInfo? ExhaustDisabledProperty = typeof(Program).Assembly
		.GetType("KSA.VolumetricExhaustRenderer")?.GetProperty("Disabled", BindingFlags.Public | BindingFlags.Instance);
	private static readonly FieldInfo? GhostOrbMultiplierField = typeof(SunbloomRenderer)
		.GetField("_sunGlowGhostOrbMultiplier", BindingFlags.NonPublic | BindingFlags.Instance);
	private static readonly FieldInfo? BentOrbMultiplierField = typeof(SunbloomRenderer)
		.GetField("_sunGlowBentOrbMultiplier", BindingFlags.NonPublic | BindingFlags.Instance);
	private static Harmony? _harmony;
	private static ComputePipelineWrapper? _pipeline;
	private static IRenderImage? _colour, _depth, _plumeDepth0, _plumeDepth1, _plumeDepth2;
	private static BufferEx? _zonesBuffer;
	private static MappedMemory? _zonesMemory;
	private static int _framesInFlight;
	private static int _zonesPerFrame;
	private static bool _failed;
	private static bool _flareFailed;

	internal static void Install()
	{
		if (_harmony is not null || _failed) return;
		try
		{
			var target = typeof(SunbloomRenderer).GetMethod(nameof(SunbloomRenderer.Render),
				[typeof(CommandBuffer), typeof(IViewport), typeof(int)])
				?? throw new MissingMethodException(nameof(SunbloomRenderer), nameof(SunbloomRenderer.Render));
			var sunbloom = typeof(SunbloomRenderer).GetMethod("UpdateShaderPass",
				[typeof(SunFlareData), typeof(IViewport), typeof(int)])
				?? throw new MissingMethodException(nameof(SunbloomRenderer), "UpdateShaderPass");
			var surfacePostfix = typeof(ShieldSurfacePass).GetMethod(nameof(AfterSunbloom), BindingFlags.NonPublic | BindingFlags.Static)!;
			var flarePrefix = typeof(ShieldSurfacePass).GetMethod(nameof(BeforeSunbloom), BindingFlags.NonPublic | BindingFlags.Static)!;
			var flareFinalizer = typeof(ShieldSurfacePass).GetMethod(nameof(RestoreFlareSettings), BindingFlags.NonPublic | BindingFlags.Static)!;
			_harmony = new Harmony(HarmonyId);
			_harmony.Patch(target, postfix: new HarmonyMethod(surfacePostfix));
			_harmony.Patch(sunbloom, prefix: new HarmonyMethod(flarePrefix),
				finalizer: new HarmonyMethod(flareFinalizer));
		}
		catch (Exception exception)
		{
			ReportFailure(exception);
		}
	}

	internal static void Remove()
	{
		_harmony?.UnpatchAll(HarmonyId);
		_harmony = null;
		// StarMap unload can run after device teardown starts; leave remaining handles to vkDestroyDevice.
		_failed = false;
		_flareFailed = false;
	}

	private static void AfterSunbloom(CommandBuffer __0, IViewport __1, int __2)
	{
		if (_failed || !ReferenceEquals(__1, Program.MainViewport)) return;

		try
		{
			if (Program.GetRenderCamera() is not { } camera || __1.OffscreenTarget is not { } target
			    || target.ColorImage is not { } colour || target.DepthImage is not { } depth) return;
			int width = (int)target.Extent.Width, height = (int)target.Extent.Height;
			if (width <= 0 || height <= 0) return;

			PoweredShieldRendering.Collect(camera, Surfaces);
			foreach (BubblePreview bubble in ShieldPreview.ActiveBubbles)
				if (!bubble.Craft.IsDisposed && !PoweredShields.HasGenerators(bubble.Craft.Parts))
					bubble.CollectSurfaces(camera, Surfaces);
			if (Surfaces.Items.Count == 0) return;
			(IRenderImage plumeDepth0, IRenderImage plumeDepth1, IRenderImage plumeDepth2) = ExhaustDepths(depth);
			EnsurePipeline(colour, depth, plumeDepth0, plumeDepth1, plumeDepth2, Surfaces.Zones.Count);
			// The GPU can still be reading the patch data for earlier frames.
			int frame = __2 % _framesInFlight;
			int zoneOffset = frame * _zonesPerFrame;
			CollectionsMarshal.AsSpan(Surfaces.Zones).CopyTo(_zonesMemory!.Value.AsSpan<Zone>().Slice(zoneOffset, _zonesPerFrame));

			Span<VkImageMemoryBarrier2> images = stackalloc VkImageMemoryBarrier2[2];
			BarrierBatch prepare = new(images);
			prepare.Add(colour, ImageBarrierInfo.Presets.StorageReadWriteC);
			prepare.Add(depth, ImageBarrierInfo.Presets.DepthSampledReadC);
			prepare.SubmitAndFlush(__0);

			try
			{
				float4x4 inverseProjection = camera.VPInv.viewProjection;
				bool dispatched = false;

				// Nested walls blend back-to-front: outermost exit first, outermost entry last.
				for (int i = Surfaces.Items.Count - 1; i >= 0; i--)
					if (!Surfaces.Items[i].Marker) DrawSurface(Surfaces.Items[i], exitOnly: true);
				foreach (Surface item in Surfaces.Items)
					DrawSurface(item, exitOnly: false);

				void DrawSurface(Surface item, bool exitOnly)
				{
					Tile tile = Bounds(camera, item.Centre, item.Radius * item.MaximumStretch, width, height);
					if (tile.GroupsX <= 0 || tile.GroupsY <= 0) return;
					if (dispatched) StorageBarrier(__0);
					float4 shapeTransform = ShapeTransform(item, out float xz, out float yz);
					Push push = new()
					{
						InverseProjection = inverseProjection,
						CentreRadius = new float4((float)item.Centre.X, (float)item.Centre.Y, (float)item.Centre.Z,
							item.Marker ? -(float)item.Radius : (float)item.Radius),
						ShapeTransform = shapeTransform,
						Colour = item.Colour,
						Tile = new float4(tile.X, tile.Y, xz, yz),
						FirstZone = zoneOffset + item.FirstZone,
						ZoneCount = item.ZoneCount,
						ExitOnly = exitOnly ? 1 : 0,
						SignedPatchFraction = item.SignedPatchFraction
					};
					_pipeline!.BindPipeline(__0, __1.ShaderSlot, default, default, push);
					__0.Dispatch(tile.GroupsX, tile.GroupsY, 1);
					dispatched = true;
				}
			}
			finally
			{
				BarrierBatch restore = new(images);
				restore.Add(colour, ImageBarrierInfo.Presets.StorageReadFc);
				restore.Add(depth, ImageBarrierInfo.Presets.DepthSampledReadVfc);
				restore.SubmitAndFlush(__0);
			}
		}
		catch (Exception exception)
		{
			ReportFailure(exception);
		}
		finally
		{
			Surfaces.Items.Clear();
			Surfaces.Zones.Clear();
		}
	}

	private static void BeforeSunbloom(object __instance, SunFlareData __0, IViewport __1,
	                                   out FlareSettingsState __state)
	{
		__state = default;
		if (_failed || _flareFailed || !__0.ShowFlare || __0.SunDot <= 0f
		    || !ReferenceEquals(__1, Program.MainViewport) || ShieldPreview.ActiveBubbles.Count == 0)
			return;

		try
		{
			if (Program.GetRenderCamera() is not { } camera) return;
			float2 sunUv = __0.ScreenspaceSunPosition;
			if (!float.IsFinite(sunUv.X) || !float.IsFinite(sunUv.Y)) return;

			float4x4 inverseProjection = camera.VPInv.viewProjection;
			double3 originEgo = Unproject(inverseProjection, sunUv, 1f);
			double3 middleEgo = Unproject(inverseProjection, sunUv, 0.5f);
			double3 directionEgo = middleEgo - originEgo;
			double directionLength = Math.Sqrt(double3.Dot(directionEgo, directionEgo));
			if (!(directionLength > 0.0) || !double.IsFinite(directionLength)) return;
			directionEgo /= directionLength;
			double3 originEcl = camera.EgoToEcl(originEgo);
			float transmission = 1f;

			foreach (BubblePreview bubble in ShieldPreview.ActiveBubbles)
			{
				Vehicle craft = bubble.Craft;
				if (craft.IsDisposed || PoweredShields.HasGenerators(craft.Parts)) continue;
				doubleQuat eclToAsmb = craft.Asmb2Ego.Inverse();
				double3 fromCentre = eclToAsmb * (originEcl - craft.GetPositionEcl())
				                     - craft.MassToGeometryAsmb;
				double3 directionAsmb = eclToAsmb * directionEgo;

				foreach (BubblePreview.Layer layer in bubble.Layers)
				{
					if (!bubble.Shape.TryFirstBoundary(fromCentre, directionAsmb, bubble.Radius(layer),
					                                   double.PositiveInfinity, out _, out double3 normal))
						continue;
					double3 parameter = bubble.Shape.ParameterFromNormal(normal);
					double3 areaDirection = bubble.Shape.EqualAreaDirection(parameter);
					transmission *= 1f - bubble.SurfaceOpacity(layer, areaDirection);
				}
			}

			if (transmission >= 1f
			    || GhostOrbMultiplierField?.GetValue(__instance) is not float ghost
			    || BentOrbMultiplierField?.GetValue(__instance) is not float bent)
				return;
			__state = new FlareSettingsState(ghost, bent, true);
			GhostOrbMultiplierField.SetValue(__instance, ghost * transmission);
			BentOrbMultiplierField.SetValue(__instance, bent * transmission);
		}
		catch (Exception exception)
		{
			_flareFailed = true;
			Console.WriteLine($"[KSAEnergyShields] Lens flare occlusion failed: {exception}");
		}
	}

	private static Exception? RestoreFlareSettings(Exception? __exception, object __instance,
	                                               FlareSettingsState __state)
	{
		if (__state.Active)
		{
			GhostOrbMultiplierField?.SetValue(__instance, __state.Ghost);
			BentOrbMultiplierField?.SetValue(__instance, __state.Bent);
		}
		return __exception;
	}

	private static double3 Unproject(float4x4 inverseProjection, float2 uv, float depth)
	{
		float4 point = float4.Transform(new float4(uv.X * 2f - 1f, uv.Y * 2f - 1f, depth, 1f), inverseProjection);
		return new double3(point.X / point.W, point.Y / point.W, point.Z / point.W);
	}

	private readonly record struct FlareSettingsState(float Ghost, float Bent, bool Active);

	private static void EnsurePipeline(IRenderImage colour, IRenderImage depth,
	                                    IRenderImage plumeDepth0, IRenderImage plumeDepth1, IRenderImage plumeDepth2,
	                                    int requiredZones)
	{
		if (_pipeline is not null && ReferenceEquals(_colour, colour) && ReferenceEquals(_depth, depth)
		    && ReferenceEquals(_plumeDepth0, plumeDepth0) && ReferenceEquals(_plumeDepth1, plumeDepth1)
		    && ReferenceEquals(_plumeDepth2, plumeDepth2) && _zonesPerFrame >= requiredZones) return;
		int previousCapacity = _zonesPerFrame;
		ReleasePipeline();
		if (!ModLibrary.TryGet<ShaderReference>("KSAEnergyShieldsSurface", out var shader) || shader is null)
			throw new InvalidOperationException("KSAEnergyShieldsSurface shader asset not found.");
		Renderer renderer = Program.GetRenderer();
		if (typeof(Renderer).GetProperty("Allocator")?.GetValue(renderer) is not IBufferAllocator allocator)
			throw new InvalidOperationException("No renderer buffer allocator is available.");
		_framesInFlight = Math.Max(renderer.MaxFramesInFlight, 1);
		int requiredCapacity = Math.Max(InitialZonesPerFrame, requiredZones);
		int grownCapacity = previousCapacity > 0 && requiredZones > previousCapacity
			? (previousCapacity <= int.MaxValue / 2 ? previousCapacity * 2 : requiredZones)
			: previousCapacity;
		_zonesPerFrame = Math.Max(requiredCapacity, grownCapacity);
		BufferEx zonesBuffer = allocator.CreateBuffer(new BufferEx.CreateInfo
		{
			Name = "Energy shield patches",
			BufferUsage = VkBufferUsageFlags.StorageBufferBit,
			BufferSize = ByteSize.Of<Zone>(_framesInFlight * _zonesPerFrame),
			AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit
		});
		_zonesBuffer = zonesBuffer;
		_zonesMemory = zonesBuffer.Map();
		VkPushConstantRange[] ranges =
		[
			new() { Size = (ByteSize32)Marshal.SizeOf<Push>(), StageFlags = VkShaderStageFlags.ComputeBit }
		];
		var pipeline = new ComputePipelineWrapper([colour], [depth, plumeDepth0, plumeDepth1, plumeDepth2],
			default, default, shader,
			default, ranges, renderer.MaxFramesInFlight, renderer, "Energy shields",
			Program.PointClampedSampler, Program.LinearClampedSampler, storageBuffers: [zonesBuffer.VkBuffer]);
		if (!pipeline.IsValid)
		{
			pipeline.Destroy(renderer.Device);
			throw new InvalidOperationException("KSA could not build the shield surface pipeline.");
		}
		_pipeline = pipeline;
		_colour = colour;
		_depth = depth;
		_plumeDepth0 = plumeDepth0;
		_plumeDepth1 = plumeDepth1;
		_plumeDepth2 = plumeDepth2;
	}

	private static (IRenderImage, IRenderImage, IRenderImage) ExhaustDepths(IRenderImage fallback)
	{
		IRenderImage first = fallback, second = fallback, third = fallback;
		object? renderer = ExhaustRendererField?.GetValue(null);
		if (renderer is null || ExhaustDisabledProperty?.GetValue(renderer) is true
		    || ExhaustInstanceCountField?.GetValue(renderer) is not int instanceCount || instanceCount <= 0
		    || FindMaxExhaustPass?.Invoke(renderer, null) is not int maxPass
		    || ExhaustPassesField?.GetValue(renderer) is not Array passes || PlumeDepthField is null)
			return (first, second, third);

		int count = 0;
		// KSA leaves depth from tiers it skips untouched.
		int renderedPasses = Math.Clamp(maxPass + 1, 0, passes.Length);
		for (int i = 0; i < renderedPasses; i++)
		{
			object? pass = passes.GetValue(i);
			if (pass is null || PlumeDepthField.GetValue(pass) is not IRenderImage image) continue;
			switch (count++)
			{
				case 0: first = image; break;
				case 1: second = image; break;
				case 2: third = image; break;
			}
		}
		return (first, second, third);
	}

	private static void ReleasePipeline()
	{
		if (_pipeline is null && _zonesBuffer is null) return;
		var device = Program.GetRenderer().Device;
		device.WaitIdle();
		_pipeline?.Destroy(device);
		_zonesMemory?.Dispose();
		_zonesMemory = null;
		_zonesBuffer?.Dispose();
		_zonesBuffer = null;
		_pipeline = null;
		_colour = _depth = null;
		_plumeDepth0 = _plumeDepth1 = _plumeDepth2 = null;
		_zonesPerFrame = 0;
	}

	private static void StorageBarrier(CommandBuffer commands)
	{
		Span<VkMemoryBarrier2> storage = stackalloc VkMemoryBarrier2[1];
		BarrierBatch batch = new(storage, default, default);
		VkMemoryBarrier2 barrier = new()
		{
			SrcStageMask = VkPipelineStageFlags2.ComputeShaderBit,
			SrcAccessMask = VkAccessFlags2.ShaderWriteBit,
			DstStageMask = VkPipelineStageFlags2.ComputeShaderBit,
			DstAccessMask = VkAccessFlags2.ShaderReadBit | VkAccessFlags2.ShaderWriteBit
		};
		batch.Add(in barrier);
		batch.SubmitAndFlush(commands);
	}

	private static Tile Bounds(Camera camera, double3 centre, double radius, int width, int height)
	{
		double left = double.PositiveInfinity, top = double.PositiveInfinity;
		double right = double.NegativeInfinity, bottom = double.NegativeInfinity;
		for (int i = 0; i < 8; i++)
		{
			double3 offset = new((i & 1) == 0 ? -radius : radius, (i & 2) == 0 ? -radius : radius,
				(i & 4) == 0 ? -radius : radius);
			double4 clip = camera.EgoToClipDouble(centre + offset);
			// A box crossing the eye plane cannot be bounded by its projected corners.
			if (!(clip.W > 0)) return new Tile(0, 0, Groups(width), Groups(height));
			double x = (clip.X / clip.W * 0.5 + 0.5) * width;
			double y = (clip.Y / clip.W * 0.5 + 0.5) * height;
			left = Math.Min(left, x);
			top = Math.Min(top, y);
			right = Math.Max(right, x);
			bottom = Math.Max(bottom, y);
		}

		int x0 = (int)Math.Clamp(Math.Floor(left) - 1, 0, width);
		int y0 = (int)Math.Clamp(Math.Floor(top) - 1, 0, height);
		int x1 = (int)Math.Clamp(Math.Ceiling(right) + 1, 0, width);
		int y1 = (int)Math.Clamp(Math.Ceiling(bottom) + 1, 0, height);
		return new Tile(x0, y0, Groups(x1 - x0), Groups(y1 - y0));
	}

	private static int Groups(int pixels) => (pixels + GroupSize - 1) / GroupSize;

	private static float4 ShapeTransform(Surface item, out float xz, out float yz)
	{
		double inverseX = 1.0 / item.Stretch.X, inverseY = 1.0 / item.Stretch.Y, inverseZ = 1.0 / item.Stretch.Z;
		double3 axisX = item.AxisX, axisY = item.AxisY, axisZ = item.AxisZ;
		double xx = inverseX * axisX.X * axisX.X + inverseY * axisY.X * axisY.X + inverseZ * axisZ.X * axisZ.X;
		double yy = inverseX * axisX.Y * axisX.Y + inverseY * axisY.Y * axisY.Y + inverseZ * axisZ.Y * axisZ.Y;
		double zz = inverseX * axisX.Z * axisX.Z + inverseY * axisY.Z * axisY.Z + inverseZ * axisZ.Z * axisZ.Z;
		double xy = inverseX * axisX.X * axisX.Y + inverseY * axisY.X * axisY.Y + inverseZ * axisZ.X * axisZ.Y;
		xz = (float)(inverseX * axisX.X * axisX.Z + inverseY * axisY.X * axisY.Z + inverseZ * axisZ.X * axisZ.Z);
		yz = (float)(inverseX * axisX.Y * axisX.Z + inverseY * axisY.Y * axisY.Z + inverseZ * axisZ.Y * axisZ.Z);
		return new float4((float)xx, (float)yy, (float)zz, (float)xy);
	}

	private static void ReportFailure(Exception exception)
	{
		_failed = true;
		Console.WriteLine($"[KSAEnergyShields] Shield render pass disabled: {exception}");
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct Push
	{
		public float4x4 InverseProjection;
		public float4 CentreRadius, ShapeTransform, Colour, Tile;
		public int FirstZone, ZoneCount, ExitOnly;
		public float SignedPatchFraction;
	}

	private readonly record struct Tile(int X, int Y, int GroupsX, int GroupsY);
	[StructLayout(LayoutKind.Sequential)]
	internal readonly record struct Zone(float4 DirectionRadiusSquared, float4 Colour);

	internal readonly record struct Surface(double3 Centre, double Radius, double3 AxisX, double3 AxisY, double3 AxisZ,
	                                        double3 Stretch, float4 Colour, bool Marker, int FirstZone = 0, int ZoneCount = 0,
	                                        float SignedPatchFraction = 0f)
	{
		internal double MaximumStretch => Math.Max(Stretch.X, Math.Max(Stretch.Y, Stretch.Z));
	}

	internal sealed class Canvas : IShieldHitCanvas
	{
		internal List<Surface> Items { get; } = [];
		internal List<Zone> Zones { get; } = [];

		public void DrawSphere(double3 positionEgo, double radiusMetres, float4 colour)
		{
			if (!(radiusMetres > 0.0) || !double.IsFinite(positionEgo.X + positionEgo.Y + positionEgo.Z + radiusMetres)
			    || !float.IsFinite(colour.X + colour.Y + colour.Z + colour.W) || colour.W <= 0f) return;
			colour.W = Math.Min(colour.W, 1f);
			Items.Add(new Surface(positionEgo, radiusMetres, new double3(1, 0, 0), new double3(0, 1, 0),
				new double3(0, 0, 1), new double3(1, 1, 1), colour, true));
		}
	}
}
