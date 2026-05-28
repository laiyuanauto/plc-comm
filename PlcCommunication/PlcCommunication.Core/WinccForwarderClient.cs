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
    /// WinCC 转发端客户端，连接到 WinccForwarder TCP 服务。
    /// 回归旧版简洁逻辑：断了就重连，不做复杂状态管理。
    /// </summary>
    public class WinccForwarderClient : IDisposable
    {
        private TcpClient? _client;
        private NetworkStream? _stream;
        private CancellationTokenSource? _cts;
        private Task? _receiveTask;
        private Task? _reconnectTask;
        private CancellationTokenSource? _reconnectCts;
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

        public event EventHandler<WinccDataPacket>? DataReceived;
        public event EventHandler<WinccDataPacket>? WriteResultReceived;
        public event EventHandler? Disconnected;
        public event EventHandler<string>? StatusChanged;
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
                // 清理旧连接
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

                _client = new TcpClient();
                RaiseStatus($"正在连接到 {_host}:{_port}...");
                await _client.ConnectAsync(_host, _port);
                _stream = _client.GetStream();

                _cts = new CancellationTokenSource();
                _receiveTask = Task.Run(() => ReceiveDataAsync(_cts.Token));

                RaiseStatus($"已连接到 WinCC 转发服务 {_host}:{_port}");
                return true;
            }
            catch (Exception ex)
            {
                RaiseError($"连接失败: {ex.Message}");
                RaiseStatus("连接失败");

                if (_autoReconnect && _reconnectCts == null)
                {
                    StartReconnect();
                }
                return false;
            }
        }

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
                RaiseStatus("已断开连接");
                try { Disconnected?.Invoke(this, EventArgs.Empty); } catch { }
            }
        }

        public async Task<bool> WriteTagAsync(string tagName, object value)
        {
            if (_stream == null || !IsConnected) return false;

            try
            {
                var json = JsonSerializer.Serialize(new WinccWriteRequest
                {
                    TagName = tagName,
                    Value = value
                }, _jsonOptions) + "\n";
                var bytes = Encoding.UTF8.GetBytes(json);
                await _stream.WriteAsync(bytes);
                return true;
            }
            catch (Exception ex)
            {
                RaiseError($"发送写入请求失败: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> SyncTagsAsync(List<WinccSyncTag> tags)
        {
            if (_stream == null || !IsConnected) return false;

            try
            {
                var json = JsonSerializer.Serialize(new WinccSyncTagsRequest { Tags = tags }, _jsonOptions) + "\n";
                var bytes = Encoding.UTF8.GetBytes(json);
                await _stream.WriteAsync(bytes);
                return true;
            }
            catch (Exception ex)
            {
                RaiseError($"同步变量列表失败: {ex.Message}");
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
                                    // 转换 JsonElement 为实际类型
                                    foreach (var v in packet.Variables)
                                    {
                                        v.Value = ConvertJsonElement(v.Value);
                                    }

                                    if (packet.Type == "writeResult")
                                        try { WriteResultReceived?.Invoke(this, packet); } catch { }
                                    else
                                        try { DataReceived?.Invoke(this, packet); } catch { }
                                }
                            }
                            catch (JsonException ex)
                            {
                                RaiseError($"JSON 解析错误: {ex.Message}");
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
                    RaiseError($"接收数据错误: {ex.Message}");
            }
            finally
            {
                // 和旧版一致：总是触发 Disconnected + 重连
                RaiseStatus("连接已断开");
                try { Disconnected?.Invoke(this, EventArgs.Empty); } catch { }

                if (_autoReconnect && !ct.IsCancellationRequested)
                {
                    StartReconnect();
                }
            }
        }

        private void StartReconnect()
        {
            StopReconnect();
            _reconnectCts = new CancellationTokenSource();
            var token = _reconnectCts.Token;

            _reconnectTask = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested && !_disposed)
                {
                    try
                    {
                        await Task.Delay(5000, token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    if (!token.IsCancellationRequested && !IsConnected && !_disposed)
                    {
                        RaiseStatus("正在重连...");
                        if (await DoConnectAsync())
                        {
                            break;
                        }
                    }
                }
                _reconnectCts = null;
            });
        }

        private void StopReconnect()
        {
            try
            {
                _reconnectCts?.Cancel();
                _reconnectCts?.Dispose();
            }
            catch { }
            _reconnectCts = null;
        }

        private static object? ConvertJsonElement(object? value)
        {
            if (value is not JsonElement element) return value;

            return element.ValueKind switch
            {
                JsonValueKind.Number when element.TryGetInt32(out int i) => i,
                JsonValueKind.Number when element.TryGetInt64(out long l) => l,
                JsonValueKind.Number when element.TryGetDouble(out double d) => d,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => element.GetString(),
                JsonValueKind.Null => null,
                _ => element.ToString()
            };
        }

        private void RaiseStatus(string msg)
        {
            try { StatusChanged?.Invoke(this, msg); } catch { }
        }

        private void RaiseError(string msg)
        {
            try { ErrorOccurred?.Invoke(this, msg); } catch { }
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                Disconnect(triggerEvent: false);
            }
        }
    }
}
