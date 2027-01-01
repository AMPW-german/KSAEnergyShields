using System.Collections.Generic;
using System.Linq;

namespace KSAEnergyShields;

internal sealed class ShieldPowerInterval
{
	internal const double MaxImpulseSeconds = 0.020;
	internal delegate Payment Debit<T>(Span<T> states, int generator, double requested);
	internal readonly record struct Payment(double Joules, bool Full);
	internal readonly record struct Generator(bool Enabled, double Watts, double Multiplier);
	internal readonly record struct Demand(int[] Members, double IdleWatts, bool GeometryValid);
	internal enum Status { Off, InvalidGeometry, InsufficientCapacity, Brownout, Online }
	internal readonly record struct Share(int Generator, double Requested, double Paid);

	internal sealed class Layer
	{
		internal Status Status;
		internal int[] Members = [];
		internal Share[] Shares = [];
		internal double Maintenance, Used, RequestedWork, DeliveredWork;
	}

	private readonly Generator[] _generators;
	private readonly double[] _remaining, _impulse;
	private readonly double _dt;
	internal Layer[] Layers { get; }

	internal ShieldPowerInterval(double dt, Generator[] generators, int layers)
	{
		if (!double.IsFinite(dt) || dt <= 0) throw new ArgumentOutOfRangeException(nameof(dt));
		_dt = dt;
		_generators = generators;
		_remaining = generators.Select(g => g.Watts * dt).ToArray();
		_impulse = new double[generators.Length];
		Layers = Enumerable.Range(0, layers).Select(_ => new Layer()).ToArray();
	}

	internal void Maintain<T>(Demand[] demands, Span<T> states, Debit<T> debit)
	{
		for (int i = 0; i < Layers.Length; i++)
		{
			Layer layer = Layers[i];
			Demand demand = demands[i];
			layer.Members = demand.Members.Distinct().Where(m => _generators[m].Enabled).ToArray();
			double cap = layer.Members.Sum(m => _generators[m].Watts);
			if (cap <= 0) continue;
			if (!demand.GeometryValid)
			{
				layer.Status = Status.InvalidGeometry;
				continue;
			}
			layer.Shares = layer.Members.Select(m =>
				new Share(m, demand.IdleWatts / cap * _generators[m].Watts * _dt, 0)).ToArray();
			if (!(demand.IdleWatts < cap) || layer.Shares.Any(s => !(s.Requested < _remaining[s.Generator])))
			{
				layer.Status = Status.InsufficientCapacity;
				continue;
			}
			bool full = true;
			for (int j = 0; j < layer.Shares.Length; j++)
			{
				Share share = layer.Shares[j];
				Payment paid = Pay(states, debit, share.Generator, share.Requested);
				layer.Shares[j] = share with { Paid = paid.Joules };
				layer.Maintenance += paid.Joules;
				full &= paid.Full;
			}
			layer.Status = full ? Status.Online : Status.Brownout;
		}
		for (int m = 0; m < _remaining.Length; m++)
			_impulse[m] = _remaining[m] * (Math.Min(_dt, MaxImpulseSeconds) / _dt);
	}

	internal double Absorb<T>(int index, double work, bool impulse, Span<T> states, Debit<T> debit,
		out double utilization)
	{
		utilization = 0;
		Layer layer = Layers[index];
		if (layer.Status != Status.Online || !(work > 0) || !double.IsFinite(work)) return 0;
		double Headroom(int m) => impulse ? Math.Min(_remaining[m], _impulse[m]) : _remaining[m];
		var candidates = new List<int>(layer.Members);
		double allowance = candidates.Sum(Headroom);
		layer.RequestedWork += work;
		double delivered = 0, used = 0;
		while (candidates.Count != 0 && work > delivered)
		{
			double possible = candidates.Sum(m => Headroom(m) * _generators[m].Multiplier);
			if (!(possible > 0)) break;
			double fraction = Math.Min(1, (work - delivered) / possible);
			bool limited = false;
			for (int i = 0; i < candidates.Count;)
			{
				int m = candidates[i];
				Payment paid = Pay(states, debit, m, Headroom(m) * fraction);
				delivered += paid.Joules * _generators[m].Multiplier;
				used += paid.Joules;
				if (impulse) _impulse[m] = Math.Max(0, _impulse[m] - paid.Joules);
				if (!paid.Full || Headroom(m) <= 0)
				{
					candidates.RemoveAt(i);
					limited |= !paid.Full;
				}
				else i++;
			}
			if (!limited) break;
		}
		layer.Used += used;
		layer.DeliveredWork += Math.Min(work, delivered);
		utilization = Ratio(used, allowance);
		return Math.Min(work, delivered);
	}

	internal double Remaining(int generator) => _remaining[generator];
	internal double Drawn(int generator) => _generators[generator].Watts * _dt - _remaining[generator];
	internal static double Ratio(double value, double max) => max > 0 ? Math.Clamp(value / max, 0, 1) : 0;

	private Payment Pay<T>(Span<T> states, Debit<T> debit, int m, double requested)
	{
		if (!(requested > 0)) return new Payment(0, true);
		Payment result = debit(states, m, requested);
		double paid = Math.Clamp(double.IsFinite(result.Joules) ? result.Joules : 0, 0, requested);
		_remaining[m] = Math.Max(0, _remaining[m] - paid);
		return new Payment(paid, result.Full);
	}
}
