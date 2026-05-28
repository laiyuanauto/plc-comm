using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using MQTTnet;
using MQTTnet.Protocol;
using MQTTnet.Server;

namespace PlcCommunication.Core
{
    /// <summary>
    /// 嵌入式 MQTT Broker 服务（支持 RBAC 认证）
    /// </summary>
    public class MqttBrokerService : IDisposable
    {
        private MqttServer? _mqttServer;
        private MqttBrokerConfig? _config;
        private CancellationTokenSource? _cts;
        private Task? _publishTask;
        private Task? _healthCheckTask;
        private bool _isRunning;
        private bool _disposed;
        private int _consecutivePublishErrors;

        private readonly ConcurrentQueue<(string Topic, string Payload)> _publishQueue = new();
        private readonly ConcurrentDictionary<string, string> _connectedClients = new();
        private readonly HashSet<string> _superuserClientIds = new();
        private readonly JsonSerializerOptions _jsonOptions;

        private const int MaxQueueSize = 100;

        public bool IsRunning => _isRunning;
        public int ConnectedClientCount => _connectedClients.Count;

        public event EventHandler<string>? StatusChanged;
        public event EventHandler<string>? ErrorOccurred;
        public event EventHandler<WriteRequestEventArgs>? WriteRequested;
        public event EventHandler<string>? ClientConnected;
        public event EventHandler<string>? ClientDisconnected;

        public MqttBrokerService()
        {
            _jsonOptions = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = false
            };
        }

        public async Task StartAsync(MqttBrokerConfig config)
        {
            if (_isRunning) return;

            _config = config ?? throw new ArgumentNullException(nameof(config));
            _cts = new CancellationTokenSource();

            try
            {
                var options = new MqttServerOptionsBuilder()
                    .WithDefaultEndpoint()
                    .WithDefaultEndpointPort(config.Port)
                    .Build();

                _mqttServer = new MqttFactory().CreateMqttServer(options);
                _mqttServer.ValidatingConnectionAsync += OnValidatingConnectionAsync;
                _mqttServer.ClientConnectedAsync += OnClientConnectedAsync;
                _mqttServer.ClientDisconnectedAsync += OnClientDisconnectedAsync;
                _mqttServer.InterceptingSubscriptionAsync += OnInterceptingSubscriptionAsync;
                _mqttServer.InterceptingPublishAsync += OnInterceptingPublishAsync;

                await _mqttServer.StartAsync();
                _isRunning = true;

                _publishTask = Task.Run(() => PublishLoopAsync(_cts.Token));
                _healthCheckTask = Task.Run(() => HealthCheckLoopAsync(_cts.Token));

                RaiseStatusChanged($"MQTT Broker 已启动，监听端口: {config.Port}");
            }
            catch (Exception ex)
            {
                _isRunning = false;
                RaiseError($"启动 MQTT Broker 失败: {ex.Message}");
                throw;
            }
        }

        public async Task StopAsync()
        {
            if (!_isRunning) return;

            try
            {
                _cts?.Cancel();

                if (_mqttServer != null)
                {
                    await _mqttServer.StopAsync();
                    _mqttServer.ValidatingConnectionAsync -= OnValidatingConnectionAsync;
                    _mqttServer.ClientConnectedAsync -= OnClientConnectedAsync;
                    _mqttServer.ClientDisconnectedAsync -= OnClientDisconnectedAsync;
                    _mqttServer.InterceptingSubscriptionAsync -= OnInterceptingSubscriptionAsync;
                    _mqttServer.InterceptingPublishAsync -= OnInterceptingPublishAsync;
                    _mqttServer.Dispose();
                    _mqttServer = null;
                }

                _connectedClients.Clear();
                _superuserClientIds.Clear();
                while (_publishQueue.TryDequeue(out _)) { }

                _isRunning = false;
                RaiseStatusChanged("MQTT Broker 已停止");
            }
            catch (Exception ex)
            {
                RaiseError($"停止 MQTT Broker 失败: {ex.Message}");
            }
        }

        public void PushData(List<VariableData> variables)
        {
            if (!_isRunning || variables == null || variables.Count == 0) return;

            foreach (var group in variables.GroupBy(v => new { v.ProjectName, v.StationName }))
            {
                var topic = $"plc/{SanitizeTopicSegment(group.Key.ProjectName)}/{SanitizeTopicSegment(group.Key.StationName)}/data";
                var payload = JsonSerializer.Serialize(new MqttDataPacket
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
                }, _jsonOptions);

                while (_publishQueue.Count >= MaxQueueSize)
                {
                    _publishQueue.TryDequeue(out _);
                }
                _publishQueue.Enqueue((topic, payload));
            }
        }

        public void PushOperatorMessages(List<OperatorMessageData> messages)
        {
            if (!_isRunning || messages == null || messages.Count == 0) return;

            var payload = JsonSerializer.Serialize(new MqttOperatorMessagePacket
            {
                Timestamp = DateTime.Now,
                Messages = messages
            }, _jsonOptions);

            while (_publishQueue.Count >= MaxQueueSize)
            {
                _publishQueue.TryDequeue(out _);
            }
            _publishQueue.Enqueue(("plc/operatorMessages", payload));
        }

        public void PushWriteLog(WriteLogData log)
        {
            if (!_isRunning || log == null) return;

            var payload = JsonSerializer.Serialize(new
            {
                timestamp = log.Timestamp,
                source = log.Source,
                clientId = log.ClientId,
                stationName = log.StationName,
                variableName = log.VariableName,
                dataType = log.DataType,
                writeValue = log.WriteValue,
                isSuccess = log.IsSuccess,
                resultMessage = log.ResultMessage,
                requestId = log.RequestId
            }, _jsonOptions);

            while (_publishQueue.Count >= MaxQueueSize)
            {
                _publishQueue.TryDequeue(out _);
            }
            _publishQueue.Enqueue(("plc/writeLogs", payload));
        }

        private Task OnValidatingConnectionAsync(ValidatingConnectionEventArgs args)
        {
            if (_config == null || !_config.UseAuthentication)
            {
                args.ReasonCode = MqttConnectReasonCode.Success;
                return Task.CompletedTask;
            }

            var username = args.UserName ?? "";
            var password = args.Password ?? "";

            if (_config.AuthenticateClient != null)
            {
                try
                {
                    var (allowed, isSuperuser) = _config.AuthenticateClient(username, password);
                    if (allowed)
                    {
                        args.ReasonCode = MqttConnectReasonCode.Success;
                        if (isSuperuser)
                        {
                            lock (_superuserClientIds) { _superuserClientIds.Add(args.ClientId); }
                        }
                    }
                    else
                    {
                        args.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
                    }
                }
                catch (Exception ex)
                {
                    args.ReasonCode = MqttConnectReasonCode.UnspecifiedError;
                    RaiseError($"认证异常: {ex.Message}");
                }
            }
            else
            {
                args.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
            }

            return Task.CompletedTask;
        }

        private Task OnClientConnectedAsync(ClientConnectedEventArgs args)
        {
            _connectedClients.TryAdd(args.ClientId, args.UserName ?? "");
            RaiseStatusChanged($"客户端已连接: {args.ClientId}（当前 {ConnectedClientCount} 个客户端）");
            try { ClientConnected?.Invoke(this, args.ClientId); } catch { }
            return Task.CompletedTask;
        }

        private Task OnClientDisconnectedAsync(ClientDisconnectedEventArgs args)
        {
            _connectedClients.TryRemove(args.ClientId, out _);
            lock (_superuserClientIds) { _superuserClientIds.Remove(args.ClientId); }
            RaiseStatusChanged($"客户端已断开: {args.ClientId}（当前 {ConnectedClientCount} 个客户端）");
            try { ClientDisconnected?.Invoke(this, args.ClientId); } catch { }
            return Task.CompletedTask;
        }

        private Task OnInterceptingSubscriptionAsync(InterceptingSubscriptionEventArgs args)
        {
            if (_config == null || !_config.UseAuthentication || _config.AuthorizeAccess == null)
            {
                args.ProcessSubscription = true;
                return Task.CompletedTask;
            }

            bool isSuperuser;
            lock (_superuserClientIds) { isSuperuser = _superuserClientIds.Contains(args.ClientId); }

            if (isSuperuser)
            {
                args.ProcessSubscription = true;
                return Task.CompletedTask;
            }

            var username = _connectedClients.GetValueOrDefault(args.ClientId, "");
            args.ProcessSubscription = _config.AuthorizeAccess(username, args.TopicFilter.Topic, false);
            if (!args.ProcessSubscription)
            {
                args.Response.ReasonCode = MqttSubscribeReasonCode.NotAuthorized;
            }

            return Task.CompletedTask;
        }

        private async Task OnInterceptingPublishAsync(InterceptingPublishEventArgs args)
        {
            var topic = args.ApplicationMessage.Topic;

            // 服务端注入的消息（无 ClientId）直接放行
            if (string.IsNullOrEmpty(args.ClientId))
            {
                args.ProcessPublish = true;
                return;
            }

            // RBAC 权限检查
            if ((_config?.UseAuthentication ?? false) && _config.AuthorizeAccess != null)
            {
                bool isSuperuser;
                lock (_superuserClientIds) { isSuperuser = _superuserClientIds.Contains(args.ClientId); }
                var username = _connectedClients.GetValueOrDefault(args.ClientId, "");

                if (!isSuperuser && !_config.AuthorizeAccess(username, topic, true))
                {
                    args.ProcessPublish = false;
                    args.Response.ReasonCode = MqttPubAckReasonCode.NotAuthorized;
                    return;
                }
            }

            args.ProcessPublish = true;

            // 拦截写入请求: plc/{project}/{station}/write
            var segments = topic.Split('/');
            if (segments.Length == 4 && segments[0] == "plc" && segments[3] == "write")
            {
                var projectName = segments[1];
                var stationName = segments[2];
                var payload = Encoding.UTF8.GetString(args.ApplicationMessage.PayloadSegment);
                await HandleWriteRequestAsync(projectName, stationName, payload);
            }
        }

        private async Task HandleWriteRequestAsync(string projectName, string stationName, string payload)
        {
            MqttWriteRequest? request = null;
            var resultTopic = $"plc/{SanitizeTopicSegment(projectName)}/{SanitizeTopicSegment(stationName)}/writeResult";

            try
            {
                request = JsonSerializer.Deserialize<MqttWriteRequest>(payload, _jsonOptions);
                if (request == null)
                {
                    await InjectMessageAsync(resultTopic, new MqttWriteResult
                    {
                        RequestId = "unknown",
                        Success = false,
                        Message = "无法解析写入请求"
                    });
                    return;
                }

                var writeRequest = new WriteRequest
                {
                    Type = "write",
                    RequestId = request.RequestId,
                    StationName = stationName,
                    Address = request.Address,
                    VariableName = request.VariableName,
                    DataType = request.DataType,
                    Value = request.Value
                };

                if (WriteRequested == null)
                {
                    await InjectMessageAsync(resultTopic, new MqttWriteResult
                    {
                        RequestId = request.RequestId,
                        Success = false,
                        Message = "写入功能未启用"
                    });
                    return;
                }

                var args = new WriteRequestEventArgs(writeRequest, $"MQTT/{projectName}/{stationName}");
                WriteRequested(this, args);

                var resultTask = args.ResultSource.Task;
                if (await Task.WhenAny(resultTask, Task.Delay(30000)) != resultTask)
                {
                    await InjectMessageAsync(resultTopic, new MqttWriteResult
                    {
                        RequestId = request.RequestId,
                        Success = false,
                        Message = "写入操作超时"
                    });
                }
                else
                {
                    var (success, message) = await resultTask;
                    await InjectMessageAsync(resultTopic, new MqttWriteResult
                    {
                        RequestId = request.RequestId,
                        Success = success,
                        Message = message
                    });
                }
            }
            catch (JsonException ex)
            {
                await InjectMessageAsync(resultTopic, new MqttWriteResult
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

        private async Task InjectMessageAsync(string topic, object payload)
        {
            if (_mqttServer == null) return;

            try
            {
                var json = JsonSerializer.Serialize(payload, _jsonOptions);
                var message = new MqttApplicationMessageBuilder()
                    .WithTopic(topic)
                    .WithPayload(json)
                    .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtMostOnce)
                    .Build();

                await _mqttServer.InjectApplicationMessage(new InjectedMqttApplicationMessage(message));
            }
            catch (Exception ex)
            {
                RaiseError($"注入消息失败: {ex.Message}");
            }
        }

        private async Task PublishLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (_mqttServer == null || !_publishQueue.TryDequeue(out var item))
                    {
                        await Task.Delay(50, ct);
                        continue;
                    }

                    var message = new MqttApplicationMessageBuilder()
                        .WithTopic(item.Topic)
                        .WithPayload(item.Payload)
                        .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtMostOnce)
                        .Build();

                    await _mqttServer.InjectApplicationMessage(new InjectedMqttApplicationMessage(message));
                    Interlocked.Exchange(ref _consecutivePublishErrors, 0);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    // Server 已被释放，退出循环等待健康检查重启
                    RaiseError("MQTT Broker 发布循环: 服务器已释放，等待恢复...");
                    break;
                }
                catch (Exception ex)
                {
                    int errors = Interlocked.Increment(ref _consecutivePublishErrors);
                    if (errors <= 3 || errors % 100 == 0)
                    {
                        RaiseError($"发布消息失败(连续{errors}次): {ex.Message}");
                    }
                    // 连续错误过多时增加延迟，避免 CPU 空转
                    int delay = Math.Min(100 * errors, 5000);
                    await Task.Delay(delay, ct);
                }
            }
        }

        /// <summary>
        /// 健康检查循环：定期检测 Broker 状态，异常时自动重启
        /// </summary>
        private async Task HealthCheckLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(30000, ct); // 每30秒检查一次

                    if (!_isRunning || _mqttServer == null) continue;

                    // 检查发布循环是否还活着
                    if (_publishTask != null && _publishTask.IsCompleted)
                    {
                        RaiseStatusChanged("MQTT Broker 发布循环已停止，正在重启...");
                        _publishTask = Task.Run(() => PublishLoopAsync(ct));
                    }

                    // 检查连续发布错误是否过多
                    int errors = Interlocked.CompareExchange(ref _consecutivePublishErrors, 0, 0);
                    if (errors > 50)
                    {
                        RaiseStatusChanged($"MQTT Broker 连续发布错误 {errors} 次，正在重启服务...");
                        await RestartAsync();
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    RaiseError($"MQTT Broker 健康检查异常: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 重启 MQTT Broker 服务
        /// </summary>
        private async Task RestartAsync()
        {
            if (_config == null) return;

            try
            {
                var savedConfig = _config;
                RaiseStatusChanged("正在重启 MQTT Broker...");

                // 停止旧服务（但保留 _isRunning 和 _cts）
                if (_mqttServer != null)
                {
                    try { await _mqttServer.StopAsync(); } catch { }
                    try
                    {
                        _mqttServer.ValidatingConnectionAsync -= OnValidatingConnectionAsync;
                        _mqttServer.ClientConnectedAsync -= OnClientConnectedAsync;
                        _mqttServer.ClientDisconnectedAsync -= OnClientDisconnectedAsync;
                        _mqttServer.InterceptingSubscriptionAsync -= OnInterceptingSubscriptionAsync;
                        _mqttServer.InterceptingPublishAsync -= OnInterceptingPublishAsync;
                        _mqttServer.Dispose();
                    }
                    catch { }
                    _mqttServer = null;
                }

                _connectedClients.Clear();
                lock (_superuserClientIds) { _superuserClientIds.Clear(); }
                while (_publishQueue.TryDequeue(out _)) { }
                Interlocked.Exchange(ref _consecutivePublishErrors, 0);

                // 重新创建并启动
                var options = new MqttServerOptionsBuilder()
                    .WithDefaultEndpoint()
                    .WithDefaultEndpointPort(savedConfig.Port)
                    .Build();

                _mqttServer = new MqttFactory().CreateMqttServer(options);
                _mqttServer.ValidatingConnectionAsync += OnValidatingConnectionAsync;
                _mqttServer.ClientConnectedAsync += OnClientConnectedAsync;
                _mqttServer.ClientDisconnectedAsync += OnClientDisconnectedAsync;
                _mqttServer.InterceptingSubscriptionAsync += OnInterceptingSubscriptionAsync;
                _mqttServer.InterceptingPublishAsync += OnInterceptingPublishAsync;

                await _mqttServer.StartAsync();

                // 重启发布循环
                if (_publishTask == null || _publishTask.IsCompleted)
                {
                    _publishTask = Task.Run(() => PublishLoopAsync(_cts?.Token ?? CancellationToken.None));
                }

                RaiseStatusChanged($"MQTT Broker 已重启成功，端口: {savedConfig.Port}");
            }
            catch (Exception ex)
            {
                RaiseError($"MQTT Broker 重启失败: {ex.Message}");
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

        private static string SanitizeTopicSegment(string segment)
        {
            if (string.IsNullOrEmpty(segment)) return "unknown";
            return segment.Replace("/", "_").Replace("+", "_").Replace("#", "_").Replace(" ", "_");
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                {
                    StopAsync().GetAwaiter().GetResult();
                    _cts?.Dispose();
                }
                _disposed = true;
            }
        }
    }
}
