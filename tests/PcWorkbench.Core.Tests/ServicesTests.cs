using PcWorkbench.Core.WinServices;

namespace PcWorkbench.Core.Tests;

public sealed class ServicesManagerTests : IDisposable
{
    private sealed class FakeControl : IServiceControl
    {
        public List<string> Calls { get; } = [];
        public void SetStartMode(string name, StartMode mode) => Calls.Add($"mode {name} {mode}");
        public void Start(string name) => Calls.Add($"start {name}");
        public void Stop(string name) => Calls.Add($"stop {name}");
    }

    private readonly string _file = Path.Combine(Path.GetTempPath(), "PcWorkbenchTests", Guid.NewGuid().ToString("N"), "changes.json");
    private readonly FakeControl _control = new();

    public void Dispose()
    {
        var dir = Path.GetDirectoryName(_file)!;
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    private static ServiceInfo Svc(string name, StartMode mode = StartMode.Manual, bool isProtected = false, bool perUser = false) =>
        new(name, name + " display", null, "Stopped", mode, null, null, 0, null, false, isProtected, perUser, []);

    [Fact]
    public void Lists_this_pcs_services_read_only()
    {
        var all = new ServicesManager(_control, _file).GetServices();
        Assert.True(all.Count > 100);
        var rpc = Assert.Single(all, s => s.Name.Equals("RpcSs", StringComparison.OrdinalIgnoreCase));
        Assert.True(rpc.IsProtected && rpc.IsRunning && rpc.IsMicrosoft);
        Assert.False(rpc.CanChangeStartMode);
        Assert.Contains(all, s => s.StartMode == StartMode.AutomaticDelayed);
        Assert.Contains(all, s => s.Dependents.Count > 0);
        Assert.Empty(_control.Calls);
    }

    [Fact]
    public void Protected_and_per_user_services_are_refused()
    {
        var m = new ServicesManager(_control, _file);
        Assert.Throws<InvalidOperationException>(() => m.SetStartMode(Svc("RpcSs", isProtected: true), StartMode.Disabled));
        Assert.Throws<InvalidOperationException>(() => m.Stop(Svc("WinDefend", isProtected: true)));
        Assert.Throws<InvalidOperationException>(() => m.SetStartMode(Svc("CDPUserSvc_1a2b", perUser: true), StartMode.Disabled));
        Assert.Empty(_control.Calls);
        Assert.Empty(m.History);
    }

    [Fact]
    public void History_keeps_the_original_mode_and_revert_restores_it()
    {
        var m = new ServicesManager(_control, _file);
        m.SetStartMode(Svc("Foo", StartMode.Automatic), StartMode.Manual);
        m.SetStartMode(Svc("Foo", StartMode.Manual), StartMode.Disabled);
        m.SetStartMode(Svc("Bar", StartMode.Manual), StartMode.Manual); // no-op

        var change = Assert.Single(new ServicesManager(_control, _file).History); // persisted
        Assert.Equal((StartMode.Automatic, StartMode.Disabled), (change.From, change.To));

        m.Revert(change);
        Assert.Equal("mode Foo Automatic", _control.Calls[^1]);
        Assert.Empty(m.History);
    }

    [Fact]
    public void Changing_back_to_the_original_clears_the_history_entry()
    {
        var m = new ServicesManager(_control, _file);
        m.SetStartMode(Svc("Foo", StartMode.AutomaticDelayed), StartMode.Disabled);
        m.SetStartMode(Svc("Foo", StartMode.Disabled), StartMode.AutomaticDelayed);
        Assert.Empty(m.History);
    }

    [Fact]
    public void Restart_stops_then_starts()
    {
        new ServicesManager(_control, _file).Restart(Svc("Foo"));
        Assert.Equal(["stop Foo", "start Foo"], _control.Calls);
    }
}
