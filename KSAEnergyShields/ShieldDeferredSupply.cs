using System.Linq;

namespace KSAEnergyShields;

internal sealed class ShieldDeferredSupply(double[] stored, int[][] circuits)
{
	private bool _settled;
	internal double[] Stored { get; } = stored;
	private double[] Owed { get; } = new double[circuits.Length];
	internal double TotalOwed => _settled ? 0 : Owed.Sum();

	internal ShieldPowerInterval.Payment Reserve(Span<double> supply, int generator, double requested)
	{
		if (_settled) return default;
		double left = requested;
		foreach (int battery in circuits[generator])
		{
			double taken = Math.Min(supply[battery], left);
			supply[battery] -= taken;
			left -= taken;
			if (left <= 0) break;
		}
		double reserved = requested - left;
		Owed[generator] += reserved;
		return new ShieldPowerInterval.Payment(reserved, left <= 0);
	}

	internal (double Paid, double Shortfall) Settle<T>(Span<T> states, ShieldPowerInterval.Debit<T> debit)
	{
		if (_settled) return default;
		_settled = true;
		double paid = 0, shortfall = 0;
		for (int i = 0; i < Owed.Length; i++)
		{
			double owed = Owed[i];
			if (!(owed > 0)) continue;
			var payment = debit(states, i, owed);
			paid += payment.Joules;
			if (!payment.Full) shortfall += Math.Max(0, owed - payment.Joules);
		}
		return (paid, shortfall);
	}
}
