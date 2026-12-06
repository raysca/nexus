using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Nexus.Core;

namespace Nexus.Hook;

/// <summary>
/// Talks to the User Agent over its pipe, for manual testing:
///   nexus-hook agent status
///   nexus-hook agent restore
///   nexus-hook agent signal started|disconnected|reconnected|ended [client name]
///   nexus-hook agent console on|off
/// </summary>
internal static class AgentClient
{
    public static async Task<int> RunAsync(string[] args)
    {
        PipeRequest? request = args.ElementAtOrDefault(1)?.ToLowerInvariant() switch
        {
            "status" => new PipeRequest("status"),
            "restore" => new PipeRequest("restore"),
            "signal" when args.Length >= 3 => new PipeRequest("signal", Signal: args[2], ClientName: args.ElementAtOrDefault(3)),
            "console" when args.Length >= 3 => new PipeRequest("set-console-mode", Enabled: args[2].Equals("on", StringComparison.OrdinalIgnoreCase)),
            _ => null,
        };

        if (request is null)
        {
            Console.Error.WriteLine("usage: nexus-hook agent status | restore | signal <started|disconnected|reconnected|ended> [client] | console <on|off>");
            return 2;
        }

        var response = await SendAsync(request, TimeSpan.FromSeconds(60));
        Console.WriteLine(JsonSerializer.Serialize(response, new JsonSerializerOptions(PipeProtocol.Json) { WriteIndented = true }));
        return response?.Ok == true ? 0 : 1;
    }

    public static async Task<PipeResponse?> SendAsync(PipeRequest request, TimeSpan timeout)
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("No user SID.");
        using var cancel = new CancellationTokenSource(timeout);
        await using var pipe = new NamedPipeClientStream(".", PipeProtocol.PipeName(sid), PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(cancel.Token);
        await PipeProtocol.WriteAsync(pipe, request, cancel.Token);
        return await PipeProtocol.ReadAsync<PipeResponse>(pipe, cancel.Token);
    }
}
