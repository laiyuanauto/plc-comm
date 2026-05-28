using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinCCAlarmViewer
{
    public class WinccCollectionService
    {
        private readonly ForwarderSettings _settings;

        private ComWorkerPool? _workerPool;
        private GrpcForwardServer? _grpcServer;
        private List<WinccTagConfig> _tags;
        private readonly object _tagsLock = new();

        // 缓存：避免每周期重建列表
        private List<WinccTagConfig> _cachedTags = new();
        private List<string> _cachedTagNames = new();
        private volatile bool _tagsDirty = true;

        private Dictionary<string, object?> _previousValues = new();
        private volatile bool _isFirstPush = true;
        private int _cycleCount;
        private long _totalReadMs;

        private CancellationTokenSource? _cts;
        private Task? _executeTask;

        public event EventHandler<string>? StatusChanged;
        public event EventHandler<string>? ErrorOccurred;
        public event EventHandler<string>? LogMessage;

        public bool IsRunning => _executeTask != null && !_executeTask.IsCompleted;

        public WinccCollectionService(ForwarderSettings settings)
        {
            _settings = settings;
            _tags = settings.Tags;
        }

        public void Start()
        {
            if (IsRunning) return;

            RaiseLog($"gRPC 端口: {_settings.TcpPort}, 采集间隔: {_settings.CollectionIntervalMs}ms, Worker: {_settings.WorkerCount}");

            _grpcServer = new GrpcForwardServer();
            _grpcServer.StatusChanged += (s, msg) => RaiseLog($"[gRPC] {msg}");
            _grpcServer.ErrorOccurred += (s, msg) => RaiseError($"[gRPC] {msg}");
            _grpcServer.ClientConnected += (s, id) => RaiseLog($"[gRPC] 客户端连接: {id}");
            _grpcServer.ClientDisconnected += (s, id) => RaiseLog($"[gRPC] 客户端断开: {id}");
            _grpcServer.WriteRequested += HandleWriteRequestAsync;
            _grpcServer.SyncTagsRequested += HandleSyncTags;
            _grpcServer.Start(_settings.TcpPort);

            _workerPool = new ComWorkerPool(_settings.WorkerCount);
            _workerPool.StatusChanged += (s, msg) => RaiseStatus(msg);
            _workerPool.ErrorOccurred += (s, msg) => RaiseError(msg);

            _cts = new CancellationTokenSource();
            _executeTask = Task.Run(async () =>
            {
                try
                {
                    await ExecuteAsync(_cts.Token);
                }
                catch (Exception ex)
                {
                    RaiseError($"采集循环异常退出: {ex.GetType().Name} - {ex.Message}");
                }
            });
        }

        public async Task StopAsync()
        {
            if (_cts != null)
            {
                _cts.Cancel();
                if (_executeTask != null)
                {
                    try { await _executeTask; } catch { }
                }
                _cts.Dispose();
                _cts = null;
            }

            if (_cycleCount > 0)
                RaiseLog($"[统计] 总采集 {_cycleCount} 轮，平均读取耗时 {_totalReadMs / _cycleCount}ms");

            if (_grpcServer != null) { await _grpcServer.StopAsync(); }
            _grpcServer = null;
            _workerPool?.Dispose();
            _workerPool = null;

            _cycleCount = 0;
            _totalReadMs = 0;
            _previousValues.Clear();
            _isFirstPush = true;
            _tagsDirty = true;

            RaiseLog("转发服务已停止");
        }

        private async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            bool wasConnected = false;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (_workerPool != null && !_workerPool.IsConnected)
                    {
                        if (wasConnected)
                            RaiseStatus("WinCC 连接丢失，尝试重连...");
                        else
                            RaiseStatus("尝试连接 WinCC Runtime...");

                        if (!_workerPool.Connect())
                        {
                            wasConnected = false;
                            await Task.Delay(5000, stoppingToken);
                            continue;
                        }
                        wasConnected = true;
                        _isFirstPush = true;
                        RaiseStatus("已连接 WinCC Runtime");
                    }

                    // 使用缓存的 tag 列表，只在变量同步时重建
                    if (_tagsDirty)
                    {
                        lock (_tagsLock)
                        {
                            _cachedTags = new List<WinccTagConfig>(_tags);
                            _cachedTagNames = new List<string>(_cachedTags.Count);
                            foreach (var t in _cachedTags)
                                _cachedTagNames.Add(t.Name);
                            _tagsDirty = false;
                        }
                    }

                    if (_cachedTags.Count > 0 && (_workerPool?.IsConnected == true))
                    {
                        var sw = Stopwatch.StartNew();
                        var values = _workerPool.ReadAllParallel(_cachedTagNames);
                        sw.Stop();

                        _cycleCount++;
                        _totalReadMs += sw.ElapsedMilliseconds;

                        if (_cycleCount % 10 == 0)
                        {
                            var avgMs = _totalReadMs / _cycleCount;
                            RaiseLog($"[性能] 读取 {_cachedTagNames.Count} 变量耗时 {sw.ElapsedMilliseconds}ms（平均 {avgMs}ms），Worker: {_workerPool.ActiveWorkerCount}");
                        }

                        // 构建推送数据
                        List<WinccTagData> tagDataList;
                        if (_settings.ChangeDetection && !_isFirstPush)
                        {
                            tagDataList = new List<WinccTagData>();
                            foreach (var tag in _cachedTags)
                            {
                                values.TryGetValue(tag.Name, out var currentValue);
                                _previousValues.TryGetValue(tag.Name, out var previousValue);
                                if (!ValuesEqual(currentValue, previousValue))
                                {
                                    tagDataList.Add(new WinccTagData
                                    {
                                        Name = tag.Name,
                                        DataType = tag.DataType,
                                        Value = currentValue,
                                        Remark = tag.Remark ?? string.Empty
                                    });
                                }
                            }
                        }
                        else
                        {
                            tagDataList = new List<WinccTagData>(_cachedTags.Count);
                            foreach (var tag in _cachedTags)
                            {
                                values.TryGetValue(tag.Name, out var val);
                                tagDataList.Add(new WinccTagData
                                {
                                    Name = tag.Name,
                                    DataType = tag.DataType,
                                    Value = val,
                                    Remark = tag.Remark ?? string.Empty
                                });
                            }
                            _isFirstPush = false;
                        }

                        // 更新历史值（普通 Dictionary，单线程写无锁开销）
                        foreach (var kv in values)
                        {
                            _previousValues[kv.Key] = kv.Value;
                        }

                        // 推送数据到 TCP（分块推送，避免单个 JSON 包过大）
                        if (tagDataList.Count > 0)
                        {
                            int chunkSize = Math.Max(100, _settings.ChunkSize);
                            if (tagDataList.Count <= chunkSize)
                            {
                                _grpcServer?.PushData(tagDataList);
                            }
                            else
                            {
                                for (int i = 0; i < tagDataList.Count; i += chunkSize)
                                {
                                    int len = Math.Min(chunkSize, tagDataList.Count - i);
                                    _grpcServer?.PushData(tagDataList.GetRange(i, len));
                                }
                            }
                        }
                    }

                    await Task.Delay(_settings.CollectionIntervalMs, stoppingToken);
                }
                catch (OperationCanceledException) { break; }
                catch (COMException)
                {
                    RaiseError("COM 异常，等待 5 秒后重建连接...");
                    _workerPool?.Disconnect();
                    wasConnected = false;
                    _isFirstPush = true;
                    await Task.Delay(5000, stoppingToken);
                }
                catch (Exception ex)
                {
                    RaiseError(ex.Message);
                    await Task.Delay(3000, stoppingToken);
                }
            }
        }

        private async Task<(bool Success, string Message)> HandleWriteRequestAsync(WinccWriteRequest request, string clientId)
        {
            if (_workerPool == null || !_workerPool.IsConnected)
                return (false, "WinCC 未连接");

            try
            {
                bool success = _workerPool.WriteTag(request.TagName, request.Value!);
                return success
                    ? (true, $"写入成功: {request.TagName} = {request.Value}")
                    : (false, $"写入失败: {request.TagName}");
            }
            catch (Exception ex)
            {
                return (false, $"写入异常: {ex.Message}");
            }
        }

        private void HandleSyncTags(object? sender, List<WinccTagConfig> tags)
        {
            // 忽略空列表（客户端用空 SyncTags 做连接探测，不应清空变量列表）
            if (tags.Count == 0) return;

            lock (_tagsLock)
            {
                _tags = tags;
                _tagsDirty = true;
            }
            _previousValues = new Dictionary<string, object?>(tags.Count);
            _isFirstPush = true;
            RaiseLog($"[同步] 客户端同步了 {tags.Count} 个变量");
        }

        private static bool ValuesEqual(object? a, object? b)
        {
            if (a == null && b == null) return true;
            if (a == null || b == null) return false;
            try { return a.Equals(b); }
            catch { return false; }
        }

        private void RaiseStatus(string msg)
        {
            try { StatusChanged?.Invoke(this, msg); } catch { }
        }

        private void RaiseError(string msg)
        {
            try { ErrorOccurred?.Invoke(this, msg); } catch { }
        }

        private void RaiseLog(string msg)
        {
            try { LogMessage?.Invoke(this, msg); } catch { }
        }
    }
}
