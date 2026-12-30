using System.Reflection;
using System.Runtime.Loader;

namespace KSAEnergyShields;

internal static class OptionalBeamAdapter
{
	internal static (IDisposable? Registration, string Status) Connect(string modDirectory)
	{
		string adapter = Path.GetFullPath(Path.Combine(modDirectory, "KSAEnergyShields.BeamAdapter.dll"));
		if (!File.Exists(adapter)) return (null, "This build does not include the KSArmory adapter.");

		// StarMap resolves optional imports in the entry assembly's load context.
		AssemblyLoadContext context = AssemblyLoadContext.GetLoadContext(typeof(OptionalBeamAdapter).Assembly)!;
		Assembly ksArmory;
		try
		{
			ksArmory = context.LoadFromAssemblyName(new AssemblyName("KSArmory"));
		}
		catch (FileNotFoundException)
		{
			return (null, "KSArmory is not loaded; bubble is visual only.");
		}
		catch (FileLoadException ex)
		{
			return Failed(ex);
		}

		try
		{
			if (ksArmory.GetType("KSArmory.CombatDefense")?.GetField("ApiVersion")?.GetRawConstantValue() is not 1
			    || ksArmory.GetType("KSArmory.BeamDefense")?.GetField("ApiVersion")?.GetRawConstantValue() is not 1)
				return (null, "Update KSArmory for combat defense API v1; bubble is visual only.");
			if (ksArmory.GetType("KSArmory.IAreaCombatDefense") is null)
				return (null, "Update KSArmory for area defense support; bubble is visual only.");

			Type entry = context.LoadFromAssemblyPath(adapter).GetType("KSAEnergyShields.Combat.BeamAdapter", throwOnError: true)!;
			MethodInfo register = entry.GetMethod("Register", BindingFlags.Public | BindingFlags.Static)
				?? throw new MissingMethodException(entry.FullName, "Register");
			return ((IDisposable)register.Invoke(null, null)!, "KSArmory beam, projectile, and blast interception active.");
		}
		catch (Exception ex) when (ex is IOException or BadImageFormatException or TypeLoadException
		                           or MissingMethodException or TargetInvocationException)
		{
			return Failed(ex);
		}
	}

	private static (IDisposable?, string) Failed(Exception exception)
	{
		Console.WriteLine($"[KSAEnergyShields] Could not load the optional beam adapter: {exception}");
		return (null, "KSArmory beam adapter failed to load; see the log.");
	}
}
