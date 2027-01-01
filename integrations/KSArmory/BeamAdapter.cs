using KSArmory;

namespace KSAEnergyShields.Combat;

public sealed class BeamAdapter : IBeamDefense, IAreaCombatDefense
{
	public static IDisposable Register()
	{
		var adapter = new BeamAdapter();
		IDisposable beam = BeamDefense.Register(adapter);
		try { return new Registration(beam, CombatDefense.Register(adapter)); }
		catch { beam.Dispose(); throw; }
	}

	public void Query(in BeamDefenseRay ray, List<BeamDefenseContact> contacts)
	{
		foreach (PreviewContact hit in ShieldPreview.FindEntries(ray.Source, ray.OriginEcl, ray.UnitDirectionEcl,
		                                                         ray.ReachMetres))
			contacts.Add(new BeamDefenseContact(hit.Craft, hit.DistanceMetres, hit.OutwardNormalEcl, hit.Token));
	}

	public double Absorb(in BeamDefenseRay ray, in BeamDefenseContact contact, double incidentJoules)
		=> ShieldPreview.Absorb(contact.Token, ray.EpochNanoseconds, incidentJoules, contact.OutwardNormalEcl, impulse: false);

	public void Query(in DefenseSweep sweep, List<DefenseContact> contacts)
	{
		foreach (PreviewSweepContact hit in ShieldPreview.FindSweepEntries(
			         sweep.Source, sweep.Target, sweep.StartEcl, sweep.StepEcl, sweep.StartOffsetSeconds, sweep.DurationSeconds))
		{
			double area = sweep.DurationSeconds == 0.0 ? ShieldPreview.ProjectedArea(hit.Token, sweep.StepEcl) : 0.0;
			contacts.Add(new DefenseContact(hit.Craft, hit.Fraction, hit.OutwardNormalEcl, area, hit.Token));
		}
	}

	public double Absorb(in DefenseContact contact, Int128 epochNanoseconds, double incidentJoules)
		=> ShieldPreview.Absorb(contact.Token, epochNanoseconds, incidentJoules, contact.OutwardNormalEcl);

	public void QueryArea(in DefenseAreaQuery query, List<DefenseAreaContact> contacts)
	{
		foreach (PreviewAreaContact hit in ShieldPreview.FindAreaEntries(query.Target, query.OriginEcl, query.StartOffsetSeconds))
			contacts.Add(new DefenseAreaContact(hit.Owner, hit.EntryDistance, hit.CentreDistance,
				hit.PathEntryDistance, hit.OutwardNormalEcl, hit.ProjectedArea, hit.Token));
	}

	public double AbsorbArea(in DefenseAreaContact contact, in DefenseAreaLoad load)
		=> ShieldPreview.AbsorbArea(contact.Token, load.EpochNanoseconds, load.IncidentJoules, load.Query.OriginEcl,
			contact.OutwardNormalEcl, load.Query.StartOffsetSeconds);

	private sealed class Registration(IDisposable beam, IDisposable combat) : IDisposable
	{
		public void Dispose()
		{
			combat.Dispose();
			beam.Dispose();
		}
	}
}
