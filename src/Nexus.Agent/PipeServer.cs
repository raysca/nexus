using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Nexus.Core;

namespace Nexus.Agent;

/// <summary>
/// Named-pipe server for the hook, the Control Center and debug tools. The pipe's ACL allows only the
/// signed-in user and SYSTEM, so another user's processes cannot connect.
/// </summary>
internal sealed class PipeServer(string pipeName, string userSid, Func<PipeRequest, Task<PipeResponse>> handler, ILog log) : IDisposable
{
    private const int MaxInstances = 4;
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;

    public void Start()
    {
        _loop = Task.Run(() => AcceptLoopAsync(_stop.Token));
        log.Info("pipe server listening", new { pipeName });
    }

    private PipeSecurity Security()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(userSid), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }

    private async Task AcceptLoopAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = NamedPipeServerStreamAcl.Create(
                    pipeName,
                    PipeDirection.InOut,
                    MaxInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 0,
                    outBufferSize: 0,
                    Security());

                await server.WaitForConnectionAsync(stop).ConfigureAwait(false);
                var connection = server;
                server = null;
                _ = Task.Run(() => ServeAsync(connection, stop), stop);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                log.Error("pipe accept failed", new { error = ex.Message });
                try
                {
                    await Task.Delay(1000, stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            finally
            {
                server?.Dispose();
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream connection, CancellationToken stop)
    {
        await using (connection.ConfigureAwait(false))
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));

                var request = await PipeProtocol.ReadAsync<PipeRequest>(connection, timeout.Token).ConfigureAwait(false);
                if (request is null)
                {
                    return;
                }

                PipeResponse response;
                try
                {
                    response = await handler(request).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    log.Error("pipe request failed", new { request.Type, error = ex.Message });
                    response = new PipeResponse(false, ex.Message);
                }

                await PipeProtocol.WriteAsync(connection, response, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException)
            {
                log.Warn("pipe client error", new { error = ex.Message });
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _stop.Dispose();
    }
}
