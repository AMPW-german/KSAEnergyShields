using Brutal.Numerics;
using KSA;

namespace KSAEnergyShields;

public readonly record struct ShieldHitFrame(
	Vehicle Craft, int LayerIndex, double3 PositionAsmb, double3 PositionEgo, double3 NormalEgo,
	double ShieldRadiusMetres, double AbsorbedJoules, double PointCapacityJoules,
	double AgeSeconds, float4 HighlightColour);

public interface IShieldHitAnimation
{
	double LifetimeSeconds { get; }
	void Draw(in ShieldHitFrame hit, IShieldHitCanvas canvas);
}

public interface IShieldHitCanvas
{
	void DrawSphere(double3 positionEgo, double radiusMetres, float4 colour);
}

internal sealed class DefaultShieldHitAnimation : IShieldHitAnimation
{
	public double LifetimeSeconds => 1.25;

	public void Draw(in ShieldHitFrame hit, IShieldHitCanvas canvas)
	{
		double radius = ShieldHitField.MarkerRadius(hit.ShieldRadiusMetres, hit.AbsorbedJoules, hit.PointCapacityJoules);
		float4 colour = hit.HighlightColour;
		colour.W *= (float)Math.Exp(-hit.AgeSeconds / 0.48);
		canvas.DrawSphere(hit.PositionEgo, radius, colour);
	}
}
