using GameEngine.Abstractions;
using GameEngine.Tests;

[assembly: PropertyStrategy(
    typeof(ITestBasePosition),
    nameof(ITestBasePosition.Position),
    typeof(BasePositionStrategy))]

[assembly: PropertyStrategy(
    typeof(ITestSpecificPosition),
    nameof(ITestSpecificPosition.Position),
    typeof(SpecificPositionStrategy))]

[assembly: PropertyStrategy(
    typeof(ITestShipVelocity),
    nameof(ITestShipVelocity.Velocity),
    typeof(ShipVelocityStrategy))]

[assembly: PropertyStrategy(
    typeof(ITestTankVelocity),
    nameof(ITestTankVelocity.Velocity),
    typeof(TankVelocityStrategy))]

[assembly: PropertyStrategy(
    typeof(ITestReadOnlyPosition),
    nameof(ITestReadOnlyPosition.Position),
    typeof(ReadOnlyReadStrategy))]
