using KSArmory;

namespace KSAEnergyShields.Combat;

public sealed class BeamAdapter : IBeamDefense
{
	public static IDisposable Register() => BeamDefense.Register(new BeamAdapter());

	public void Query(in BeamDefenseRay ray, List<BeamDefenseContact> contacts)
	{
		foreach (PreviewContact hit in ShieldPreview.FindEntries(ray.Source, ray.OriginEcl, ray.UnitDirectionEcl,
		                                                         ray.ReachMetres))
			contacts.Add(new BeamDefenseContact(hit.Craft, hit.DistanceMetres, hit.OutwardNormalEcl, hit.Token));
	}

	public double Absorb(in BeamDefenseRay ray, in BeamDefenseContact contact, double incidentJoules)
		=> ShieldPreview.Absorb(contact.Token, ray.EpochNanoseconds, incidentJoules, contact.OutwardNormalEcl);
}
