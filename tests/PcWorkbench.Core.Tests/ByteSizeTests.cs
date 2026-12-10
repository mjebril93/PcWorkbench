using System.Globalization;
using PcWorkbench.Core.Common;

namespace PcWorkbench.Core.Tests;

public class ByteSizeTests
{
    public ByteSizeTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(1048576, "1 MB")]
    [InlineData(157286400, "150 MB")]
    [InlineData(5368709120, "5 GB")]
    [InlineData(-2048, "-2 KB")]
    public void Formats_with_binary_units(long bytes, string expected) =>
        Assert.Equal(expected, ByteSize.Format(bytes));
}
