using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PcWorkbench.Mouse.Devices;
using static PcWorkbench.Mouse.Windows.HidNativeMethods;

namespace PcWorkbench.Mouse.Windows;

/// <summary>
/// Lists HID interfaces with SetupAPI. Each one is opened with zero access rights: Windows then allows
/// only descriptor queries (attributes, capabilities, name strings), so no report can be read or sent.
/// </summary>
public sealed class WindowsHidEnumerator : IHidEnumerator
{
    private static readonly IntPtr InvalidHandle = new(-1);

    public IReadOnlyList<HidDeviceInfo> Enumerate()
    {
        HidD_GetHidGuid(out var hidGuid);
        var set = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == InvalidHandle)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Couldn't list HID devices.");

        try
        {
            var result = new List<HidDeviceInfo>();
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint index = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, index, ref data); index++)
            {
                if (GetPath(set, ref data) is { } path)
                    result.Add(Describe(path));
            }
            return result;
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
    }

    private static string? GetPath(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data)
    {
        SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out var size, IntPtr.Zero);
        if (size <= 0)
            return null;

        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            // SP_DEVICE_INTERFACE_DETAIL_DATA_W: cbSize is 8 on 64-bit, 6 on 32-bit; the path follows the DWORD.
            Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
            if (!SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, size, out _, IntPtr.Zero))
                return null;
            return Marshal.PtrToStringUni(buffer + 4);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static HidDeviceInfo Describe(string path)
    {
        var fromPath = HidPath.Parse(path);
        var fallback = new HidDeviceInfo
        {
            Path = path,
            VendorId = fromPath.VendorId,
            ProductId = fromPath.ProductId,
            HasDetails = false,
        };

        using var handle = CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid)
            return fallback;

        var attributes = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
        if (!HidD_GetAttributes(handle, ref attributes))
            return fallback;

        var info = fallback with
        {
            VendorId = attributes.VendorID,
            ProductId = attributes.ProductID,
            Version = attributes.VersionNumber,
            Manufacturer = ReadString(handle, HidD_GetManufacturerString),
            Product = ReadString(handle, HidD_GetProductString),
            HasDetails = true,
        };

        if (!HidD_GetPreparsedData(handle, out var preparsed))
            return info;
        try
        {
            if (HidP_GetCaps(preparsed, out var caps) != HIDP_STATUS_SUCCESS)
                return info;
            return info with
            {
                UsagePage = caps.UsagePage,
                Usage = caps.Usage,
                InputReportLength = caps.InputReportByteLength,
                OutputReportLength = caps.OutputReportByteLength,
                FeatureReportLength = caps.FeatureReportByteLength,
            };
        }
        finally
        {
            HidD_FreePreparsedData(preparsed);
        }
    }

    private static string ReadString(SafeFileHandle handle, Func<SafeFileHandle, char[], int, bool> read)
    {
        // HID strings are at most 126 UTF-16 characters plus a terminator; the length is in bytes.
        var buffer = new char[127];
        if (!read(handle, buffer, buffer.Length * sizeof(char)))
            return "";
        var end = Array.IndexOf(buffer, '\0');
        return new string(buffer, 0, end < 0 ? buffer.Length : end).Trim();
    }
}
