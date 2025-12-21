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
    /// 数据转发服务（TCP Server）
    /// </summary>
    public class DataForwardService : IDisposable
    {
        private TcpListener? _listener;
        private readonly ConcurrentDictionary<string, TcpClient> _clients = new();
        private CancellationTokenSource? _cts;
        private Task? _acceptTask;
        private Task? _broadcastTask;
        private readonly object _lockObject = new();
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

        public DataForwardService()
        {
            _jsonOptions = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = false
            };
        }

        /// <summary>
        /// 启动转发服务
        /// </summary>
        /// <param name="port">监听端口，默认8888</param>
        public void Start(int port = 8888)
        {
            if (_isRunning)
            {
                return;
            }

            try
            {
                _port = port;
                _cts = new CancellationTokenSource();
                _listener = new TcpListener(IPAddress.Any, port);
                _listener.Start();
                _isRunning = true;

                // 启动接受连接的任务
                _acceptTask = Task.Run(() => AcceptClientsAsync(_cts.Token));

                // 启动广播任务
                _broadcastTask = Task.Run(() => BroadcastDataAsync(_cts.Token));

                StatusChanged?.Invoke(this, $"数据转发服务已启动，监听端口: {port}");
            }
            catch (Exception ex)
            {
                _isRunning = false;
                ErrorOccurred?.Invoke(this, $"启动服务失败: {ex.Message}");
                throw;
            }
        }

        /// <summary>
        /// 停止转发服务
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

                // 关闭所有客户端连接
                foreach (var client in _clients.Values)
                {
                    try
                    {
                        client.Close();
                    }
                    catch { }
                }
                _clients.Clear();

                // 停止监听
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

        /// <summary>
        /// 推送变量数据（供外部调用）
        /// </summary>
        /// <param name="variables">变量数据列表</param>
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
        /// 接受客户端连接
        /// </summary>
        private async Task AcceptClientsAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && _listener != null)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(cancellationToken);
                    var clientId = $"{((IPEndPoint)client.Client.RemoteEndPoint!).Address}:{((IPEndPoint)client.Client.RemoteEndPoint!).Port}";

                    _clients.TryAdd(clientId, client);
                    ClientConnected?.Invoke(this, clientId);
                    StatusChanged?.Invoke(this, $"客户端已连接: {clientId}，当前连接数: {_clients.Count}");

                    // 启动客户端监控任务（检测断开）
                    _ = Task.Run(() => MonitorClientAsync(clientId, client, cancellationToken));
                }
                catch (OperationCanceledException)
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
        /// 监控客户端连接状态并处理写入请求
        /// </summary>
        private async Task MonitorClientAsync(string clientId, TcpClient client, CancellationToken cancellationToken)
        {
            var buffer = new byte[8192];
            var dataBuffer = new StringBuilder();

            try
            {
                var stream = client.GetStream();

                while (!cancellationToken.IsCancellationRequested && client.Connected)
                {
                    // 尝试读取数据来检测连接状态
                    if (client.Client.Poll(100000, SelectMode.SelectRead)) // 100ms超时
                    {
                        if (client.Client.Available == 0)
                        {
                            // 连接已断开
                            break;
                        }
                        else
                        {
                            // 读取客户端发来的数据
                            int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
                            if (bytesRead > 0)
                            {
                                string data = Encoding.UTF8.GetString(buffer, 0, bytesRead);
                                dataBuffer.Append(data);

                                // 按换行符分割处理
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
                // 连接异常
            }
            finally
            {
                RemoveClient(clientId, client);
            }
        }

        /// <summary>
        /// 处理客户端消息
        /// </summary>
        private async Task ProcessClientMessageAsync(string clientId, TcpClient client, string json)
        {
            try
            {
                // 尝试解析为写入请求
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
                            await HandleWriteRequestAsync(clientId, client, request);
                        }
                    }
                }
            }
            catch (JsonException ex)
            {
                // 发送错误响应
                await SendToClientAsync(client, new DataPacket
                {
                    Type = "error",
                    Timestamp = DateTime.Now,
                    Message = $"JSON解析错误: {ex.Message}"
                });
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, $"处理客户端消息失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 处理写入请求
        /// </summary>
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
                // 触发写入请求事件，让外部处理实际的写入操作
                if (WriteRequested != null)
                {
                    var args = new WriteRequestEventArgs(request, clientId);
                    WriteRequested.Invoke(this, args);

                    // 等待写入结果（超时30秒）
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

            // 发送响应给客户端
            await SendToClientAsync(client, response);
        }

        /// <summary>
        /// 发送数据给单个客户端
        /// </summary>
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
                ErrorOccurred?.Invoke(this, $"发送数据失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 移除客户端
        /// </summary>
        private void RemoveClient(string clientId, TcpClient client)
        {
            if (_clients.TryRemove(clientId, out _))
            {
                try
                {
                    client.Close();
                }
                catch { }

                ClientDisconnected?.Invoke(this, clientId);
                StatusChanged?.Invoke(this, $"客户端已断开: {clientId}，当前连接数: {_clients.Count}");
            }
        }

        /// <summary>
        /// 广播数据给所有客户端
        /// </summary>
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
                    ErrorOccurred?.Invoke(this, $"广播数据失败: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 发送数据给所有客户端
        /// </summary>
        private async Task SendToAllClientsAsync(DataPacket packet)
        {
            if (_clients.IsEmpty)
            {
                return;
            }

            var json = JsonSerializer.Serialize(packet, DataPacketJsonContext.Default.DataPacket);
            var data = Encoding.UTF8.GetBytes(json + "\n"); // 使用换行符作为消息分隔符

            var disconnectedClients = new List<string>();

            foreach (var kvp in _clients)
            {
                try
                {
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

            // 移除断开的客户端
            foreach (var clientId in disconnectedClients)
            {
                if (_clients.TryRemove(clientId, out var client))
                {
                    try { client.Close(); } catch { }
                    ClientDisconnected?.Invoke(this, clientId);
                }
            }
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
