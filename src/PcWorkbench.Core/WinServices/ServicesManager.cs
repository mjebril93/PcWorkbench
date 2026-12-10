using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.Json;
using Microsoft.Win32;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Startup;

namespace PcWorkbench.Core.WinServices;

/// <summary>Low-level service operations, separated so the change history can be tested without admin.</summary>
public interface IServiceControl
{
    void SetStartMode(string name, StartMode mode);
    void Start(string name);
    void Stop(string name);
}

public interface IServicesManager
{
    IReadOnlyList<ServiceInfo> GetServices();
    void SetStartMode(ServiceInfo service, StartMode mode);
    void Start(ServiceInfo service);
    void Stop(ServiceInfo service);
    void Restart(ServiceInfo service);
    IReadOnlyList<ServiceChange> History { get; }
    void Revert(ServiceChange change);
}

/// <summary>
/// Windows services: listing (WMI + registry), start/stop, and start-type changes. Core and security services are
/// protected, and every start-type change is recorded with its original value so it can be reverted.
/// </summary>
public sealed class ServicesManager(IServiceControl? control = null, string? historyFile = null) : IServicesManager
{
    // Stopping or disabling these breaks Windows, sign-in, networking basics or security.
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "Power", "PlugPlay", "BrokerInfrastructure", "SamSs", "EventLog",
        "Winmgmt", "CryptSvc", "ProfSvc", "gpsvc", "Schedule", "SystemEventsBroker", "CoreMessagingRegistrar",
        "StateRepository", "UserManager", "Appinfo", "AppXSvc", "camsvc", "TimeBrokerSvc", "Dhcp", "Dnscache", "nsi",
        "BFE", "mpssvc", "WinDefend", "WdNisSvc", "SecurityHealthService", "wscsvc", "Sense", "KeyIso", "VaultSvc",
        "TrustedInstaller", "msiserver", "AudioEndpointBuilder", "Audiosrv", "Themes", "FontCache", "Wcmsvc",
        "netprofm", "NlaSvc", "LanmanWorkstation", "EFS", "TokenBroker", "ClipSVC", "sppsvc", "DeviceInstall",
        "WaaSMedicSvc", "SgrmBroker", "TabletInputService", "TextInputManagementService", "DispBrokerDesktopSvc",
    };

    private readonly IServiceControl _control = control ?? new Win32ServiceControl();
    private readonly string _historyFile = historyFile ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench", "service-changes.json");
    private readonly Dictionary<string, (string? Company, bool Microsoft)> _publishers = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    public static bool IsProtectedName(string name) => Protected.Contains(name);

    public IReadOnlyList<ServiceInfo> GetServices()
    {
        // Service type flags (WMI doesn't expose the per-user bits).
        var types = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var dependents = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var sc in ServiceController.GetServices())
        {
            using (sc)
            {
                types[sc.ServiceName] = (int)sc.ServiceType;
                try
                {
                    foreach (var dep in sc.ServicesDependedOn)
                    {
                        if (!dependents.TryGetValue(dep.ServiceName, out var list)) dependents[dep.ServiceName] = list = [];
                        list.Add(sc.DisplayName);
                        dep.Dispose();
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
            }
        }

        return Wmi.Query(@"root\cimv2", "SELECT Name, DisplayName, Description, State, StartMode, PathName, ProcessId, StartName FROM Win32_Service", m =>
            {
                string name = m.Str("Name")!;
                string? path = m.Str("PathName");
                string? image = ImageOf(name, path);
                var (company, microsoft) = PublisherOf(image);
                // Windows hides some services' paths/files from non-admins: those live in the Windows folder or report nothing.
                if (company is null && !microsoft)
                    microsoft = string.IsNullOrWhiteSpace(path) || (path.TrimStart('"').StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase)
                                    && !path.Contains(@"\DriverStore\", StringComparison.OrdinalIgnoreCase));  // vendor drivers' helpers live here
                int type = types.GetValueOrDefault(name);
                return new ServiceInfo(
                    name,
                    m.Str("DisplayName") ?? name,
                    Clean(m.Str("Description")),
                    m.Str("State") ?? "Unknown",
                    ParseStartMode(m.Str("StartMode"), name),
                    image,
                    company,
                    Convert.ToInt32(m["ProcessId"] ?? 0),
                    m.Str("StartName"),
                    microsoft,
                    Protected.Contains(name),
                    (type & 0x80) != 0,   // SERVICE_USERSERVICE_INSTANCE
                    dependents.TryGetValue(name, out var d) ? d : []);
            })
            .OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string? Clean(string? description) =>
        string.IsNullOrWhiteSpace(description) || description.StartsWith('@') ? null : description.Trim();

    private static StartMode ParseStartMode(string? mode, string name) => mode switch
    {
        "Auto" => IsDelayed(name) ? StartMode.AutomaticDelayed : StartMode.Automatic,
        "Manual" => StartMode.Manual,
        "Disabled" => StartMode.Disabled,
        _ => StartMode.Other,
    };

    private static bool IsDelayed(string name) =>
        ReadServiceValue(name, null, "DelayedAutostart") is int v && v == 1;

    /// <summary>Some services' keys are locked down for non-admins; treat those as "no value".</summary>
    private static object? ReadServiceValue(string name, string? subKey, string value)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}" + (subKey is null ? "" : "\\" + subKey));
            return k?.GetValue(value);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>The service's real binary: for shared svchost services, the ServiceDll.</summary>
    private static string? ImageOf(string name, string? commandLine)
    {
        string? exe = CommandLine.ExtractExecutable(commandLine);
        if (exe is not null && Path.GetFileName(exe).Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (ReadServiceValue(name, "Parameters", "ServiceDll") is string dll && dll.Length > 0) return Environment.ExpandEnvironmentVariables(dll);
        }
        return exe;
    }

    private (string? Company, bool Microsoft) PublisherOf(string? file)
    {
        if (file is null) return (null, false);
        lock (_publishers)
        {
            if (_publishers.TryGetValue(file, out var cached)) return cached;
        }
        string? company = null;
        try { if (File.Exists(file)) company = FileVersionInfo.GetVersionInfo(file).CompanyName?.Trim(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        bool microsoft = company?.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) == true
                         || (company is null && file.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase));
        var result = (string.IsNullOrEmpty(company) ? null : company, microsoft);
        lock (_publishers) _publishers[file] = result;
        return result;
    }

    public void SetStartMode(ServiceInfo service, StartMode mode)
    {
        if (!service.CanChangeStartMode) throw new InvalidOperationException(Refusal(service));
        if (mode == service.StartMode) return;
        _control.SetStartMode(service.Name, mode);
        Record(new ServiceChange(service.Name, service.DisplayName, service.StartMode, mode, DateTime.Now));
    }

    public void Start(ServiceInfo service) => _control.Start(service.Name);

    public void Stop(ServiceInfo service)
    {
        if (service.IsProtected) throw new InvalidOperationException(Refusal(service));
        _control.Stop(service.Name);
    }

    public void Restart(ServiceInfo service)
    {
        Stop(service);
        Start(service);
    }

    private static string Refusal(ServiceInfo s) => s.IsPerUserInstance
        ? $"{s.DisplayName} is a per-user copy of a service; Windows resets its settings at every sign-in."
        : $"{s.DisplayName} is a core Windows or security service. Changing it can break Windows, so PcWorkbench won't.";

    // ---- change history ----

    public IReadOnlyList<ServiceChange> History => LoadHistory();

    public void Revert(ServiceChange change)
    {
        _control.SetStartMode(change.Name, change.From);
        var list = LoadHistory().ToList();
        list.RemoveAll(c => c.Name.Equals(change.Name, StringComparison.OrdinalIgnoreCase));
        SaveHistory(list);
    }

    private void Record(ServiceChange change)
    {
        var list = LoadHistory().ToList();
        // Keep the ORIGINAL value if this service was already changed, so Revert goes all the way back.
        int i = list.FindIndex(c => c.Name.Equals(change.Name, StringComparison.OrdinalIgnoreCase));
        if (i >= 0)
        {
            change = change with { From = list[i].From };
            list.RemoveAt(i);
        }
        if (change.From != change.To) list.Insert(0, change);
        SaveHistory(list);
    }

    private List<ServiceChange> LoadHistory()
    {
        try
        {
            return File.Exists(_historyFile) ? JsonSerializer.Deserialize<List<ServiceChange>>(File.ReadAllText(_historyFile)) ?? [] : [];
        }
        catch (JsonException) { return []; }
    }

    private void SaveHistory(List<ServiceChange> list)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_historyFile)!);
        File.WriteAllText(_historyFile, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>Real implementation: Service Control Manager. Needs admin.</summary>
public sealed class Win32ServiceControl : IServiceControl
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public void Start(string name)
    {
        using var sc = new ServiceController(name);
        if (sc.Status == ServiceControllerStatus.Running) return;
        Wrap(() =>
        {
            sc.Start();
            sc.WaitForStatus(ServiceControllerStatus.Running, Timeout);
        });
    }

    public void Stop(string name)
    {
        using var sc = new ServiceController(name);
        if (sc.Status == ServiceControllerStatus.Stopped) return;
        if (!sc.CanStop) throw new InvalidOperationException($"{sc.DisplayName} doesn't accept stop requests.");
        Wrap(() =>
        {
            sc.Stop(); // stops services that depend on it first
            sc.WaitForStatus(ServiceControllerStatus.Stopped, Timeout);
        });
    }

    private static void Wrap(Action action)
    {
        try { action(); }
        catch (System.ServiceProcess.TimeoutException) { throw new InvalidOperationException("The service didn't respond within 30 seconds."); }
        catch (InvalidOperationException e) when (e.InnerException is Win32Exception w)
        {
            throw new InvalidOperationException(w.NativeErrorCode == 5 ? "Access denied. Restart PcWorkbench as administrator." : w.Message, e);
        }
    }

    public void SetStartMode(string name, StartMode mode)
    {
        IntPtr scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero) throw Error();
        try
        {
            IntPtr svc = OpenService(scm, name, ServiceChangeConfig | ServiceQueryConfig);
            if (svc == IntPtr.Zero) throw Error();
            try
            {
                uint startType = mode switch
                {
                    StartMode.Automatic or StartMode.AutomaticDelayed => 2,
                    StartMode.Manual => 3,
                    StartMode.Disabled => 4,
                    _ => throw new ArgumentOutOfRangeException(nameof(mode)),
                };
                if (!ChangeServiceConfig(svc, NoChange, startType, NoChange, null, null, IntPtr.Zero, null, null, null, null)) throw Error();
                if (mode is StartMode.Automatic or StartMode.AutomaticDelayed)
                {
                    var info = new DelayedAutoStartInfo { Delayed = mode == StartMode.AutomaticDelayed };
                    if (!ChangeServiceConfig2(svc, ConfigDelayedAutoStart, ref info)) throw Error();
                }
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private static Exception Error()
    {
        int code = Marshal.GetLastWin32Error();
        return new InvalidOperationException(code == 5 ? "Access denied. Restart PcWorkbench as administrator." : new Win32Exception(code).Message);
    }

    private const uint ScManagerConnect = 0x1, ServiceQueryConfig = 0x1, ServiceChangeConfig = 0x2, NoChange = 0xFFFFFFFF;
    private const uint ConfigDelayedAutoStart = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct DelayedAutoStartInfo
    {
        [MarshalAs(UnmanagedType.Bool)] public bool Delayed;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr scm, string name, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChangeServiceConfig(IntPtr service, uint type, uint start, uint error, string? binary, string? group,
        IntPtr tag, string? dependencies, string? account, string? password, string? displayName);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ChangeServiceConfig2(IntPtr service, uint level, ref DelayedAutoStartInfo info);

    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
