using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PlcCommunication.Core
{
    /// <summary>
    /// JSON 序列化源生成器上下文（高性能序列化）
    /// </summary>
    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        WriteIndented = false)]
    [JsonSerializable(typeof(DataPacket))]
    [JsonSerializable(typeof(List<VariableData>))]
    [JsonSerializable(typeof(WriteLogData))]
    internal partial class DataPacketJsonContext : JsonSerializerContext
    {
    }

    /// <summary>
    /// 变量数据传输模型
    /// </summary>
    public class VariableData
    {
        /// <summary>
        /// 变量名
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// 变量地址
        /// </summary>
        public string Address { get; set; } = string.Empty;

        /// <summary>
        /// 数据类型
        /// </summary>
        public string DataType { get; set; } = string.Empty;

        /// <summary>
        /// 当前值
        /// </summary>
        public object? Value { get; set; }

        /// <summary>
        /// 所属站点名
        /// </summary>
        public string StationName { get; set; } = string.Empty;

        /// <summary>
        /// 所属项目名
        /// </summary>
        public string ProjectName { get; set; } = string.Empty;

        /// <summary>
        /// 备注
        /// </summary>
        public string Remark { get; set; } = string.Empty;
    }

    /// <summary>
    /// 数据包模型
    /// </summary>
    public class DataPacket
    {
        /// <summary>
        /// 数据包类型: "variables" | "heartbeat" | "error" | "writeResult"
        /// </summary>
        public string Type { get; set; } = "variables";

        /// <summary>
        /// 时间戳
        /// </summary>
        public DateTime Timestamp { get; set; } = DateTime.Now;

        /// <summary>
        /// 变量数据列表
        /// </summary>
        public List<VariableData> Variables { get; set; } = new();

        /// <summary>
        /// 消息（用于错误或状态信息）
        /// </summary>
        public string? Message { get; set; }

        /// <summary>
        /// 请求ID（用于写入请求/响应匹配）
        /// </summary>
        public string? RequestId { get; set; }

        /// <summary>
        /// 操作是否成功（用于写入响应）
        /// </summary>
        public bool? Success { get; set; }

        /// <summary>
        /// 写入日志数据
        /// </summary>
        public WriteLogData? WriteLog { get; set; }
    }

    /// <summary>
    /// 写入请求模型
    /// </summary>
    public class WriteRequest
    {
        /// <summary>
        /// 请求类型，固定为 "write"
        /// </summary>
        public string Type { get; set; } = "write";

        /// <summary>
        /// 请求ID，用于匹配响应
        /// </summary>
        public string RequestId { get; set; } = Guid.NewGuid().ToString();

        /// <summary>
        /// PLC 站点名称
        /// </summary>
        public string StationName { get; set; } = string.Empty;

        /// <summary>
        /// 变量名称
        /// </summary>
        public string VariableName { get; set; } = string.Empty;

        /// <summary>
        /// 变量地址
        /// </summary>
        public string Address { get; set; } = string.Empty;

        /// <summary>
        /// 数据类型: Bit, Byte, Word, DWord, Int, DInt, Real, String
        /// </summary>
        public string DataType { get; set; } = string.Empty;

        /// <summary>
        /// 要写入的值
        /// </summary>
        public object? Value { get; set; }
    }

    /// <summary>
    /// 写入请求事件参数
    /// </summary>
    public class WriteRequestEventArgs : EventArgs
    {
        public WriteRequest Request { get; }
        public string ClientId { get; }
        public TaskCompletionSource<(bool Success, string Message)> ResultSource { get; }

        public WriteRequestEventArgs(WriteRequest request, string clientId)
        {
            Request = request;
            ClientId = clientId;
            ResultSource = new TaskCompletionSource<(bool Success, string Message)>();
        }
    }

    /// <summary>
    /// 数据转发服务（TCP Server），支持 RBAC 认证
    /// </summary>
    public class DataForwardService : IDisposable
    {
        private TcpListener? _listener;
        private readonly ConcurrentDictionary<string, TcpClient> _clients = new();
        private CancellationTokenSource? _cts;
        private Task? _acceptTask;
        private Task? _broadcastTask;
        private readonly object _lockObject = new();
        private volatile bool _isRunning;
        private int _port;

        private TcpForwardConfig? _config;
        private readonly ConcurrentDictionary<string, ClientAuthInfo> _clientAuthInfo = new();
        private readonly HashSet<string> _superusers = new();

        private readonly ConcurrentQueue<DataPacket> _dataQueue = new();
        private readonly JsonSerializerOptions _jsonOptions;

        private const int MaxQueueSize = 100;
        private const int MaxRestartAttempts = 5;
        private const int RestartDelayMs = 3000;

        public bool IsRunning => _isRunning;
        public int Port => _port;
        public int ClientCount => _clients.Count;

        public event EventHandler<string>? ClientConnected;
        public event EventHandler<string>? ClientDisconnected;
        public event EventHandler<string>? StatusChanged;
        public event EventHandler<string>? ErrorOccurred;
        public event EventHandler<WriteRequestEventArgs>? WriteRequested;

        /// <summary>
        /// 服务意外停止时触发
        /// </summary>
        public event EventHandler? Stopped;

        public DataForwardService()
        {
            _jsonOptions = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = false
            };
        }

        /// <summary>
        /// 使用配置启动转发服务（支持 RBAC）
        /// </summary>
        public void Start(TcpForwardConfig config)
        {
            if (_isRunning) return;

            try
            {
                _config = config ?? throw new ArgumentNullException(nameof(config));
                _port = config.Port;
                _cts = new CancellationTokenSource();
                _listener = new TcpListener(IPAddress.Any, config.Port);
                _listener.Start();
                _isRunning = true;

                _acceptTask = Task.Run(() => AcceptClientsWithRestartAsync(_cts.Token));
                _broadcastTask = Task.Run(() => BroadcastDataAsync(_cts.Token));

                var authInfo = config.UseAuthentication ? "（已启用 RBAC 认证）" : "";
                StatusChanged?.Invoke(this, $"数据转发服务已启动，监听端口: {config.Port}{authInfo}");
            }
            catch (Exception ex)
            {
                _isRunning = false;
                ErrorOccurred?.Invoke(this, $"启动服务失败: {ex.Message}");
                throw;
            }
        }

        /// <summary>
        /// 使用端口启动转发服务（向后兼容，无认证）
        /// </summary>
        public void Start(int port = 8888)
        {
            Start(new TcpForwardConfig { Port = port });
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
                _clientAuthInfo.Clear();
                lock (_superusers) { _superusers.Clear(); }

                _listener?.Stop();
                _listener = null;

                _isRunning = false;
                StatusChanged?.Invoke(this, "数据转发服务已停止");
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, $"停止服务失败: {ex.Message}");
            }
        }

        public void PushData(List<VariableData> variables)
        {
            if (!_isRunning || variables == null || variables.Count == 0) return;

            var packet = new DataPacket
            {
                Type = "variables",
                Timestamp = DateTime.Now,
                Variables = variables
            };

            while (_dataQueue.Count >= MaxQueueSize)
            {
                _dataQueue.TryDequeue(out _);
            }
            _dataQueue.Enqueue(packet);
        }

        /// <summary>
        /// 推送写入日志
        /// </summary>
        public void PushWriteLog(WriteLogData log)
        {
            if (!_isRunning || log == null) return;

            var packet = new DataPacket
            {
                Type = "writeLog",
                Timestamp = log.Timestamp,
                WriteLog = log
            };

            while (_dataQueue.Count >= MaxQueueSize)
            {
                _dataQueue.TryDequeue(out _);
            }
            _dataQueue.Enqueue(packet);
        }

        private async Task AcceptClientsWithRestartAsync(CancellationToken ct)
        {
            int restartCount = 0;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await AcceptClientsAsync(ct);
                    if (ct.IsCancellationRequested) break;

                    restartCount++;
                    if (restartCount > MaxRestartAttempts)
                    {
                        RaiseError($"TCP 转发 accept 循环连续 {MaxRestartAttempts} 次异常退出，已停止自动重启");
                        break;
                    }
                    RaiseError($"TCP 转发 accept 循环意外退出，{RestartDelayMs / 1000} 秒后第 {restartCount} 次重启...");
                    await Task.Delay(RestartDelayMs, ct);

                    try { _listener?.Stop(); } catch { }
                    _listener = new TcpListener(IPAddress.Any, _port);
                    _listener.Start();
                    RaiseStatusChanged($"TCP 转发 accept 循环已重启（第 {restartCount} 次），端口: {_port}");
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested) break;
                    restartCount++;
                    if (restartCount > MaxRestartAttempts)
                    {
                        RaiseError($"TCP 转发重启失败 ({ex.Message})，已达最大重试次数");
                        break;
                    }
                    RaiseError($"TCP 转发重启失败: {ex.Message}，{RestartDelayMs / 1000} 秒后重试...");
                    try { await Task.Delay(RestartDelayMs, ct); } catch { break; }
                }
            }

            if (!ct.IsCancellationRequested)
            {
                _isRunning = false;
                try { _listener?.Stop(); } catch { }
                _listener = null;
                RaiseStatusChanged("TCP 数据转发服务已意外停止");
                try { Stopped?.Invoke(this, EventArgs.Empty); } catch { }
            }
        }

        private async Task AcceptClientsAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && _listener != null)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(cancellationToken);
                    var clientId = $"{((IPEndPoint)client.Client.RemoteEndPoint!).Address}:{((IPEndPoint)client.Client.RemoteEndPoint!).Port}";

                    _clients.TryAdd(clientId, client);
                    _clientAuthInfo.TryAdd(clientId, new ClientAuthInfo());
                    try { ClientConnected?.Invoke(this, clientId); } catch { }
                    RaiseStatusChanged($"客户端已连接: {clientId}，当前连接数: {_clients.Count}");

                    _ = Task.Run(() => MonitorClientAsync(clientId, client, cancellationToken));

                    // 如果启用了认证，发送认证要求并启动超时任务
                    if (_config?.UseAuthentication ?? false)
                    {
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Task.Delay((_config.AuthTimeoutSeconds > 0 ? _config.AuthTimeoutSeconds : 10) * 1000, cancellationToken);
                                if (_clientAuthInfo.TryGetValue(clientId, out var authInfo) && !authInfo.IsAuthenticated)
                                {
                                    await SendToClientAsync(client, new DataPacket
                                    {
                                        Type = "error",
                                        Timestamp = DateTime.Now,
                                        Message = "认证超时，连接已断开"
                                    });
                                    RemoveClient(clientId, client);
                                }
                            }
                            catch (OperationCanceledException) { }
                            catch { }
                        });

                        await SendToClientAsync(client, new DataPacket
                        {
                            Type = "authRequired",
                            Timestamp = DateTime.Now,
                            Message = "请发送认证信息: {\"type\":\"auth\",\"username\":\"...\",\"apiKey\":\"...\"}"
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    if (!cancellationToken.IsCancellationRequested) return;
                    break;
                }
                catch (SocketException ex)
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    RaiseError($"接受连接 Socket 异常: {ex.SocketErrorCode} - {ex.Message}");
                    try { await Task.Delay(100, cancellationToken); } catch { break; }
                }
                catch (Exception ex)
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        RaiseError($"接受连接失败: {ex.Message}");
                        try { await Task.Delay(100, cancellationToken); } catch { break; }
                    }
                }
            }
        }

        private async Task MonitorClientAsync(string clientId, TcpClient client, CancellationToken cancellationToken)
        {
            var buffer = new byte[8192];
            var dataBuffer = new StringBuilder();

            try
            {
                var stream = client.GetStream();

                while (!cancellationToken.IsCancellationRequested && client.Connected)
                {
                    if (client.Client.Poll(100000, SelectMode.SelectRead))
                    {
                        if (client.Client.Available == 0)
                        {
                            break;
                        }
                        else
                        {
                            int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
                            if (bytesRead > 0)
                            {
                                string data = Encoding.UTF8.GetString(buffer, 0, bytesRead);
                                dataBuffer.Append(data);

                                string bufferContent = dataBuffer.ToString();
                                int newlineIndex;
                                while ((newlineIndex = bufferContent.IndexOf('\n')) >= 0)
                                {
                                    string jsonLine = bufferContent.Substring(0, newlineIndex).Trim();
                                    bufferContent = bufferContent.Substring(newlineIndex + 1);

                                    if (!string.IsNullOrEmpty(jsonLine))
                                    {
                                        await ProcessClientMessageAsync(clientId, client, jsonLine);
                                    }
                                }
                                dataBuffer.Clear();
                                dataBuffer.Append(bufferContent);
                            }
                        }
                    }

                    await Task.Delay(50, cancellationToken);
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                RemoveClient(clientId, client);
            }
        }

        private async Task ProcessClientMessageAsync(string clientId, TcpClient client, string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (!root.TryGetProperty("type", out var typeElement)) return;
                var type = typeElement.GetString();

                // 处理认证请求
                if (type == "auth")
                {
                    await HandleAuthRequestAsync(clientId, client, json);
                    return;
                }

                // 如果启用了认证，检查是否已认证
                if ((_config?.UseAuthentication ?? false) &&
                    (!_clientAuthInfo.TryGetValue(clientId, out var authInfo) || !authInfo.IsAuthenticated))
                {
                    await SendToClientAsync(client, new DataPacket
                    {
                        Type = "error",
                        Timestamp = DateTime.Now,
                        Message = "未认证，请先发送认证请求"
                    });
                    return;
                }

                if (type == "write")
                {
                    // 检查写入权限
                    if (_config?.UseAuthentication ?? false)
                    {
                        var writeAuthInfo = _clientAuthInfo.GetValueOrDefault(clientId);
                        if (writeAuthInfo != null && !writeAuthInfo.IsSuperuser &&
                            !(_config.AuthorizeAccess?.Invoke(writeAuthInfo.Username, "plc:write", true) ?? false))
                        {
                            await SendToClientAsync(client, new DataPacket
                            {
                                Type = "writeResult",
                                Timestamp = DateTime.Now,
                                Success = false,
                                Message = "权限不足: 需要 plc:write 权限"
                            });
                            return;
                        }
                    }

                    var request = JsonSerializer.Deserialize<WriteRequest>(json, _jsonOptions);
                    if (request != null)
                    {
                        await HandleWriteRequestAsync(clientId, client, request);
                    }
                }
            }
            catch (JsonException ex)
            {
                await SendToClientAsync(client, new DataPacket
                {
                    Type = "error",
                    Timestamp = DateTime.Now,
                    Message = $"JSON解析错误: {ex.Message}"
                });
            }
            catch (Exception ex)
            {
                RaiseError($"处理客户端消息失败: {ex.Message}");
            }
        }

        private async Task HandleAuthRequestAsync(string clientId, TcpClient client, string json)
        {
            try
            {
                var authRequest = JsonSerializer.Deserialize<AuthRequest>(json, _jsonOptions);
                if (authRequest == null || string.IsNullOrEmpty(authRequest.Username) || string.IsNullOrEmpty(authRequest.ApiKey))
                {
                    await SendToClientAsync(client, new DataPacket
                    {
                        Type = "authResult",
                        Success = false,
                        Timestamp = DateTime.Now,
                        Message = "认证失败: 缺少用户名或 API Key"
                    });
                    return;
                }

                if (_config?.AuthenticateClient != null)
                {
                    var (allowed, isSuperuser) = _config.AuthenticateClient(authRequest.Username, authRequest.ApiKey);
                    if (allowed)
                    {
                        if (_clientAuthInfo.TryGetValue(clientId, out var info))
                        {
                            info.IsAuthenticated = true;
                            info.Username = authRequest.Username;
                            info.IsSuperuser = isSuperuser;
                        }
                        if (isSuperuser)
                        {
                            lock (_superusers) { _superusers.Add(authRequest.Username); }
                        }

                        await SendToClientAsync(client, new DataPacket
                        {
                            Type = "authResult",
                            Success = true,
                            Timestamp = DateTime.Now,
                            Message = "认证成功"
                        });
                    }
                    else
                    {
                        await SendToClientAsync(client, new DataPacket
                        {
                            Type = "authResult",
                            Success = false,
                            Timestamp = DateTime.Now,
                            Message = "认证失败: 用户名或 API Key 无效"
                        });
                        await Task.Delay(100);
                        RemoveClient(clientId, client);
                    }
                }
                else
                {
                    await SendToClientAsync(client, new DataPacket
                    {
                        Type = "authResult",
                        Success = false,
                        Timestamp = DateTime.Now,
                        Message = "认证失败: 认证服务未配置"
                    });
                }
            }
            catch (Exception ex)
            {
                RaiseError($"处理认证请求失败: {ex.Message}");
            }
        }

        private async Task HandleWriteRequestAsync(string clientId, TcpClient client, WriteRequest request)
        {
            var response = new DataPacket
            {
                Type = "writeResult",
                Timestamp = DateTime.Now,
                RequestId = request.RequestId
            };

            try
            {
                if (WriteRequested != null)
                {
                    var args = new WriteRequestEventArgs(request, clientId);
                    WriteRequested.Invoke(this, args);

                    var resultTask = args.ResultSource.Task;
                    if (await Task.WhenAny(resultTask, Task.Delay(30000)) == resultTask)
                    {
                        var result = await resultTask;
                        response.Success = result.Success;
                        response.Message = result.Message;
                    }
                    else
                    {
                        response.Success = false;
                        response.Message = "写入操作超时";
                    }
                }
                else
                {
                    response.Success = false;
                    response.Message = "写入功能未启用";
                }
            }
            catch (Exception ex)
            {
                response.Success = false;
                response.Message = $"写入失败: {ex.Message}";
            }

            await SendToClientAsync(client, response);
        }

        private async Task SendToClientAsync(TcpClient client, DataPacket packet)
        {
            try
            {
                if (client.Connected)
                {
                    var json = JsonSerializer.Serialize(packet, DataPacketJsonContext.Default.DataPacket);
                    var data = Encoding.UTF8.GetBytes(json + "\n");
                    var stream = client.GetStream();
                    await stream.WriteAsync(data, 0, data.Length);
                    await stream.FlushAsync();
                }
            }
            catch (Exception ex)
            {
                RaiseError($"发送数据失败: {ex.Message}");
            }
        }

        private void RemoveClient(string clientId, TcpClient client)
        {
            if (!_clients.TryRemove(clientId, out _)) return;

            if (_clientAuthInfo.TryRemove(clientId, out var authInfo) && authInfo.IsSuperuser)
            {
                lock (_superusers) { _superusers.Remove(authInfo.Username); }
            }

            try { client.Close(); } catch { }

            try { ClientDisconnected?.Invoke(this, clientId); } catch { }
            RaiseStatusChanged($"客户端已断开: {clientId}，当前连接数: {_clients.Count}");
        }

        private async Task BroadcastDataAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (_dataQueue.TryDequeue(out var packet))
                    {
                        await SendToAllClientsAsync(packet);
                    }
                    else
                    {
                        await Task.Delay(100, cancellationToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    RaiseError($"广播数据失败: {ex.Message}");
                }
            }
        }

        private void RaiseStatusChanged(string message)
        {
            try { StatusChanged?.Invoke(this, message); } catch { }
        }

        private void RaiseError(string message)
        {
            try { ErrorOccurred?.Invoke(this, message); } catch { }
        }

        private async Task SendToAllClientsAsync(DataPacket packet)
        {
            if (_clients.IsEmpty) return;

            byte[] data;
            try
            {
                var json = JsonSerializer.Serialize(packet, _jsonOptions);
                data = Encoding.UTF8.GetBytes(json + "\n");
            }
            catch (Exception ex)
            {
                RaiseError($"TCP 序列化失败: {ex.Message}");
                return;
            }

            var disconnectedClients = new List<string>();

            foreach (var kvp in _clients)
            {
                try
                {
                    // RBAC 权限检查
                    if (_config?.UseAuthentication ?? false)
                    {
                        if (!_clientAuthInfo.TryGetValue(kvp.Key, out var authInfo) || !authInfo.IsAuthenticated)
                            continue;

                        if (!authInfo.IsSuperuser && _config.AuthorizeAccess != null)
                        {
                            try
                            {
                                if (!_config.AuthorizeAccess(authInfo.Username, "plc:read", false))
                                    continue;
                            }
                            catch (Exception ex)
                            {
                                RaiseError($"TCP 权限检查异常({authInfo.Username}): {ex.Message}");
                                continue;
                            }
                        }
                    }

                    if (kvp.Value.Connected)
                    {
                        var stream = kvp.Value.GetStream();
                        await stream.WriteAsync(data, 0, data.Length);
                        await stream.FlushAsync();
                    }
                    else
                    {
                        disconnectedClients.Add(kvp.Key);
                    }
                }
                catch (Exception)
                {
                    disconnectedClients.Add(kvp.Key);
                }
            }

            foreach (var clientId in disconnectedClients)
            {
                if (_clients.TryRemove(clientId, out var client))
                {
                    _clientAuthInfo.TryRemove(clientId, out _);
                    try { client.Close(); } catch { }
                    try { ClientDisconnected?.Invoke(this, clientId); } catch { }
                }
            }
        }

        public List<string> GetConnectedClients()
        {
            return _clients.Keys.ToList();
        }

        public void Dispose()
        {
            Stop();
            _cts?.Dispose();
        }
    }
}
