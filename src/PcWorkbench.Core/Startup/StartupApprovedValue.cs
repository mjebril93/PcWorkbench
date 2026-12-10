namespace PcWorkbench.Core.Startup;

/// <summary>
/// The 12-byte REG_BINARY Explorer/Task Manager keep under ...\Explorer\StartupApproved. Byte 0 even = enabled
/// (02 or 06), odd = disabled (03); bytes 4..11 hold the FILETIME when it was disabled. No value means enabled.
/// </summary>
public static class StartupApprovedValue
{
    public static bool IsEnabled(byte[]? value) => value is not { Length: > 0 } || (value[0] & 1) == 0;

    public static byte[] Create(bool enabled, DateTime utcNow)
    {
        var bytes = new byte[12];
        if (enabled)
        {
            bytes[0] = 0x02;
            return bytes;
        }
        bytes[0] = 0x03;
        BitConverter.GetBytes(utcNow.ToFileTimeUtc()).CopyTo(bytes, 4);
        return bytes;
    }
}
