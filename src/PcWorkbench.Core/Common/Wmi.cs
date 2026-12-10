using System.Management;
using System.Runtime.InteropServices;

namespace PcWorkbench.Core.Common;

public static class Wmi
{
    /// <summary>Runs a WQL query and maps each row. Returns an empty list on access/namespace errors.</summary>
    public static List<T> Query<T>(string scope, string wql, Func<ManagementBaseObject, T> map)
    {
        var results = new List<T>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, wql);
            using var collection = searcher.Get();
            foreach (var obj in collection)
                using (obj) results.Add(map(obj));
        }
        catch (ManagementException) { }
        catch (COMException) { }
        catch (UnauthorizedAccessException) { }
        return results;
    }

    public static T? Get<T>(this ManagementBaseObject o, string property) where T : struct
    {
        try
        {
            object? v = o[property];
            return v is null ? null : (T)Convert.ChangeType(v, typeof(T));
        }
        catch (ManagementException) { return null; }
        catch (InvalidCastException) { return null; }
    }

    public static string? Str(this ManagementBaseObject o, string property)
    {
        try { return o[property]?.ToString()?.Trim(); }
        catch (ManagementException) { return null; }
    }
}
