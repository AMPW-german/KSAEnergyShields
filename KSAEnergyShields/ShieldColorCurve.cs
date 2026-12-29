using System.Collections.Generic;
using Brutal.Numerics;

namespace KSAEnergyShields;

internal sealed class ShieldColorCurve(params ShieldColorCurve.Point[] points)
{
	internal readonly record struct Point(float Charge, float4 Colour);

	private readonly List<Point> _points = [.. points];
	internal IReadOnlyList<Point> Points => _points;

	internal static ShieldColorCurve CreateMain() => new(
		new Point(0f, new float4(0.08f, 0.42f, 1f, 0f)),
		new Point(1f, new float4(0.08f, 0.42f, 1f, 0.3f)));

	internal static ShieldColorCurve CreateHit() => new(
		new Point(0f, new float4(1f, 0.24f, 0.04f, 0f)),
		new Point(0.1f, new float4(1f, 0.24f, 0.04f, 1f)),
		new Point(1f, new float4(1f, 0.24f, 0.04f, 0f)));

	internal float4 Sample(float charge)
	{
		if (charge <= 0f) return _points[0].Colour;
		if (charge >= 1f) return _points[^1].Colour;
		for (int i = 1; i < _points.Count; i++)
		{
			Point right = _points[i];
			if (charge > right.Charge) continue;
			Point left = _points[i - 1];
			float t = (charge - left.Charge) / (right.Charge - left.Charge);
			return left.Colour + (right.Colour - left.Colour) * t;
		}
		return _points[^1].Colour;
	}

	internal void Edit(int index, float charge, float4 colour)
	{
		if (index == 0) colour.W = 0f;
		if (index > 0 && index < _points.Count - 1 && float.IsFinite(charge))
			charge = Math.Clamp(charge, float.BitIncrement(_points[index - 1].Charge),
				float.BitDecrement(_points[index + 1].Charge));
		else
			charge = _points[index].Charge;
		_points[index] = new Point(charge, colour);
	}

	internal void AddPoint()
	{
		int right = 1;
		for (int i = 2; i < _points.Count; i++)
			if (_points[i].Charge - _points[i - 1].Charge > _points[right].Charge - _points[right - 1].Charge)
				right = i;
		float charge = (_points[right - 1].Charge + _points[right].Charge) * 0.5f;
		if (charge > _points[right - 1].Charge && charge < _points[right].Charge)
			_points.Insert(right, new Point(charge, Sample(charge)));
	}

	internal void RemovePoint(int index)
	{
		if (index > 0 && index < _points.Count - 1)
			_points.RemoveAt(index);
	}

	internal static float4 Blend(float4 main, float4 hit)
	{
		float total = main.W + hit.W;
		if (total <= 0f) return default;
		float4 colour = (main * main.W + hit * hit.W) / total;
		colour.W = Math.Min(total, 1f);
		return colour;
	}
}
