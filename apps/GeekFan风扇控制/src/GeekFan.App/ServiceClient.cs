using System.IO.Pipes;
using System.Text;
using GeekFan.Core;

namespace GeekFan.App;

/// <summary>
/// Keeps a connection to the service pipe, re-subscribing after every reconnect.
/// Messages are passed through as raw JSON lines; the web UI owns request correlation.
/// </summary>
internal sealed class ServiceClient : IDisposable
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private StreamWriter? _writer;

    public event Action<string>? MessageReceived;
    public event Action<bool, string?>? ConnectionChanged;

    public bool Connected { get; private set; }

    public void Start() => _ = Task.Run(RunAsync);

    public async Task<bool> SendAsync(string jsonLine)
    {
        var writer = _writer;
        if (writer is null)
            return false;
        await _writeLock.WaitAsync();
        try
        {
            await writer.WriteLineAsync(jsonLine);
            await writer.FlushAsync();
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public void Dispose()
    {
        _cancel.Cancel();
        _writer = null;
    }

    private async Task RunAsync()
    {
        var token = _cancel.Token;
        string? lastError = null;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeClientStream(".", GeekFanProtocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(2000, token);
                var reader = new StreamReader(pipe, new UTF8Encoding(false));
                _writer = new StreamWriter(pipe, new UTF8Encoding(false)) { NewLine = "\n" };
                SetConnected(true, null);
                lastError = null;
                await SendAsync("{\"id\":0,\"type\":\"subscribe\"}");
                while (!token.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(token);
                    if (line is null)
                        break;
                    MessageReceived?.Invoke(line);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (TimeoutException)
            {
                lastError = "没有找到 GeekFan 后台服务。";
            }
            catch (UnauthorizedAccessException)
            {
                lastError = "没有权限连接后台服务。";
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }
            _writer = null;
            SetConnected(false, lastError ?? "与后台服务的连接已断开。");
            try
            {
                await Task.Delay(1500, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void SetConnected(bool connected, string? error)
    {
        if (Connected == connected && connected)
            return;
        Connected = connected;
        ConnectionChanged?.Invoke(connected, error);
    }
}
