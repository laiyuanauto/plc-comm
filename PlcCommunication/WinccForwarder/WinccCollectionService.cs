using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace WinccForwarder
{
    /// <summary>
    /// WinCC 数据采集转发后台服务
    /// </summary>
    public class WinccCollectionService : BackgroundService
    {
        private readonly ILogger<WinccCollectionService> _logger;
        private readonly AppSettings _settings;

        private WinccComClient? _winccClient;
        private TcpForwardServer? _tcpServer;
        private List<WinccTagConfig> _tags;
        private readonly object _tagsLock = new();

        public WinccCollectionService(ILogger<WinccCollectionService> logger, IConfiguration configuration)
        {
            _logger = logger;
            _settings = new AppSettings();
            configuration.GetSection("WinccForwarder").Bind(_settings);
            _tags = _settings.Tags;
        }

        public override Task StartAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("==========================================");
            _logger.LogInformation("    WinCC 数据转发服务 (WinccForwarder)");
            _logger.LogInformation("==========================================");
            _logger.LogInformation("TCP 端口: {Port}", _settings.TcpPort);
            _logger.LogInformation("采集间隔: {Interval}ms", _settings.CollectionIntervalMs);
            _logger.LogInformation("预配置变量数: {Count}", _tags.Count);

            // 初始化 TCP 服务
            _tcpServer = new TcpForwardServer();
            _tcpServer.StatusChanged += (s, msg) => _logger.LogInformation("[TCP] {Message}", msg);
            _tcpServer.ErrorOccurred += (s, msg) => _logger.LogError("[TCP] {Message}", msg);
            _tcpServer.ClientConnected += (s, id) => _logger.LogInformation("[TCP] 客户端连接: {ClientId}", id);
            _tcpServer.ClientDisconnected += (s, id) => _logger.LogWarning("[TCP] 客户端断开: {ClientId}", id);
            _tcpServer.WriteRequested += HandleWriteRequestAsync;
            _tcpServer.SyncTagsRequested += HandleSyncTags;
            _tcpServer.Start(_settings.TcpPort);

            // 初始化 WinCC COM 客户端
            _winccClient = new WinccComClient();
            _winccClient.StatusChanged += (s, msg) => _logger.LogInformation("[WinCC] {Message}", msg);
            _winccClient.ErrorOccurred += (s, msg) => _logger.LogError("[WinCC] {Message}", msg);

            return base.StartAsync(cancellationToken);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            bool wasConnected = false;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // 尝试连接 WinCC
                    if (_winccClient != null && !_winccClient.IsConnected)
                    {
                        if (wasConnected)
                            _logger.LogWarning("[WinCC] 连接丢失，尝试重连...");
                        else
                            _logger.LogInformation("[WinCC] 尝试连接 WinCC Runtime...");

                        bool connected = _winccClient.Connect();
                        if (!connected)
                        {
                            wasConnected = false;
                            await Task.Delay(5000, stoppingToken);
                            continue;
                        }
                        wasConnected = true;
                    }

                    // 读取变量
                    List<WinccTagConfig> currentTags;
                    lock (_tagsLock)
                    {
                        currentTags = new List<WinccTagConfig>(_tags);
                    }

                    if (currentTags.Count > 0 && _winccClient?.IsConnected == true)
                    {
                        var tagNames = currentTags.Select(t => t.Name).ToList();
                        var values = _winccClient.ReadTags(tagNames);

                        var tagDataList = currentTags.Select(tag => new WinccTagData
                        {
                            Name = tag.Name,
                            DataType = tag.DataType,
                            Value = values.GetValueOrDefault(tag.Name),
                            Remark = tag.Remark ?? string.Empty
                        }).ToList();

                        _tcpServer?.PushData(tagDataList);
                    }

                    await Task.Delay(_settings.CollectionIntervalMs, stoppingToken);
                }
                catch (OperationCanceledException) { break; }
                catch (AccessViolationException)
                {
                    _logger.LogError("[WinCC] AccessViolationException，等待 5 秒后重建 COM 客户端...");
                    _winccClient?.Disconnect();
                    wasConnected = false;
                    await Task.Delay(5000, stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError("[错误] {Message}", ex.Message);
                    await Task.Delay(3000, stoppingToken);
                }
            }
        }

        public override Task StopAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("[系统] 服务正在停止...");
            _tcpServer?.Dispose();
            _winccClient?.Dispose();
            _logger.LogInformation("[系统] 服务已停止");
            return base.StopAsync(cancellationToken);
        }

        private async Task<(bool Success, string Message)> HandleWriteRequestAsync(WinccWriteRequest request, string clientId)
        {
            if (_winccClient == null || !_winccClient.IsConnected)
                return (false, "WinCC 未连接");

            try
            {
                bool success = _winccClient.WriteTag(request.TagName, request.Value!);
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
            lock (_tagsLock)
            {
                _tags = tags;
            }
            _logger.LogInformation("[同步] 客户端同步了 {Count} 个变量", tags.Count);
        }
    }
}
