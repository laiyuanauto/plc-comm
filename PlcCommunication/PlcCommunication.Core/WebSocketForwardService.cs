using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace PlcCommunication.Core
{
    /// <summary>
    /// WebSocket 数据转发服务（供前端网站使用）
    /// </summary>
    public class WebSocketForwardService : IDisposable
    {
        private HttpListener? _httpListener;
        private readonly ConcurrentDictionary<string, WebSocket> _clients = new();
        private CancellationTokenSource? _cts;
        private Task? _acceptTask;
        private Task? _broadcastTask;
        private bool _isRunning;
        private int _port;

        private readonly ConcurrentQueue<DataPacket> _dataQueue = new();
        private readonly JsonSerializerOptions _jsonOptions;

        /// <summary>
        /// 队列最大容量（防止内存溢出）
        /// </summary>
        private const int MaxQueueSize = 100;

        /// <summary>
        /// 服务是否正在运行
        /// </summary>
        public bool IsRunning => _isRunning;

        /// <summary>
        /// 当前监听端口
        /// </summary>
        public int Port => _port;

        /// <summary>
        /// 已连接的客户端数量
        /// </summary>
        public int ClientCount => _clients.Count;

        /// <summary>
        /// 客户端连接事件
        /// </summary>
        public event EventHandler<string>? ClientConnected;

        /// <summary>
        /// 客户端断开事件
        /// </summary>
        public event EventHandler<string>? ClientDisconnected;

        /// <summary>
        /// 状态变更事件
        /// </summary>
        public event EventHandler<string>? StatusChanged;

        /// <summary>
        /// 错误事件
        /// </summary>
        public event EventHandler<string>? ErrorOccurred;

        /// <summary>
        /// 写入请求事件（外部订阅此事件来处理写入操作）
        /// </summary>
        public event EventHandler<WriteRequestEventArgs>? WriteRequested;

        public WebSocketForwardService()
        {
            _jsonOptions = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = false
            };
        }

        /// <summary>
        /// 启动 WebSocket 服务
        /// </summary>
        /// <param name="port">监听端口，默认8889</param>
        public void Start(int port = 8889)
        {
            if (_isRunning)
            {
                return;
            }

            try
            {
                _port = port;
                _cts = new CancellationTokenSource();

                _httpListener = new HttpListener();
                _httpListener.Prefixes.Add($"http://+:{port}/ws/");
                _httpListener.Start();
                _isRunning = true;

                // 启动接受连接的任务
                _acceptTask = Task.Run(() => AcceptClientsAsync(_cts.Token));

                // 启动广播任务
                _broadcastTask = Task.Run(() => BroadcastDataAsync(_cts.Token));

                StatusChanged?.Invoke(this, $"WebSocket 服务已启动，端口: {port}，地址: ws://localhost:{port}/ws/");
            }
            catch (Exception ex)
            {
                _isRunning = false;
                ErrorOccurred?.Invoke(this, $"启动 WebSocket 服务失败: {ex.Message}");
                throw;
            }
        }

        /// <summary>
        /// 停止服务
        /// </summary>
        public void Stop()
        {
            if (!_isRunning)
            {
                return;
            }

            try
            {
                _cts?.Cancel();

                // 关闭所有 WebSocket 连接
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

                // 停止监听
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

        /// <summary>
        /// 推送变量数据
        /// </summary>
        public void PushData(List<VariableData> variables)
        {
            if (!_isRunning || variables == null || variables.Count == 0)
            {
                return;
            }

            var packet = new DataPacket
            {
                Type = "variables",
                Timestamp = DateTime.Now,
                Variables = variables
            };

            // 队列容量限制：丢弃旧数据保证实时性
            while (_dataQueue.Count >= MaxQueueSize)
            {
                _dataQueue.TryDequeue(out _);
            }

            _dataQueue.Enqueue(packet);
        }

        /// <summary>
        /// 接受 WebSocket 连接
        /// </summary>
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
                        // 返回简单的 HTML 页面说明
                        var response = context.Response;
                        var html = GetInfoHtml();
                        var buffer = Encoding.UTF8.GetBytes(html);
                        response.ContentType = "text/html; charset=utf-8";
                        response.ContentLength64 = buffer.Length;

                        // 添加 CORS 头
                        response.Headers.Add("Access-Control-Allow-Origin", "*");

                        await response.OutputStream.WriteAsync(buffer, 0, buffer.Length, cancellationToken);
                        response.Close();
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (HttpListenerException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        ErrorOccurred?.Invoke(this, $"接受连接失败: {ex.Message}");
                    }
                }
            }
        }

        /// <summary>
        /// 处理 WebSocket 连接
        /// </summary>
        private async Task HandleWebSocketAsync(HttpListenerContext context, CancellationToken cancellationToken)
        {
            WebSocket? webSocket = null;
            var clientId = $"{context.Request.RemoteEndPoint}";

            try
            {
                var wsContext = await context.AcceptWebSocketAsync(null);
                webSocket = wsContext.WebSocket;

                _clients.TryAdd(clientId, webSocket);
                ClientConnected?.Invoke(this, clientId);
                StatusChanged?.Invoke(this, $"WebSocket 客户端已连接: {clientId}，当前连接数: {_clients.Count}");

                // 发送欢迎消息
                var welcomeMsg = JsonSerializer.Serialize(new
                {
                    type = "welcome",
                    message = "已连接到 PLC 数据转发服务（支持读写）",
                    timestamp = DateTime.Now
                }, _jsonOptions);
                var welcomeBytes = Encoding.UTF8.GetBytes(welcomeMsg);
                await webSocket.SendAsync(new ArraySegment<byte>(welcomeBytes), WebSocketMessageType.Text, true, cancellationToken);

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

                            // 如果消息接收完整
                            if (result.EndOfMessage)
                            {
                                var fullMessage = messageBuffer.ToString();
                                messageBuffer.Clear();

                                // 处理客户端消息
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
                ErrorOccurred?.Invoke(this, $"WebSocket 处理错误: {ex.Message}");
            }
            finally
            {
                RemoveClient(clientId, webSocket);
            }
        }

        /// <summary>
        /// 处理客户端消息
        /// </summary>
        private async Task ProcessClientMessageAsync(string clientId, WebSocket webSocket, string json, CancellationToken cancellationToken)
        {
            try
            {
                // 尝试解析消息
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (root.TryGetProperty("type", out var typeElement))
                {
                    var type = typeElement.GetString();
                    if (type == "write")
                    {
                        var request = JsonSerializer.Deserialize<WriteRequest>(json, _jsonOptions);
                        if (request != null)
                        {
                            await HandleWriteRequestAsync(clientId, webSocket, request, cancellationToken);
                        }
                    }
                }
            }
            catch (JsonException ex)
            {
                // 发送错误响应
                await SendToClientAsync(webSocket, new DataPacket
                {
                    Type = "error",
                    Timestamp = DateTime.Now,
                    Message = $"JSON解析错误: {ex.Message}"
                }, cancellationToken);
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, $"处理客户端消息失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 处理写入请求
        /// </summary>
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
                // 触发写入请求事件，让外部处理实际的写入操作
                if (WriteRequested != null)
                {
                    var args = new WriteRequestEventArgs(request, clientId);
                    WriteRequested.Invoke(this, args);

                    // 等待写入结果（超时30秒）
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

            // 发送响应给客户端
            await SendToClientAsync(webSocket, response, cancellationToken);
        }

        /// <summary>
        /// 发送数据给单个 WebSocket 客户端
        /// </summary>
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
                ErrorOccurred?.Invoke(this, $"发送数据失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 移除客户端
        /// </summary>
        private void RemoveClient(string clientId, WebSocket? webSocket)
        {
            if (_clients.TryRemove(clientId, out _))
            {
                try
                {
                    webSocket?.Dispose();
                }
                catch { }

                ClientDisconnected?.Invoke(this, clientId);
                StatusChanged?.Invoke(this, $"WebSocket 客户端已断开: {clientId}，当前连接数: {_clients.Count}");
            }
        }

        /// <summary>
        /// 广播数据
        /// </summary>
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
                    ErrorOccurred?.Invoke(this, $"广播数据失败: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 发送数据给所有客户端
        /// </summary>
        private async Task SendToAllClientsAsync(DataPacket packet, CancellationToken cancellationToken)
        {
            if (_clients.IsEmpty)
            {
                return;
            }

            var json = JsonSerializer.Serialize(packet, DataPacketJsonContext.Default.DataPacket);
            var data = Encoding.UTF8.GetBytes(json);

            var disconnectedClients = new List<string>();

            foreach (var kvp in _clients)
            {
                try
                {
                    if (kvp.Value.State == WebSocketState.Open)
                    {
                        await kvp.Value.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Text, true, cancellationToken);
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

            // 移除断开的客户端
            foreach (var clientId in disconnectedClients)
            {
                if (_clients.TryRemove(clientId, out var ws))
                {
                    try { ws.Dispose(); } catch { }
                    ClientDisconnected?.Invoke(this, clientId);
                }
            }
        }

        /// <summary>
        /// 获取信息页面 HTML
        /// </summary>
        private string GetInfoHtml()
        {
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
        <h1>🔌 PLC 数据转发服务 (WebSocket)</h1>
        <p>状态: <span class=""status"">● 运行中</span></p>
        <p>端口: <code>{_port}</code></p>
        <p>连接数: <code>{_clients.Count}</code></p>

        <h2>📡 连接方式</h2>
        <p>WebSocket 地址: <code>ws://您的IP:{_port}/ws/</code></p>

        <h2>📝 JavaScript 示例代码</h2>
        <pre>
const ws = new WebSocket('ws://localhost:{_port}/ws/');

ws.onopen = () => {{
    console.log('已连接到 PLC 数据服务');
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

        <h2>📦 数据格式</h2>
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

        /// <summary>
        /// 获取已连接的客户端列表
        /// </summary>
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
