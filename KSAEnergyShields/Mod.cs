using Brutal.ImGuiApi;
using HarmonyLib;
using StarMap.API;

namespace KSAEnergyShields;

[StarMapMod]
public class KSAEnergyShields
{
	private bool _showWelcome = true;

	[StarMapAllModsLoaded]
	public void AllModsLoaded()
	{
		new Harmony("KSAEnergyShields").PatchAll();
	}

	[StarMapAfterGui]
	public void AfterGui(double dt)
	{
		if (!_showWelcome)
			return;

		if (ImGui.Begin("Welcome to KSAEnergyShields", ref _showWelcome, ImGuiWindowFlags.NoSavedSettings))
		{
			ImGui.Text("Hello from KSAEnergyShields!");
			ImGui.TextDisabled("This window is drawn from [StarMapAfterGui]. Close it to dismiss.");
			ImGui.End();
		}
	}
}
