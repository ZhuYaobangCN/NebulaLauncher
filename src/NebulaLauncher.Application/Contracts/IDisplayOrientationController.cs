using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Application.Contracts;

public interface IDisplayOrientationController
{
    DisplayOrientation GetAtPointer();
    DisplayOrientation Read(string deviceName);
    void Apply(DisplayOrientation expected, uint quarterTurns);
}
