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
