using PcWorkbench.Mouse;

namespace PcWorkbench.Mouse.Tests;

public class AppInfoTests
{
    [Fact]
    public void DataDirectory_IsUnderAppData() =>
        Assert.Equal(AppInfo.Name, Path.GetFileName(AppInfo.DataDirectory));
}
