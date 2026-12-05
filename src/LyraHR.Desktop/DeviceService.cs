using System.IO;
using System.IO.Ports;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace LyraHR;

/// <summary>
/// One logical device session over either USB serial or TCP/Wi-Fi.
/// All commands and events retain the existing JSON-lines protocol.
/// </summary>
public sealed class DeviceService : IDisposable
{
    private SerialPort? _port;
    private TcpClient? _tcpClient;
    private NetworkStream? _networkStream;
    private CancellationTokenSource? _networkReadCancellation;
    private Task? _networkReadTask;
    private CancellationTokenSource? _heartbeatCancellation;
    private Task? _heartbeatTask;

    private readonly StringBuilder _buffer = new();
    private readonly object _gate = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private TaskCompletionSource<bool>? _readySignal;
    private TaskCompletionSource<bool>? _transportSignal;
    private volatile bool _isReady;
    private long _lastMessageUtcTicks;
    private bool _disposed;

    public event EventHandler<DeviceMessage>? MessageReceived;
    public event EventHandler<string>? StatusChanged;

    public bool IsUsbConnected => _port?.IsOpen == true;
    public bool IsWifiConnected => _tcpClient?.Connected == true && _networkStream is not null;
    public bool IsConnected => IsUsbConnected || IsWifiConnected;
    public bool IsReady => _isReady;
    public string? PortName => IsUsbConnected ? _port?.PortName : null;
    public string ConnectionDescription => IsUsbConnected
        ? $"USB — {PortName}"
        : IsWifiConnected ? "Wi-Fi — 192.168.4.1" : "بدون اتصال";

    public DateTime? LastMessageUtc
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastMessageUtcTicks);
            return ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc);
        }
    }

    public static string[] AvailablePorts() =>
        SerialPort.GetPortNames().OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();

    public void Connect(string portName, int baudRate = 115200)
    {
        ThrowIfDisposed();
        Disconnect(notify: false);
        ResetSessionState();

        var port = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
        {
            Encoding = Encoding.UTF8,
            NewLine = "\n",
            ReadTimeout = 500,
            WriteTimeout = 1500,
            DtrEnable = true,
            RtsEnable = true
        };
        port.DataReceived += OnDataReceived;
        port.ErrorReceived += OnErrorReceived;
        _port = port;

        try
        {
            port.Open();
            StartHeartbeatLoop();
            StatusChanged?.Invoke(this, $"درگاه USB {portName} باز شد؛ در حال شناسایی ESP32...");
        }
        catch
        {
            _port = null;
            port.DataReceived -= OnDataReceived;
            port.ErrorReceived -= OnErrorReceived;
            port.Dispose();
            throw;
        }
    }

    public async Task<bool> ConnectAndIdentifyAsync(
        string portName,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        try
        {
            Connect(portName);
            var identified = await ProbeTransportAsync(timeout, cancellationToken);
            if (identified)
            {
                try { await PingAsync(cancellationToken); } catch { }
            }
            else
            {
                Disconnect(notify: false);
            }
            return identified && IsUsbConnected;
        }
        catch (TimeoutException)
        {
            Disconnect(notify: false);
            return false;
        }
        catch
        {
            Disconnect(notify: false);
            throw;
        }
    }

    public async Task<bool> ConnectWifiAndIdentifyAsync(
        string host,
        int port,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        Disconnect(notify: false);
        ResetSessionState();

        var deadline = DateTime.UtcNow + timeout;
        TcpClient? client = null;
        try
        {
            // Wi-Fi association and DHCP can finish after netsh has returned.
            // Retry short TCP connects rather than treating the first refusal as
            // a dead device or waiting in one long, opaque connect call.
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidate = new TcpClient { NoDelay = true };
                try
                {
                    var remaining = deadline - DateTime.UtcNow;
                    var attemptTimeout = remaining < TimeSpan.FromSeconds(2)
                        ? remaining
                        : TimeSpan.FromSeconds(2);
                    await candidate.ConnectAsync(host, port).WaitAsync(attemptTimeout, cancellationToken);
                    client = candidate;
                    break;
                }
                catch (Exception ex) when (ex is SocketException or TimeoutException)
                {
                    candidate.Dispose();
                    var delay = deadline - DateTime.UtcNow;
                    if (delay > TimeSpan.Zero)
                        await Task.Delay(delay < TimeSpan.FromMilliseconds(400)
                            ? delay
                            : TimeSpan.FromMilliseconds(400), cancellationToken);
                }
            }

            if (client is null)
                throw new TimeoutException($"پاسخی از سرور Wi-Fi دستگاه در {host}:{port} دریافت نشد.");

            try { client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true); } catch { }
            _tcpClient = client;
            _networkStream = client.GetStream();
            _networkReadCancellation = new CancellationTokenSource();
            var stream = _networkStream;
            var token = _networkReadCancellation.Token;
            _networkReadTask = Task.Run(() => ReadNetworkAsync(stream, token), CancellationToken.None);
            StartHeartbeatLoop();

            StatusChanged?.Invoke(this, $"اتصال Wi-Fi به دستگاه برقرار شد ({host}:{port})؛ در حال شناسایی کانال فرمان...");
            var identified = await ProbeTransportAsync(timeout, cancellationToken);
            if (identified)
            {
                try { await PingAsync(cancellationToken); } catch { }
            }
            else
            {
                Disconnect(notify: false);
            }
            return identified && IsWifiConnected;
        }
        catch
        {
            if (ReferenceEquals(_tcpClient, client))
                Disconnect(notify: false);
            else
                client?.Dispose();
            throw;
        }
    }

    private void ResetSessionState()
    {
        _isReady = false;
        _readySignal = null;
        _transportSignal = null;
        Interlocked.Exchange(ref _lastMessageUtcTicks, 0);
        lock (_gate) _buffer.Clear();
    }

    private void OnErrorReceived(object sender, SerialErrorReceivedEventArgs e) =>
        StatusChanged?.Invoke(this, "خطای درگاه سریال: " + e.EventType);

    private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        var port = (SerialPort)sender;
        try
        {
            var chunk = port.ReadExisting();
            if (!string.IsNullOrEmpty(chunk))
                ProcessIncomingChunk(chunk);
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke(this, "خطای دریافت USB: " + ex.Message);
        }
    }

    private async Task ReadNetworkAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var bytes = new byte[2048];
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var count = await stream.ReadAsync(bytes.AsMemory(0, bytes.Length), cancellationToken);
                if (count == 0) break;
                ProcessIncomingChunk(Encoding.UTF8.GetString(bytes, 0, count));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (IOException ex)
        {
            if (!cancellationToken.IsCancellationRequested)
                StatusChanged?.Invoke(this, "ارتباط Wi-Fi قطع شد: " + ex.Message);
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested &&
                ReferenceEquals(_networkStream, stream))
            {
                Disconnect(notify: true);
            }
        }
    }

    private void ProcessIncomingChunk(string chunk)
    {
        List<string> lines = new();
        lock (_gate)
        {
            _buffer.Append(chunk);
            while (true)
            {
                var all = _buffer.ToString();
                var index = all.IndexOf('\n');
                if (index < 0) break;
                var line = all[..index].Trim('\r', ' ', '\t');
                _buffer.Remove(0, index + 1);
                if (line.Length > 0) lines.Add(line);
            }
            if (_buffer.Length > 65536) _buffer.Clear();
        }

        foreach (var line in lines)
        {
            try
            {
                var message = JsonSerializer.Deserialize<DeviceMessage>(line,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (message is null || string.IsNullOrWhiteSpace(message.Event)) continue;

                Interlocked.Exchange(ref _lastMessageUtcTicks, DateTime.UtcNow.Ticks);
                if (message.Event == "boot")
                    _isReady = false;
                if (message.Event == "ready")
                {
                    _isReady = true;
                    _readySignal?.TrySetResult(true);
                }
                else if (message.Event == "heartbeat_ack")
                {
                    _transportSignal?.TrySetResult(true);
                }
                else if (message.Event == "sensor_error")
                {
                    _isReady = false;
                }

                MessageReceived?.Invoke(this, message);
            }
            catch (JsonException)
            {
                StatusChanged?.Invoke(this, "پیام نامعتبر از دستگاه دریافت شد: " + line[..Math.Min(100, line.Length)]);
            }
        }
    }

    public async Task<bool> ProbeTransportAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (!IsConnected) return false;

        var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _transportSignal = signal;
        try
        {
            await SendAsync(new { cmd = "heartbeat" }, cancellationToken);
            await signal.Task.WaitAsync(timeout, cancellationToken);
            return IsConnected;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (ReferenceEquals(_transportSignal, signal)) _transportSignal = null;
        }
    }

    public async Task<bool> ProbeAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (!IsConnected) return false;

        var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _readySignal = signal;
        try
        {
            await PingAsync(cancellationToken);
            await signal.Task.WaitAsync(timeout, cancellationToken);
            return IsConnected && IsReady;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (ReferenceEquals(_readySignal, signal)) _readySignal = null;
        }
    }

    private void StartHeartbeatLoop()
    {
        _heartbeatCancellation?.Cancel();
        _heartbeatCancellation?.Dispose();
        _heartbeatCancellation = new CancellationTokenSource();
        var token = _heartbeatCancellation.Token;
        _heartbeatTask = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
            try
            {
                while (await timer.WaitForNextTickAsync(token))
                {
                    if (!IsConnected) break;
                    try
                    {
                        await SendAsync(new { cmd = "heartbeat" }, token);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        StatusChanged?.Invoke(this, "ارسال heartbeat ناموفق بود: " + ex.Message);
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }, CancellationToken.None);
    }

    public async Task SendAsync(object command, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(command) + "\n");
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var port = _port;
            var stream = _networkStream;
            if (port?.IsOpen == true)
            {
                var line = Encoding.UTF8.GetString(json);
                await Task.Run(() => port.Write(line), cancellationToken);
            }
            else if (stream is not null && _tcpClient?.Connected == true)
            {
                await stream.WriteAsync(json.AsMemory(0, json.Length), cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
            else
            {
                throw new InvalidOperationException("دستگاه از طریق USB یا Wi-Fi متصل نیست.");
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task PingAsync(CancellationToken cancellationToken = default) =>
        SendAsync(new { cmd = "ping" }, cancellationToken);

    public Task EnrollAsync(int id) => SendAsync(new { cmd = "enroll", id });
    public Task DeleteAsync(int id) => SendAsync(new { cmd = "delete", id });
    public Task RequestWifiInfoAsync(CancellationToken cancellationToken = default) =>
        SendAsync(new { cmd = "wifi_info" }, cancellationToken);

    public void Disconnect(bool notify = true)
    {
        var port = _port;
        var client = _tcpClient;
        var hadConnection = port is not null || client is not null;

        _port = null;
        _tcpClient = null;
        _isReady = false;
        _readySignal?.TrySetCanceled();
        _readySignal = null;
        _transportSignal?.TrySetCanceled();
        _transportSignal = null;

        _heartbeatCancellation?.Cancel();
        _heartbeatCancellation?.Dispose();
        _heartbeatCancellation = null;
        _networkReadCancellation?.Cancel();
        _networkReadCancellation?.Dispose();
        _networkReadCancellation = null;
        _networkStream = null;

        if (port is not null)
        {
            try
            {
                port.DataReceived -= OnDataReceived;
                port.ErrorReceived -= OnErrorReceived;
                if (port.IsOpen) port.Close();
                port.Dispose();
            }
            catch { }
        }

        try { client?.Close(); client?.Dispose(); } catch { }

        if (notify && hadConnection)
            StatusChanged?.Invoke(this, "اتصال دستگاه قطع شد.");
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Disconnect(notify: false);
        // Keep the semaphore alive until process shutdown: the heartbeat task
        // may still be unwinding from cancellation on a different thread.
    }
}
