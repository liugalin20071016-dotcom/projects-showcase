using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using GeekFan.Core;
using Microsoft.Extensions.Hosting;

namespace GeekFan.Service;

/// <summary>
/// Local control pipe. Only SYSTEM, administrators and interactively signed-in users may connect;
/// network access is denied. Every command is validated by <see cref="ControllerHost"/>.
/// </summary>
internal sealed class PipeServer(ControllerHost host, FileLog log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var first = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = Create(first);
                first = false;
            }
            catch (Exception ex)
            {
                log.Write("无法创建控制管道：" + ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                continue;
            }

            try
            {
                await pipe.WaitForConnectionAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync();
                return;
            }
            _ = Task.Run(() => ServeAsync(pipe, stoppingToken), stoppingToken);
        }
    }

    private static NamedPipeServerStream Create(bool firstInstance)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        var options = PipeOptions.Asynchronous | (firstInstance ? PipeOptions.FirstPipeInstance : PipeOptions.None);
        return NamedPipeServerStreamAcl.Create(
            GeekFanProtocol.PipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            options,
            0,
            0,
            security);
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken stoppingToken)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var outbox = Channel.CreateBounded<string>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        });
        Action<ControllerStatus>? subscription = null;
        await using (pipe)
        {
            var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { NewLine = "\n" };
            var pump = Task.Run(async () =>
            {
                try
                {
                    await foreach (var line in outbox.Reader.ReadAllAsync(cancel.Token))
                    {
                        await writer.WriteLineAsync(line);
                        await writer.FlushAsync(cancel.Token);
                    }
                }
                catch
                {
                    cancel.Cancel();
                }
            });

            void Send(PipeMessage message) =>
                outbox.Writer.TryWrite(JsonSerializer.Serialize(message, GeekFanProtocol.Json));

            try
            {
                while (!cancel.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(cancel.Token);
                    if (line is null)
                        break;
                    PipeRequest? request;
                    try
                    {
                        request = JsonSerializer.Deserialize<PipeRequest>(line, GeekFanProtocol.Json);
                    }
                    catch
                    {
                        Send(new PipeMessage(GeekFanProtocol.Events.Result, Ok: false, Error: "无法解析请求。"));
                        continue;
                    }
                    if (request is null)
                        continue;

                    if (request.Type == GeekFanProtocol.Requests.Subscribe)
                    {
                        if (subscription is null)
                        {
                            subscription = status => Send(new PipeMessage(GeekFanProtocol.Events.Status, Data: status));
                            host.StatusChanged += subscription;
                        }
                        Send(new PipeMessage(GeekFanProtocol.Events.Config, Data: host.Config));
                        Send(new PipeMessage(GeekFanProtocol.Events.History, Data: host.History));
                        if (host.Status is { } current)
                            Send(new PipeMessage(GeekFanProtocol.Events.Status, Data: current));
                        Send(new PipeMessage(GeekFanProtocol.Events.Result, request.Id, true));
                        continue;
                    }

                    try
                    {
                        var data = await Task.Run(() => Dispatch(request), cancel.Token);
                        Send(new PipeMessage(GeekFanProtocol.Events.Result, request.Id, true, Data: data));
                        if (data is GeekFanConfig config)
                            Send(new PipeMessage(GeekFanProtocol.Events.Config, Data: config));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Send(new PipeMessage(GeekFanProtocol.Events.Result, request.Id, false, ex.Message));
                    }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException)
            {
            }
            finally
            {
                if (subscription is not null)
                    host.StatusChanged -= subscription;
                outbox.Writer.TryComplete();
                cancel.Cancel();
                try { await pump; } catch { }
            }
        }
    }

    private object? Dispatch(PipeRequest request)
    {
        switch (request.Type)
        {
            case GeekFanProtocol.Requests.GetHistory:
                return host.History;
            case GeekFanProtocol.Requests.GetConfig:
                return host.Config;
            case GeekFanProtocol.Requests.SaveConfig:
                var config = request.Payload?.Deserialize<GeekFanConfig>(GeekFanProtocol.Json)
                             ?? throw new InvalidDataException("缺少配置内容。");
                return host.SaveConfig(config);
            case GeekFanProtocol.Requests.ResetPolicy:
                return host.ResetPolicy();
            case GeekFanProtocol.Requests.SetEnabled:
                var enabled = request.Payload?.GetProperty("enabled").GetBoolean()
                              ?? throw new InvalidDataException("缺少 enabled。");
                return host.SetEnabled(enabled);
            case GeekFanProtocol.Requests.SwitchMode:
                var mode = request.Payload?.GetProperty("mode").Deserialize<LenovoMode>(GeekFanProtocol.Json)
                           ?? throw new InvalidDataException("缺少 mode。");
                host.SwitchMode(mode);
                return null;
            case GeekFanProtocol.Requests.TrustBios:
                return host.TrustBios();
            default:
                throw new InvalidOperationException($"未知请求：{request.Type}");
        }
    }
}
