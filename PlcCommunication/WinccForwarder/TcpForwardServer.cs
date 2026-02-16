using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace WinccForwarder
{
    /// <summary>
    /// TCP 转发服务端，将 WinCC 变量数据推送给连接的客户端，并处理写入请求
    /// </summary>
    public class TcpForwardServer : IDisposable
    {
        private TcpListener? _listener;
        private readonly ConcurrentDictionary<string, TcpClient> _clients = new();
        private CancellationTokenSource? _cts;
        private Task? _acceptTask;
        private Task? _broadcastTask;
        private bool _isRunning;
        private int _port;

        private readonly ConcurrentQueue<WinccDataPacket> _dataQueue = new();
        private const int MaxQueueSize = 100;

        private readonly JsonSerializerOptions _jsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        public bool IsRunning => _isRunning;
        public int Port => _port;
        public int ClientCount => _clients.Count;

        public event EventHandler<string>? StatusChanged;
        public event EventHandler<string>? ErrorOccurred;
        public event EventHandler<string>? ClientConnected;
        public event EventHandler<string>? ClientDisconnected;

        /// <summary>
        /// 收到写入请求事件，外部处理写入操作
        /// </summary>
        public event Func<WinccWriteRequest, string, Task<(bool Success, string Message)>>? WriteRequested;

        /// <summary>
        /// 收到变量列表同步请求
        /// </summary>
        public event EventHandler<List<WinccTagConfig>>? SyncTagsRequested;

        public void Start(int port = 8890)
        {
            if (_isRunning) return;

            try
            {
                _port = port;
                _cts = new CancellationTokenSource();
                _listener = new TcpListener(IPAddress.Any, port);
                _listener.Start();
                _isRunning = true;

                _acceptTask = Task.Run(() => AcceptClientsAsync(_cts.Token));
                _broadcastTask = Task.Run(() => BroadcastDataAsync(_cts.Token));

                StatusChanged?.Invoke(this, $"TCP 服务已启动，监听端口: {port}");
            }
            catch (Exception ex)
            {
                _isRunning = false;
                ErrorOccurred?.Invoke(this, $"启动 TCP 服务失败: {ex.Message}");
            }
        }

        public void Stop()
        {
            if (!_isRunning) return;

            try
            {
                _cts?.Cancel();
                foreach (var client in _clients.Values)
                {
                    try { client.Close(); } catch { }
                }
                _clients.Clear();
                _listener?.Stop();
                _listener = null;
                _isRunning = false;
                StatusChanged?.Invoke(this, "TCP 服务已停止");
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, $"停止服务失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 推送变量数据到队列
        /// </summary>
        public void PushData(List<WinccTagData> variables)
        {
            if (!_isRunning || _clients.IsEmpty) return;

            while (_dataQueue.Count >= MaxQueueSize)
            {
                _dataQueue.TryDequeue(out _);
            }

            _dataQueue.Enqueue(new WinccDataPacket
            {
                Type = "variables",
                Timestamp = DateTime.Now,
                Variables = variables
            });
        }

        private async Task AcceptClientsAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _listener != null)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(ct);
                    var clientId = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
                    _clients[clientId] = client;
                    ClientConnected?.Invoke(this, clientId);
                    StatusChanged?.Invoke(this, $"客户端已连接: {clientId}，当前 {_clients.Count} 个");

                    _ = Task.Run(() => MonitorClientAsync(clientId, client, ct), ct);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested)
                        ErrorOccurred?.Invoke(this, $"接受连接失败: {ex.Message}");
                }
            }
        }

        private async Task MonitorClientAsync(string clientId, TcpClient client, CancellationToken ct)
        {
            var buffer = new byte[65536];
            var dataBuffer = new StringBuilder();

            try
            {
                var stream = client.GetStream();
                while (!ct.IsCancellationRequested && client.Connected)
                {
                    int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, ct);
                    if (bytesRead == 0) break;

                    dataBuffer.Append(Encoding.UTF8.GetString(buffer, 0, bytesRead));
                    string content = dataBuffer.ToString();
                    int newlineIndex;

                    while ((newlineIndex = content.IndexOf('\n')) >= 0)
                    {
                        string jsonLine = content.Substring(0, newlineIndex).Trim();
                        content = content.Substring(newlineIndex + 1);

                        if (!string.IsNullOrEmpty(jsonLine))
                        {
                            await ProcessClientMessageAsync(clientId, client, jsonLine);
                        }
                    }
                    dataBuffer.Clear();
                    dataBuffer.Append(content);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    ErrorOccurred?.Invoke(this, $"客户端 {clientId} 异常: {ex.Message}");
            }
            finally
            {
                _clients.TryRemove(clientId, out _);
                try { client.Close(); } catch { }
                ClientDisconnected?.Invoke(this, clientId);
                StatusChanged?.Invoke(this, $"客户端已断开: {clientId}，剩余 {_clients.Count} 个");
            }
        }

        private async Task ProcessClientMessageAsync(string clientId, TcpClient client, string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var type = doc.RootElement.GetProperty("type").GetString();

                switch (type)
                {
                    case "write":
                        var writeReq = JsonSerializer.Deserialize<WinccWriteRequest>(json, _jsonOptions);
                        if (writeReq != null)
                            await HandleWriteRequestAsync(clientId, client, writeReq);
                        break;

                    case "syncTags":
                        var syncReq = JsonSerializer.Deserialize<WinccSyncTagsRequest>(json, _jsonOptions);
                        if (syncReq != null)
                            SyncTagsRequested?.Invoke(this, syncReq.Tags);
                        break;
                }
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, $"处理客户端消息失败: {ex.Message}");
            }
        }

        private async Task HandleWriteRequestAsync(string clientId, TcpClient client, WinccWriteRequest request)
        {
            var resultPacket = new WinccDataPacket
            {
                Type = "writeResult",
                RequestId = request.RequestId,
                Timestamp = DateTime.Now
            };

            try
            {
                if (WriteRequested != null)
                {
                    var (success, message) = await WriteRequested.Invoke(request, clientId);
                    resultPacket.Success = success;
                    resultPacket.Message = message;
                }
                else
                {
                    resultPacket.Success = false;
                    resultPacket.Message = "写入处理程序未注册";
                }
            }
            catch (Exception ex)
            {
                resultPacket.Success = false;
                resultPacket.Message = $"写入异常: {ex.Message}";
            }

            // 发送写入结果给请求的客户端
            try
            {
                var json = JsonSerializer.Serialize(resultPacket, _jsonOptions) + "\n";
                var bytes = Encoding.UTF8.GetBytes(json);
                await client.GetStream().WriteAsync(bytes);
            }
            catch { }
        }

        private async Task BroadcastDataAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (_dataQueue.TryDequeue(out var packet))
                    {
                        var json = JsonSerializer.Serialize(packet, _jsonOptions) + "\n";
                        var bytes = Encoding.UTF8.GetBytes(json);
                        await SendToAllClientsAsync(bytes);
                    }
                    else
                    {
                        await Task.Delay(50, ct);
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    ErrorOccurred?.Invoke(this, $"广播数据失败: {ex.Message}");
                    await Task.Delay(100, ct);
                }
            }
        }

        private async Task SendToAllClientsAsync(byte[] data)
        {
            var deadClients = new List<string>();

            foreach (var (clientId, client) in _clients)
            {
                try
                {
                    if (client.Connected)
                    {
                        await client.GetStream().WriteAsync(data);
                    }
                    else
                    {
                        deadClients.Add(clientId);
                    }
                }
                catch
                {
                    deadClients.Add(clientId);
                }
            }

            foreach (var clientId in deadClients)
            {
                if (_clients.TryRemove(clientId, out var client))
                {
                    try { client.Close(); } catch { }
                    ClientDisconnected?.Invoke(this, clientId);
                }
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
