using Grpc.Core;
using Grpc.Net.Client;
using GrpcProto = PlcCommunication.Grpc;

namespace PlcCommunication.Core
{
    /// <summary>
    /// WinCC gRPC 客户端。
    /// 连接流程：SyncTags 确认服务端在线 → 启动 Subscribe 流接收数据。
    /// </summary>
    public class WinccGrpcClient : IDisposable
    {
        private GrpcChannel? _channel;
        private GrpcProto.WinccForwarder.WinccForwarderClient? _grpcClient;
        private CancellationTokenSource? _subscribeCts;
        private Task? _subscribeTask;
        private Task? _reconnectTask;
        private CancellationTokenSource? _reconnectCts;
        private bool _autoReconnect;
        private string _host = string.Empty;
        private int _port;
        private bool _disposed;
        private volatile bool _isConnected;
        private List<WinccSyncTag>? _syncTags; // 保存变量列表，重连时复用

        public bool IsConnected => _isConnected;
        public string Host => _host;
        public int Port => _port;

        public event EventHandler<WinccDataPacket>? DataReceived;
        public event EventHandler<WinccDataPacket>? WriteResultReceived;
        public event EventHandler? Connected;
        public event EventHandler? Disconnected;
        public event EventHandler<string>? StatusChanged;
        public event EventHandler<string>? ErrorOccurred;

        /// <summary>
        /// 连接到 WinCC gRPC 服务
        /// </summary>
        /// <param name="host">服务端地址</param>
        /// <param name="port">服务端端口</param>
        /// <param name="initialTags">初始变量列表（连接时发送给服务端）</param>
        /// <param name="autoReconnect">是否自动重连</param>
        public async Task<bool> ConnectAsync(string host, int port, List<WinccSyncTag>? initialTags = null, bool autoReconnect = true)
        {
            _host = host;
            _port = port;
            _autoReconnect = autoReconnect;
            if (initialTags != null)
                _syncTags = initialTags;

            StopReconnect();
            return await DoConnectAsync();
        }

        private async Task<bool> DoConnectAsync()
        {
            try
            {
                CleanupConnection();

                RaiseStatus($"正在连接到 {_host}:{_port} (gRPC)...");

                _channel = GrpcChannel.ForAddress($"http://{_host}:{_port}", new GrpcChannelOptions
                {
                    MaxReceiveMessageSize = 16 * 1024 * 1024,
                    MaxSendMessageSize = 16 * 1024 * 1024
                });
                _grpcClient = new GrpcProto.WinccForwarder.WinccForwarderClient(_channel);

                // 第一步：用空 SyncTags 快速确认服务端是否在线（不带变量，不影响服务端状态）
                using var pingCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await _grpcClient.SyncTagsAsync(new GrpcProto.SyncTagsRequest(), cancellationToken: pingCts.Token);

                // 第二步：启动 Subscribe 流（让客户端注册为订阅者）
                _subscribeCts = new CancellationTokenSource();
                _subscribeTask = Task.Run(() => SubscribeLoopAsync(_subscribeCts.Token));

                // 给 Subscribe 流一点时间注册到服务端
                await Task.Delay(200);

                // 第三步：发送真正的变量列表（触发服务端全量推送给已注册的订阅者）
                if (_syncTags != null && _syncTags.Count > 0)
                {
                    var syncRequest = new GrpcProto.SyncTagsRequest();
                    foreach (var t in _syncTags)
                    {
                        syncRequest.Tags.Add(new GrpcProto.TagConfig
                        {
                            Name = t.Name,
                            DataType = t.DataType,
                            Remark = t.Remark ?? string.Empty
                        });
                    }
                    using var syncCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await _grpcClient.SyncTagsAsync(syncRequest, cancellationToken: syncCts.Token);
                }

                _isConnected = true;
                RaiseStatus($"已连接到 WinCC gRPC 服务 {_host}:{_port}");
                try { Connected?.Invoke(this, EventArgs.Empty); } catch { }
                return true;
            }
            catch (Exception ex)
            {
                _isConnected = false;
                CleanupConnection();
                var msg = ex is RpcException rpc ? rpc.Status.Detail : ex.Message;
                RaiseError($"连接失败: {msg}");
                RaiseStatus("连接失败");
                if (_autoReconnect && _reconnectCts == null)
                    StartReconnect();
                return false;
            }
        }

        private async Task SubscribeLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && !_disposed)
            {
                bool streamError = false;
                try
                {
                    var clientId = $"PlcApp-{Environment.MachineName}-{Environment.ProcessId}";
                    using var call = _grpcClient!.Subscribe(
                        new GrpcProto.SubscribeRequest { ClientId = clientId },
                        cancellationToken: ct);

                    await foreach (var packet in call.ResponseStream.ReadAllAsync(ct))
                    {
                        try
                        {
                            var dataPacket = ConvertToDataPacket(packet);
                            try { DataReceived?.Invoke(this, dataPacket); } catch { }
                        }
                        catch (Exception ex)
                        {
                            RaiseError($"处理数据包异常: {ex.Message}");
                        }
                    }

                    // 流正常结束（服务端关闭流），立即重新订阅
                    if (!ct.IsCancellationRequested)
                    {
                        RaiseStatus("订阅流结束，正在重新订阅...");
                        await Task.Delay(500, ct);
                        continue;
                    }
                }
                catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled) { break; }
                catch (OperationCanceledException) { break; }
                catch (RpcException ex)
                {
                    if (!ct.IsCancellationRequested)
                    {
                        RaiseError($"gRPC 流异常: {ex.Status.Detail}");
                        streamError = true;
                    }
                }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested)
                    {
                        RaiseError($"接收数据错误: {ex.Message}");
                        streamError = true;
                    }
                }

                // 出现错误时退出循环，走完整重连流程
                if (streamError)
                    break;
            }

            // 只有在非主动取消时才标记断开并重连
            if (!ct.IsCancellationRequested)
            {
                _isConnected = false;
                RaiseStatus("连接已断开");
                try { Disconnected?.Invoke(this, EventArgs.Empty); } catch { }

                if (_autoReconnect && !_disposed)
                    StartReconnect();
            }
        }

        public async Task<bool> WriteTagAsync(string tagName, object value)
        {
            if (_grpcClient == null || !_isConnected) return false;

            try
            {
                var request = new GrpcProto.WriteTagRequest
                {
                    RequestId = Guid.NewGuid().ToString(),
                    TagName = tagName
                };
                SetWriteValue(request, value);

                var response = await _grpcClient.WriteTagAsync(request);
                try
                {
                    WriteResultReceived?.Invoke(this, new WinccDataPacket
                    {
                        Type = "writeResult",
                        RequestId = response.RequestId,
                        Success = response.Success,
                        Message = response.Message
                    });
                }
                catch { }
                return response.Success;
            }
            catch (Exception ex)
            {
                RaiseError($"写入请求失败: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> SyncTagsAsync(List<WinccSyncTag> tags)
        {
            _syncTags = tags; // 保存，重连时复用
            if (_grpcClient == null || !_isConnected) return false;

            try
            {
                var request = new GrpcProto.SyncTagsRequest();
                foreach (var t in tags)
                {
                    request.Tags.Add(new GrpcProto.TagConfig
                    {
                        Name = t.Name,
                        DataType = t.DataType,
                        Remark = t.Remark ?? string.Empty
                    });
                }
                var response = await _grpcClient.SyncTagsAsync(request);
                return response.Success;
            }
            catch (Exception ex)
            {
                RaiseError($"同步变量列表失败: {ex.Message}");
                return false;
            }
        }

        public void Disconnect()
        {
            _autoReconnect = false;
            StopReconnect();
            CleanupConnection();
            _isConnected = false;
            RaiseStatus("已断开连接");
            try { Disconnected?.Invoke(this, EventArgs.Empty); } catch { }
        }

        private void CleanupConnection()
        {
            _isConnected = false;
            try { _subscribeCts?.Cancel(); } catch { }
            _subscribeCts?.Dispose();
            _subscribeCts = null;
            try { _channel?.Dispose(); } catch { }
            _channel = null;
            _grpcClient = null;
        }

        private void StartReconnect()
        {
            StopReconnect();
            _reconnectCts = new CancellationTokenSource();
            var token = _reconnectCts.Token;

            _reconnectTask = Task.Run(async () =>
            {
                int attempt = 0;
                while (!token.IsCancellationRequested && !_disposed)
                {
                    attempt++;
                    int delaySec = attempt <= 2 ? 3 : attempt <= 5 ? 5 : 10;

                    try { await Task.Delay(delaySec * 1000, token); }
                    catch (OperationCanceledException) { break; }

                    if (token.IsCancellationRequested || _disposed) break;

                    RaiseStatus($"正在重连（第{attempt}次）...");
                    if (await DoConnectAsync())
                        break;
                }
            });
        }

        private void StopReconnect()
        {
            try { _reconnectCts?.Cancel(); _reconnectCts?.Dispose(); } catch { }
            _reconnectCts = null;
        }

        private static WinccDataPacket ConvertToDataPacket(GrpcProto.DataPacket packet)
        {
            var result = new WinccDataPacket
            {
                Type = "variables",
                Timestamp = new DateTime(packet.TimestampTicks, DateTimeKind.Utc).ToLocalTime(),
                Variables = new List<WinccTagData>(packet.Variables.Count)
            };
            foreach (var v in packet.Variables)
            {
                result.Variables.Add(new WinccTagData
                {
                    Name = v.Name,
                    DataType = v.DataType,
                    Remark = v.Remark,
                    Value = ExtractValue(v)
                });
            }
            return result;
        }

        private static object? ExtractValue(GrpcProto.TagData tag)
        {
            if (!tag.HasValue) return null;
            return tag.ValueCase switch
            {
                GrpcProto.TagData.ValueOneofCase.IntValue => tag.IntValue,
                GrpcProto.TagData.ValueOneofCase.LongValue => tag.LongValue,
                GrpcProto.TagData.ValueOneofCase.DoubleValue => tag.DoubleValue,
                GrpcProto.TagData.ValueOneofCase.BoolValue => tag.BoolValue,
                GrpcProto.TagData.ValueOneofCase.StringValue => tag.StringValue,
                _ => null
            };
        }

        private static void SetWriteValue(GrpcProto.WriteTagRequest request, object value)
        {
            switch (value)
            {
                case int i: request.IntValue = i; break;
                case long l: request.LongValue = l; break;
                case float f: request.DoubleValue = f; break;
                case double d: request.DoubleValue = d; break;
                case bool b: request.BoolValue = b; break;
                default: request.StringValue = value?.ToString() ?? string.Empty; break;
            }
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
                _autoReconnect = false;
                StopReconnect();
                CleanupConnection();
            }
        }
    }
}
