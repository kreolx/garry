using Hogsmeade.Server.Modules.Realtime;

namespace Hogsmeade.Tests.Realtime;

public sealed class BroomSpeedTests
{
    [Fact]
    public void ComputeMoveSpeed_AppliesBroomMultiplier()
    {
        Assert.Equal(200f, SimulationBackgroundService.ComputeMoveSpeed(200f, broomActive: false), 3);
        Assert.Equal(300f, SimulationBackgroundService.ComputeMoveSpeed(200f, broomActive: true), 3);
    }
}
