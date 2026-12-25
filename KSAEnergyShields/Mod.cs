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
	private float _nextPatchPercent = 5f;
	private float _stretchX = 1f;
	private float _stretchY = 1f;
	private float _stretchZ = 1f;
    private string? _nextAnimation;
	private float _highlightRed = 0.08f;
	private float _highlightGreen = 0.42f;
	private float _highlightBlue = 1f;
	private float _highlightAlpha = 1f;

    [StarMapImmediateLoad]
	public void ImmediateLoad(Mod mod) => _modDirectory = mod.DirectoryPath;

	[StarMapAllModsLoaded]
	public void AllModsLoaded()
	{
		if (_modDirectory is null || _beamRegistration is not null) return;
		ShieldSurfacePass.Install();
		(_beamRegistration, _beamStatus) = OptionalBeamAdapter.Connect(_modDirectory);
		Console.WriteLine($"[KSAEnergyShields] {_beamStatus}");
	}

	[StarMapAfterOnFrame]
	public void AfterFrame(double currentPlayerTime, double dtPlayer)
	{
		if (ShieldPreview.Active is not { } preview) return;
		if (preview.Craft.IsDisposed)
			ShieldPreview.Active = null;
		else
			preview.Advance(Universe.GetElapsedTime().Nanoseconds);
	}

	[StarMapAfterGui]
	public void AfterGui(double dt)
	{
		if (ShieldPreview.Active?.Craft.IsDisposed == true)
			ShieldPreview.Active = null;

		Vehicle? controlled = Program.ControlledVehicle;
		if (ImGui.Begin("Energy Shields Preview"))
		{
			ImGui.TextDisabled(_beamStatus);
			if (ShieldPreview.Active is null && ImGui.BeginCombo("New bubble hit animation", _nextAnimation ?? "Default"))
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

            bool stretchChanged = false;
			stretchChanged |= ImGui.SliderFloat("Bubble stretch along craft X", ref _stretchX, 1f, 4f, "%.1fx");
            stretchChanged |= ImGui.SliderFloat("Bubble stretch along craft Y", ref _stretchY, 1f, 4f, "%.1fx");
            stretchChanged |= ImGui.SliderFloat("Bubble stretch along craft Z", ref _stretchZ, 1f, 4f, "%.1fx");
			if (stretchChanged)
			{
				ShieldPreview.Active?.SetStretch(new double3(_stretchX, _stretchY, _stretchZ));
            }

			bool colourChanged = false;
			colourChanged |= ImGui.SliderFloat("Highlight red", ref _highlightRed, 0f, 1f, "%.2f");
			colourChanged |= ImGui.SliderFloat("Highlight green", ref _highlightGreen, 0f, 1f, "%.2f");
			colourChanged |= ImGui.SliderFloat("Highlight blue", ref _highlightBlue, 0f, 1f, "%.2f");
            colourChanged |= ImGui.SliderFloat("Highlight alpha", ref _highlightAlpha, 0f, 1f, "%.2f");
            _highlightRed = float.IsFinite(_highlightRed) ? Math.Clamp(_highlightRed, 0f, 1f) : 0.08f;
			_highlightGreen = float.IsFinite(_highlightGreen) ? Math.Clamp(_highlightGreen, 0f, 1f) : 0.42f;
			_highlightBlue = float.IsFinite(_highlightBlue) ? Math.Clamp(_highlightBlue, 0f, 1f) : 1f;
			if (colourChanged)
				ShieldPreview.Active?.SetHighlightColour(new float4(_highlightRed, _highlightGreen, _highlightBlue, _highlightAlpha));
			if (ShieldPreview.Active is { } preview)
			{
				ImGui.Text($"Attached to {preview.Craft.Id} ({preview.Shape.StretchX:0.0}x along craft X)");
				for (int i = preview.Layers.Count - 1; i >= 0; i--)
				{
					BubblePreview.Layer layer = preview.Layers[i];
					ShieldReserve reserve = layer.Reserve;
					ImGui.Text($"Layer {i + 1} ({preview.Radius(layer):0.0} m): {reserve.RemainingJoules / 1e6:0.0} / {reserve.TotalJoules / 1e6:0.0} MJ");
					double local = layer.LastPatchDirection is { } direction
						? reserve.LocalRemaining(direction) : reserve.PointJoules;
					ImGui.TextDisabled($"  Point: {local / 1e6:0.0} / {reserve.PointJoules / 1e6:0.0} MJ ({reserve.PatchPercent:0}% area)");
				}
				if (preview.Layers.Count < BubblePreview.MaxLayers && ImGui.Button("Add outer layer"))
					preview.AddLayer(_nextPatchPercent, Universe.GetElapsedTime().Nanoseconds);
				if (ImGui.Button("Remove bubble"))
					ShieldPreview.Active = null;
			}
			else if (controlled is { IsDisposed: false })
			{
				if (ImGui.Button("Spawn bubble on controlled craft"))
				{
					var bubble = ShieldPreview.CreateBubble(controlled, new double3(_stretchX, _stretchY, _stretchZ), _nextAnimation);
					bubble.SetHighlightColour(new float4(_highlightRed, _highlightGreen, _highlightBlue, 1f));
					bubble.AddLayer(_nextPatchPercent, Universe.GetElapsedTime().Nanoseconds);
					ShieldPreview.Active = bubble;
				}
			}
			else
			{
				ImGui.TextDisabled("Enter flight and take control of a craft.");
			}
		}
		ImGui.End();
	}

	[StarMapUnload]
	public void Unload()
	{
		_beamRegistration?.Dispose();
		_beamRegistration = null;
		ShieldPreview.Active = null;
		ShieldSurfacePass.Remove();
	}
}
