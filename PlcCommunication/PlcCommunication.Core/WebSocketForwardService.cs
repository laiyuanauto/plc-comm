using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace PlcCommunication.Core
{
    /// <summary>
    /// WebSocket 数据转发服务（供前端网站使用），支持 RBAC 认证
    /// </summary>
    public class WebSocketForwardService : IDisposable
    {
        private HttpListener? _httpListener;
        private readonly ConcurrentDictionary<string, WebSocket> _clients = new();
        private CancellationTokenSource? _cts;
        private Task? _acceptTask;
        private Task? _broadcastTask;
        private volatile bool _isRunning;
        private int _port;

        private WebSocketForwardConfig? _config;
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

        public WebSocketForwardService()
        {
            _jsonOptions = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = false
            };
        }

        /// <summary>
        /// 使用配置启动 WebSocket 服务（支持 RBAC）
        /// </summary>
        public void Start(WebSocketForwardConfig config)
        {
            if (_isRunning) return;

            try
            {
                _config = config ?? throw new ArgumentNullException(nameof(config));
                _port = config.Port;
                _cts = new CancellationTokenSource();

                _httpListener = new HttpListener();
                _httpListener.Prefixes.Add($"http://+:{config.Port}/ws/");
                _httpListener.Start();
                _isRunning = true;

                _acceptTask = Task.Run(() => AcceptClientsWithRestartAsync(_cts.Token));
                _broadcastTask = Task.Run(() => BroadcastDataAsync(_cts.Token));

                var authInfo = config.UseAuthentication ? "（已启用 RBAC 认证）" : "";
                StatusChanged?.Invoke(this, $"WebSocket 服务已启动，端口: {config.Port}，地址: ws://localhost:{config.Port}/ws/{authInfo}");
            }
            catch (Exception ex)
            {
                _isRunning = false;
                ErrorOccurred?.Invoke(this, $"启动 WebSocket 服务失败: {ex.Message}");
                throw;
            }
        }

        /// <summary>
        /// 使用端口启动 WebSocket 服务（向后兼容，无认证）
        /// </summary>
        public void Start(int port = 8889)
        {
            Start(new WebSocketForwardConfig { Port = port });
        }

        public void Stop()
        {
            if (!_isRunning) return;

            try
            {
                _cts?.Cancel();

                foreach (var kvp in _clients)
                {
                    try
                    {
                        if (kvp.Value.State == WebSocketState.Open)
                        {
                            kvp.Value.CloseAsync(WebSocketCloseStatus.NormalClosure, "服务关闭", CancellationToken.None).Wait(1000);
                        }
                        kvp.Value.Dispose();
                    }
                    catch { }
                }
                _clients.Clear();
                _clientAuthInfo.Clear();
                lock (_superusers) { _superusers.Clear(); }

                _httpListener?.Stop();
                _httpListener?.Close();
                _httpListener = null;

                _isRunning = false;
                StatusChanged?.Invoke(this, "WebSocket 服务已停止");
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, $"停止 WebSocket 服务失败: {ex.Message}");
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
                        RaiseError($"WebSocket accept 循环连续 {MaxRestartAttempts} 次异常退出，已停止自动重启");
                        break;
                    }
                    RaiseError($"WebSocket accept 循环意外退出，{RestartDelayMs / 1000} 秒后第 {restartCount} 次重启...");
                    await Task.Delay(RestartDelayMs, ct);

                    try { _httpListener?.Stop(); _httpListener?.Close(); } catch { }
                    _httpListener = new HttpListener();
                    _httpListener.Prefixes.Add($"http://+:{_port}/ws/");
                    _httpListener.Start();
                    RaiseStatusChanged($"WebSocket accept 循环已重启（第 {restartCount} 次），端口: {_port}");
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested) break;
                    restartCount++;
                    if (restartCount > MaxRestartAttempts)
                    {
                        RaiseError($"WebSocket 重启失败 ({ex.Message})，已达最大重试次数");
                        break;
                    }
                    RaiseError($"WebSocket 重启失败: {ex.Message}，{RestartDelayMs / 1000} 秒后重试...");
                    try { await Task.Delay(RestartDelayMs, ct); } catch { break; }
                }
            }

            if (!ct.IsCancellationRequested)
            {
                _isRunning = false;
                try { _httpListener?.Stop(); _httpListener?.Close(); } catch { }
                _httpListener = null;
                RaiseStatusChanged("WebSocket 服务已意外停止");
                try { Stopped?.Invoke(this, EventArgs.Empty); } catch { }
            }
        }

        private async Task AcceptClientsAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && _httpListener != null)
            {
                try
                {
                    var context = await _httpListener.GetContextAsync();

                    if (context.Request.IsWebSocketRequest)
                    {
                        _ = Task.Run(() => HandleWebSocketAsync(context, cancellationToken));
                    }
                    else
                    {
                        var response = context.Response;
                        var html = GetInfoHtml();
                        var buffer = Encoding.UTF8.GetBytes(html);
                        response.ContentType = "text/html; charset=utf-8";
                        response.ContentLength64 = buffer.Length;
                        response.Headers.Add("Access-Control-Allow-Origin", "*");
                        await response.OutputStream.WriteAsync(buffer, 0, buffer.Length, cancellationToken);
                        response.Close();
                    }
                }
                catch (ObjectDisposedException)
                {
                    if (!cancellationToken.IsCancellationRequested) return;
                    break;
                }
                catch (HttpListenerException)
                {
                    if (!cancellationToken.IsCancellationRequested) return;
                    break;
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

        private async Task HandleWebSocketAsync(HttpListenerContext context, CancellationToken cancellationToken)
        {
            WebSocket? webSocket = null;
            var clientId = $"{context.Request.RemoteEndPoint}";

            try
            {
                var wsContext = await context.AcceptWebSocketAsync(null);
                webSocket = wsContext.WebSocket;

                _clients.TryAdd(clientId, webSocket);
                _clientAuthInfo.TryAdd(clientId, new ClientAuthInfo());
                try { ClientConnected?.Invoke(this, clientId); } catch { }
                RaiseStatusChanged($"WebSocket 客户端已连接: {clientId}，当前连接数: {_clients.Count}");

                if (_config?.UseAuthentication ?? false)
                {
                    // 发送认证要求
                    var authRequiredMsg = JsonSerializer.Serialize(new DataPacket
                    {
                        Type = "authRequired",
                        Timestamp = DateTime.Now,
                        Message = "请发送认证信息: {\"type\":\"auth\",\"username\":\"...\",\"apiKey\":\"...\"}"
                    }, _jsonOptions);
                    var authBytes = Encoding.UTF8.GetBytes(authRequiredMsg);
                    await webSocket.SendAsync(new ArraySegment<byte>(authBytes), WebSocketMessageType.Text, true, cancellationToken);

                    // 启动认证超时任务
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await Task.Delay((_config.AuthTimeoutSeconds > 0 ? _config.AuthTimeoutSeconds : 10) * 1000, cancellationToken);
                            if (_clientAuthInfo.TryGetValue(clientId, out var authInfo) && !authInfo.IsAuthenticated)
                            {
                                await SendToClientAsync(webSocket, new DataPacket
                                {
                                    Type = "error",
                                    Timestamp = DateTime.Now,
                                    Message = "认证超时，连接已断开"
                                }, CancellationToken.None);
                                RemoveClient(clientId, webSocket);
                            }
                        }
                        catch (OperationCanceledException) { }
                        catch { }
                    });
                }
                else
                {
                    // 未启用认证时发送欢迎消息
                    var welcomeMsg = JsonSerializer.Serialize(new
                    {
                        type = "welcome",
                        message = "已连接到 PLC 数据转发服务（支持读写）",
                        timestamp = DateTime.Now
                    }, _jsonOptions);
                    var welcomeBytes = Encoding.UTF8.GetBytes(welcomeMsg);
                    await webSocket.SendAsync(new ArraySegment<byte>(welcomeBytes), WebSocketMessageType.Text, true, cancellationToken);
                }

                // 保持连接并监听客户端消息
                var buffer = new byte[8192];
                var messageBuffer = new StringBuilder();

                while (webSocket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        var result = await webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);

                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            break;
                        }

                        if (result.MessageType == WebSocketMessageType.Text)
                        {
                            var message = Encoding.UTF8.GetString(buffer, 0, result.Count);
                            messageBuffer.Append(message);

                            if (result.EndOfMessage)
                            {
                                var fullMessage = messageBuffer.ToString();
                                messageBuffer.Clear();
                                await ProcessClientMessageAsync(clientId, webSocket, fullMessage, cancellationToken);
                            }
                        }
                    }
                    catch (WebSocketException)
                    {
                        break;
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                RaiseError($"WebSocket 处理错误: {ex.Message}");
            }
            finally
            {
                RemoveClient(clientId, webSocket);
            }
        }

        private async Task ProcessClientMessageAsync(string clientId, WebSocket webSocket, string json, CancellationToken cancellationToken)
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
                    await HandleAuthRequestAsync(clientId, webSocket, json, cancellationToken);
                    return;
                }

                // 如果启用了认证，检查是否已认证
                if ((_config?.UseAuthentication ?? false) &&
                    (!_clientAuthInfo.TryGetValue(clientId, out var authInfo) || !authInfo.IsAuthenticated))
                {
                    await SendToClientAsync(webSocket, new DataPacket
                    {
                        Type = "error",
                        Timestamp = DateTime.Now,
                        Message = "未认证，请先发送认证请求"
                    }, cancellationToken);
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
                            await SendToClientAsync(webSocket, new DataPacket
                            {
                                Type = "writeResult",
                                Timestamp = DateTime.Now,
                                Success = false,
                                Message = "权限不足: 需要 plc:write 权限"
                            }, cancellationToken);
                            return;
                        }
                    }

                    var request = JsonSerializer.Deserialize<WriteRequest>(json, _jsonOptions);
                    if (request != null)
                    {
                        await HandleWriteRequestAsync(clientId, webSocket, request, cancellationToken);
                    }
                }
            }
            catch (JsonException ex)
            {
                await SendToClientAsync(webSocket, new DataPacket
                {
                    Type = "error",
                    Timestamp = DateTime.Now,
                    Message = $"JSON解析错误: {ex.Message}"
                }, cancellationToken);
            }
            catch (Exception ex)
            {
                RaiseError($"处理客户端消息失败: {ex.Message}");
            }
        }

        private async Task HandleAuthRequestAsync(string clientId, WebSocket webSocket, string json, CancellationToken cancellationToken)
        {
            try
            {
                var request = JsonSerializer.Deserialize<AuthRequest>(json, _jsonOptions);
                if (request == null || string.IsNullOrEmpty(request.Username) || string.IsNullOrEmpty(request.ApiKey))
                {
                    await SendToClientAsync(webSocket, new DataPacket
                    {
                        Type = "authResult",
                        Success = false,
                        Timestamp = DateTime.Now,
                        Message = "认证失败: 缺少用户名或 API Key"
                    }, cancellationToken);
                    return;
                }

                if (_config?.AuthenticateClient != null)
                {
                    var (allowed, isSuperuser) = _config.AuthenticateClient(request.Username, request.ApiKey);
                    if (allowed)
                    {
                        if (_clientAuthInfo.TryGetValue(clientId, out var info))
                        {
                            info.IsAuthenticated = true;
                            info.Username = request.Username;
                            info.IsSuperuser = isSuperuser;
                        }
                        if (isSuperuser)
                        {
                            lock (_superusers) { _superusers.Add(request.Username); }
                        }

                        await SendToClientAsync(webSocket, new DataPacket
                        {
                            Type = "authResult",
                            Success = true,
                            Timestamp = DateTime.Now,
                            Message = "认证成功"
                        }, cancellationToken);
                    }
                    else
                    {
                        await SendToClientAsync(webSocket, new DataPacket
                        {
                            Type = "authResult",
                            Success = false,
                            Timestamp = DateTime.Now,
                            Message = "认证失败: 用户名或 API Key 无效"
                        }, cancellationToken);
                        await Task.Delay(100, cancellationToken);
                        RemoveClient(clientId, webSocket);
                    }
                }
                else
                {
                    await SendToClientAsync(webSocket, new DataPacket
                    {
                        Type = "authResult",
                        Success = false,
                        Timestamp = DateTime.Now,
                        Message = "认证失败: 认证服务未配置"
                    }, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                RaiseError($"处理认证请求失败: {ex.Message}");
            }
        }

        private async Task HandleWriteRequestAsync(string clientId, WebSocket webSocket, WriteRequest request, CancellationToken cancellationToken)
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
                    if (await Task.WhenAny(resultTask, Task.Delay(30000, cancellationToken)) == resultTask)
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

            await SendToClientAsync(webSocket, response, cancellationToken);
        }

        private async Task SendToClientAsync(WebSocket webSocket, DataPacket packet, CancellationToken cancellationToken)
        {
            try
            {
                if (webSocket.State == WebSocketState.Open)
                {
                    var json = JsonSerializer.Serialize(packet, DataPacketJsonContext.Default.DataPacket);
                    var data = Encoding.UTF8.GetBytes(json);
                    await webSocket.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Text, true, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                RaiseError($"发送数据失败: {ex.Message}");
            }
        }

        private void RemoveClient(string clientId, WebSocket? webSocket)
        {
            if (!_clients.TryRemove(clientId, out _)) return;

            if (_clientAuthInfo.TryRemove(clientId, out var authInfo) && authInfo.IsSuperuser)
            {
                lock (_superusers) { _superusers.Remove(authInfo.Username); }
            }

            try { webSocket?.Dispose(); } catch { }

            try { ClientDisconnected?.Invoke(this, clientId); } catch { }
            RaiseStatusChanged($"WebSocket 客户端已断开: {clientId}，当前连接数: {_clients.Count}");
        }

        private async Task BroadcastDataAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (_dataQueue.TryDequeue(out var packet))
                    {
                        await SendToAllClientsAsync(packet, cancellationToken);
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

        private async Task SendToAllClientsAsync(DataPacket packet, CancellationToken cancellationToken)
        {
            if (_clients.IsEmpty) return;

            byte[] data;
            try
            {
                var json = JsonSerializer.Serialize(packet, _jsonOptions);
                data = Encoding.UTF8.GetBytes(json);
            }
            catch (Exception ex)
            {
                RaiseError($"WebSocket 序列化失败: {ex.Message}");
                return;
            }

            var disconnectedClients = new ConcurrentBag<string>();

            // 并行发送给所有客户端，单个客户端超时 5 秒，避免慢客户端阻塞整个广播
            var sendTasks = _clients.Select(async kvp =>
            {
                try
                {
                    // RBAC 权限检查
                    if (_config?.UseAuthentication ?? false)
                    {
                        if (!_clientAuthInfo.TryGetValue(kvp.Key, out var authInfo) || !authInfo.IsAuthenticated)
                            return;

                        if (!authInfo.IsSuperuser && _config.AuthorizeAccess != null)
                        {
                            try
                            {
                                if (!_config.AuthorizeAccess(authInfo.Username, "plc:read", false))
                                    return;
                            }
                            catch (Exception ex)
                            {
                                RaiseError($"WebSocket 权限检查异常({authInfo.Username}): {ex.Message}");
                                return;
                            }
                        }
                    }

                    if (kvp.Value.State == WebSocketState.Open)
                    {
                        using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        sendCts.CancelAfter(5000);
                        await kvp.Value.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Text, true, sendCts.Token);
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
            });

            await Task.WhenAll(sendTasks);

            foreach (var clientId in disconnectedClients)
            {
                if (_clients.TryRemove(clientId, out var ws))
                {
                    _clientAuthInfo.TryRemove(clientId, out _);
                    try { ws.Dispose(); } catch { }
                    try { ClientDisconnected?.Invoke(this, clientId); } catch { }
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

        private string GetInfoHtml()
        {
            var authSection = (_config?.UseAuthentication ?? false) ? @"
        <h2>&#128274; 认证说明</h2>
        <p>本服务已启用 <strong>RBAC 认证</strong>，连接后需先发送认证消息：</p>
        <pre>
{
    ""type"": ""auth"",
    ""username"": ""your_username"",
    ""apiKey"": ""your_api_key""
}
        </pre>
        <p>认证成功后才能接收数据推送和发送写入请求。未认证客户端将在 10 秒后被断开。</p>
" : "";

            var authStatus = (_config?.UseAuthentication ?? false) ? "已启用" : "未启用";

            var authCodeSample = (_config?.UseAuthentication ?? false) ? @"

    // 发送认证信息
    ws.send(JSON.stringify({
        type: 'auth',
        username: 'your_username',
        apiKey: 'your_api_key'
    }));" : "";

            return $@"<!DOCTYPE html>
<html>
<head>
    <title>PLC 数据转发服务</title>
    <meta charset=""utf-8"">
    <style>
        body {{ font-family: Arial, sans-serif; margin: 40px; background: #f5f5f5; }}
        .container {{ background: white; padding: 30px; border-radius: 8px; box-shadow: 0 2px 10px rgba(0,0,0,0.1); max-width: 800px; }}
        h1 {{ color: #333; }}
        code {{ background: #e8e8e8; padding: 2px 8px; border-radius: 4px; }}
        pre {{ background: #2d2d2d; color: #f8f8f2; padding: 15px; border-radius: 4px; overflow-x: auto; }}
        .status {{ color: green; font-weight: bold; }}
    </style>
</head>
<body>
    <div class=""container"">
        <h1>&#128268; PLC 数据转发服务 (WebSocket)</h1>
        <p>状态: <span class=""status"">● 运行中</span></p>
        <p>端口: <code>{_port}</code></p>
        <p>连接数: <code>{_clients.Count}</code></p>
        <p>认证: <code>{authStatus}</code></p>
{authSection}
        <h2>&#128225; 连接方式</h2>
        <p>WebSocket 地址: <code>ws://您的IP:{_port}/ws/</code></p>

        <h2>&#128221; JavaScript 示例代码</h2>
        <pre>
const ws = new WebSocket('ws://localhost:{_port}/ws/');

ws.onopen = () => {{
    console.log('已连接到 PLC 数据服务');{authCodeSample}
}};

ws.onmessage = (event) => {{
    const data = JSON.parse(event.data);
    console.log('收到数据:', data);

    if (data.type === 'variables') {{
        data.variables.forEach(v => {{
            console.log(`${{v.name}}: ${{v.value}}`);
        }});
    }}
}};

ws.onclose = () => {{
    console.log('连接已断开');
}};

ws.onerror = (error) => {{
    console.error('WebSocket 错误:', error);
}};
        </pre>

        <h2>&#128230; 数据格式</h2>
        <pre>
{{
    ""type"": ""variables"",
    ""timestamp"": ""2024-01-01T12:00:00"",
    ""variables"": [
        {{
            ""name"": ""温度"",
            ""address"": ""DB1.DBD0"",
            ""dataType"": ""Real"",
            ""value"": 25.5,
            ""stationName"": ""PLC1"",
            ""projectName"": ""项目1"",
            ""remark"": ""温度传感器""
        }}
    ]
}}
        </pre>
    </div>
</body>
</html>";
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
