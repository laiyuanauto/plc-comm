using System.Collections.Concurrent;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;

namespace PlcCommunication.Core
{
    /// <summary>
    /// MQTT 连接配置
    /// </summary>
    public class MqttConnectionConfig
    {
        /// <summary>
        /// Broker 地址
        /// </summary>
        public string BrokerAddress { get; set; } = "localhost";

        /// <summary>
        /// Broker 端口
        /// </summary>
        public int BrokerPort { get; set; } = 1883;

        /// <summary>
        /// 客户端 ID（每个连接需唯一）
        /// </summary>
        public string ClientId { get; set; } = $"PlcCommunication_{Guid.NewGuid():N}";

        /// <summary>
        /// 是否使用认证
        /// </summary>
        public bool UseAuthentication { get; set; } = false;

        /// <summary>
        /// 用户名（当 UseAuthentication 为 true 时使用）
        /// </summary>
        public string? Username { get; set; }

        /// <summary>
        /// 密码（当 UseAuthentication 为 true 时使用）
        /// </summary>
        public string? Password { get; set; }

        /// <summary>
        /// 是否使用 TLS/SSL 加密连接
        /// </summary>
        public bool UseTls { get; set; } = false;

        /// <summary>
        /// 是否允许不受信任的证书（自签名证书）
        /// </summary>
        public bool AllowUntrustedCertificates { get; set; } = false;

        /// <summary>
        /// 是否自动重连
        /// </summary>
        public bool AutoReconnect { get; set; } = true;

        /// <summary>
        /// 重连间隔（毫秒）
        /// </summary>
        public int ReconnectInterval { get; set; } = 5000;

        /// <summary>
        /// 保活间隔（秒）
        /// </summary>
        public int KeepAliveInterval { get; set; } = 60;
    }

    /// <summary>
    /// MQTT 写入请求模型
    /// </summary>
    public class MqttWriteRequest
    {
        /// <summary>
        /// 请求ID，用于匹配响应
        /// </summary>
        public string RequestId { get; set; } = Guid.NewGuid().ToString();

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
    /// MQTT 写入结果模型
    /// </summary>
    public class MqttWriteResult
    {
        /// <summary>
        /// 请求ID
        /// </summary>
        public string RequestId { get; set; } = string.Empty;

        /// <summary>
        /// 是否成功
        /// </summary>
        public bool Success { get; set; }

        /// <summary>
        /// 消息
        /// </summary>
        public string Message { get; set; } = string.Empty;
    }

    /// <summary>
    /// MQTT 数据包模型（用于发布）
    /// </summary>
    public class MqttDataPacket
    {
        /// <summary>
        /// 时间戳
        /// </summary>
        public DateTime Timestamp { get; set; } = DateTime.Now;

        /// <summary>
        /// 变量数据列表
        /// </summary>
        public List<MqttVariableData> Variables { get; set; } = new();
    }

    /// <summary>
    /// MQTT 变量数据（简化版，不含站点和项目名）
    /// </summary>
    public class MqttVariableData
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
        /// 备注
        /// </summary>
        public string Remark { get; set; } = string.Empty;
    }

    /// <summary>
    /// MQTT 转发服务
    /// </summary>
    public class MqttForwardService : IDisposable
    {
        private IMqttClient? _mqttClient;
        private MqttConnectionConfig? _config;
        private CancellationTokenSource? _cts;
        private Task? _reconnectTask;
        private Task? _publishTask;
        private bool _isRunning;
        private bool _disposed;
        private readonly object _lockObject = new();

        private readonly ConcurrentQueue<(string Topic, string Payload)> _publishQueue = new();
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
        /// 是否已连接到 Broker
        /// </summary>
        public bool IsConnected => _mqttClient?.IsConnected ?? false;

        /// <summary>
        /// 已发布消息计数
        /// </summary>
        public long PublishedMessageCount { get; private set; }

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

        /// <summary>
        /// 连接成功事件
        /// </summary>
        public event EventHandler? Connected;

        /// <summary>
        /// 断开连接事件
        /// </summary>
        public event EventHandler? Disconnected;

        public MqttForwardService()
        {
            _jsonOptions = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = false
            };
        }

        /// <summary>
        /// 启动 MQTT 转发服务
        /// </summary>
        /// <param name="config">连接配置</param>
        public async Task StartAsync(MqttConnectionConfig config)
        {
            if (_isRunning)
            {
                return;
            }

            _config = config ?? throw new ArgumentNullException(nameof(config));
            _cts = new CancellationTokenSource();

            try
            {
                // 创建 MQTT 客户端
                var factory = new MqttFactory();
                _mqttClient = factory.CreateMqttClient();

                // 注册事件处理
                _mqttClient.ConnectedAsync += OnConnectedAsync;
                _mqttClient.DisconnectedAsync += OnDisconnectedAsync;
                _mqttClient.ApplicationMessageReceivedAsync += OnMessageReceivedAsync;

                _isRunning = true;

                // 连接到 Broker
                await ConnectAsync();

                // 启动发布任务
                _publishTask = Task.Run(() => PublishLoopAsync(_cts.Token));

                RaiseStatusChanged($"MQTT 服务已启动，Broker: {config.BrokerAddress}:{config.BrokerPort}");
            }
            catch (Exception ex)
            {
                _isRunning = false;
                RaiseError($"启动 MQTT 服务失败: {ex.Message}");
                throw;
            }
        }

        /// <summary>
        /// 停止 MQTT 转发服务
        /// </summary>
        public async Task StopAsync()
        {
            if (!_isRunning)
            {
                return;
            }

            try
            {
                _cts?.Cancel();

                // 断开连接
                if (_mqttClient?.IsConnected == true)
                {
                    await _mqttClient.DisconnectAsync();
                }

                // 清理事件处理
                if (_mqttClient != null)
                {
                    _mqttClient.ConnectedAsync -= OnConnectedAsync;
                    _mqttClient.DisconnectedAsync -= OnDisconnectedAsync;
                    _mqttClient.ApplicationMessageReceivedAsync -= OnMessageReceivedAsync;
                    _mqttClient.Dispose();
                    _mqttClient = null;
                }

                // 清空发布队列
                while (_publishQueue.TryDequeue(out _)) { }

                _isRunning = false;
                RaiseStatusChanged("MQTT 服务已停止");
            }
            catch (Exception ex)
            {
                RaiseError($"停止 MQTT 服务失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 推送变量数据
        /// </summary>
        /// <param name="variables">变量数据列表</param>
        public void PushData(List<VariableData> variables)
        {
            if (!_isRunning || !IsConnected || variables == null || variables.Count == 0)
            {
                return;
            }

            // 按项目和站点分组
            var groupedData = variables.GroupBy(v => new { v.ProjectName, v.StationName });

            foreach (var group in groupedData)
            {
                var topic = $"plc/{SanitizeTopicSegment(group.Key.ProjectName)}/{SanitizeTopicSegment(group.Key.StationName)}/data";

                var packet = new MqttDataPacket
                {
                    Timestamp = DateTime.Now,
                    Variables = group.Select(v => new MqttVariableData
                    {
                        Name = v.Name,
                        Address = v.Address,
                        DataType = v.DataType,
                        Value = v.Value,
                        Remark = v.Remark
                    }).ToList()
                };

                var payload = JsonSerializer.Serialize(packet, _jsonOptions);

                // 队列容量限制：丢弃旧数据保证实时性
                while (_publishQueue.Count >= MaxQueueSize)
                {
                    _publishQueue.TryDequeue(out _);
                }

                _publishQueue.Enqueue((topic, payload));
            }
        }

        /// <summary>
        /// 推送操作员消息到 MQTT
        /// </summary>
        public void PushOperatorMessages(List<OperatorMessageData> messages)
        {
            if (!_isRunning || !IsConnected || messages == null || messages.Count == 0)
                return;

            var packet = new MqttOperatorMessagePacket
            {
                Timestamp = DateTime.Now,
                Messages = messages
            };

            var payload = JsonSerializer.Serialize(packet, _jsonOptions);

            while (_publishQueue.Count >= MaxQueueSize)
            {
                _publishQueue.TryDequeue(out _);
            }

            _publishQueue.Enqueue(("plc/operatorMessages", payload));
        }

        /// <summary>
        /// 连接到 MQTT Broker
        /// </summary>
        private async Task ConnectAsync()
        {
            if (_mqttClient == null || _config == null)
            {
                return;
            }

            try
            {
                var optionsBuilder = new MqttClientOptionsBuilder()
                    .WithTcpServer(_config.BrokerAddress, _config.BrokerPort)
                    .WithClientId(_config.ClientId)
                    .WithKeepAlivePeriod(TimeSpan.FromSeconds(_config.KeepAliveInterval))
                    .WithCleanSession(true);

                // 配置认证
                if (_config.UseAuthentication && !string.IsNullOrEmpty(_config.Username))
                {
                    optionsBuilder.WithCredentials(_config.Username, _config.Password);
                }

                // 配置 TLS/SSL
                if (_config.UseTls)
                {
                    optionsBuilder.WithTlsOptions(tlsOptions =>
                    {
                        tlsOptions.UseTls(true);
                        tlsOptions.WithSslProtocols(SslProtocols.Tls12 | SslProtocols.Tls13);

                        // 如果允许不受信任的证书（自签名证书）
                        if (_config.AllowUntrustedCertificates)
                        {
                            tlsOptions.WithCertificateValidationHandler(_ => true);
                        }
                    });
                }

                var options = optionsBuilder.Build();

                var tlsInfo = _config.UseTls ? " (TLS)" : "";
                RaiseStatusChanged($"正在连接到 MQTT Broker: {_config.BrokerAddress}:{_config.BrokerPort}{tlsInfo}");

                await _mqttClient.ConnectAsync(options, _cts?.Token ?? CancellationToken.None);
            }
            catch (Exception ex)
            {
                RaiseError($"连接 MQTT Broker 失败: {ex.Message}");
                throw;
            }
        }

        /// <summary>
        /// 连接成功处理
        /// </summary>
        private async Task OnConnectedAsync(MqttClientConnectedEventArgs args)
        {
            RaiseStatusChanged("已连接到 MQTT Broker");
            try { Connected?.Invoke(this, EventArgs.Empty); } catch { }

            // 订阅写入请求 Topic: plc/+/+/write
            try
            {
                var subscribeOptions = new MqttClientSubscribeOptionsBuilder()
                    .WithTopicFilter("plc/+/+/write", MqttQualityOfServiceLevel.AtMostOnce)
                    .Build();

                await _mqttClient!.SubscribeAsync(subscribeOptions);
                RaiseStatusChanged("已订阅写入请求 Topic: plc/+/+/write");
            }
            catch (Exception ex)
            {
                RaiseError($"订阅写入 Topic 失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 断开连接处理
        /// </summary>
        private Task OnDisconnectedAsync(MqttClientDisconnectedEventArgs args)
        {
            RaiseStatusChanged("已断开 MQTT Broker 连接");
            try { Disconnected?.Invoke(this, EventArgs.Empty); } catch { }

            // 如果服务仍在运行且配置了自动重连，则启动重连
            if (_isRunning && _config?.AutoReconnect == true)
            {
                StartReconnectTask();
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// 收到消息处理
        /// </summary>
        private async Task OnMessageReceivedAsync(MqttApplicationMessageReceivedEventArgs args)
        {
            try
            {
                var topic = args.ApplicationMessage.Topic;
                var payload = Encoding.UTF8.GetString(args.ApplicationMessage.PayloadSegment);

                System.Diagnostics.Debug.WriteLine($"MQTT 收到消息: Topic={topic}");

                // 解析 Topic: plc/{projectName}/{stationName}/write
                var segments = topic.Split('/');
                if (segments.Length == 4 && segments[0] == "plc" && segments[3] == "write")
                {
                    var projectName = segments[1];
                    var stationName = segments[2];

                    await HandleWriteRequestAsync(projectName, stationName, payload);
                }
            }
            catch (Exception ex)
            {
                RaiseError($"处理 MQTT 消息失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 处理写入请求
        /// </summary>
        private async Task HandleWriteRequestAsync(string projectName, string stationName, string payload)
        {
            MqttWriteRequest? request = null;
            var resultTopic = $"plc/{SanitizeTopicSegment(projectName)}/{SanitizeTopicSegment(stationName)}/writeResult";

            try
            {
                request = JsonSerializer.Deserialize<MqttWriteRequest>(payload, _jsonOptions);

                if (request == null)
                {
                    await PublishWriteResultAsync(resultTopic, new MqttWriteResult
                    {
                        RequestId = "unknown",
                        Success = false,
                        Message = "无法解析写入请求"
                    });
                    return;
                }

                // 构造标准写入请求
                var writeRequest = new WriteRequest
                {
                    Type = "write",
                    RequestId = request.RequestId,
                    StationName = stationName,
                    Address = request.Address,
                    DataType = request.DataType,
                    Value = request.Value
                };

                // 触发写入请求事件
                if (WriteRequested != null)
                {
                    var args = new WriteRequestEventArgs(writeRequest, $"MQTT/{projectName}/{stationName}");
                    WriteRequested.Invoke(this, args);

                    // 等待写入结果（超时30秒）
                    var resultTask = args.ResultSource.Task;
                    if (await Task.WhenAny(resultTask, Task.Delay(30000)) == resultTask)
                    {
                        var result = await resultTask;
                        await PublishWriteResultAsync(resultTopic, new MqttWriteResult
                        {
                            RequestId = request.RequestId,
                            Success = result.Success,
                            Message = result.Message
                        });
                    }
                    else
                    {
                        await PublishWriteResultAsync(resultTopic, new MqttWriteResult
                        {
                            RequestId = request.RequestId,
                            Success = false,
                            Message = "写入操作超时"
                        });
                    }
                }
                else
                {
                    await PublishWriteResultAsync(resultTopic, new MqttWriteResult
                    {
                        RequestId = request.RequestId,
                        Success = false,
                        Message = "写入功能未启用"
                    });
                }
            }
            catch (JsonException ex)
            {
                await PublishWriteResultAsync(resultTopic, new MqttWriteResult
                {
                    RequestId = request?.RequestId ?? "unknown",
                    Success = false,
                    Message = $"JSON 解析错误: {ex.Message}"
                });
            }
            catch (Exception ex)
            {
                RaiseError($"处理写入请求失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 发布写入结果
        /// </summary>
        private async Task PublishWriteResultAsync(string topic, MqttWriteResult result)
        {
            if (_mqttClient?.IsConnected != true)
            {
                return;
            }

            try
            {
                var payload = JsonSerializer.Serialize(result, _jsonOptions);
                var message = new MqttApplicationMessageBuilder()
                    .WithTopic(topic)
                    .WithPayload(payload)
                    .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtMostOnce)
                    .Build();

                await _mqttClient.PublishAsync(message);
            }
            catch (Exception ex)
            {
                RaiseError($"发布写入结果失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 发布循环
        /// </summary>
        private async Task PublishLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (_mqttClient?.IsConnected == true && _publishQueue.TryDequeue(out var item))
                    {
                        var message = new MqttApplicationMessageBuilder()
                            .WithTopic(item.Topic)
                            .WithPayload(item.Payload)
                            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtMostOnce)
                            .Build();

                        await _mqttClient.PublishAsync(message, cancellationToken);
                        PublishedMessageCount++;
                    }
                    else
                    {
                        await Task.Delay(50, cancellationToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    RaiseError($"发布消息失败: {ex.Message}");
                    await Task.Delay(100, cancellationToken);
                }
            }
        }

        /// <summary>
        /// 启动重连任务
        /// </summary>
        private void StartReconnectTask()
        {
            if (_reconnectTask != null && !_reconnectTask.IsCompleted)
            {
                return;
            }

            _reconnectTask = Task.Run(async () =>
            {
                while (_isRunning && _mqttClient?.IsConnected != true)
                {
                    try
                    {
                        RaiseStatusChanged($"正在尝试重新连接 MQTT Broker...");
                        await Task.Delay(_config?.ReconnectInterval ?? 5000, _cts?.Token ?? CancellationToken.None);

                        if (!_isRunning)
                        {
                            break;
                        }

                        await ConnectAsync();
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        RaiseError($"重连失败: {ex.Message}");
                    }
                }
            });
        }

        /// <summary>
        /// 清理 Topic 段中的特殊字符
        /// </summary>
        private void RaiseStatusChanged(string message)
        {
            try { StatusChanged?.Invoke(this, message); } catch { }
        }

        private void RaiseError(string message)
        {
            try { ErrorOccurred?.Invoke(this, message); } catch { }
        }

        private static string SanitizeTopicSegment(string segment)
        {
            if (string.IsNullOrEmpty(segment))
            {
                return "unknown";
            }

            // 替换 MQTT Topic 中不允许的字符
            return segment
                .Replace("/", "_")
                .Replace("+", "_")
                .Replace("#", "_")
                .Replace(" ", "_");
        }

        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// 释放资源
        /// </summary>
        protected virtual void Dispose(bool disposing)
        {
            if (_disposed)
            {
                return;
            }

            if (disposing)
            {
                StopAsync().GetAwaiter().GetResult();
                _cts?.Dispose();
            }

            _disposed = true;
        }
    }
}
