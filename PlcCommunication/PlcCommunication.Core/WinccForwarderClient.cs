using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PlcCommunication.Core
{
    /// <summary>
    /// WinCC 变量数据（传输用）
    /// </summary>
    public class WinccTagData
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("dataType")]
        public string DataType { get; set; } = string.Empty;

        [JsonPropertyName("value")]
        public object? Value { get; set; }

        [JsonPropertyName("remark")]
        public string Remark { get; set; } = string.Empty;
    }

    /// <summary>
    /// WinCC 数据包
    /// </summary>
    public class WinccDataPacket
    {
        [JsonPropertyName("type")]
        public string Type { get; set; } = "variables";

        [JsonPropertyName("timestamp")]
        public DateTime Timestamp { get; set; }

        [JsonPropertyName("variables")]
        public List<WinccTagData> Variables { get; set; } = new();

        [JsonPropertyName("message")]
        public string? Message { get; set; }

        [JsonPropertyName("requestId")]
        public string? RequestId { get; set; }

        [JsonPropertyName("success")]
        public bool? Success { get; set; }
    }

    /// <summary>
    /// WinCC 写入请求
    /// </summary>
    public class WinccWriteRequest
    {
        [JsonPropertyName("type")]
        public string Type { get; set; } = "write";

        [JsonPropertyName("requestId")]
        public string RequestId { get; set; } = Guid.NewGuid().ToString();

        [JsonPropertyName("tagName")]
        public string TagName { get; set; } = string.Empty;

        [JsonPropertyName("value")]
        public object? Value { get; set; }
    }

    /// <summary>
    /// WinCC 变量同步请求
    /// </summary>
    public class WinccSyncTagsRequest
    {
        [JsonPropertyName("type")]
        public string Type { get; set; } = "syncTags";

        [JsonPropertyName("tags")]
        public List<WinccSyncTag> Tags { get; set; } = new();
    }

    public class WinccSyncTag
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("dataType")]
        public string DataType { get; set; } = "Real";

        [JsonPropertyName("remark")]
        public string? Remark { get; set; }
    }

    /// <summary>
    /// WinCC 转发端客户端，连接到 WinccForwarder TCP 服务
    /// </summary>
    public class WinccForwarderClient : IDisposable
    {
        private TcpClient? _client;
        private NetworkStream? _stream;
        private CancellationTokenSource? _cts;
        private Task? _receiveTask;
        private Task? _reconnectTask;
        private bool _autoReconnect;
        private string _host = string.Empty;
        private int _port;
        private bool _disposed;

        private readonly JsonSerializerOptions _jsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };

        public bool IsConnected => _client?.Connected ?? false;
        public string Host => _host;
        public int Port => _port;

        /// <summary>
        /// 收到变量数据
        /// </summary>
        public event EventHandler<WinccDataPacket>? DataReceived;

        /// <summary>
        /// 收到写入结果
        /// </summary>
        public event EventHandler<WinccDataPacket>? WriteResultReceived;

        /// <summary>
        /// 连接断开
        /// </summary>
        public event EventHandler? Disconnected;

        /// <summary>
        /// 状态变更
        /// </summary>
        public event EventHandler<string>? StatusChanged;

        /// <summary>
        /// 错误
        /// </summary>
        public event EventHandler<string>? ErrorOccurred;

        /// <summary>
        /// 连接到 WinccForwarder
        /// </summary>
        public async Task<bool> ConnectAsync(string host, int port, bool autoReconnect = true)
        {
            _host = host;
            _port = port;
            _autoReconnect = autoReconnect;

            return await DoConnectAsync();
        }

        private async Task<bool> DoConnectAsync()
        {
            try
            {
                Disconnect(triggerEvent: false);

                _client = new TcpClient();
                StatusChanged?.Invoke(this, $"正在连接到 {_host}:{_port}...");

                await _client.ConnectAsync(_host, _port);
                _stream = _client.GetStream();

                _cts = new CancellationTokenSource();
                _receiveTask = Task.Run(() => ReceiveDataAsync(_cts.Token));

                StatusChanged?.Invoke(this, $"已连接到 WinCC 转发服务 {_host}:{_port}");
                return true;
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, $"连接失败: {ex.Message}");
                StatusChanged?.Invoke(this, "连接失败");

                if (_autoReconnect)
                    StartReconnect();

                return false;
            }
        }

        /// <summary>
        /// 断开连接
        /// </summary>
        public void Disconnect()
        {
            Disconnect(triggerEvent: true);
        }

        private void Disconnect(bool triggerEvent)
        {
            _autoReconnect = false;
            StopReconnect();

            try
            {
                _cts?.Cancel();
                _stream?.Close();
                _client?.Close();
            }
            catch { }
            finally
            {
                _client = null;
                _stream = null;
                _cts?.Dispose();
                _cts = null;
            }

            if (triggerEvent)
            {
                StatusChanged?.Invoke(this, "已断开连接");
                Disconnected?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// 发送写入请求到 WinCC
        /// </summary>
        public async Task<bool> WriteTagAsync(string tagName, object value)
        {
            if (_stream == null || !IsConnected) return false;

            try
            {
                var request = new WinccWriteRequest
                {
                    TagName = tagName,
                    Value = value
                };

                var json = JsonSerializer.Serialize(request, _jsonOptions) + "\n";
                var bytes = Encoding.UTF8.GetBytes(json);
                await _stream.WriteAsync(bytes);
                return true;
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, $"发送写入请求失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 同步变量列表到转发端
        /// </summary>
        public async Task<bool> SyncTagsAsync(List<WinccSyncTag> tags)
        {
            if (_stream == null || !IsConnected) return false;

            try
            {
                var request = new WinccSyncTagsRequest { Tags = tags };
                var json = JsonSerializer.Serialize(request, _jsonOptions) + "\n";
                var bytes = Encoding.UTF8.GetBytes(json);
                await _stream.WriteAsync(bytes);
                return true;
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, $"同步变量列表失败: {ex.Message}");
                return false;
            }
        }

        private async Task ReceiveDataAsync(CancellationToken ct)
        {
            var buffer = new byte[65536];
            var dataBuffer = new StringBuilder();

            try
            {
                while (!ct.IsCancellationRequested && _stream != null)
                {
                    int bytesRead = await _stream.ReadAsync(buffer, 0, buffer.Length, ct);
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
                            try
                            {
                                var packet = JsonSerializer.Deserialize<WinccDataPacket>(jsonLine, _jsonOptions);
                                if (packet != null)
                                {
                                    if (packet.Type == "writeResult")
                                        WriteResultReceived?.Invoke(this, packet);
                                    else
                                        DataReceived?.Invoke(this, packet);
                                }
                            }
                            catch (JsonException ex)
                            {
                                ErrorOccurred?.Invoke(this, $"JSON 解析错误: {ex.Message}");
                            }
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
                    ErrorOccurred?.Invoke(this, $"接收数据错误: {ex.Message}");
            }
            finally
            {
                StatusChanged?.Invoke(this, "连接已断开");
                Disconnected?.Invoke(this, EventArgs.Empty);

                if (_autoReconnect && !ct.IsCancellationRequested)
                    StartReconnect();
            }
        }

        private void StartReconnect()
        {
            StopReconnect();
            _reconnectTask = Task.Run(async () =>
            {
                while (_autoReconnect && !_disposed)
                {
                    await Task.Delay(5000);
                    if (_autoReconnect && !IsConnected && !_disposed)
                    {
                        StatusChanged?.Invoke(this, "正在重连...");
                        bool connected = await DoConnectAsync();
                        if (connected) break;
                    }
                }
            });
        }

        private void StopReconnect()
        {
            // 仅标记停止，不阻塞等待
            _autoReconnect = false;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _autoReconnect = false;
                try
                {
                    _cts?.Cancel();
                    _stream?.Close();
                    _client?.Close();
                }
                catch { }
                _cts?.Dispose();
            }
        }
    }
}
