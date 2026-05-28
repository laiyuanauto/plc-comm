using System.Collections.Concurrent;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PlcCommunication.Grpc;

namespace WinCCAlarmViewer
{
    /// <summary>
    /// gRPC 转发服务端，替代 TcpForwardServer。
    /// WinCCAlarmViewer 作为 gRPC 服务端，PlcCommunication.App 作为客户端连接并订阅数据。
    /// </summary>
    public class GrpcForwardServer : IDisposable
    {
        private WebApplication? _app;
        private Task? _hostTask;
        private volatile bool _isRunning;
        private int _port;

        // 活跃的订阅者
        private readonly ConcurrentDictionary<string, SubscriberContext> _subscribers = new();

        // 写入请求处理
        public event Func<WinccWriteRequest, string, Task<(bool Success, string Message)>>? WriteRequested;

        // 变量同步
        public event EventHandler<List<WinccTagConfig>>? SyncTagsRequested;

        public event EventHandler<string>? StatusChanged;
        public event EventHandler<string>? ErrorOccurred;
        public event EventHandler<string>? ClientConnected;
        public event EventHandler<string>? ClientDisconnected;

        public bool IsRunning => _isRunning;
        public int Port => _port;
        public int ClientCount => _subscribers.Count;

        /// <summary>
        /// 启动 gRPC 服务
        /// </summary>
        public void Start(int port = 8893)
        {
            if (_isRunning) return;

            try
            {
                _port = port;
                var builder = WebApplication.CreateBuilder();
                builder.WebHost.ConfigureKestrel(options =>
                {
                    options.ListenAnyIP(port, listenOptions =>
                    {
                        listenOptions.Protocols = HttpProtocols.Http2;
                    });
                });
                builder.Services.AddGrpc(options =>
                {
                    options.MaxReceiveMessageSize = 16 * 1024 * 1024; // 16MB
                    options.MaxSendMessageSize = 16 * 1024 * 1024;
                });
                builder.Services.AddSingleton(this);

                _app = builder.Build();
                _app.MapGrpcService<WinccForwarderServiceImpl>();

                _isRunning = true;
                _hostTask = _app.RunAsync();

                // 监控 host 异常，防止闪退
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _hostTask;
                    }
                    catch (Exception ex)
                    {
                        _isRunning = false;
                        RaiseError($"gRPC 服务异常退出: {ex.Message}");
                    }
                });

                RaiseStatus($"gRPC 服务已启动，端口: {port}");
            }
            catch (Exception ex)
            {
                _isRunning = false;
                RaiseError($"启动 gRPC 服务失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 停止 gRPC 服务
        /// </summary>
        public async Task StopAsync()
        {
            if (!_isRunning) return;

            try
            {
                // 通知所有订阅者断开
                foreach (var sub in _subscribers.Values)
                {
                    sub.Cancel();
                }
                _subscribers.Clear();

                if (_app != null)
                {
                    await _app.StopAsync();
                    await _app.DisposeAsync();
                    _app = null;
                }

                _isRunning = false;
                RaiseStatus("gRPC 服务已停止");
            }
            catch (Exception ex)
            {
                RaiseError($"停止 gRPC 服务失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 推送变量数据给所有订阅者
        /// </summary>
        public void PushData(List<WinccTagData> variables)
        {
            if (!_isRunning || _subscribers.IsEmpty || variables.Count == 0) return;

            var packet = new DataPacket
            {
                TimestampTicks = DateTime.UtcNow.Ticks
            };

            foreach (var v in variables)
            {
                var tag = new TagData
                {
                    Name = v.Name,
                    DataType = v.DataType,
                    Remark = v.Remark ?? string.Empty
                };
                SetTagValue(tag, v.Value);
                packet.Variables.Add(tag);
            }

            foreach (var sub in _subscribers.Values)
            {
                sub.Enqueue(packet);
            }
        }

        internal void RegisterSubscriber(string clientId, SubscriberContext ctx)
        {
            _subscribers[clientId] = ctx;
            try { ClientConnected?.Invoke(this, clientId); } catch { }
            RaiseStatus($"gRPC 客户端已订阅: {clientId}，当前 {_subscribers.Count} 个");
        }

        internal void UnregisterSubscriber(string clientId)
        {
            _subscribers.TryRemove(clientId, out _);
            try { ClientDisconnected?.Invoke(this, clientId); } catch { }
            RaiseStatus($"gRPC 客户端已断开: {clientId}，当前 {_subscribers.Count} 个");
        }

        internal async Task<(bool, string)> HandleWriteAsync(WinccWriteRequest request, string clientId)
        {
            if (WriteRequested != null)
                return await WriteRequested(request, clientId);
            return (false, "写入处理程序未注册");
        }

        internal void HandleSyncTags(List<WinccTagConfig> tags)
        {
            try { SyncTagsRequested?.Invoke(this, tags); } catch { }
        }

        private static void SetTagValue(TagData tag, object? value)
        {
            if (value == null)
            {
                tag.HasValue = false;
                return;
            }
            tag.HasValue = true;
            switch (value)
            {
                case int i: tag.IntValue = i; break;
                case long l: tag.LongValue = l; break;
                case float f: tag.DoubleValue = f; break;
                case double d: tag.DoubleValue = d; break;
                case bool b: tag.BoolValue = b; break;
                case string s: tag.StringValue = s; break;
                default: tag.StringValue = value.ToString() ?? string.Empty; break;
            }
        }

        internal void RaiseStatus(string msg)
        {
            try { StatusChanged?.Invoke(this, msg); } catch { }
        }

        internal void RaiseError(string msg)
        {
            try { ErrorOccurred?.Invoke(this, msg); } catch { }
        }

        public void Dispose()
        {
            StopAsync().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// 订阅者上下文，每个客户端一个
    /// </summary>
    internal class SubscriberContext
    {
        private readonly ConcurrentQueue<DataPacket> _queue = new();
        private readonly SemaphoreSlim _signal = new(0);
        private readonly CancellationTokenSource _cts = new();
        private const int MaxQueueSize = 200;

        public CancellationToken Token => _cts.Token;

        public void Enqueue(DataPacket packet)
        {
            while (_queue.Count >= MaxQueueSize)
                _queue.TryDequeue(out _);
            _queue.Enqueue(packet);
            _signal.Release();
        }

        public async Task<DataPacket?> DequeueAsync(CancellationToken ct)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
            await _signal.WaitAsync(linked.Token);
            _queue.TryDequeue(out var packet);
            return packet;
        }

        public void Cancel()
        {
            try { _cts.Cancel(); } catch { }
        }
    }

    /// <summary>
    /// gRPC 服务接口实现
    /// </summary>
    internal class WinccForwarderServiceImpl : WinccForwarder.WinccForwarderBase
    {
        private readonly GrpcForwardServer _server;

        public WinccForwarderServiceImpl(GrpcForwardServer server)
        {
            _server = server;
        }

        public override async Task Subscribe(
            SubscribeRequest request,
            IServerStreamWriter<DataPacket> responseStream,
            ServerCallContext context)
        {
            var clientId = request.ClientId;
            if (string.IsNullOrEmpty(clientId))
                clientId = context.Peer ?? "unknown";

            var subCtx = new SubscriberContext();
            _server.RegisterSubscriber(clientId, subCtx);

            try
            {
                while (!context.CancellationToken.IsCancellationRequested)
                {
                    var packet = await subCtx.DequeueAsync(context.CancellationToken);
                    if (packet != null)
                    {
                        await responseStream.WriteAsync(packet);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (RpcException) { }
            catch (Exception ex)
            {
                _server.RaiseError($"gRPC 推送异常({clientId}): {ex.Message}");
            }
            finally
            {
                _server.UnregisterSubscriber(clientId);
            }
        }

        public override Task<SyncTagsResponse> SyncTags(SyncTagsRequest request, ServerCallContext context)
        {
            var tags = request.Tags.Select(t => new WinccTagConfig
            {
                Name = t.Name,
                DataType = t.DataType,
                Remark = t.Remark
            }).ToList();

            _server.HandleSyncTags(tags);

            return Task.FromResult(new SyncTagsResponse
            {
                Success = true,
                Message = "OK",
                TagCount = tags.Count
            });
        }

        public override async Task<WriteTagResponse> WriteTag(WriteTagRequest request, ServerCallContext context)
        {
            var writeReq = new WinccWriteRequest
            {
                RequestId = request.RequestId,
                TagName = request.TagName,
                Value = ExtractValue(request)
            };

            try
            {
                var (success, message) = await _server.HandleWriteAsync(writeReq, context.Peer ?? "unknown");
                return new WriteTagResponse
                {
                    RequestId = request.RequestId,
                    Success = success,
                    Message = message
                };
            }
            catch (Exception ex)
            {
                return new WriteTagResponse
                {
                    RequestId = request.RequestId,
                    Success = false,
                    Message = $"写入异常: {ex.Message}"
                };
            }
        }

        private static object? ExtractValue(WriteTagRequest req)
        {
            return req.ValueCase switch
            {
                WriteTagRequest.ValueOneofCase.IntValue => req.IntValue,
                WriteTagRequest.ValueOneofCase.LongValue => req.LongValue,
                WriteTagRequest.ValueOneofCase.DoubleValue => req.DoubleValue,
                WriteTagRequest.ValueOneofCase.BoolValue => req.BoolValue,
                WriteTagRequest.ValueOneofCase.StringValue => req.StringValue,
                _ => null
            };
        }
    }
}
