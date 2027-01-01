using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;
using StarMap.API;

namespace KSAEnergyShields;

[StarMapMod]
public class KSAEnergyShields
{
	private string? _modDirectory;
	private IDisposable? _beamRegistration;
	private string _beamStatus = "Checking for KSArmory...";
	private string _pressureStatus = "Checking the KSA aerodynamic hook...";
	private string _radiationStatus = "Checking the KSA radiation hooks...";
	private float _nextPatchPercent = 5f;
	private float _nextPatchRecoveryDelay = (float)ShieldReserve.DefaultLocalRecoveryDelaySeconds;
	private float _nextDynamicPressureAbsorptionPercent;
	private float _hardeningDelay = (float)ShieldHardening.Default.Delay;
	private float _hardeningRamp = (float)ShieldHardening.Default.Ramp;
	private float _hardeningMultiplier = (float)ShieldHardening.Default.Multiplier;
	private float _stretchX = 1f;
	private float _stretchY = 1f;
	private float _stretchZ = 1f;
	private string? _nextAnimation;
	private readonly ShieldColorCurve _mainCurve = ShieldColorCurve.CreateMain();
	private readonly ShieldColorCurve _hitCurve = ShieldColorCurve.CreateHit();

	[StarMapImmediateLoad]
	public void ImmediateLoad(Mod mod) => _modDirectory = mod.DirectoryPath;

	[StarMapBeforeMain]
	public void BeforeMain() => ShieldGeneratorHooks.Install();

	[StarMapAllModsLoaded]
	public void AllModsLoaded()
	{
		if (_modDirectory is null || _beamRegistration is not null) return;
		ShieldSurfacePass.Install();
		_pressureStatus = ShieldPressurePass.Install();
		_radiationStatus = ShieldRadiationPass.Install();
		(_beamRegistration, _beamStatus) = OptionalBeamAdapter.Connect(_modDirectory);
		Console.WriteLine($"[KSAEnergyShields] {_pressureStatus}");
		Console.WriteLine($"[KSAEnergyShields] {_radiationStatus}");
		Console.WriteLine($"[KSAEnergyShields] {_beamStatus}");
		Console.WriteLine("[KSAEnergyShields] Powered radiation and external contacts reserve measured circuit charge and settle at the next positive solver commit.");
	}

	[StarMapAfterOnFrame]
	public void AfterFrame(double currentPlayerTime, double dtPlayer)
	{
		ShieldPreview.PruneDisposed();
		if (ShieldPreview.ActiveBubbles.Count == 0) return;

		Int128 epoch = Universe.GetElapsedTime().Nanoseconds;
		foreach (BubblePreview bubble in ShieldPreview.ActiveBubbles)
			bubble.Advance(epoch);
	}

	[StarMapAfterGui]
	public void AfterGui(double dt)
	{
		ShieldPreview.PruneDisposed();

		Vehicle? controlled = Program.ControlledVehicle;
		if (ImGui.Begin("Energy Shields Preview"))
		{
			ImGui.TextDisabled(_beamStatus);
			ImGui.TextDisabled(_pressureStatus);
			ImGui.TextDisabled(_radiationStatus);
			float radiationPower = ShieldRadiationPass.MegajoulesPerSecondPerSievert;
			if (ImGui.InputFloat("Radiation power (MJ / (s * Sv))", ref radiationPower, 0f, 0f, "%.6g")
			    && float.IsFinite(radiationPower) && radiationPower > 0f)
				ShieldRadiationPass.MegajoulesPerSecondPerSievert = radiationPower;
			ImGui.TextDisabled("Uses the unshielded dose expected over one second. Applies to all bubbles.");
			if (ImGui.BeginCombo("New bubble hit animation", _nextAnimation ?? "Default"))
			{
				if (ImGui.Selectable("Default", _nextAnimation is null))
					_nextAnimation = null;
				foreach (string id in ShieldPreview.AnimationIds)
					if (ImGui.Selectable(id, id == _nextAnimation))
						_nextAnimation = id;
				ImGui.EndCombo();
			}
			if (ImGui.SliderFloat("New layer patch area (%)", ref _nextPatchPercent, 1f, 100f, "%.0f"))
				_nextPatchPercent = float.IsFinite(_nextPatchPercent) ? Math.Clamp(_nextPatchPercent, 1f, 100f) : 5f;
			if (ImGui.InputFloat("New layer patch recovery delay (s)", ref _nextPatchRecoveryDelay))
				_nextPatchRecoveryDelay = float.IsFinite(_nextPatchRecoveryDelay)
					? Math.Max(0f, _nextPatchRecoveryDelay) : (float)ShieldReserve.DefaultLocalRecoveryDelaySeconds;
			if (ImGui.SliderFloat("New bubble dynamic pressure absorption (%)",
				ref _nextDynamicPressureAbsorptionPercent, 0f, 100f, "%.0f"))
				_nextDynamicPressureAbsorptionPercent = float.IsFinite(_nextDynamicPressureAbsorptionPercent)
					? Math.Clamp(_nextDynamicPressureAbsorptionPercent, 0f, 100f) : 0f;
			ImGui.TextDisabled("Pressure shielding uses 1% of airflow work for balance; drag remains full and static pressure is unchanged.");
			EditHardeningTime("New layer hardening delay (s)", ref _hardeningDelay);
			EditHardeningTime("New layer hardening ramp (s)", ref _hardeningRamp);
			ImGui.SliderFloat("New layer hardened damage multiplier", ref _hardeningMultiplier, 0.01f, 1f, "%.2fx");
			var hardening = new ShieldHardening(_hardeningDelay, _hardeningRamp,
				float.IsFinite(_hardeningMultiplier) ? Math.Clamp(_hardeningMultiplier, 0.01f, 1f) : ShieldHardening.Default.Multiplier);

			ImGui.SliderFloat("New bubble stretch along craft X", ref _stretchX, 1f, 64f, "%.1fx");
			ImGui.SliderFloat("New bubble stretch along craft Y", ref _stretchY, 1f, 64f, "%.1fx");
			ImGui.SliderFloat("New bubble stretch along craft Z", ref _stretchZ, 1f, 64f, "%.1fx");

			DrawCurve("Main color curve", _mainCurve);
			DrawCurve("Hit color curve", _hitCurve);
			if (controlled is { IsDisposed: false })
			{
				if (PoweredShields.HasGenerators(controlled.Parts))
					ImGui.TextDisabled("Preview disabled on craft with shield generator parts.");
				else if (ShieldPreview.ForCraft(controlled) is null)
				{
					if (ImGui.Button($"Spawn bubble on {controlled.Id}"))
					{
						var bubble = ShieldPreview.CreateBubble(controlled, new double3(_stretchX, _stretchY, _stretchZ),
							_nextAnimation, _mainCurve, _hitCurve);
						bubble.SetDynamicPressureAbsorptionPercent(_nextDynamicPressureAbsorptionPercent);
						bubble.AddLayer(_nextPatchPercent, _nextPatchRecoveryDelay, hardening, Universe.GetElapsedTime().Nanoseconds);
						ShieldPreview.Add(bubble);
					}
				}
				else
					ImGui.TextDisabled($"Controlled craft {controlled.Id} already has a bubble.");
			}
			else
			{
				ImGui.TextDisabled("Enter flight and take control of a craft to add its bubble.");
			}

			for (int i = ShieldPreview.ActiveBubbles.Count - 1; i >= 0; i--)
			{
				BubblePreview preview = ShieldPreview.ActiveBubbles[i];
				ImGui.PushID(preview.Craft.Id);
				if (ImGui.CollapsingHeader($"Shield on {preview.Craft.Id}"))
				{
					float absorption = preview.DynamicPressureAbsorptionPercent;
					if (ImGui.SliderFloat("Dynamic pressure absorption (%)", ref absorption, 0f, 100f, "%.0f"))
						preview.SetDynamicPressureAbsorptionPercent(absorption);
					BubblePreview.PressureReadout pressure = preview.LastPressureReadout;
					ImGui.TextDisabled($"Last pressure sample: {pressure.Speed:0.##} m/s, " +
						$"{pressure.Density:0.####} kg/m^3, {pressure.Area:0.##} m^2, dt {pressure.Dt:0.####} s");
					ImGui.TextDisabled($"Pressure energy: {FormatEnergy(pressure.AbsorbedJoules)} / " +
						$"{FormatEnergy(pressure.RequestedJoules)} requested");
					BubblePreview.RadiationReadout radiation = preview.LastRadiationReadout;
					if (radiation.RequestedJoules > 0.0)
						ImGui.TextDisabled($"Last radiation sample: {radiation.Transmission:P1} passed, " +
							$"{FormatEnergy(radiation.AbsorbedJoules)} / {FormatEnergy(radiation.RequestedJoules)} spent");

					float stretchX = (float)preview.Shape.StretchX;
					float stretchY = (float)preview.Shape.StretchY;
					float stretchZ = (float)preview.Shape.StretchZ;
					bool stretchChanged = false;
					stretchChanged |= ImGui.SliderFloat("Bubble stretch along craft X", ref stretchX, 1f, 64f, "%.1fx");
					stretchChanged |= ImGui.SliderFloat("Bubble stretch along craft Y", ref stretchY, 1f, 64f, "%.1fx");
					stretchChanged |= ImGui.SliderFloat("Bubble stretch along craft Z", ref stretchZ, 1f, 64f, "%.1fx");
					if (stretchChanged)
						preview.SetStretch(new double3(stretchX, stretchY, stretchZ));

					for (int layerIndex = preview.Layers.Count - 1; layerIndex >= 0; layerIndex--)
					{
						BubblePreview.Layer layer = preview.Layers[layerIndex];
						lock (layer.Sync)
						{
							ShieldReserve reserve = layer.Reserve;
							ImGui.Text($"Layer {layerIndex + 1} ({preview.Radius(layer):0.0} m): " +
								$"{FormatEnergy(reserve.RemainingJoules)} / {FormatEnergy(reserve.TotalJoules)}");
							double local = layer.LastPatchDirection is { } direction
								? reserve.LocalRemaining(direction) : reserve.FreshPointRemaining;
							ImGui.TextDisabled($"  Point: {FormatEnergy(local)} / {FormatEnergy(reserve.PointJoules)} " +
								$"({reserve.PatchPercent:0}% area, {reserve.LocalRecoveryDelaySeconds:0.###} s delay)");
							ImGui.TextDisabled($"  Last load: {layer.LastCoverage:0.##}% area, " +
								$"{FormatEnergy(layer.LastLoad.Blocked)} blocked, {FormatEnergy(layer.LastLoad.Spent)} spent");
						}
					}
					if (preview.Layers.Count < BubblePreview.MaxLayers && ImGui.Button("Add outer layer"))
						preview.AddLayer(_nextPatchPercent, _nextPatchRecoveryDelay, hardening, Universe.GetElapsedTime().Nanoseconds);
					if (ImGui.Button("Remove bubble"))
						ShieldPreview.Remove(preview);
				}
				ImGui.PopID();
			}
		}
		ImGui.End();
	}

	private static void EditHardeningTime(string label, ref float seconds)
	{
		if (ImGui.InputFloat(label, ref seconds))
			seconds = float.IsFinite(seconds) ? Math.Max(0f, seconds) : 0.5f;
	}

	private static string FormatEnergy(double joules)
	{
		if (joules >= 1e12) return $"{joules / 1e12:0.###} TJ";
		if (joules >= 1e9) return $"{joules / 1e9:0.###} GJ";
		if (joules >= 1e6) return $"{joules / 1e6:0.###} MJ";
		if (joules >= 1e3) return $"{joules / 1e3:0.###} kJ";
		return $"{joules:0.###} J";
	}

	private static void DrawCurve(string label, ShieldColorCurve curve)
	{
		if (!ImGui.CollapsingHeader(label)) return;
		ImGui.PushID(label);
		int remove = -1;
		for (int i = 0; i < curve.Points.Count; i++)
		{
			ImGui.PushID(i);
			ShieldColorCurve.Point point = curve.Points[i];
			float percent = point.Charge * 100f;
			float4 colour = point.Colour;
			bool interior = i > 0 && i < curve.Points.Count - 1;
			bool changed = false;
			if (interior)
			{
				changed = ImGui.SliderFloat("Charge remaining (%)", ref percent, 0f, 100f, "%.1f");
				ImGui.SameLine();
				if (ImGui.SmallButton("Remove")) remove = i;
			}
			else
				ImGui.TextDisabled(i == 0 ? "Empty (0%, transparent)" : "Full (100%)");
			bool colourChanged = i == 0
				? ImGui.ColorEdit4("RGB", ref colour, ImGuiColorEditFlags.NoAlpha)
				: ImGui.ColorEdit4("RGBA", ref colour, ImGuiColorEditFlags.AlphaBar);
			if (changed || colourChanged)
				curve.Edit(i, changed ? percent / 100f : point.Charge, colour);
			ImGui.PopID();
		}
		if (remove >= 0) curve.RemovePoint(remove);
		if (ImGui.Button("Add point")) curve.AddPoint();
		ImGui.PopID();
	}

	[StarMapUnload]
	public void Unload()
	{
		_beamRegistration?.Dispose();
		_beamRegistration = null;
		ShieldPreview.Clear();
		ShieldPressurePass.Remove();
		ShieldRadiationPass.Remove();
		ShieldSurfacePass.Remove();
		ShieldGeneratorHooks.Remove();
		PoweredShieldRendering.Clear();
	}
}
