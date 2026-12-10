using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace PcWorkbench.App.Services;

/// <summary>
/// Lets a second launch (e.g. from Explorer's right-click menu) hand its command-line to the copy already running,
/// over a named pipe only this user can open. Works when the running copy is elevated and the new one isn't,
/// so a right-click never needs a second administrator prompt.
/// </summary>
public static class InstanceChannel
{
    private static readonly string PipeName = "PcWorkbench-" + WindowsIdentity.GetCurrent().User!.Value + App.InstanceSuffix;

    public static void Listen(Action<string[]> onCommand, CancellationToken stop)
    {
        var thread = new Thread(() =>
        {
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using var server = NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous, 0, 0, security);
                    server.WaitForConnectionAsync(stop).GetAwaiter().GetResult();
                    using var reader = new StreamReader(server);
                    var args = JsonSerializer.Deserialize<string[]>(reader.ReadToEnd()) ?? [];
                    onCommand(args);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
                {
                    Thread.Sleep(200); // a bad message or a client that hung up: keep listening
                }
            }
        }) { IsBackground = true, Name = "PcWorkbench instance channel" };
        thread.Start();
    }

    /// <summary>Sends the arguments to the running copy. False if it can't be reached.</summary>
    public static bool TrySend(string[] args)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                client.Connect(1500);
                using var writer = new StreamWriter(client);
                writer.Write(JsonSerializer.Serialize(args));
                writer.Flush();
                return true;
            }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(300); // the running copy may still be starting up
            }
        }
        return false;
    }
}
